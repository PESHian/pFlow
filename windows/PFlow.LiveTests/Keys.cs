using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using PFlow.Core;
using PFlow.Windows;
using TriggerAction = PFlow.Core.TriggerAction;

// W029 S2 on the VM (Windows 0.1.29). Keys are sent with SendInput and an extra-info tag that pFlow's keyboard hook
// counts as the person's (KeyboardHook.PersonTag), so they pass through the real low-level hook and the real Windows
// key state. The target is a fictional box of the harness's own, in front.
// --keys  W2: hold, double-tap, continuous and Escape with Right Windows, Right Ctrl, F8 and a learned F13; Ctrl+F8
//         passes through as a shortcut; Press a key refuses a chord and A; with a German layout loaded, Right Alt is
//         refused, AltGr+Q types @ with Left Ctrl chosen and starts nothing, Left Ctrl still dictates, and a saved Right
//         Alt is fitted to Right Windows. The layout is unloaded again if the harness loaded it.
// --held  W8: after arrows, F keys, volume keys, AltGr on the German layout and the chosen key used as a shortcut, how
//         long each of pFlow's held-key reads stays true after the last release (want < 100 ms). Win+L and unlock:
//         NOT RUN (the lock screen takes no input from SSH). One line each: HELD <scenario> ready= typing= router= ms.
internal static partial class Program
{
    static bool keysOnly, heldOnly;
    // PersonTag, LoadKeyboardLayout, GetKeyboardLayout and UnloadKeyboardLayout are the harness's own (Diag.cs).
    [DllImport("user32.dll")] static extern IntPtr ActivateKeyboardLayout(IntPtr layout, uint flags);
    [DllImport("user32.dll")] static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[]? layouts);

    // pFlow's reads of Windows' key state before it writes (code: LiveKeyField.ReadyToWrite and InsertionTarget.
    // RequireNoShortcutKeys; LiveKeyField.KeyDown; the activation router's modifiers through KeyboardHook's `held`).
    static readonly (string Name, uint[] Keys)[] HeldReads = [
        ("ready", [0x10, 0x11, 0x12, 0x5B, 0x5C]),
        ("typing", [.. Enumerable.Range(0x08, 0xF7).Select(key => (uint)key)]),
        ("router", [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C])];
    static bool Down(uint key) => Native.GetAsyncKeyState((int)key) < 0;

    static Native.Input Person(ushort vk, bool up, bool extended = false, ushort scan = 0, bool byScan = false) => new() { Type = 1, Data = new() { Keyboard = new() {
        Vk = byScan ? (ushort)0 : vk, Scan = scan != 0 ? scan : (ushort)Native.MapVirtualKey(vk, 0),
        Flags = (up ? Native.KEYEVENTF_KEYUP : 0) | (extended ? Native.KEYEVENTF_EXTENDEDKEY : 0) | (byScan ? 8u : 0), Extra = PersonTag } } };
    static async Task Tap(ushort vk, bool extended = false, int hold = 40) { Native.Send(Person(vk, false, extended)); await Task.Delay(hold); Native.Send(Person(vk, true, extended)); await Task.Delay(40); }

    /// A box of the harness's own, in front, that records the keys reaching it (and with which modifiers).
    static async Task<(Window Window, TextBox Box, List<string> Seen)> KeyTarget()
    {
        var seen = new List<string>();
        var box = new TextBox { AcceptsReturn = false, FontSize = 16 };
        box.PreviewKeyDown += (_, e) => seen.Add(System.Windows.Input.Keyboard.Modifiers + "+" + (e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key));
        var window = new Window { Title = "pflow-fictional-keys", Width = 420, Height = 160, Content = box, Topmost = true };
        window.Show(); await Task.Delay(300);
        IntPtr handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        Front(handle); window.Activate(); box.Focus(); await Task.Delay(300);
        Check("the fictional key box is in front", Native.GetForegroundWindow() == handle);
        return (window, box, seen);
    }

    /// The German layout for the harness's thread (the one in front). Returns the layout and whether the harness loaded it.
    static (IntPtr German, bool Loaded, IntPtr Before) German()
    {
        IntPtr before = GetKeyboardLayout(0);
        var loaded = new IntPtr[Math.Max(GetKeyboardLayoutList(0, null), 1)]; GetKeyboardLayoutList(loaded.Length, loaded);
        IntPtr german = LoadKeyboardLayout("00000407", 1);
        return (german, !loaded.Contains(german), before);
    }
    static void Restore((IntPtr German, bool Loaded, IntPtr Before) layout)
    {
        ActivateKeyboardLayout(layout.Before, 0);
        if (layout.Loaded) Console.WriteLine("German layout unloaded again: " + UnloadKeyboardLayout(layout.German));
    }

    static async Task Keys()
    {
        var actions = new List<TriggerAction>(); var learned = new List<ActivationKey>(); var issues = new List<string>();
        var (window, box, seen) = await KeyTarget();
        KeyboardHook.PersonTag = PersonTag;
        try {
            using var keys = new KeyboardHook(actions.Add, ActivationKeys.DefaultId);
            keys.KeyCaptured += (_, key, issue) => { if (key != null) learned.Add(key); if (issue != null) issues.Add(issue); };
            bool ReadyHeld() => HeldReads[0].Keys.Any(Down);
            async Task Takes(string name, ushort vk, bool extended)
            {
                actions.Clear(); seen.Clear();
                Native.Send(Person(vk, false, extended)); await Task.Delay(200);
                bool heldBack = ReadyHeld(); await Task.Delay(200);
                Native.Send(Person(vk, true, extended)); await Task.Delay(150);
                Check(name + ": hold starts and stops, the held key never reads as held, the box gets nothing",
                    actions.SequenceEqual([TriggerAction.Start, TriggerAction.Stop]) && !heldBack && seen.Count == 0);
                actions.Clear();
                await Tap(vk, extended, 50); await Task.Delay(60); Native.Send(Person(vk, false, extended)); await Task.Delay(60); Native.Send(Person(vk, true, extended)); await Task.Delay(500);
                await Tap(vk, extended, 50);
                Check(name + ": double-tap is continuous, a tap ends it", actions.SequenceEqual([TriggerAction.Start, TriggerAction.Stop, TriggerAction.Continuous, TriggerAction.Stop]) && seen.Count == 0);
                actions.Clear(); await Task.Delay(400);
                Native.Send(Person(vk, false, extended)); await Task.Delay(150); await Tap(0x1B); Native.Send(Person(vk, true, extended)); await Task.Delay(150);
                Check(name + ": Escape cancels the take", actions.SequenceEqual([TriggerAction.Start, TriggerAction.Cancel]));
                Console.WriteLine($"KEYS {name} hold/double-tap/continuous/Escape PASS");
                await Task.Delay(400);
            }
            await Takes("Right Windows", 0x5C, true);
            keys.SelectActivationKey("rightControl"); await Takes("Right Ctrl", 0xA3, true);
            keys.SelectActivationKey("f8"); await Takes("F8", 0x77, false);
            actions.Clear(); seen.Clear();
            Native.Send(Person(0xA2, false)); await Task.Delay(50); await Tap(0x77); Native.Send(Person(0xA2, true)); await Task.Delay(150);
            Check("Ctrl+F8 passes through as a shortcut and starts nothing", actions.Count == 0 && seen.Contains("Control+F8"));
            keys.BeginKeyCapture(); await Tap(0x7C);
            Check("Press a key learns F13", learned.LastOrDefault()?.VirtualKey == 0x7C && !keys.Capturing);
            keys.SelectActivationKey(learned.Last().Id); await Takes("learned F13", 0x7C, false);
            keys.BeginKeyCapture(); Native.Send(Person(0xA2, false)); await Task.Delay(50); Native.Send(Person(0x43, false)); await Task.Delay(100);
            Native.Send(Person(0x43, true)); Native.Send(Person(0xA2, true)); await Task.Delay(150);
            Check("Press a key refuses two keys at once", issues.LastOrDefault() == "Press one key on its own, then release it." && !keys.Capturing && keys.ActivationKey == learned.Last().Id);
            string before = box.Text; keys.BeginKeyCapture(); await Tap(0x41);
            Check("Press a key refuses A, with its reason, and the box gets no a", issues.LastOrDefault() == ActivationKeys.Refusal(0x41, false) && box.Text == before && !keys.Capturing);
            bool hadAltGr = KeyboardLayouts.HasAltGr();
            var layout = German();
            try {
                Check("the probe finds AltGr once a German layout is loaded", layout.German != IntPtr.Zero && KeyboardLayouts.HasAltGr() && keys.LayoutHasAltGr);
                ActivateKeyboardLayout(layout.German, 0); await Task.Delay(200);
                Check("Settings' list leaves Right Alt out", !KeyLabels.Options(keys.ActivationKey, keys.LayoutHasAltGr).Any(key => key.Id == "rightAlt"));
                keys.BeginKeyCapture();
                Native.Send(Person(0xA5, false, true, 0x38, byScan: true)); await Task.Delay(80); Native.Send(Person(0xA5, true, true, 0x38, byScan: true)); await Task.Delay(200);
                Check("Press a key refuses Right Alt (AltGr) with its reason", issues.LastOrDefault() == ActivationKeys.Refusal(0xA5, true) && !keys.Capturing);
                keys.SelectActivationKey("leftControl"); actions.Clear(); string typed = box.Text;
                Native.Send(Person(0xA5, false, true, 0x38, byScan: true)); await Task.Delay(40);
                Native.Send(Person(0x51, false, false, 0x10, byScan: true)); Native.Send(Person(0x51, true, false, 0x10, byScan: true)); await Task.Delay(40);
                Native.Send(Person(0xA5, true, true, 0x38, byScan: true)); await Task.Delay(150);
                Check("Left Ctrl chosen: AltGr+Q types @ and starts nothing", actions.Count == 0 && box.Text == typed + "@");
                await Takes("Left Ctrl (German layout)", 0xA2, false);
                var saved = new Preferences { ActivationKey = "rightAlt" };
                Check("a saved Right Alt is fitted to Right Windows with its note", saved.FitActivationKey(KeyboardLayouts.HasAltGr()) && saved.ActivationKey == ActivationKeys.DefaultId && ActivationKeys.MovedNote(saved.MovedActivationKey) != null);
            } finally { Restore(layout); }
            Console.WriteLine($"KEYS altgr before={hadAltGr} afterUnload={KeyboardLayouts.HasAltGr()}");
        } finally { KeyboardHook.PersonTag = 0; window.Close(); }
    }

    static async Task Held()
    {
        var actions = new List<TriggerAction>();
        var (window, box, seen) = await KeyTarget();
        KeyboardHook.PersonTag = PersonTag;
        var raw = new List<string>(); bool recording = false;
        Native.HookProc watch = (code, wp, lp) => {
            if (code >= 0 && recording) { var key = Marshal.PtrToStructure<Native.HookKey>(lp); raw.Add($"{key.Vk:X2}/{key.Scan:X3}/{key.Flags:X2}/{(key.Extra == PersonTag ? "tag" : "-")}/{((int)wp.ToInt64() is 0x100 or 0x104 ? "down" : "up")}"); }
            return Native.CallNextHookEx(IntPtr.Zero, code, wp, lp);
        };
        IntPtr observer = IntPtr.Zero;
        int over = 0, runs = 0;
        try {
            using var keys = new KeyboardHook(actions.Add, "rightControl");
            // Installed after pFlow's hook, so it is called first and also sees the keys pFlow's hook keeps from the app.
            observer = Native.SetWindowsHookEx(13, watch, Native.GetModuleHandle(null), 0);
            async Task Measure(string name, Func<Task> keysPressed)
            {
                actions.Clear(); seen.Clear(); raw.Clear(); recording = true;
                await keysPressed();
                var clock = Stopwatch.StartNew(); var done = new long?[HeldReads.Length]; string stuck = "none";
                while (clock.ElapsedMilliseconds < 3000 && done.Any(x => x == null)) {
                    for (int i = 0; i < HeldReads.Length; i++) if (done[i] == null && !HeldReads[i].Keys.Any(Down)) done[i] = clock.ElapsedMilliseconds;
                    if (clock.ElapsedMilliseconds >= 100 && stuck == "none") { var down = HeldReads[1].Keys.Where(Down).ToList(); if (down.Count > 0) stuck = string.Join(",", down.Select(key => key.ToString("X2"))); }
                    await Task.Delay(1);
                }
                recording = false; runs++;
                if (done.Any(x => x is null or > 100)) over++;
                Console.WriteLine($"HELD {name} " + string.Join(" ", HeldReads.Select((read, i) => read.Name + "=" + (done[i]?.ToString() ?? ">3000"))) + " ms"
                    + " stuck=" + stuck + " actions=" + string.Join(",", actions) + " seen=" + string.Join(",", seen));
            }
            await Measure("arrows", async () => { for (int round = 0; round < 3; round++) foreach (ushort arrow in new ushort[] { 0x25, 0x26, 0x27, 0x28 }) await Tap(arrow, true, 30); });
            await Measure("fkeys", async () => { foreach (ushort f in new ushort[] { 0x71, 0x76, 0x7C }) await Tap(f, false, 30); });
            await Measure("volume", async () => { await Tap(0xAF, true); await Tap(0xAE, true); await Tap(0xAD, true); await Tap(0xAD, true); });
            await Measure("shortcut-rightctrl-c", async () => { Native.Send(Person(0xA3, false, true)); await Task.Delay(80); await Tap(0x43); Native.Send(Person(0xA3, true, true)); await Task.Delay(20); });
            keys.SelectActivationKey("f8");
            await Measure("shortcut-ctrl-f8", async () => { Native.Send(Person(0xA2, false)); await Task.Delay(50); await Tap(0x77); Native.Send(Person(0xA2, true)); await Task.Delay(20); });
            var layout = German();
            try {
                ActivateKeyboardLayout(layout.German, 0); await Task.Delay(200);
                string text = box.Text;
                await Measure("altgr-q", async () => {
                    Native.Send(Person(0xA5, false, true, 0x38, byScan: true)); await Task.Delay(40);
                    Native.Send(Person(0x51, false, false, 0x10, byScan: true)); await Task.Delay(30); Native.Send(Person(0x51, true, false, 0x10, byScan: true)); await Task.Delay(30);
                    Native.Send(Person(0xA5, true, true, 0x38, byScan: true)); await Task.Delay(20);
                });
                Console.WriteLine("HELD altgr typed=" + (box.Text.Length > text.Length ? "U+" + ((int)box.Text[^1]).ToString("X4") : "nothing") + " raw=" + string.Join(" ", raw));
                // The 0.1.28 problem W2 removes: Right Alt chosen on an AltGr layout holds Windows' Left Ctrl down during the hold.
                keys.SelectActivationKey("rightAlt");
                bool heldWhileDown = false;
                await Measure("rightalt-chosen-altgr-hold", async () => {
                    Native.Send(Person(0xA5, false, true, 0x38, byScan: true)); await Task.Delay(300);
                    heldWhileDown = HeldReads[0].Keys.Any(Down); Native.Send(Person(0xA5, true, true, 0x38, byScan: true)); await Task.Delay(20);
                });
                Console.WriteLine("HELD rightalt-chosen readyHeldWhileDown=" + heldWhileDown + " raw=" + string.Join(" ", raw));
            } finally { Restore(layout); keys.SelectActivationKey("rightControl"); }
            Console.WriteLine("HELD lock NOT RUN: unlocking needs a person at the VM (the lock screen takes no input from SSH)");
            Console.WriteLine($"HELD total scenarios={runs} over100ms={over}");
        } finally { KeyboardHook.PersonTag = 0; if (observer != IntPtr.Zero) Native.UnhookWindowsHookEx(observer); GC.KeepAlive(watch); window.Close(); }
    }
}
