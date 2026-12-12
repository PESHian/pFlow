using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.LiveTests;
using PFlow.Windows;
using TriggerAction = PFlow.Core.TriggerAction;

// W1 real-app pass line: drives PFlow.Windows.Program's real take path (OnTrigger, ShowLive, UpdatePreview,
// Finish, EndLive, Cancel, SpacingWatch, TextServiceHost, LiveCursorSession) over the installed TSF DLL.
internal static partial class Program
{
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out W1Rect rect);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);
    [DllImport("user32.dll", EntryPoint = "GetGUIThreadInfo")] static extern bool W1GetGUIThreadInfo(uint threadId, ref W1GuiThreadInfo info);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref W1Point pt);
    delegate bool W1EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "EnumWindows")] static extern bool W1EnumWindows(W1EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")] static extern bool W1IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] static extern int W1GetClassName(IntPtr hwnd, System.Text.StringBuilder sb, int cap);
    static string W1ClassName(IntPtr hwnd) { var sb = new System.Text.StringBuilder(128); int n = W1GetClassName(hwnd, sb, sb.Capacity); return n > 0 ? sb.ToString() : ""; }
    [StructLayout(LayoutKind.Sequential)] struct W1Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct W1Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct W1GuiThreadInfo
    {
        public uint cbSize, flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public W1Rect rcCaret;
    }

    const BindingFlags AppFields = BindingFlags.Instance | BindingFlags.NonPublic;
    static async Task CheckCapsulePosition()
    {
        var area = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var desk = new Window { WindowStyle = WindowStyle.None, WindowState = WindowState.Maximized,
            Background = System.Windows.Media.Brushes.SlateGray };
        desk.Show();
        string dir = Path.Combine(root, "scale-" + Guid.NewGuid());
        try {
            foreach (bool saved in new[] { false, true }) {
                var store = new StateStore(dir);
                if (saved) {
                    store.Preferences.CapsuleX = area.Left + 230;
                    store.Preferences.CapsuleY = area.Bottom - 180;
                    store.Preferences.CapsulePositionVersion = 1;
                    store.SavePreferences();
                }
                var capsule = new Capsule(new StateStore(dir));
                try {
                    capsule.Set(Phase.Recording); await Task.Delay(550);
                    GetWindowRect(capsule.Handle, out var r);
                    int height = r.Bottom - r.Top, width = r.Right - r.Left;
                    int x = saved ? area.Left + 230 : area.Left + (area.Width - width) / 2;
                    int y = saved ? area.Bottom - 180 : area.Bottom - (int)Math.Round(height * 2.25);
                    uint dpi = GetDpiForWindow(capsule.Handle);
                    Console.WriteLine($"W1_PLACE saved={saved} dpi={dpi} gap={area.Bottom - r.Bottom} expected={area.Bottom - y - height} dx={r.Left - x} dy={r.Top - y}");
                    using var bmp = new Bitmap(area.Width, area.Height);
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
                    bmp.Save(Path.Combine(root, $"capsule-150-{saved}.png"));
                    Check("150 percent position", dpi == 144 && Math.Abs(r.Top - y) <= 1 && Math.Abs(r.Left - x) <= 1);
                } finally { capsule.Close(); }
            }
        } finally { desk.Close(); }
    }

    static void W1GuardChecks()
    {
        var blank = new int[128 * 24];
        var blink = new int[blank.Length];
        for (int i = 0; i < 24; i++) blink[i * 128] = 0xffffff;
        var ink = Enumerable.Repeat(0xffffff, blank.Length).ToArray();
        Check("ack without paint fails even with blinking caret", !Painted(true, PaintedColumns(128, blank, blink, ink, [])));
        Check("Live Off motion excluded", !Painted(true, PaintedColumns(128, blank, ink, ink, Enumerable.Range(0, ink.Length).ToHashSet())));
        Check("paint requires ack", !Painted(false, 40));

        foreach (var (profile, json, show) in new[] {
            ("fresh", (string?)null, true), ("legacy", "{}", true), ("off", "{\"liveTextMode\":\"off\"}", false),
            ("unknown", "{\"liveTextMode\":\"bad\"}", false), ("alias", "{\"liveTextMode\":\"preview\"}", true),
            ("show", "{\"liveTextMode\":\"show\"}", true), ("corrupt", "{", false)
        }) {
            string dir = Directory.CreateDirectory(Path.Combine(root, profile + Guid.NewGuid())).FullName;
            string file = Path.Combine(dir, "settings.json");
            if (json != null) File.WriteAllText(file, json);
            try {
                var prefs = new StateStore(dir).Preferences;
                Check("profile " + profile, profile != "corrupt" && LiveTextModes.ShowsPreview(prefs.LiveTextMode) == show);
            } catch (System.Text.Json.JsonException) when (profile == "corrupt") {
                Check("corrupt preserved", File.ReadAllText(file) == json);
            }
        }
    }

    static string CharKind(string s)
    {
        if (s.Length == 0) return "none";
        var kinds = new List<string>();
        foreach (char c in s) {
            if (c is '\r' or '\n') kinds.Add("lineBreak");
            else if (char.IsWhiteSpace(c)) kinds.Add("space");
            else kinds.Add("other");
        }
        return string.Join(",", kinds);
    }

    static Rectangle CaretArea(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out var wr);
        int x = wr.Left + 8, y = wr.Top + 40;
        int w = Math.Max(80, (wr.Right - wr.Left) - 16);
        int h = Math.Max(80, (wr.Bottom - wr.Top) - 52);

        uint tid = Native.GetWindowThreadProcessId(hwnd, out _);
        var gi = new W1GuiThreadInfo { cbSize = (uint)Marshal.SizeOf<W1GuiThreadInfo>() };
        if (tid != 0 && W1GetGUIThreadInfo(tid, ref gi) && gi.hwndCaret != IntPtr.Zero
            && (gi.rcCaret.Right > gi.rcCaret.Left || gi.rcCaret.Bottom > gi.rcCaret.Top)) {
            var pt = new W1Point { X = gi.rcCaret.Left, Y = gi.rcCaret.Top };
            if (ClientToScreen(gi.hwndCaret, ref pt)) {
                int caretH = Math.Max(20, gi.rcCaret.Bottom - gi.rcCaret.Top);
                int cx = Math.Clamp(pt.X - 40, wr.Left, Math.Max(wr.Left, wr.Right - 120));
                int cy = Math.Clamp(pt.Y - 24, wr.Top, Math.Max(wr.Top, wr.Bottom - 80));
                int cw = Math.Min(480, Math.Max(120, wr.Right - cx));
                int ch = Math.Min(Math.Max(90, caretH * 3), Math.Max(80, wr.Bottom - cy));
                x = cx; y = cy; w = cw; h = ch;
            }
        }
        return new Rectangle(x, y, w, h);
    }

    // Keep the original screen coordinates even when composition moves the caret.
    static int[] Frame(Rectangle area)
    {
        using var bmp = new Bitmap(area.Width, area.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
        var data = bmp.LockBits(new Rectangle(System.Drawing.Point.Empty, area.Size),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var pixels = new int[area.Width * area.Height];
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        bmp.UnlockBits(data);
        return pixels;
    }

    // The exact final insertion supplies the ink mask for editors that hide their caret.
    // Require a run of glyphs in that mask, excluding motion also seen during Live Off.
    static int PaintedColumns(int width, int[] before, int[] mid, int[] final, HashSet<int> noise)
    {
        var bands = new Dictionary<int, Dictionary<int, int>>();
        static int Light(int pixel) => (pixel & 255) + ((pixel >> 8) & 255) + ((pixel >> 16) & 255);
        for (int i = 0; i < before.Length; i++) {
            int delta = Light(mid[i]) - Light(before[i]);
            if (Math.Abs(delta) < 160 || noise.Contains(i)) continue;
            int landed = Light(final[i]) - Light(before[i]);
            if (Math.Abs(landed) < 160 || Math.Sign(delta) != Math.Sign(landed)) continue;
            int row = i / width / 16;
            if (!bands.TryGetValue(row, out var columns)) bands[row] = columns = new();
            int col = i % width;
            columns[col] = columns.GetValueOrDefault(col) + 1;
        }
        return bands.Values.Select(c => c.Values.Count(hits => hits >= 2)).DefaultIfEmpty().Max();
    }

    static bool Painted(bool acknowledged, int columns) => acknowledged && columns >= 18;

    static async Task W1PassLine()
    {
        string appArg = "all";
        for (int i = 0; i < harnessArgs.Length - 1; i++)
            if (harnessArgs[i] == "--app") appArg = harnessArgs[i + 1].ToLowerInvariant();

        if (appArg == "stress") { await RunStress(); return; }
        if (appArg == "pipe-refusal") { await RunPipeRefusal(); return; }
        if (appArg == "sizelimit") { await RunSizeLimit(); return; }
        if (appArg == "helper-checks") { await RunHelperChecks(); return; }

        if (appArg == "scale") { await CheckCapsulePosition(); return; }
        if (appArg == "guards") { W1GuardChecks(); return; }

        string assets = Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "pFlow", "engine"))
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "pFlow")
            : PackageAssets;
        string wavDir = Directory.Exists(@"C:\pflow-w1") ? @"C:\pflow-w1" : root;
        string wav1 = File.Exists(Path.Combine(wavDir, "take1.wav")) ? Path.Combine(wavDir, "take1.wav") : Path.Combine(root, "short-fictional.wav");
        string wav2 = File.Exists(Path.Combine(wavDir, "take2.wav")) ? Path.Combine(wavDir, "take2.wav") : Path.Combine(root, "short-fictional.wav");
        string wavLong = File.Exists(Path.Combine(wavDir, "take_live.wav")) ? Path.Combine(wavDir, "take_live.wav") : wav1;

        string directory = Path.Combine(root, "w1-passline-real-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(directory);
        var app = (PFlow.Windows.Program)Application.Current;
        var store = new StateStore(directory);
        store.Preferences.Language = "en";
        store.Preferences.Sounds = false;
        store.Preferences.CopyDictationToClipboard = false;
        Check("fresh profile starts on Show", store.Preferences.LiveTextMode == LiveTextModes.Show);
        store.Preferences.Cleanup = false;
        store.Preferences.Paragraphs = false;
        store.Preferences.Templates.Clear();
        store.Preferences.ActiveTemplateId = null;
        store.Preferences.ActivationKey = "rightAlt";
        store.SavePreferences();

        var diag = new DiagnosticRecorder();
        Diagnostics.Recorder = diag;
        var logLines = new List<string>();
        var logLock = new object();
        var log = TroubleshootingLog.Start(directory, true, diag);
        InsertionLog.Log = log;
        diag.Compact = line => { InsertionLog.Append(line); lock (logLock) logLines.Add(line); };

        await using var whisper = new Whisper(directory, assets);
        await whisper.Prewarm();
        var textModel = new LocalTextModel(directory, assets);
        var capsule = new Capsule(store);
        var preview = new LivePreview(store) { KeepOpen = true };
        var prompt = new PromptCard(store);
        using var textServiceHost = new TextServiceHost();
        textServiceHost.Start();
        Check("TextServiceHost claimed FirstPipeInstance", textServiceHost.PipeAvailable);

        var caretSpacing = (CaretSpacing)typeof(PFlow.Windows.Program).GetField("caretSpacing", AppFields)!.GetValue(app)!;
        var onTrigger = (Action<TriggerAction>)Delegate.CreateDelegate(typeof(Action<TriggerAction>), app,
            typeof(PFlow.Windows.Program).GetMethod("OnTrigger", AppFields)!);
        var cancelMethod = (Action)Delegate.CreateDelegate(typeof(Action), app,
            typeof(PFlow.Windows.Program).GetMethod("Cancel", AppFields)!);

        capsule.ToggleRecording += (Action)Delegate.CreateDelegate(typeof(Action), app,
            typeof(PFlow.Windows.Program).GetMethod("ToggleRecording", AppFields)!);
        capsule.Cancel += cancelMethod;
        KeyboardHook.PersonTag = PersonTag;
        using var keys = new KeyboardHook(onTrigger, "rightAlt") { Enabled = true };
        using var spacingWatch = app.CreateSpacingWatch(keys.IsActivationKey);

        foreach (var (name, val) in new (string, object)[] {
            ("store", store), ("whisper", whisper), ("textModel", textModel),
            ("capsule", capsule), ("preview", preview), ("prompt", prompt),
            ("keyboard", keys), ("textService", textServiceHost), ("spacingWatch", spacingWatch)
        }) typeof(PFlow.Windows.Program).GetField(name, AppFields)!.SetValue(app, val);

        foreach (Window w in new Window[] { capsule, preview, prompt }) {
            IntPtr h = new WindowInteropHelper(w).EnsureHandle();
            InsertionTarget.RefusedWindows.Add(h);
            if (w != preview) spacingWatch.AddOwnWindow(h);
        }
        var restoreTimer = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromMilliseconds(200),
            System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => ClipboardLease.RestorePending(),
            app.Dispatcher);
        restoreTimer.Start();
        spacingWatch.Start();

        var stealWin = new Window { Title = "pFlow w1 focus steal", Width = 280, Height = 120, Left = 40, Top = 40, Content = new TextBox { Text = "" } };
        stealWin.Show();
        IntPtr stealHwnd = new WindowInteropHelper(stealWin).Handle;
        stealWin.Hide();

        HashSet<int>? noise = null;
        int leftovers = 0;
        void CountLeftover(string line) { if (line.EndsWith("live: leftover=1")) Interlocked.Increment(ref leftovers); }
        InsertionLog.Written += CountLeftover;
        const string marker = "pflow w1 fictional clipboard marker";

        Phase AppPhase() => (Phase)typeof(PFlow.Windows.Program).GetField("phase", AppFields)!.GetValue(app)!;
        bool AppBusy() => ((OperationGate)typeof(PFlow.Windows.Program).GetField("operations", AppFields)!.GetValue(app)!).Busy;
        LiveCursorSession? AppLiveCursor() => (LiveCursorSession?)typeof(PFlow.Windows.Program).GetField("liveCursor", AppFields)!.GetValue(app);
        bool AppPreviewActive() => (bool)typeof(PFlow.Windows.Program).GetField("previewBackupActive", AppFields)!.GetValue(app)!;
        bool AppPromptVisible() => prompt.IsVisible;

        async Task<(bool StartedCursor, int ConfirmedShown, uint MaxChars, int PaintColumns, bool PreviewShown, bool HistoryAdded, string FinalText, bool PromptShown)>
            RunRealAppTake(string label, IntPtr win, string wavPath, bool continuous, string mode,
                Func<LiveCursorSession, Task<bool>>? interrupt = null)
        {
            if (store.Preferences.LiveTextMode != mode) store.Preferences.LiveTextMode = mode;
            int histBefore = store.History.Count;
            byte[] pcm = Pcm(wavPath);
            WaveRecorder.TestAudioPcm = () => pcm;
            WaveRecorder.TestAudioFinished = false;

            await Front(win, label);
            await Task.Delay(250);
            await DocsClipboard(marker);

            var area = CaretArea(win);
            var before = Frame(area);
            int[]? mid = null, late = null;
            int maxPaintColumns = 0;
            bool previewSeen = false;
            bool startedCursor = false;
            int confirmedShown = 0;
            uint maxChars = 0;
            bool midSampled = false;
            bool canceled = false;

            // Real trigger key into Program's real KeyboardHook -> Program.OnTrigger.
            if (continuous) {
                Native.Send(Person(0xA5, false, true)); await Task.Delay(45);
                Native.Send(Person(0xA5, true, true)); await Task.Delay(90);
                Native.Send(Person(0xA5, false, true)); await Task.Delay(45);
                Native.Send(Person(0xA5, true, true));
            } else {
                Native.Send(Person(0xA5, false, true));
            }

            // Wait for Program.OnTrigger to start recording (up to 4s).
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 4000 && AppPhase() is not (Phase.Recording or Phase.Continuous))
                await Task.Delay(20);
            var activeCursor = AppLiveCursor();
            startedCursor = activeCursor?.UsingCursor == true;

            // Let fictional audio stream through WaveRecorder -> LiveRecognizer -> Program.ShowLive -> LiveCursorSession.
            var takeWatch = Stopwatch.StartNew();
            while (takeWatch.ElapsedMilliseconds < 25000) {
                if (AppPreviewActive() || preview.IsVisible) previewSeen = true;
                activeCursor = AppLiveCursor();
                if (activeCursor != null) {
                    confirmedShown = Math.Max(confirmedShown, activeCursor.ConfirmedShownUpdates);
                    maxChars = Math.Max(maxChars, activeCursor.MaxConfirmedChars);
                    if (activeCursor.UsingCursor) startedCursor = true;
                }
                if (mode == LiveTextModes.Off && mid == null && takeWatch.ElapsedMilliseconds > 900)
                    mid = Frame(area);
                if (!midSampled && activeCursor != null && activeCursor.ConfirmedShownUpdates >= 1) {
                    await Task.Delay(250);
                    if (Native.GetForegroundWindow() == win) mid = Frame(area);
                    if (AppPreviewActive() || preview.IsVisible) previewSeen = true;
                    midSampled = true;
                    if (interrupt != null) {
                        canceled = await interrupt(activeCursor);
                        if (AppPreviewActive() || preview.IsVisible) previewSeen = true;
                        if (canceled) break;
                    }
                }
                if (WaveRecorder.TestAudioFinished && takeWatch.ElapsedMilliseconds > 800) {
                    if (interrupt != null && !midSampled && activeCursor != null) {
                        canceled = await interrupt(activeCursor);
                        if (AppPreviewActive() || preview.IsVisible) previewSeen = true;
                        midSampled = true;
                        if (canceled) break;
                    }
                    await Task.Delay(350);
                    if (interrupt == null && Native.GetForegroundWindow() == win &&
                        (mode == LiveTextModes.Off || activeCursor?.IsComposingActive == true))
                        late = Frame(area);
                    break;
                }
                await Task.Delay(35);
            }

            if (activeCursor != null) {
                confirmedShown = Math.Max(confirmedShown, activeCursor.ConfirmedShownUpdates);
                maxChars = Math.Max(maxChars, activeCursor.MaxConfirmedChars);
            }
            if (AppPreviewActive() || preview.IsVisible) previewSeen = true;

            if (canceled) {
                if (!continuous) Native.Send(Person(0xA5, true, true));
                cancelMethod();
                await Task.Delay(250);
                while (AppBusy()) await Task.Delay(30);
                WaveRecorder.TestAudioPcm = null;
                return (startedCursor, confirmedShown, maxChars, maxPaintColumns, previewSeen, false, "", AppPromptVisible());
            }

            // Release trigger key (or second tap for continuous) to trigger Program.DelayedFinish -> Program.Finish.
            if (continuous) {
                Native.Send(Person(0xA5, false, true)); await Task.Delay(45);
                Native.Send(Person(0xA5, true, true));
            } else {
                Native.Send(Person(0xA5, true, true));
            }

            var waitEnd = Stopwatch.StartNew();
            while (waitEnd.ElapsedMilliseconds < 45000 && (AppBusy() || AppPhase() is Phase.Recording or Phase.Continuous or Phase.Processing or Phase.Inserting)) {
                if (AppPreviewActive() || preview.IsVisible) previewSeen = true;
                await Task.Delay(50);
            }
            await Task.Delay(300);
            WaveRecorder.TestAudioPcm = null;
            if (mid != null && Native.GetForegroundWindow() == win) {
                if (label.EndsWith("-control")) {
                    noise = new();
                    for (int i = 0; i < mid.Length; i++)
                        if (before[i] != mid[i] || late != null && before[i] != late[i]) noise.Add(i);
                } else if (noise != null && interrupt == null) {
                    var final = Frame(area);
                    int earlyColumns = PaintedColumns(area.Width, before, mid, final, noise);
                    int lateColumns = late == null ? 0 : PaintedColumns(area.Width, before, late, final, noise);
                    maxPaintColumns = Math.Max(earlyColumns, lateColumns);
                    Console.WriteLine($"W1_PAINT {label} early={earlyColumns} late={lateColumns}");
                }
            }
            bool histAdded = store.History.Count > histBefore;
            string finalText = histAdded ? store.History[0].Text : "";
            return (startedCursor, confirmedShown, maxChars, maxPaintColumns, previewSeen, histAdded, finalText, AppPromptVisible());
        }

        async Task MeasureSizes(string name, IntPtr win, Func<Task> clear, Func<Task<string>> read, bool terminator)
        {
            async Task<string> Document()
            {
                string text = name == "VSCode" ? await DocsSnapshot(false) : await read();
                return terminator ? DocsMatch.TrimSingleTerminator(text) : text;
            }

            // Run only in the measurement build, with 32768-byte frames in both codecs.
            Check("size probe requires extended frames", TextServiceProtocol.MaxMarkUtf8Bytes >= 32000);
            bool passed = true;
            Native.GetWindowThreadProcessId(win, out uint pid);
            LiveCursorSession Start()
            {
                var hit = textServiceHost.QueryFocus(pid, win.ToInt64(), waitMs: 500);
                Check("measurement focus", hit?.Report.CanCompose == true && spacingWatch.Arm());
                var report = hit!.Value.Report;
                var facts = new LiveCursorStartFacts(true, true, true, win.ToInt64(), pid, report.WindowHandle,
                    report.ProcessId, true, false, false, false, false, true, false);
                var session = new LiveCursorSession(textServiceHost, () => { }, _ => { }, () => { }, maxBytes: 32000);
                Check("measurement started", session.BeginTake(facts, hit.Value.ConnectionId, report.ContextId));
                return session;
            }

            const string line = "Fictional garden lights shine over quiet paths in the evening. ";
            string script = string.Concat(Enumerable.Repeat(line, 600));
            foreach (int size in new[] { 4000, 8000, 16000, 24000, 32000 }) {
                await clear();
                DocsText("Seed "); await Task.Delay(450);
                var target = InsertionTarget.Capture();
                using var session = Start();
                var timings = new List<double>();
                bool responsive = true;
                var sw = new Stopwatch();
                double ms = 0;
                void Ack(long id, TextServiceAck ack) { if (ack.CharCount > 0) Volatile.Write(ref ms, sw.Elapsed.TotalMilliseconds); }
                textServiceHost.AckReceived += Ack;
                // Sample the last 200 bytes of each size band at 5 bytes per 300 ms.
                for (int bytes = size - 195; bytes <= size; bytes += 5) {
                    Volatile.Write(ref ms, 0);
                    string update = script[..bytes];
                    sw.Restart();
                    session.ApplyUpdate(update);
                    while (session.UsingCursor && session.MaxConfirmedChars < bytes && sw.ElapsedMilliseconds < 1100)
                        await Task.Delay(5);
                    responsive &= InsertionTarget.Answers(win, 150);
                    if (session.MaxConfirmedChars != bytes || Volatile.Read(ref ms) <= 0) break;
                    timings.Add(Volatile.Read(ref ms));
                    await Task.Delay(Math.Max(1, 300 - (int)sw.ElapsedMilliseconds));
                }
                textServiceHost.AckReceived -= Ack;
                var cleared = await session.ClearBeforePasteAsync(default);
                bool clean = cleared.Cleared && !cleared.RefuseComposing && !session.LeftoverReported && await Document() == "Seed ";
                bool final = false;
                if (clean) {
                    string text = script[..(size-1)] + "z";
                    await DocsClipboard(marker);
                    var result = await target.DeliverTake(text, capsule.Handle, false, new(), () => false, default, liveClear: _ => Task.FromResult(cleared));
                    await Task.Delay(500);
                    final = result.Sent && await Document() == "Seed " + text;
                }
                await clear();
                DocsText("Seed "); await Task.Delay(450);
                using var cancel = Start();
                cancel.ApplyUpdate(script[..size]);
                await Task.Delay(600);
                cancel.CancelTake();
                await Task.Delay(300);
                bool canceled = cancel.MaxConfirmedChars == size && !cancel.LeftoverReported && await Document() == "Seed ";
                timings.Sort();
                double Quantile(double q) => timings.Count == 0 ? -1 : timings[(int)Math.Ceiling(q * timings.Count) - 1];
                passed &= timings.Count == 40 && responsive && clean && final && canceled && Quantile(.95) < 150;
                Console.WriteLine($"W1_SIZE {name} bytes={size} n={timings.Count} median={Quantile(.5):F1} p95={Quantile(.95):F1} responsive={responsive} clear={clean} final={final} cancel={canceled}");
            }
            await clear();
            Check("all size bands", passed);
        }

        async Task RunAppPassLine(string appName, IntPtr win, Func<Task> clearField, Func<Task<string>> readField, Action clickEdit, bool stripTrailingBreak = false)
        {
            Console.WriteLine($"=== W1 APP START {appName} ===");
            await Front(win, appName);
            clickEdit();
            await Task.Delay(600);
            await clearField();
            caretSpacing.OnWindowChanged(win.ToInt64());

            if (harnessArgs.Contains("--sizes")) {
                await MeasureSizes(appName, win, clearField, readField, stripTrailingBreak);
                return;
            }
            noise = null;
            var control = await RunRealAppTake(appName + "-control", win, wav1, false, LiveTextModes.Off);
            string controlText = await readField();
            if (stripTrailingBreak) controlText = DocsMatch.TrimSingleTerminator(controlText);
            bool controlExact = DocsMatch.Exact(controlText, control.FinalText, true);
            Console.WriteLine($"W1_CONTROL {appName} cursor={control.StartedCursor} preview={control.PreviewShown} history={control.HistoryAdded} sampled={noise != null} exact={controlExact} len={controlText.Length} expected={control.FinalText.Length}");
            Check(appName + " Live Off control", !control.StartedCursor && !control.PreviewShown && control.HistoryAdded &&
                controlExact && noise != null);
            await clearField();

            // 1. 20 takes in a row with live words on (10 held, 10 double-tap).
            string expected = "";
            bool checksPassed = true;
            int cursorTakes = 0, previewTakes = 0, minShown = int.MaxValue, minChars = int.MaxValue, minColumns = int.MaxValue;
            for (int take = 1; take <= 20; take++) {
                bool continuous = take > 10;
                string wav = (take % 2 == 1) ? wav1 : wav2;
                var r = await RunRealAppTake($"{appName}-take{take}", win, wav, continuous, LiveTextModes.Show);
                bool clipOk = DocsRead() == marker;
                expected = take == 1 ? r.FinalText : expected + " " + r.FinalText;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool exact = DocsMatch.Exact(actual, expected, allowSingleSentenceSpace: true);
                bool liveAtCursor = r.StartedCursor && Painted(r.ConfirmedShown >= 1 && r.MaxChars > 0, r.PaintColumns) && !r.PreviewShown;
                if (liveAtCursor) cursorTakes++;
                if (r.PreviewShown) previewTakes++;
                minShown = Math.Min(minShown, r.ConfirmedShown);
                minChars = Math.Min(minChars, (int)r.MaxChars);
                minColumns = Math.Min(minColumns, r.PaintColumns);
                bool deliveryOk = r.HistoryAdded && !r.PromptShown && exact && clipOk;
                Console.WriteLine($"W1_TAKE {appName} {take}/20 held={!continuous} cursor={r.StartedCursor} shown={r.ConfirmedShown} maxChars={r.MaxChars} columns={r.PaintColumns} preview={r.PreviewShown} exact={exact} clip={clipOk} visible={liveAtCursor} ok={liveAtCursor && deliveryOk}");
                if (!deliveryOk) {
                    int pre = 0; while (pre < actual.Length && pre < expected.Length && actual[pre] == expected[pre]) pre++;
                    int suf = 0; while (suf < actual.Length - pre && suf < expected.Length - pre && actual[actual.Length - 1 - suf] == expected[expected.Length - 1 - suf]) suf++;
                    Console.WriteLine($"W1_FAIL {appName} {take}/20 hist={r.HistoryAdded} prompt={r.PromptShown} actLen={actual.Length} expLen={expected.Length} pre={pre} suf={suf} finalLen={r.FinalText.Length}");
                    checksPassed = false;
                    if (!exact || r.PromptShown) throw new Exception($"W1 delivery failed in {appName} at take {take}");
                }
            }
            Console.WriteLine($"W1_LIVE {appName} live={cursorTakes} preview={previewTakes} minShown={minShown} minChars={minChars} minColumns={minColumns}");
            bool passedLive = cursorTakes >= 19 && previewTakes <= 1;

            // 2. Undo must restore both sides of the insertion.
            await clearField();
            caretSpacing.OnWindowChanged(win.ToInt64());
            const string seed = "West East";
            DocsText(seed); await Task.Delay(300);
            for (int n = 0; n < 4; n++) await Tap(0x25, extended: true);
            await Task.Delay(250);
            var undoTake = await RunRealAppTake($"{appName}-undo", win, wav1, false, LiveTextModes.Show);
            Check($"{appName} undo setup take inserted", undoTake.StartedCursor && undoTake.HistoryAdded);
            await Front(win, appName);
            Keys(0x11, 0x5A); await Task.Delay(350);
            string afterUndo = await readField();
            if (stripTrailingBreak) afterUndo = DocsMatch.TrimSingleTerminator(afterUndo);
            Console.WriteLine($"W1_UNDO {appName} live=on clean={afterUndo == seed} remainingLen={afterUndo.Length} whitespaceOnly={afterUndo.Replace('\u00a0', ' ') == seed}");

            // 3. 3 Cancels (Cancel mid-take while composing: clears composing text, nothing left, nothing delivered).
            for (int c = 1; c <= 3; c++) {
                await clearField();
                DocsText("Keep"); await Task.Delay(250);
                var r = await RunRealAppTake($"{appName}-cancel{c}", win, wavLong, true, LiveTextModes.Show, async _ => {
                    await Task.Delay(100);
                    return true;
                });
                await Task.Delay(200);
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool ok = r.StartedCursor && r.ConfirmedShown >= 1 && actual == "Keep" && clipOk;
                Console.WriteLine($"W1_CANCEL {appName} {c}/3 cursor={r.StartedCursor} shown={r.ConfirmedShown} clean={actual == "Keep"} clip={clipOk} ok={ok}");
                checksPassed &= ok;
            }

            // 4a. 2 Mid-take clicks (Cancel after click: hook clears composing before click acts, opens preview).
            for (int k = 1; k <= 2; k++) {
                await clearField();
                DocsText("Alpha"); await Task.Delay(250);
                var r = await RunRealAppTake($"{appName}-click-cancel{k}", win, wavLong, true, LiveTextModes.Show, async _ => {
                    clickEdit();
                    await Task.Delay(250);
                    return true;
                });
                await Task.Delay(200);
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool ok = r.StartedCursor && r.ConfirmedShown >= 1 && r.PreviewShown && actual == "Alpha" && clipOk;
                Console.WriteLine($"W1_CLICK_CANCEL {appName} {k}/2 cursor={r.StartedCursor} shown={r.ConfirmedShown} preview={r.PreviewShown} clean={actual == "Alpha"} clip={clipOk} ok={ok}");
                checksPassed &= ok;
            }

            // 4b. 2 Mid-take clicks that release & paste finished text ONCE (S9).
            for (int k = 1; k <= 2; k++) {
                await clearField();
                DocsText("Alpha"); await Task.Delay(250);
                var r = await RunRealAppTake($"{appName}-click-release{k}", win, wavLong, true, LiveTextModes.Show, async _ => {
                    clickEdit();
                    await Task.Delay(250);
                    return false; // keep going and release to paste!
                });
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool exact = DocsMatch.Exact(actual, "Alpha " + r.FinalText, allowSingleSentenceSpace: true)
                    || DocsMatch.Exact(actual, "Alpha" + r.FinalText, allowSingleSentenceSpace: true);
                bool ok = r.StartedCursor && r.ConfirmedShown >= 1 && r.PreviewShown && r.HistoryAdded && !r.PromptShown && exact && clipOk;
                Console.WriteLine($"W1_CLICK_RELEASE {appName} {k}/2 cursor={r.StartedCursor} shown={r.ConfirmedShown} preview={r.PreviewShown} exact={exact} clip={clipOk} ok={ok}");
                checksPassed &= ok;
            }

            // 5a. 2 Mid-take typed keys (Cancel after key: hook clears before 'x' acts, opens preview, field == "Betax").
            for (int k = 1; k <= 2; k++) {
                await clearField();
                DocsText("Beta"); await Task.Delay(250);
                var r = await RunRealAppTake($"{appName}-key-cancel{k}", win, wavLong, true, LiveTextModes.Show, async _ => {
                    Native.Send(Person(0x58, false)); await Task.Delay(30);
                    Native.Send(Person(0x58, true));
                    await Task.Delay(250);
                    return true;
                });
                await Task.Delay(200);
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool ok = r.StartedCursor && r.ConfirmedShown >= 1 && r.PreviewShown && actual == "Betax" && clipOk;
                Console.WriteLine($"W1_KEY_CANCEL {appName} {k}/2 cursor={r.StartedCursor} shown={r.ConfirmedShown} preview={r.PreviewShown} clean={actual == "Betax"} clip={clipOk} ok={ok}");
                checksPassed &= ok;
            }

            // 5b. 2 Mid-take typed keys that release & paste finished text ONCE (S9).
            for (int k = 1; k <= 2; k++) {
                await clearField();
                DocsText("Beta"); await Task.Delay(250);
                var r = await RunRealAppTake($"{appName}-key-release{k}", win, wavLong, true, LiveTextModes.Show, async _ => {
                    Native.Send(Person(0x58, false)); await Task.Delay(30);
                    Native.Send(Person(0x58, true));
                    await Task.Delay(250);
                    return false; // keep going and release to paste!
                });
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool exact = DocsMatch.Exact(actual, "Betax " + r.FinalText, allowSingleSentenceSpace: true);
                bool ok = r.StartedCursor && r.ConfirmedShown >= 1 && r.PreviewShown && r.HistoryAdded && !r.PromptShown && exact && clipOk;
                Console.WriteLine($"W1_KEY_RELEASE {appName} {k}/2 cursor={r.StartedCursor} shown={r.ConfirmedShown} preview={r.PreviewShown} exact={exact} clip={clipOk} ok={ok}");
                checksPassed &= ok;
            }

            // 6. 2 Focus steals (switching window clears composing words, opens preview, field stays "Gamma").
            for (int f = 1; f <= 2; f++) {
                await clearField();
                DocsText("Gamma"); await Task.Delay(250);
                var r = await RunRealAppTake($"{appName}-steal{f}", win, wavLong, true, LiveTextModes.Show, async _ => {
                    stealWin.Show();
                    await Front(stealHwnd, "steal window");
                    await Task.Delay(350);
                    stealWin.Hide();
                    return true;
                });
                await Front(win, appName);
                await Task.Delay(200);
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool ok = r.StartedCursor && r.ConfirmedShown >= 1 && r.PreviewShown && actual == "Gamma" && clipOk;
                Console.WriteLine($"W1_STEAL {appName} {f}/2 cursor={r.StartedCursor} shown={r.ConfirmedShown} preview={r.PreviewShown} clean={actual == "Gamma"} clip={clipOk} ok={ok}");
                checksPassed &= ok;
            }
            bool capsuleOk = true;
            foreach (bool right in new[] { false, true }) {
                await clearField();
                // The fixture clears with tagged keys. Send a real End so the previous key test's spacing cannot leak in.
                await Tap(0x23, extended: true);
                bool stayed = false, menu = false;
                var take = await RunRealAppTake($"{appName}-capsule-{right}", win, wavLong, true, LiveTextModes.Show, async cursor => {
                    GetWindowRect(capsule.Handle, out var bounds);
                    int x = (bounds.Left + bounds.Right) / 2, y = (bounds.Top + bounds.Bottom) / 2;
                    GetPhysicalCursorPos(out var previous);
                    Check("capsule under pointer", SetPhysicalCursorPos(x, y) && WindowFromPoint(new ScreenPoint { X = x, Y = y }) == capsule.Handle);
                    int before = cursor.ConfirmedShownUpdates;
                    mouse_event(right ? 8u : 2u, 0, 0, 0, 0);
                    await Task.Delay(80);
                    mouse_event(right ? 16u : 4u, 0, 0, 0, 0);
                    await Task.Delay(500);
                    menu = capsule.ContextMenu!.IsOpen;
                    stayed = capsule.IsVisible && AppPhase() == Phase.Continuous && cursor.IsComposingActive && Native.GetForegroundWindow() == win;
                    capsule.ContextMenu.IsOpen = false;
                    SetPhysicalCursorPos(previous.X, previous.Y);
                    await Task.Delay(1500);
                    stayed &= cursor.IsComposingActive && cursor.ConfirmedShownUpdates > before;
                    return false;
                });
                bool clip = DocsRead() == marker;
                string text = await readField();
                if (stripTrailingBreak) text = DocsMatch.TrimSingleTerminator(text);
                bool exact = take.HistoryAdded && DocsMatch.Exact(text, take.FinalText, true);
                bool ok = stayed && menu == right && !take.PreviewShown && !take.PromptShown && exact && clip;
                Console.WriteLine($"W1_CAPSULE {appName} right={right} menu={menu} continued={stayed} preview={take.PreviewShown} exact={exact} clip={clip} ok={ok}");
                capsuleOk &= ok;
            }
            Console.WriteLine($"W1_SUMMARY {appName} live={cursorTakes} undo={afterUndo == seed} leftovers={leftovers}");
            Check(appName + " all pass-line checks", checksPassed && afterUndo == seed && leftovers == 0 && passedLive && capsuleOk);
            Console.WriteLine($"=== W1 APP PASS {appName} ===");
        }

        void ClickElementOrCenter(IntPtr hwnd, string automationId, double rx, double ry)
        {
            try {
                var el = AutomationElement.FromHandle(hwnd).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
                if (el != null) {
                    var br = el.Current.BoundingRectangle;
                    if (!br.IsEmpty && br.Width > 10 && br.Height > 10) {
                        int cx = (int)(br.Left + Math.Min(br.Width * 0.4, 120));
                        int cy = (int)(br.Top + br.Height * 0.5);
                        SetCursorPos(cx, cy);
                        Thread.Sleep(40);
                        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
                        Thread.Sleep(25);
                        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
                        return;
                    }
                }
            } catch { }
            ClickWindowCenter(hwnd, rx, ry);
        }

        void ClickWindowCenter(IntPtr hwnd, double rx = 0.45, double ry = 0.45)
        {
            GetWindowRect(hwnd, out var r);
            int x = r.Left + (int)((r.Right - r.Left) * rx);
            int y = r.Top + (int)((r.Bottom - r.Top) * ry);
            SetCursorPos(x, y);
            Thread.Sleep(40);
            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
            Thread.Sleep(25);
            mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
        }

        async Task ClearGoogleDoc(IntPtr docsWin)
        {
            await Front(docsWin, "Google Docs");
            ClickWindowCenter(docsWin, 0.50, 0.42); await Task.Delay(250);
            Keys(0x11, 0x41); await Task.Delay(250);
            Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(350);
        }

        try {
            bool Want(string name) => appArg == "all" || appArg == name;

            if (appArg == "undo-compare") {
                Console.WriteLine("=== W1 GOOGLE DOCS UNDO COMPARE (LIVE OFF VS ON) ===");
                foreach (var (procName, label) in new[] { ("chrome", "Chrome-Google-Docs"), ("msedge", "Edge-Google-Docs") }) {
                    IntPtr docsWin = IntPtr.Zero;
                    foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"))) {
                        try {
                            if (!Process.GetProcessById(window.Current.ProcessId).ProcessName.Equals(procName, StringComparison.OrdinalIgnoreCase)) continue;
                            if (window.Current.Name.Contains("Google Docs", StringComparison.OrdinalIgnoreCase)) { docsWin = new IntPtr(window.Current.NativeWindowHandle); break; }
                        } catch { }
                    }
                    if (docsWin == IntPtr.Zero) { Console.WriteLine($"W1_UNDO_COMPARE {label} NOT_OPEN"); continue; }
                    ShowWindow(docsWin, 3); await Task.Delay(400);
                    ClickWindowCenter(docsWin, 0.50, 0.12); await Task.Delay(300);
                    foreach (var mode in new[] { LiveTextModes.Off, LiveTextModes.Show }) {
                        await ClearGoogleDoc(docsWin);
                        string emptyRaw = await DocsSnapshot(stripDocTrailingBreak: false);
                        caretSpacing.OnWindowChanged(docsWin.ToInt64());
                        caretSpacing.OnClick();
                        var take = await RunRealAppTake($"{label}-undo-{mode}", docsWin, wav1, false, mode);
                        await Front(docsWin, label);
                        string beforeUndoRaw = await DocsSnapshot(stripDocTrailingBreak: false);
                        Keys(0x11, 0x5A); await Task.Delay(500);
                        string afterUndoRaw = await DocsSnapshot(stripDocTrailingBreak: false);
                        string afterUndoTrim = DocsMatch.TrimSingleTerminator(afterUndoRaw);
                        Console.WriteLine($"W1_UNDO_COMPARE {label} mode={mode} cursor={take.StartedCursor} hist={take.HistoryAdded} finalLen={take.FinalText.Length} emptyLen={emptyRaw.Length} emptyKinds={CharKind(emptyRaw)} beforeLen={beforeUndoRaw.Length} afterRawLen={afterUndoRaw.Length} afterTrimLen={afterUndoTrim.Length} rawKinds={CharKind(afterUndoRaw)} trimKinds={CharKind(afterUndoTrim)}");
                    }
                    await ClearGoogleDoc(docsWin);
                }
                Console.WriteLine("W1_UNDO_COMPARE_DONE");
                return;
            }

            if (Want("notepad") || Want("hooks")) {
                string npFile = Path.Combine(directory, "w1-notepad.txt");
                File.WriteAllText(npFile, "");
                foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(true); p.WaitForExit(2000); } catch { } }
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{npFile}\"") { UseShellExecute = false });
                IntPtr npWin = IntPtr.Zero;
                for (int i = 0; i < 60 && npWin == IntPtr.Zero; i++) {
                    await Task.Delay(200);
                    foreach (var p in Process.GetProcessesByName("Notepad"))
                        if (p.MainWindowHandle != IntPtr.Zero) { npWin = p.MainWindowHandle; break; }
                }
                Check("Notepad window opened", npWin != IntPtr.Zero);
                var npDoc = AutomationElement.FromHandle(npWin).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                try {
                    ShowWindow(npWin, 3); await Task.Delay(300);
                    await Front(npWin, "Notepad"); npDoc?.SetFocus(); await Task.Delay(400);
                    async Task ClearNp() { await Front(npWin, "Notepad"); npDoc?.SetFocus(); await Task.Delay(80); Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(180); }
                    async Task<string> ReadNp() { await Front(npWin, "Notepad"); npDoc?.SetFocus(); await Task.Delay(60); return await DocsSnapshot(stripDocTrailingBreak: false); }
                    if (Want("hooks")) {
                        var install = spacingWatch.InstallHook;
                        foreach (int fail in new[] { 13, 14, 0 }) {
                            spacingWatch.InstallHook = (id, callback) => id == fail ? 0 : install(id, callback);
                            await ClearNp();
                            var take = await RunRealAppTake("hook-" + fail, npWin, wav1, false, LiveTextModes.Show);
                            bool exact = DocsMatch.Exact(DocsMatch.TrimSingleTerminator(await ReadNp()), take.FinalText, true);
                            Check($"hook={fail} cursor={take.StartedCursor} preview={take.PreviewShown} exact={exact}",
                                take.StartedCursor == (fail == 0) && take.PreviewShown == (fail != 0) && take.HistoryAdded && exact);
                        }
                        await ClearNp();
                        var lost = await RunRealAppTake("hook-loss", npWin, wavLong, true, LiveTextModes.Show, async cursor => {
                            spacingWatch.InstallHook = (id, callback) => id == 14 ? 0 : install(id, callback);
                            await Task.Delay(750);
                            return false;
                        });
                        Check("lost hook cleared draft and delivered once", lost.StartedCursor && lost.ConfirmedShown > 0 &&
                            lost.PreviewShown && lost.HistoryAdded && DocsMatch.Exact(DocsMatch.TrimSingleTerminator(await ReadNp()), lost.FinalText, true));
                    } else await RunAppPassLine("Notepad", npWin, ClearNp, ReadNp, () => ClickWindowCenter(npWin, 0.50, 0.55), stripTrailingBreak: true);
                } finally {
                    PostMessage(npWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(300);
                    foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(true); } catch { } }
                }
            }

            if (Want("textarea") || Want("contenteditable")) {
                string htmlPath = Path.Combine(wavDir, "testpage.html");
                string browser = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
                string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
                if (File.Exists(chrome)) browser = chrome;
                string profile = Path.Combine(directory, "web-profile-" + Guid.NewGuid().ToString("N")[..6]);
                Directory.CreateDirectory(profile);
                var proc = Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --disable-fre --disable-sync --new-window \"file:///{htmlPath.Replace('\\', '/')}\"") { UseShellExecute = false })!;
                IntPtr webWin = IntPtr.Zero;
                for (int i = 0; i < 60 && webWin == IntPtr.Zero; i++) {
                    await Task.Delay(250);
                    foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(browser)))
                        if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains("W0 Test", StringComparison.OrdinalIgnoreCase)) { webWin = p.MainWindowHandle; break; }
                }
                Check("Web testpage window opened", webWin != IntPtr.Zero);
                try {
                    ShowWindow(webWin, 3); await Task.Delay(1000);
                    ClickWindowCenter(webWin, 0.50, 0.12); await Task.Delay(300);
                    await Front(webWin, "Web testpage"); await Task.Delay(600);
                    if (Want("textarea")) {
                        void ClickTa() => ClickElementOrCenter(webWin, "ta", 0.25, 0.25);
                        async Task ClearTa() { await Front(webWin, "textarea"); ClickTa(); await Task.Delay(120); Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(180); }
                        async Task<string> ReadTa() { await Front(webWin, "textarea"); return await DocsSnapshot(stripDocTrailingBreak: false); }
                        await RunAppPassLine("Web-textarea", webWin, ClearTa, ReadTa, ClickTa);
                    }
                    if (Want("contenteditable")) {
                        void ClickCe() => ClickElementOrCenter(webWin, "ce", 0.25, 0.52);
                        async Task ClearCe() { await Front(webWin, "contenteditable"); ClickCe(); await Task.Delay(120); Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(180); }
                        async Task<string> ReadCe() { await Front(webWin, "contenteditable"); return await DocsSnapshot(stripDocTrailingBreak: false); }
                        await RunAppPassLine("Web-contenteditable", webWin, ClearCe, ReadCe, ClickCe, stripTrailingBreak: true);
                    }
                } finally {
                    PostMessage(webWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(400);
                    Kill(proc); try { Directory.Delete(profile, true); } catch { }
                }
            }

            if (Want("vscode")) {
                string codeExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe");
                Check("VS Code installed", File.Exists(codeExe));
                string userDir = Path.Combine(directory, "vscode-data-" + Guid.NewGuid().ToString("N")[..6]);
                string extDir = Path.Combine(directory, "vscode-ext-" + Guid.NewGuid().ToString("N")[..6]);
                string docFile = Path.Combine(directory, "w1-vscode.txt");
                Directory.CreateDirectory(userDir); Directory.CreateDirectory(extDir); File.WriteAllText(docFile, "");
                var start = new ProcessStartInfo(codeExe) { UseShellExecute = false };
                foreach (var a in new[] { "--user-data-dir", userDir, "--extensions-dir", extDir, "--disable-workspace-trust", "--skip-welcome", "--skip-release-notes", "--new-window", docFile }) start.ArgumentList.Add(a);
                var proc = Process.Start(start)!;
                IntPtr win = IntPtr.Zero;
                for (int i = 0; i < 100 && win == IntPtr.Zero; i++) {
                    await Task.Delay(250);
                    foreach (var p in Process.GetProcessesByName("Code"))
                        try { if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains("w1-vscode.txt")) win = p.MainWindowHandle; } catch { }
                }
                Check("VS Code window opened", win != IntPtr.Zero);
                try {
                    ShowWindow(win, 3); await Task.Delay(3000);
                    await Front(win, "VS Code"); Keys(0x11, 0x31); await Task.Delay(300);
                    async Task ClearCode() { await Front(win, "VS Code"); Keys(0x11, 0x31); await Task.Delay(120); Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(180); }
                    await RunAppPassLine("VSCode", win, ClearCode, () => SavedText(win, docFile, "VS Code"), () => ClickWindowCenter(win, 0.45, 0.35), stripTrailingBreak: true);
                } finally {
                    PostMessage(win, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(800);
                    foreach (var p in Process.GetProcessesByName("Code")) { try { p.Kill(true); } catch { } }
                    try { Directory.Delete(userDir, true); Directory.Delete(extDir, true); } catch { }
                }
            }

            if (Want("writer")) {
                Check("LibreOffice Writer installed", File.Exists(Soffice));
                string profile = WriterProfile();
                string docFile = Path.Combine(directory, "w1-writer.txt");
                File.WriteAllText(docFile, "");
                var writer = await OpenWriter(profile, docFile, "w1-writer.txt");
                try {
                    ShowWindow(writer.Window, 3); await Task.Delay(300);
                    await Front(writer.Window, "LibreOffice Writer"); await Task.Delay(600);
                    async Task ClearW() { await Front(writer.Window, "Writer"); Keys(0x11, 0x41); await Task.Delay(100); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(200); }
                    await RunAppPassLine("LibreOffice-Writer", writer.Window, ClearW, () => SavedText(writer.Window, docFile, "Writer"), () => ClickWindowCenter(writer.Window, 0.45, 0.45), stripTrailingBreak: true);
                } finally {
                    PostMessage(writer.Window, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(1000);
                    foreach (var p in Process.GetProcessesByName("soffice.bin")) { try { p.Kill(true); } catch { } }
                    try { Directory.Delete(profile, true); } catch { }
                }
            }

            if (Want("chrome-docs") || Want("edge-docs")) {
                string procName = Want("chrome-docs") ? "chrome" : "msedge";
                string appLabel = Want("chrome-docs") ? "Chrome-Google-Docs" : "Edge-Google-Docs";
                IntPtr docsWin = IntPtr.Zero;
                foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"))) {
                    try {
                        if (!Process.GetProcessById(window.Current.ProcessId).ProcessName.Equals(procName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (window.Current.Name.Contains("Google Docs", StringComparison.OrdinalIgnoreCase)) { docsWin = new IntPtr(window.Current.NativeWindowHandle); break; }
                    } catch { }
                }
                Check($"{appLabel} window open", docsWin != IntPtr.Zero);
                ShowWindow(docsWin, 3); await Task.Delay(500);
                ClickWindowCenter(docsWin, 0.50, 0.12); await Task.Delay(300);
                try {
                    await ClearGoogleDoc(docsWin);
                    // Calibrate the empty paragraph terminator using a known synthetic selection.
                    const string probe = "Harbor";
                    DocsText(probe);
                    await Task.Delay(450);
                    string snapshot = DocsMatch.NormalizeLineEndings(await DocsSnapshot(false));
                    Check($"Docs selection has only the fixture and paragraph breaks (length {snapshot.Length})",
                        snapshot == probe || snapshot == probe + "\n" || snapshot == probe + "\n\n");
                    string suffix = snapshot[probe.Length..];
                    async Task<string> ReadDoc()
                    {
                        string value = DocsMatch.NormalizeLineEndings(await DocsSnapshot(false));
                        return value.EndsWith(suffix, StringComparison.Ordinal) ? value[..^suffix.Length] : value;
                    }
                    await RunAppPassLine(appLabel, docsWin, () => ClearGoogleDoc(docsWin), ReadDoc, () => ClickWindowCenter(docsWin, 0.50, 0.42));
                } finally {
                    if (Native.GetForegroundWindow() == docsWin) await ClearGoogleDoc(docsWin);
                }
            }

            if (appArg == "backups") {
                Console.WriteLine("=== W1 BACKUPS & LIVE OFF ===");
                // 1. Password box in Chrome
                string pwHtml = Path.Combine(directory, "w1-password.html");
                File.WriteAllText(pwHtml, "<!doctype html><html><head><title>W1 Password Test</title></head><body style='margin:40px'><input id='pwd' type='password' autofocus style='width:600px;height:80px;font-size:28px'></body></html>");
                string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
                string profile = Path.Combine(directory, "pw-profile-" + Guid.NewGuid().ToString("N")[..6]);
                Directory.CreateDirectory(profile);
                var proc = Process.Start(new ProcessStartInfo(chrome, $"--user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check --disable-fre --disable-sync --new-window \"file:///{pwHtml.Replace('\\', '/')}\"") { UseShellExecute = false })!;
                IntPtr webWin = IntPtr.Zero;
                for (int i = 0; i < 60 && webWin == IntPtr.Zero; i++) {
                    await Task.Delay(250);
                    foreach (var p in Process.GetProcessesByName("chrome"))
                        if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains("W1 Password Test", StringComparison.OrdinalIgnoreCase)) { webWin = p.MainWindowHandle; break; }
                }
                Check("Password testpage opened", webWin != IntPtr.Zero);
                try {
                    ShowWindow(webWin, 3); await Task.Delay(1000);
                    ClickWindowCenter(webWin, 0.50, 0.12); await Task.Delay(300);
                    await Front(webWin, "Password box");
                    ClickElementOrCenter(webWin, "pwd", 0.15, 0.18);
                    await Task.Delay(500);
                    IntPtr pwFront = Native.GetForegroundWindow();
                    Native.GetWindowThreadProcessId(pwFront, out uint pwPid);
                    var pwHit = textServiceHost.QueryFocus(pwPid, pwFront.ToInt64(), waitMs: 250);
                    bool captureRefused = false;
                    try { InsertionTarget.Capture(); }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)) { captureRefused = true; }
                    bool tsfPassword = pwHit?.Report.IsPassword == true;
                    Console.WriteLine($"W1_BACKUP password captureRefused={captureRefused} tsfIsPassword={tsfPassword} focusPresent={pwHit != null}");
                    Check("Backup password: refused at capture and TSF reports IsPassword", captureRefused && tsfPassword);
                } finally {
                    PostMessage(webWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(400);
                    Kill(proc); try { Directory.Delete(profile, true); } catch { }
                }

                // 2. Windows Terminal (wt.exe)
                Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true });
                IntPtr wtWin = IntPtr.Zero;
                for (int i = 0; i < 40 && wtWin == IntPtr.Zero; i++) {
                    await Task.Delay(250);
                    foreach (var p in Process.GetProcessesByName("WindowsTerminal"))
                        if (p.MainWindowHandle != IntPtr.Zero) { wtWin = p.MainWindowHandle; break; }
                }
                Check("Windows Terminal opened", wtWin != IntPtr.Zero);
                try {
                    await Front(wtWin, "Windows Terminal"); await Task.Delay(600);
                    var rTerm = await RunRealAppTake("backup-terminal", wtWin, wav1, false, LiveTextModes.Show);
                    bool termClip = DocsRead() == marker;
                    Console.WriteLine($"W1_BACKUP terminal cursor={rTerm.StartedCursor} preview={rTerm.PreviewShown} prompt={rTerm.PromptShown} clipRestored={termClip}");
                    Check("Backup terminal: used preview and held slice 1a refusal", !rTerm.StartedCursor && rTerm.PreviewShown && rTerm.PromptShown && termClip);
                } finally {
                    PostMessage(wtWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(400);
                }

                // 3. Text selected + Live text Off in Notepad
                string npFile = Path.Combine(directory, "w1-backup-np.txt");
                File.WriteAllText(npFile, "");
                foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(); p.WaitForExit(2000); } catch { } }
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{npFile}\"") { UseShellExecute = false });
                IntPtr npWin = IntPtr.Zero;
                for (int i = 0; i < 60 && npWin == IntPtr.Zero; i++) {
                    await Task.Delay(200);
                    foreach (var p in Process.GetProcessesByName("Notepad"))
                        if (p.MainWindowHandle != IntPtr.Zero) { npWin = p.MainWindowHandle; break; }
                }
                Check("Notepad backup window opened", npWin != IntPtr.Zero);
                var npBakDoc = AutomationElement.FromHandle(npWin).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                try {
                    ShowWindow(npWin, 3); await Task.Delay(300);
                    await Front(npWin, "Notepad selection"); npBakDoc?.SetFocus(); await Task.Delay(300);
                    DocsText("Replace this"); await Task.Delay(200);
                    Keys(0x11, 0x41); await Task.Delay(200);
                    var rSel = await RunRealAppTake("backup-selection", npWin, wav1, false, LiveTextModes.Show);
                    bool selClip = DocsRead() == marker;
                    string selActual = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                    Console.WriteLine($"W1_BACKUP selection cursor={rSel.StartedCursor} preview={rSel.PreviewShown} replaced={DocsMatch.Exact(selActual, rSel.FinalText, true)} clip={selClip}");
                    Check("Backup selection: used preview and replaced selection once", !rSel.StartedCursor && rSel.PreviewShown && DocsMatch.Exact(selActual, rSel.FinalText, true) && selClip);

                    // Live text Off (3 takes)
                    npBakDoc?.SetFocus(); await Task.Delay(100);
                    Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Person(8, false), Person(8, true)); await Task.Delay(180);
                    caretSpacing.OnClick();
                    string offExp = "";
                    for (int t = 1; t <= 3; t++) {
                        var rOff = await RunRealAppTake($"live-off-{t}", npWin, t % 2 == 1 ? wav1 : wav2, t == 3, LiveTextModes.Off);
                        bool offClip = DocsRead() == marker;
                        offExp = t == 1 ? rOff.FinalText : offExp + " " + rOff.FinalText;
                        string offAct = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                        bool ok = !rOff.StartedCursor && rOff.ConfirmedShown == 0 && !rOff.PreviewShown && rOff.HistoryAdded && !rOff.PromptShown && DocsMatch.Exact(offAct, offExp, true) && offClip;
                        Console.WriteLine($"W1_OFF {t}/3 shown={rOff.ConfirmedShown} preview={rOff.PreviewShown} exact={DocsMatch.Exact(offAct, offExp, true)} clip={offClip} ok={ok}");
                        Check($"Live text Off take {t}/3 exact slice 1a behavior", ok);
                    }
                } finally {
                    PostMessage(npWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(300);
                    foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(); } catch { } }
                }
            }

            if (appArg == "unregistered") {
                Console.WriteLine("=== W1 BACKUP UNREGISTERED ===");
                Check("Text service is unregistered for backup check", !TextServiceRegistration.IsRegistered());
                string npFile = Path.Combine(directory, "w1-unreg-np.txt");
                File.WriteAllText(npFile, "");
                foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(); p.WaitForExit(2000); } catch { } }
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{npFile}\"") { UseShellExecute = false });
                IntPtr npWin = IntPtr.Zero;
                for (int i = 0; i < 60 && npWin == IntPtr.Zero; i++) {
                    await Task.Delay(200);
                    foreach (var p in Process.GetProcessesByName("Notepad"))
                        if (p.MainWindowHandle != IntPtr.Zero) { npWin = p.MainWindowHandle; break; }
                }
                Check("Notepad unregistered window opened", npWin != IntPtr.Zero);
                var npUnregDoc = AutomationElement.FromHandle(npWin).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                try {
                    ShowWindow(npWin, 3); await Task.Delay(300);
                    await Front(npWin, "Notepad unregistered"); npUnregDoc?.SetFocus(); await Task.Delay(300);
                    var rUnreg = await RunRealAppTake("backup-unregistered", npWin, wav1, false, LiveTextModes.Show);
                    bool unregClip = DocsRead() == marker;
                    string unregActual = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                    Console.WriteLine($"W1_BACKUP unregistered cursor={rUnreg.StartedCursor} preview={rUnreg.PreviewShown} exact={DocsMatch.Exact(unregActual, rUnreg.FinalText, true)} clip={unregClip}");
                    Check("Backup unregistered: used preview and delivered cleanly", !rUnreg.StartedCursor && rUnreg.PreviewShown && rUnreg.HistoryAdded && DocsMatch.Exact(unregActual, rUnreg.FinalText, true) && unregClip);
                } finally {
                    PostMessage(npWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(300);
                    foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(); } catch { } }
                }
            }

            // 8. Explorer (N3 multi-UI-thread process): file rename box + address bar
            if (appArg is "all" or "explorer") {
                Console.WriteLine("=== W1 APP: Explorer (rename box + address bar) ===");
                string expDir = Path.Combine(directory, "explorer-test");
                Directory.CreateDirectory(expDir);
                string targetFile = Path.Combine(expDir, "w1-sample.txt");
                File.WriteAllText(targetFile, "x");
                var existingExp = new HashSet<IntPtr>();
                W1EnumWindows((h, _) => { if (W1IsWindowVisible(h) && W1ClassName(h) == "CabinetWClass") existingExp.Add(h); return true; }, IntPtr.Zero);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{expDir}\"") { UseShellExecute = true });
                IntPtr expWin = IntPtr.Zero;
                for (int i = 0; i < 60 && expWin == IntPtr.Zero; i++) {
                    await Task.Delay(200);
                    W1EnumWindows((h, _) => {
                        if (!existingExp.Contains(h) && W1IsWindowVisible(h) && W1ClassName(h) == "CabinetWClass") {
                            expWin = h;
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);
                }
                Check("Explorer window opened", expWin != IntPtr.Zero);
                try {
                    ShowWindow(expWin, 3); await Task.Delay(600);
                    await Front(expWin, "Explorer"); await Task.Delay(400);

                    // 8a. Explorer address bar (Alt+D -> Backspace to clear selection -> live dictation)
                    await Front(expWin, "Explorer address bar");
                    Keys(0x12, 0x44); // Alt+D focuses address bar edit control
                    await Task.Delay(400);
                    Native.Send(Native.Key(0x08), Native.Key(0x08, true)); // Backspace clears selected path so L2 sees no selection
                    await Task.Delay(400);
                    var rAddr = await RunRealAppTake("explorer-addressbar", expWin, wavLong, true, LiveTextModes.Show);
                    bool addrClip = DocsRead() == marker;
                    string addrText = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                    Console.WriteLine($"W1_EXPLORER addressbar cursor={rAddr.StartedCursor} shown={rAddr.ConfirmedShown} chars={rAddr.MaxChars} preview={rAddr.PreviewShown} prompt={rAddr.PromptShown} exact={DocsMatch.Exact(addrText, rAddr.FinalText, true)} clip={addrClip}");
                    Native.Send(Native.Key(0x1B), Native.Key(0x1B, true)); // Esc dismisses address bar edit
                    await Task.Delay(300);
                    Check("Explorer address bar: live at cursor stayed Showing (N3) and delivered cleanly",
                        rAddr.StartedCursor && rAddr.ConfirmedShown > 0 && !rAddr.PreviewShown && !rAddr.PromptShown && rAddr.HistoryAdded
                        && DocsMatch.Exact(addrText, rAddr.FinalText, true) && addrClip);

                    // 8b. Explorer file rename box (click item list -> Home -> F2 -> Backspace -> live dictation)
                    await DocsClipboard(marker);
                    await Front(expWin, "Explorer rename box");
                    ClickWindowCenter(expWin, 0.45, 0.35);
                    await Task.Delay(300);
                    Native.Send(Native.Key(0x24), Native.Key(0x24, true)); // Home selects first file in folder
                    await Task.Delay(250);
                    Native.Send(Native.Key(0x71), Native.Key(0x71, true)); // F2 opens inline rename Edit control
                    await Task.Delay(400);
                    Native.Send(Native.Key(0x08), Native.Key(0x08, true)); // Backspace clears selected filename stem so L2 sees no selection
                    await Task.Delay(400);
                    var rRename = await RunRealAppTake("explorer-rename", expWin, wavLong, true, LiveTextModes.Show);
                    bool renameClip = DocsRead() == marker;
                    string renameText = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                    Console.WriteLine($"W1_EXPLORER renamebox cursor={rRename.StartedCursor} shown={rRename.ConfirmedShown} chars={rRename.MaxChars} preview={rRename.PreviewShown} prompt={rRename.PromptShown} exact={DocsMatch.Exact(renameText, rRename.FinalText, true)} clip={renameClip}");
                    Native.Send(Native.Key(0x1B), Native.Key(0x1B, true)); // Esc cancels rename so temp file stays clean
                    await Task.Delay(300);
                    Check("Explorer rename box: live at cursor stayed Showing (N3) and delivered cleanly",
                        rRename.StartedCursor && rRename.ConfirmedShown > 0 && !rRename.PreviewShown && !rRename.PromptShown && rRename.HistoryAdded
                        && DocsMatch.Exact(renameText, rRename.FinalText, true));
                } finally {
                    PostMessage(expWin, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    await Task.Delay(400);
                }
            }

            Console.WriteLine("W1_PASSLINE_ALL_OK");
        } finally {
            restoreTimer.Stop();
            WaveRecorder.TestAudioPcm = null;
            KeyboardHook.PersonTag = 0;
            stealWin.Close();
            prompt.Close();
            preview.Close();
            capsule.Close();
            InsertionLog.Written -= CountLeftover;
        }
    }

    /// K1/K2/N2/N4/M2 checks on the real installed Setup output and helper binary.
    static async Task RunHelperChecks()
    {
        Console.WriteLine("=== W1 HELPER, ACL, REGISTRY & POST-KILL IDLE CHECKS ===");
        string? pf = TextServiceRegistration.ReadProgramFilesDir();
        Check("N2 ProgramFilesDir read from 64-bit HKLM", pf != null && TextServiceInstallPolicy.IsValidProgramFilesPath(pf));
        string appRoot = TextServiceInstallPolicy.AppRoot(pf!);
        string helper = TextServiceInstallPolicy.HelperPath(pf!);
        string localTs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "pFlow", "text-service");

        Check("K2 helper exists in Program Files and no text-service in LocalAppData",
            File.Exists(helper) && !Directory.Exists(localTs));
        Check("K2 TextServiceRegistration.IsRegistered() true", TextServiceRegistration.IsRegistered());

        using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,
            Environment.Is64BitOperatingSystem ? Microsoft.Win32.RegistryView.Registry64 : Microsoft.Win32.RegistryView.Registry32))
        using (var clsid = hklm.OpenSubKey(TextServiceInstallPolicy.ClsidSubKey))
        using (var inproc = hklm.OpenSubKey(TextServiceInstallPolicy.InprocSubKey)) {
            string? regDll = inproc?.GetValue(null) as string;
            object? proto = clsid?.GetValue(TextServiceInstallPolicy.ProtocolVersionValueName);
            object? hostExe = clsid?.GetValue("HostExe");
            Check("N4 HKLM HostExe is absent and ProtocolVersion matches",
                hostExe == null && proto is int p && p == TextServiceProtocol.Version
                && TextServiceInstallPolicy.IsUnderTrustedRoot(regDll, TextServiceInstallPolicy.MachineRoot(pf!)));
            using var entry = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\pFlowTextService");
            Check("Installed apps can remove the registered add-on", entry?.GetValue("DisplayName") as string == "pFlow Live Words" &&
                entry.GetValue("UninstallString") as string == $"\"{helper}\" --unregister");
            using var manager = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            var pending = manager?.GetValue("PendingFileRenameOperations") as string[] ?? [];
            Check("reinstall survives pending reboot cleanup", !pending.Any(path =>
                path.EndsWith(helper, StringComparison.OrdinalIgnoreCase) || path.EndsWith(regDll!, StringComparison.OrdinalIgnoreCase)));
            var dirAcl = new DirectoryInfo(appRoot).GetAccessControl();
            var helperAcl = new FileInfo(helper).GetAccessControl();
            var dllAcl = new FileInfo(regDll!).GetAccessControl();
            var admins = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
            Check("K2 protected admin ACLs on Program Files\\pFlow, helper, and DLL",
                dirAcl.AreAccessRulesProtected && admins.Equals(dirAcl.GetOwner(typeof(System.Security.Principal.SecurityIdentifier)))
                && helperAcl.AreAccessRulesProtected && admins.Equals(helperAcl.GetOwner(typeof(System.Security.Principal.SecurityIdentifier)))
                && dllAcl.AreAccessRulesProtected && admins.Equals(dllAcl.GetOwner(typeof(System.Security.Principal.SecurityIdentifier))));
        }

        // Helper refuses any path or unexpected arguments with exit code 2
        foreach (string badArgs in new[] { @"--register C:\evil.dll", @"C:\evil.dll", "--bogus", "" }) {
            using var p = Process.Start(new ProcessStartInfo(helper, badArgs) { UseShellExecute = false, CreateNoWindow = true })!;
            p.WaitForExit(10000);
            Check($"K2 helper rejects '{badArgs}' with exit 2 (got {p.ExitCode})", p.HasExited && p.ExitCode == 2);
        }

        // M2: zero polling after pFlow.exe is force-killed (Notepad CPU stays ~0 ms over 3 s)
        string installedExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "pFlow", "pFlow.exe");
        Check("installed pFlow.exe exists", File.Exists(installedExe));
        foreach (var p in Process.GetProcessesByName("pFlow")) { try { p.Kill(true); p.WaitForExit(3000); } catch { } }
        foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(true); p.WaitForExit(3000); } catch { } }

        string dir = Path.Combine(root, "w1-idle-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        string npFile = Path.Combine(dir, "idle.txt");
        File.WriteAllText(npFile, "");

        var pflowProc = Process.Start(new ProcessStartInfo(installedExe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installedExe) })!;
        await Task.Delay(2500);
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{npFile}\"") { UseShellExecute = false });
        Process? npProc = null;
        for (int i = 0; i < 40 && npProc == null; i++) {
            await Task.Delay(200);
            npProc = Process.GetProcessesByName("Notepad").FirstOrDefault(x => x.MainWindowHandle != IntPtr.Zero);
        }
        Check("M2 Notepad started while installed pFlow.exe running", npProc != null);
        try {
            await Task.Delay(1500);
            // Force-kill pFlow.exe without clean Dispose() so wake event would stay signaled unless add-on resets it.
            if (!pflowProc.HasExited) { pflowProc.Kill(true); pflowProc.WaitForExit(5000); }
            await Task.Delay(1200);
            npProc!.Refresh();
            var cpuBefore = npProc.TotalProcessorTime;
            await Task.Delay(3000);
            npProc.Refresh();
            double cpuDeltaMs = (npProc.TotalProcessorTime - cpuBefore).TotalMilliseconds;
            Console.WriteLine($"W1_IDLE_AFTER_KILL notepad_cpu_delta_ms={cpuDeltaMs:F1}");
            Check($"M2 Notepad idle after pFlow force-kill (cpuDelta={cpuDeltaMs:F1} ms < 50 ms)", cpuDeltaMs < 50.0);
        } finally {
            try { if (!pflowProc.HasExited) pflowProc.Kill(true); } catch { }
            foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(true); } catch { } }
        }

        Console.WriteLine("W1_HELPER_CHECKS_OK");
    }

    /// Item 8 (S7): Measures a real long live composition in Notepad past DefaultMaxBytes (3500 bytes).
    static async Task RunSizeLimit()
    {
        Console.WriteLine("=== W1 SIZE LIMIT MEASUREMENT ===");
        string dir = Path.Combine(root, "w1-sizelimit-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        string npFile = Path.Combine(dir, "w1-size.txt");
        File.WriteAllText(npFile, "");
        using var host = new TextServiceHost();
        host.Start();
        Check("SizeLimit host claimed pipe", host.PipeAvailable);

        foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(true); p.WaitForExit(2000); } catch { } }
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{npFile}\"") { UseShellExecute = false });
        IntPtr npWin = IntPtr.Zero;
        for (int i = 0; i < 60 && npWin == IntPtr.Zero; i++) {
            await Task.Delay(200);
            foreach (var p in Process.GetProcessesByName("Notepad"))
                if (p.MainWindowHandle != IntPtr.Zero) { npWin = p.MainWindowHandle; break; }
        }
        Check("SizeLimit Notepad opened", npWin != IntPtr.Zero);
        var npDoc = AutomationElement.FromHandle(npWin).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        try {
            ShowWindow(npWin, 3); await Task.Delay(300);
            await Front(npWin, "Notepad size limit"); npDoc?.SetFocus(); await Task.Delay(600);
            Native.GetWindowThreadProcessId(npWin, out uint pid);
            var hit = host.QueryFocus(pid, npWin.ToInt64(), waitMs: 500);
            Check("SizeLimit focus hit received", hit != null && hit.Value.Report.CanCompose);

            int previewShown = 0;
            string previewText = "";
            using var session = new LiveCursorSession(host, () => previewShown++, t => previewText = t, () => { }, maxBytes: LiveCursorState.DefaultMaxBytes);
            var facts = new LiveCursorStartFacts(true, true, true, npWin.ToInt64(), pid, hit!.Value.Report.WindowHandle, hit.Value.Report.ProcessId, true, false, false, false, false, true, false);
            Check("SizeLimit session started at cursor", session.BeginTake(facts, hit.Value.ConnectionId, hit.Value.Report.ContextId));

            int maxAckedBytes = 0;
            int tripBytes = 0;
            string sentence = "Fictional steady dictation sentence growing toward the live cursor byte ceiling. ";
            string body = "";
            while (body.Length < LiveCursorState.DefaultMaxBytes + 400) {
                body += sentence;
                int bytes = System.Text.Encoding.UTF8.GetByteCount(body);
                session.ApplyUpdate(body);
                await Task.Delay(80);
                if (session.Phase == LiveCursorPhase.Showing && session.MaxConfirmedChars > 0) {
                    maxAckedBytes = bytes;
                } else if (session.Phase == LiveCursorPhase.Stopped && tripBytes == 0) {
                    tripBytes = bytes;
                    break;
                }
            }
            await Task.Delay(250);
            string afterTrip = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
            var clearRes = await session.ClearBeforePasteAsync(CancellationToken.None);
            Console.WriteLine($"W1_SIZELIMIT maxLimit={LiveCursorState.DefaultMaxBytes} maxAckedBytes={maxAckedBytes} tripBytes={tripBytes} previewShown={previewShown} previewBytes={System.Text.Encoding.UTF8.GetByteCount(previewText)} fieldLenAfterClear={afterTrip.Length} refuse={clearRes.RefuseComposing}");
            Check("SizeLimit composed cleanly up to limit and switched to preview past limit",
                maxAckedBytes >= 3400 && maxAckedBytes <= LiveCursorState.DefaultMaxBytes
                && tripBytes > LiveCursorState.DefaultMaxBytes
                && previewShown == 1
                && System.Text.Encoding.UTF8.GetByteCount(previewText) == tripBytes
                && afterTrip.Length == 0
                && !clearRes.RefuseComposing);
        } finally {
            PostMessage(npWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(300);
            foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(); } catch { } }
        }
        Console.WriteLine("W1_SIZELIMIT_OK");
    }

    /// Item 9 (S1): 500 focus changes + 50 connect/disconnect cycles across Chrome, Edge, and Explorer.
    static async Task RunStress()
    {
        Console.WriteLine("=== W1 STRESS: 500 FOCUS CHANGES + 50 CONNECT/DISCONNECT CYCLES ===");
        string dir = Path.Combine(root, "w1-stress-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        string html = Path.Combine(dir, "stress.html");
        File.WriteAllText(html, "<!doctype html><html><head><title>W1 Stress</title></head><body><input id='a' autofocus><input id='b'></body></html>");
        string chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        string edgeExe = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        string profC = Path.Combine(dir, "chrome"); string profE = Path.Combine(dir, "edge");
        Directory.CreateDirectory(profC); Directory.CreateDirectory(profE);

        var pChrome = Process.Start(new ProcessStartInfo(chromeExe, $"--user-data-dir=\"{profC}\" --no-first-run --new-window \"file:///{html.Replace('\\', '/')}\"") { UseShellExecute = false })!;
        var pEdge = Process.Start(new ProcessStartInfo(edgeExe, $"--user-data-dir=\"{profE}\" --no-first-run --new-window \"file:///{html.Replace('\\', '/')}\"") { UseShellExecute = false })!;
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });

        IntPtr wChrome = IntPtr.Zero, wEdge = IntPtr.Zero, wExp = IntPtr.Zero;
        for (int i = 0; i < 80 && (wChrome == IntPtr.Zero || wEdge == IntPtr.Zero || wExp == IntPtr.Zero); i++) {
            await Task.Delay(250);
            if (wChrome == IntPtr.Zero)
                foreach (var p in Process.GetProcessesByName("chrome"))
                    if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains("W1 Stress", StringComparison.OrdinalIgnoreCase)) { wChrome = p.MainWindowHandle; break; }
            if (wEdge == IntPtr.Zero)
                foreach (var p in Process.GetProcessesByName("msedge"))
                    if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains("W1 Stress", StringComparison.OrdinalIgnoreCase)) { wEdge = p.MainWindowHandle; break; }
            if (wExp == IntPtr.Zero) {
                foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "CabinetWClass"))) {
                    try { if (w.Current.Name.Contains("w1-stress-", StringComparison.OrdinalIgnoreCase)) { wExp = new IntPtr(w.Current.NativeWindowHandle); break; } } catch { }
                }
            }
        }
        Check("Stress windows opened (Chrome, Edge, Explorer)", wChrome != IntPtr.Zero && wEdge != IntPtr.Zero && wExp != IntPtr.Zero);

        Native.GetWindowThreadProcessId(wChrome, out uint pidChrome);
        Native.GetWindowThreadProcessId(wEdge, out uint pidEdge);
        Native.GetWindowThreadProcessId(wExp, out uint pidExp);
        static int HandlesOf(uint pid) { try { using var p = Process.GetProcessById((int)pid); p.Refresh(); return p.HandleCount; } catch { return -1; } }

        try {
            // Warm up and let fresh browser profiles settle before taking baseline handle counts.
            using (var warm = new TextServiceHost()) {
                warm.Start();
                foreach (var w in new[] { wChrome, wEdge, wExp }) {
                    ShowWindow(w, 9);
                    SetForegroundWindow(w);
                    await Task.Delay(350);
                }
            }
            await Task.Delay(4000);
            int hChrome0 = HandlesOf(pidChrome), hEdge0 = HandlesOf(pidEdge), hExp0 = HandlesOf(pidExp);
            Console.WriteLine($"W1_STRESS_BEFORE chrome={hChrome0} edge={hEdge0} explorer={hExp0}");

            // 50 connect/disconnect cycles while rotating 500 focus changes across all 3 apps.
            int focusChanges = 0;
            int hChromeMid = 0, hEdgeMid = 0, hExpMid = 0;
            IntPtr[] wins = [wChrome, wEdge, wExp];
            for (int cycle = 1; cycle <= 50; cycle++) {
                using var host = new TextServiceHost();
                host.Start();
                Check($"Stress cycle {cycle} claimed pipe", host.PipeAvailable);
                for (int f = 0; f < 10; f++) {
                    IntPtr target = wins[focusChanges % wins.Length];
                    SetForegroundWindow(target);
                    Native.Send(Native.Key(0x09), Native.Key(0x09, true));
                    focusChanges++;
                    await Task.Delay(15);
                }
                if (cycle == 25) {
                    hChromeMid = HandlesOf(pidChrome); hEdgeMid = HandlesOf(pidEdge); hExpMid = HandlesOf(pidExp);
                    Console.WriteLine($"W1_STRESS_MID25 chrome={hChromeMid} edge={hEdgeMid} explorer={hExpMid}");
                }
            }

            await Task.Delay(1200);
            bool aliveChrome = !Process.GetProcessById((int)pidChrome).HasExited;
            bool aliveEdge = !Process.GetProcessById((int)pidEdge).HasExited;
            bool aliveExp = !Process.GetProcessById((int)pidExp).HasExited;
            int hChrome1 = HandlesOf(pidChrome), hEdge1 = HandlesOf(pidEdge), hExp1 = HandlesOf(pidExp);
            int dChrome = hChrome1 - hChromeMid, dEdge = hEdge1 - hEdgeMid, dExp = hExp1 - hExpMid;
            Console.WriteLine($"W1_STRESS_AFTER focusChanges={focusChanges} cycles=50 alive=({aliveChrome},{aliveEdge},{aliveExp}) chrome={hChrome1}(mid->{dChrome:+#;-#;0}) edge={hEdge1}(mid->{dEdge:+#;-#;0}) explorer={hExp1}(mid->{dExp:+#;-#;0})");
            Check("Stress zero crashes across Chrome, Edge, Explorer", aliveChrome && aliveEdge && aliveExp && focusChanges == 500);
            Check("Stress no unbounded handle growth (cycle 25 -> 50)", dChrome < 80 && dEdge < 80 && dExp < 80);
        } finally {
            PostMessage(wChrome, 0x0010, IntPtr.Zero, IntPtr.Zero);
            PostMessage(wEdge, 0x0010, IntPtr.Zero, IntPtr.Zero);
            PostMessage(wExp, 0x0010, IntPtr.Zero, IntPtr.Zero);
            await Task.Delay(500);
            Kill(pChrome); Kill(pEdge);
            try { Directory.Delete(dir, true); } catch { }
        }
        Console.WriteLine("W1_STRESS_OK");
    }

    /// Proves FirstPipeInstance squatter rejection and same-SID/session/IL connection without HostExe (N4).
    static async Task RunPipeRefusal()
    {
        Console.WriteLine("=== W1 PIPE REFUSAL & IDLE CHECK ===");
        // 1. FirstPipeInstance: second TextServiceHost must fail cleanly while first holds the pipe.
        using (var first = new TextServiceHost()) {
            first.Start();
            Check("First TextServiceHost owns pipe", first.PipeAvailable);
            using var second = new TextServiceHost();
            second.Start();
            Check("Second TextServiceHost sees squatted pipe and falls back to preview", !second.PipeAvailable && !second.IsRegistered);
            Console.WriteLine("W1_C3_FIRST_INSTANCE_OK");
        }

        // 2. Same user SID, session, and integrity level connects without any HKLM HostExe pin (N4).
        int framesReceived = 0;
        using (var host = new TextServiceHost()) {
            host.FocusReceived += (_, _) => Interlocked.Increment(ref framesReceived);
            host.Start();
            Check("N4 same-SID host started pipe", host.PipeAvailable);

            string npFile = Path.Combine(root, "w1-n4-np.txt");
            File.WriteAllText(npFile, "");
            foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(true); p.WaitForExit(2000); } catch { } }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{npFile}\"") { UseShellExecute = false });
            IntPtr npWin = IntPtr.Zero;
            for (int i = 0; i < 60 && npWin == IntPtr.Zero; i++) {
                await Task.Delay(200);
                foreach (var p in Process.GetProcessesByName("Notepad"))
                    if (p.MainWindowHandle != IntPtr.Zero) { npWin = p.MainWindowHandle; break; }
            }
            Check("N4 Notepad opened", npWin != IntPtr.Zero);
            try {
                await Front(npWin, "N4 Notepad");
                await Task.Delay(800);
                Native.GetWindowThreadProcessId(npWin, out uint npPid);
                var hit = host.QueryFocus(npPid, npWin.ToInt64(), waitMs: 300);
                Console.WriteLine($"W1_N4_SAME_SID frames={framesReceived} queryHit={hit != null}");
                Check("N4 add-on connects to same-SID/session/IL host without HostExe", framesReceived > 0 && hit != null);
            } finally {
                PostMessage(npWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(300);
                foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(); } catch { } }
            }
        }
        Console.WriteLine("W1_PIPE_REFUSAL_OK");
    }
}
