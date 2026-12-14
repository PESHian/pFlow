namespace PFlow.Windows;

internal sealed class KeyboardHook : IDisposable
{
    readonly Native.HookProc callback;
    readonly Action<TriggerAction> action;
    readonly ActivationRouter router;
    readonly Action<Native.Input[]> replay;
    readonly Func<uint, bool> held;
    readonly Func<bool> altGr;
    IntPtr hook;
    readonly object sync = new();
    int disposed;
    long resetGeneration;
    readonly Thread thread;
    System.Windows.Threading.Dispatcher hookDispatcher = null!;
    KeyCapture? capture;
    long lastControlTime = long.MinValue;
    uint lastDown;
    // Left Ctrl chosen: what its press started, held back until the next key event (at most 20 ms), see ProcessKey.
    TriggerAction heldBack;
    long heldBackAt, heldBackSeen;
    System.Windows.Threading.DispatcherTimer? heldBackTimer;
    public bool Enabled { get { lock (sync) return router.Enabled; } set { lock (sync) {
        if (value != router.Enabled) CancelKeyCapture();
        // A start still held back was never posted, so neither is its cancel.
        bool unseen = heldBack != TriggerAction.None; DropHeldBack();
        var action = router.SetEnabled(value); if (!(unseen && action == TriggerAction.Cancel)) Post(action);
    } } }
    public string ActivationKey { get { lock (sync) return router.Selected.Id; } }
    public bool IsActivationKeyDown { get { lock (sync) return held(router.Selected.VirtualKey); } }
    public bool Capturing { get { lock (sync) return capture != null && !capture.Drained; } }
    public bool CanRebind { get { lock (sync) return router.CanRebind && (capture == null || capture.Drained); } }
    public void SelectActivationKey(string id) { lock (sync) { if (!CanRebind) throw new InvalidOperationException("Release the keys and finish key selection first."); router.Select(id); } }
    /// A keyboard layout on this PC types with Right Alt (AltGr): Right Alt is then neither offered nor learned (ActivationKeys.Refusal).
    public bool LayoutHasAltGr => altGr();
    /// Test seam: input a program sends with this extra-info tag counts as the person's (the live checks cannot make
    /// input Windows does not mark as injected). 0, the default, counts no injected input; pFlow's own tag is distinct and never matches.
    internal static nuint PersonTag { get; set; }
    /// W11c: when the key event behind the action being run happened (Environment.TickCount64's clock), or 0 outside one.
    /// A take's 0.3 s minimum counts the key itself: the field lookup at a take's start can hold its actions back.
    public long ActionTime { get; private set; }
    /// W11f: when this hook saw that key event (Environment.TickCount64), or 0 outside one. The router's double-tap window
    /// counts from here, so the wait after a stop does too (TakeStart.FinishWaitMs).
    public long ActionSeen { get; private set; }
    public event Action<uint, uint>? PhysicalKey;
    public event Action<KeyCapture, ActivationKey?, string?>? KeyCaptured;
    public KeyboardHook(Action<TriggerAction> action, string? activationKey = ActivationKeys.DefaultId,
        Action<Native.Input[]>? replay = null, Func<uint, bool>? held = null, Func<bool>? altGr = null)
    {
        this.action = action; callback = OnKey; router = new(activationKey);
        this.replay = replay ?? Native.Send; this.held = held ?? (key => Native.GetAsyncKeyState((int)key) < 0); this.altGr = altGr ?? KeyboardLayouts.HasAltGr;
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() => {
            hookDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            hook = Native.SetWindowsHookEx(13, callback, Native.GetModuleHandle(null), 0);
            ready.Set();
            if (hook == IntPtr.Zero) return;
            try { System.Windows.Threading.Dispatcher.Run(); }
            finally { lock (sync) { DropHeldBack(); Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; } }
        }) { IsBackground = true, Name = "pFlow dictation keys" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); ready.Wait();
        if (hook == IntPtr.Zero) throw new InvalidOperationException("Windows could not start the dictation key listener.");
    }
    public KeyCapture BeginKeyCapture()
    { lock (sync) {
        if (!CanRebind) throw new InvalidOperationException("Finish or cancel dictation and release its key first.");
        capture = new KeyCapture(Enumerable.Range(8,248).Select(x => (uint)x).Where(key => ActivationKeys.IsKey(key) && held(key)), altGr());
        return capture;
     } }
    public void CancelKeyCapture()
    { lock (sync) {
        if (capture is { } current && current.Cancel()) Report(current,null,"Key selection canceled.");
        if (capture?.Drained == true) capture = null;
     } }
    void Report(KeyCapture owner, ActivationKey? key, string? issue) => Application.Current.Dispatcher.BeginInvoke(() => KeyCaptured?.Invoke(owner,key,issue));
    void Post(TriggerAction value, long at = 0, long seen = 0)
    {
        if (value == TriggerAction.None) return;
        long generation = Volatile.Read(ref resetGeneration);
        long now = Environment.TickCount64;
        if (at == 0) at = now;
        if (seen == 0) seen = now;
        Application.Current.Dispatcher.BeginInvoke(() => {
            if (value != TriggerAction.Cancel && generation != Volatile.Read(ref resetGeneration)) return;
            long outer = ActionTime, outerSeen = ActionSeen; ActionTime = at; ActionSeen = seen;
            try { action(value); } finally { ActionTime = outer; ActionSeen = outerSeen; }
        });
    }
    /// When a key event happened, from its own timestamp: the hook itself can run late while pFlow's thread is busy.
    static long EventTime(Native.HookKey key, long now)
    {
        uint age = unchecked((uint)now - key.Time);
        return key.Time != 0 && age < 5000 ? now - age : now;
    }
    IntPtr OnKey(int code, IntPtr wp, IntPtr lp)
    {
        if (code < 0) return Native.CallNextHookEx(hook, code, wp, lp);
        var key = Marshal.PtrToStructure<Native.HookKey>(lp);
        bool down = wp.ToInt64() is 0x100 or 0x104;
        if (ProcessKey(key, down, Environment.TickCount64)) return (IntPtr)1;
        return Native.CallNextHookEx(hook, code, wp, lp);
    }
    internal static uint Normalize(Native.HookKey key) => key.Vk switch {
        0x11 => (key.Flags & 1) != 0 ? 0xA3u : 0xA2u,
        0x12 => (key.Flags & 1) != 0 ? 0xA5u : 0xA4u,
        0x10 => (key.Scan & 255) == 0x36 ? 0xA1u : 0xA0u,
        _ => key.Vk
    };
    internal static Action<uint, long>? KeySeen { get; set; }
    internal bool ProcessKey(Native.HookKey key, bool down, long time)
    {
        ActivationKey? replayKey;
        bool consume;
        lock (sync) consume = RouteKey(key, down, time, out replayKey);
        if (replayKey is { } selected) {
            try { replay([selected.ScanCode == 0 ? Native.Key((ushort)selected.VirtualKey, extended:selected.Extended) : Native.ScanKey((ushort)selected.ScanCode, selected.Extended)]); }
            catch (InvalidOperationException) { lock (sync) { router.ReplayFailed(); Post(TriggerAction.Cancel); } return true; }
        }
        return consume;
    }
    bool RouteKey(Native.HookKey key, bool down, long time, out ActivationKey? replayKey)
    {
        replayKey = null;
        KeySeen?.Invoke(key.Vk, time);
        bool injected = (key.Flags & 0x10) != 0 && !(PersonTag != 0 && key.Extra == PersonTag), extended = (key.Flags & 1) != 0;
        uint code = Normalize(key), scan = key.Scan & 255;
        long stamp = key.Time == 0 ? time : key.Time;
        bool altGr = code == 0xA5 && down && lastDown == 0xA2 && lastControlTime == stamp;
        if (down && (!injected || code == 0xA2 && scan == 0x1D)) { lastDown = code; if (code == 0xA2) lastControlTime = stamp; }
        if (capture is { } learning) {
            var learned = learning.Process(code,scan,extended,down,injected,stamp);
            if (learning.Drained) capture = null;
            if (learned.Key != null || learned.Issue != null) Report(learning,learned.Key,learned.Issue);
            return learned.Consume;
        }
        if (!injected && down && (code == 0x5B || router.Selected.Matches(code,scan,extended) || ActivationKeys.Choices.Any(choice => choice.VirtualKey == code)))
            Application.Current.Dispatcher.BeginInvoke(() => PhysicalKey?.Invoke(code,scan));
        bool Held(uint modifier) => !(altGr && router.Selected.VirtualKey == 0xA5 && modifier == 0xA2) && held(modifier);
        // AltGr sends the layout's Left Ctrl first. Windows marks it (scan 0x21D) and the router lets it pass untouched.
        // Where the mark is missing, a Left Ctrl press that starts a take is held back until this next event: a Right Alt
        // with that Ctrl's timestamp makes it AltGr's after all, so neither the start nor the cancel it brings is posted
        // (the router's replay gives Windows the Ctrl back, so the character still types).
        var waited = heldBack; long waitedAt = heldBackAt, waitedSeen = heldBackSeen; DropHeldBack();
        bool altGrAfterAll = waited != TriggerAction.None && altGr && !injected;
        if (!altGrAfterAll) Post(waited, waitedAt, waitedSeen);
        long at = EventTime(key, time);
        var route = router.Process(code,down,injected,time,Held,key.Scan,extended);
        replayKey = route.Replay;
        if (altGrAfterAll && route.Action == TriggerAction.Cancel) return route.Consume;
        if (route.Action is TriggerAction.Start or TriggerAction.Continuous && code == 0xA2 && down && !injected && router.Selected.VirtualKey == 0xA2) {
            heldBack = route.Action; heldBackAt = at; heldBackSeen = time;
            (heldBackTimer ??= new(TimeSpan.FromMilliseconds(20), System.Windows.Threading.DispatcherPriority.Send, (_, _) => { lock (sync) { var action = heldBack; long pressed = heldBackAt, seen = heldBackSeen; DropHeldBack(); Post(action, pressed, seen); } }, hookDispatcher)).Start();
            return route.Consume;
        }
        Post(route.Action, at, time); return route.Consume;
     }
    void DropHeldBack() { heldBack = TriggerAction.None; heldBackTimer?.Stop(); }
    /// The selected activation key, as a low-level hook sees it (InputWatch, on its own thread: reads the selection only).
    internal bool IsActivationKey(Native.HookKey key) => router.Selected.Matches(Normalize(key), key.Scan & 255, (key.Flags & 1) != 0);
    public void Reset() { lock (sync) { DropHeldBack(); Interlocked.Increment(ref resetGeneration); router.Reset(); } }
    public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) != 0) return; hookDispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Send); if (Thread.CurrentThread != thread) thread.Join(); lock (sync) capture = null; }
}
