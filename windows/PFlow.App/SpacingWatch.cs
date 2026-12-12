namespace PFlow.Windows;

internal sealed class SpacingWatch : IDisposable
{
    const int WM_QUIT = 0x0012;
    const uint ToUnicodeDoNotChangeState = 0x4u;
    readonly Action<uint, bool, bool, bool, char?> onKey;
    readonly Action onClick;
    readonly Action? onBeforePersonInput;
    readonly Func<Native.HookKey, bool>? activationKey;
    readonly Native.HookProc keyboardCallback, mouseCallback;
    readonly ManualResetEventSlim ready = new();
    IntPtr[] ownWindows = [];
    IntPtr keyboard, mouse, capsule, dismissTarget;
    uint rightClickTime;
    uint threadId;
    volatile bool ended, guarded;
    const uint Renew = 0x8001, Timer = 0x113;
    TaskCompletionSource<bool>? request;
    internal Func<int, Native.HookProc, IntPtr> InstallHook = (id, callback) =>
        Native.SetWindowsHookEx(id, callback, Native.GetModuleHandle(null), 0);

    // Fresh handles prove both callbacks are installed and the message loop is responsive.
    internal bool Arm()
    {
        if (ended || threadId == 0) return false;
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref request, reply);
        return PostThreadMessage(threadId, Renew, 0, 0) && reply.Task.Wait(100) && reply.Task.Result;
    }

    internal void Disarm() => guarded = false;

    void Refresh(bool starting)
    {
        var nextKey = InstallHook(13, keyboardCallback);
        var nextMouse = InstallHook(14, mouseCallback);
        bool intact = keyboard != 0 && Native.UnhookWindowsHookEx(keyboard);
        intact &= mouse != 0 && Native.UnhookWindowsHookEx(mouse);
        keyboard = nextKey;
        mouse = nextMouse;
        bool readyNow = keyboard != 0 && mouse != 0;
        if (starting) { dismissTarget = 0; guarded = readyNow; }
        else if (guarded && (!readyNow || !intact)) {
            guarded = false;
            onBeforePersonInput?.Invoke();
        }
    }

    internal SpacingWatch(Action<uint, bool, bool, bool, char?> onKey, Action onClick, Func<Native.HookKey, bool>? activationKey = null, Action? onBeforePersonInput = null)
    {
        this.onKey = onKey;
        this.onClick = onClick;
        this.activationKey = activationKey;
        this.onBeforePersonInput = onBeforePersonInput;
        keyboardCallback = OnKey;
        mouseCallback = OnMouse;
    }

    internal void AddOwnWindow(IntPtr window, bool isCapsule)
    {
        if (window == IntPtr.Zero) return;
        if (isCapsule) capsule = window;
        lock (this) {
            if (Array.IndexOf(ownWindows, window) >= 0) return;
            var next = new IntPtr[ownWindows.Length + 1];
            Array.Copy(ownWindows, next, ownWindows.Length);
            next[^1] = window;
            Volatile.Write(ref ownWindows, next);
        }
    }

    internal void Start()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "pFlow spacing watch" };
        thread.Start();
        ready.Wait(500);
    }

    void Run()
    {
        threadId = GetCurrentThreadId();
        var timer = SetTimer(0, 0, 500, 0);
        try {
            Refresh(false);
            ready.Set();
            while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0) {
                if (message.Id == Renew) {
                    var reply = Interlocked.Exchange(ref request, null);
                    Refresh(true);
                    reply?.TrySetResult(guarded && timer != 0);
                } else if (message.Id == Timer) {
                    if (guarded) Refresh(false);
                } else DispatchMessage(ref message);
            }
        } finally {
            if (guarded) onBeforePersonInput?.Invoke();
            if (timer != 0) KillTimer(0, timer);
            if (keyboard != IntPtr.Zero) Native.UnhookWindowsHookEx(keyboard);
            if (mouse != IntPtr.Zero) Native.UnhookWindowsHookEx(mouse);
            keyboard = mouse = IntPtr.Zero;
            ended = true;
        }
    }

    IntPtr OnKey(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0) {
            var key = Marshal.PtrToStructure<Native.HookKey>(lp);
            bool own = key.Extra == Native.OwnInputTag;
            bool activation = activationKey?.Invoke(key) == true;
            if (PersonInput.Counts((int)wp.ToInt64(), own, activation)) {
                // A bare Esc immediately following a capsule right-click dismisses nothing.
                // Keep it out of the editor, where it could cancel the composition.
                var target = dismissTarget;
                dismissTarget = 0;
                if (guarded && target != 0 && key.Vk == 0x1B && key.Time - rightClickTime < 1000
                    && target == Native.GetForegroundWindow() && !Down(0x10) && !Down(0x11) && !Down(0x12)
                    && !Down(0x5B) && !Down(0x5C) && Native.GetPhysicalCursorPos(out var pt)
                    && OverCapsule(pt.X, pt.Y)) return 1;
                onBeforePersonInput?.Invoke();
                bool ctrl = Down(0xA2) || Down(0xA3) || Down(0x11);
                bool alt = Down(0xA4) || Down(0xA5) || Down(0x12);
                bool win = Down(0x5B) || Down(0x5C);
                char? typed = null;
                if (!CaretSpacing.IsModifierOnly(key.Vk) && !ctrl && !alt && !win && key.Vk is not (0x20 or 0x09 or 0x0D))
                    typed = TranslateKey(key.Vk, key.Scan);
                onKey(key.Vk, ctrl, alt, win, typed);
            }
        }
        return Native.CallNextHookEx(keyboard, code, wp, lp);
    }

    static char? TranslateKey(uint vk, uint scan)
    {
        var state = new byte[256];
        if (Down(0xA0) || Down(0xA1) || Down(0x10)) state[0x10] = 0x80;
        if ((Native.GetKeyState(0x14) & 0x0001) != 0) state[0x14] = 0x01;
        if ((Native.GetKeyState(0x90) & 0x0001) != 0) state[0x90] = 0x01;
        var buffer = new char[8];
        uint frontThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        IntPtr layout = Native.GetKeyboardLayout(frontThread);
        int count = Native.ToUnicodeEx(vk, scan, state, buffer, buffer.Length, ToUnicodeDoNotChangeState, layout);
        return CaretSpacing.SingleTypedChar(count, buffer);
    }

    IntPtr OnMouse(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0 && PersonInput.Counts((int)wp.ToInt64(), false, false)) {
            var info = Marshal.PtrToStructure<HookMouse>(lp);
            dismissTarget = 0;
            if (guarded && wp == PersonInput.RightDown && OverCapsule(info.X, info.Y)) {
                dismissTarget = Native.GetForegroundWindow();
                rightClickTime = info.Time;
            } else if (!InOwnWindow(info.X, info.Y)) {
                onBeforePersonInput?.Invoke();
                onClick();
            }
        }
        return Native.CallNextHookEx(mouse, code, wp, lp);
    }

    bool OverCapsule(int x, int y) => capsule != 0 && IsWindowVisible(capsule)
        && Native.GetWindowRect(capsule, out var r) && x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;

    bool InOwnWindow(int x, int y)
    {
        var windows = Volatile.Read(ref ownWindows);
        if (windows.Length == 0) return false;
        Span<WorkArea> bounds = stackalloc WorkArea[windows.Length];
        int count = 0;
        foreach (var w in windows) {
            if (w != IntPtr.Zero && IsWindowVisible(w) && Native.GetWindowRect(w, out var r))
                bounds[count++] = new WorkArea(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
        return CaretSpacing.ClickInOwnWindow(x, y, bounds[..count]);
    }

    static bool Down(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (threadId != 0 && !ended) PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)] struct HookMouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct Msg { public IntPtr Window; public uint Id; public IntPtr WParam, LParam; public uint Time; public int X, Y; }
    [DllImport("user32.dll")] static extern nuint SetTimer(IntPtr window, nuint id, uint ms, IntPtr callback);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr window, nuint id);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern int GetMessage(out Msg message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref Msg message);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint message, IntPtr wp, IntPtr lp);
}
