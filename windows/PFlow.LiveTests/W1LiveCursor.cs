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
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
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
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--simulate-sharing") {
            UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true
        })!;
        string reason = child.StandardError.ReadToEnd().Trim();
        child.WaitForExit();
        Check("sharing refuses launch", child.ExitCode == 2 && reason.Contains("VM clipboard sharing") && !reason.Contains('\n'));

        var blank = new int[128 * 24];
        var blink = new int[blank.Length];
        for (int i = 0; i < 24; i++) blink[i * 128] = 0xffffff;
        var ink = Enumerable.Repeat(0xffffff, blank.Length).ToArray();
        Check("ack without paint fails even with blinking caret", !Painted(true, PaintedColumns(128, blank, blink, ink, [])));
        Check("Live Off motion excluded", !Painted(true, PaintedColumns(128, blank, ink, ink, Enumerable.Range(0, ink.Length).ToHashSet())));
        Check("visible synthetic ink passes", Painted(true, PaintedColumns(128, blank, ink, ink, [])));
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

    static void SaveFrame(string path, Rectangle area, int[] pixels)
    {
        using var bmp = new Bitmap(area.Width, area.Height);
        var data = bmp.LockBits(new Rectangle(System.Drawing.Point.Empty, area.Size),
            System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        bmp.UnlockBits(data);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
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

    // Align once so a spelling difference earlier in the take cannot shift every later join.
    static bool CheckJoins(string[] script, List<string[]> parts)
    {
        var heard = parts.SelectMany(x => x).ToArray();
        if (parts.Count < 2) return false;
        var distance = new int[heard.Length + 1, script.Length + 1];
        for (int i = 0; i <= heard.Length; i++) distance[i, 0] = i;
        for (int j = 0; j <= script.Length; j++) distance[0, j] = j;
        int Cost(int i, int j) => heard[i - 1] == script[j - 1] ? 0 : 1;
        for (int i = 1; i <= heard.Length; i++)
            for (int j = 1; j <= script.Length; j++)
                distance[i, j] = Math.Min(distance[i - 1, j - 1] + Cost(i, j), 1 + Math.Min(distance[i, j - 1], distance[i - 1, j]));
        int[] positions = new int[heard.Length];
        int h = heard.Length, s = script.Length;
        while (h > 0) {
            if (s > 0 && distance[h, s] == distance[h - 1, s - 1] + Cost(h, s)) positions[--h] = --s;
            else if (distance[h, s] == distance[h - 1, s] + 1) positions[--h] = -1;
            else s--;
        }
        int at = 0, errors = 0;
        foreach (var part in parts.SkipLast(1)) {
            at += part.Length;
            int start = at >= 3 ? positions[at - 3] : -1;
            bool exact = start >= 0 && at + 3 <= heard.Length && start + 6 <= script.Length &&
                Enumerable.Range(0, 6).All(i => positions[at - 3 + i] == start + i && heard[at - 3 + i] == script[start + i]);
            if (!exact) errors++;
            Console.WriteLine($"W1_JOIN word={at} script={start + 3} exact={exact}");
        }
        return errors == 0;
    }

    static void FieldDifference(string actual, string expected)
    {
        int at = 0, suffix = 0;
        int shortest = Math.Min(actual.Length, expected.Length);
        while (at < shortest && actual[at] == expected[at]) at++;
        while (suffix < shortest - at && actual[^(suffix + 1)] == expected[^(suffix + 1)]) suffix++;
        static string Kind(string text, int pos) => pos == text.Length ? "end" : text[pos] switch {
            '\r' => "CR", '\n' => "LF", ' ' => "space", '\u00a0' => "nbsp", _ => char.GetUnicodeCategory(text[pos]).ToString() };
        Console.WriteLine($"W1_DIFF position={at} actualKind={Kind(actual, at)} expectedKind={Kind(expected, at)} actualRun={actual.Length-at-suffix} expectedRun={expected.Length-at-suffix} suffix={suffix} lineEndingsOnly={DocsMatch.NormalizeLineEndings(actual)==DocsMatch.NormalizeLineEndings(expected)}");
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

        if (appArg == "tray") {
            var control = new Capsule(store);
            try {
                typeof(PFlow.Windows.Program).GetField("store", AppFields)!.SetValue(app, store);
                typeof(PFlow.Windows.Program).GetField("capsule", AppFields)!.SetValue(app, control);
                using var menu = app.CreateTrayMenu();
                var items = menu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToArray();
                foreach (var phase in Enum.GetValues<Phase>()) {
                    control.Set(phase);
                    await Task.Delay(100);
                    Console.WriteLine($"W1_VISIBILITY phase={phase} visible={control.IsVisible}");
                    Check("capsule visible only for active phases", control.IsVisible == TakeControls.CanCancel(phase));
                }
                var center = items.SingleOrDefault(item => item.Text == "Center capsule at bottom");
                Check("tray centers capsule without an idle control", center != null && !items.Any(item => item.Text == "Show recording control") && !control.IsVisible);
                Check("capsule has no idle actions", control.ContextMenu == null && typeof(Capsule).GetEvent("ToggleRecording") == null);
                store.Preferences.CapsuleX = 100;
                store.Preferences.CapsuleY = 100;
                store.Preferences.CapsulePositionVersion = 1;
                store.SavePreferences();
                center!.PerformClick();
                var saved = new StateStore(directory).Preferences;
                Check("tray resets the saved position without showing the capsule", !control.IsVisible &&
                    saved.CapsuleX == -1 && saved.CapsuleY == -1 && saved.CapsulePositionVersion == 0);
            } finally { control.Close(); }
            return;
        }

        var diag = new DiagnosticRecorder();
        Diagnostics.Recorder = diag;
        var logLines = new List<string>();
        var logLock = new object();
        var log = TroubleshootingLog.Start(directory, true, diag);
        InsertionLog.Log = log;
        diag.Compact = line => { InsertionLog.Append(line); lock (logLock) logLines.Add(line); };

        await using var whisper = new Whisper(directory, assets);
        string? longScript = harnessArgs.Contains("--long20") ? "long20" : harnessArgs.Contains("--long6") ? "long6" : null;
        bool lateCancel = harnessArgs.Contains("--late-cancel");
        if (longScript != null) whisper.SelectedEngine = () => store.Preferences.SpeechListener;
        ParakeetWorker? Child() => (ParakeetWorker?)typeof(Whisper).GetField("parakeet", AppFields)!.GetValue(whisper);
        long Peak() {
            if (Child() is not { } child) return 0;
            var process = (Process)typeof(ParakeetWorker).GetField("process", AppFields)!.GetValue(child)!;
            process.Refresh();
            return process.PeakWorkingSet64;
        }
        if (appArg == "piece-loss") {
            whisper.SelectedEngine = () => SpeechListeners.Parakeet;
            var pieces = whisper.BeginPieces("en", default)!;
            byte[] bytes = File.ReadAllBytes(Path.Combine(wavDir, "long6.pcm"))[..(40 * 32000)];
            pieces.Append(MemoryMarshal.Cast<byte, short>(bytes));
            await (Task)typeof(ParakeetPieces).GetField("pending", AppFields)!.GetValue(pieces)!;
            Check("first request finished", pieces.Cuts == 1 && Peak() > 0);
            var child = Child()!;
            whisper.EndLiveWorker();
            await Task.Delay(150);
            Check("live shutdown leaves Parakeet running", !child.Exited);
            child.Abort();
            for (int i = 0; i < 100 && !child.Exited; i++) await Task.Delay(50);
            Check("worker lost between pieces", child.Exited);
            string audio = Path.Combine(directory, "fixture.wav");
            using (var w = new BinaryWriter(File.Create(audio))) {
                w.Write("RIFF"u8); w.Write(36 + bytes.Length); w.Write("WAVEfmt "u8);
                w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000);
                w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(bytes.Length); w.Write(bytes);
            }
            var text = await whisper.Transcribe(audio, "en", [], default);
            Console.WriteLine($"W1_LOSS joined={pieces.Parts.Count} parakeet={whisper.FinishedEngine.StartsWith("Parakeet")} words={TextProcessing.WordCount(text)}");
            Check("worker death between requests starts a new worker for the tail", pieces.Parts.Count == 2 && whisper.FinishedEngine.StartsWith("Parakeet") && text.Length > 0);
            return;
        }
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
            (_, _) => { if (ClipboardLease.Waiting) RequirePrivateClipboard(); ClipboardLease.RestorePending(); },
            app.Dispatcher);
        restoreTimer.Start();
        spacingWatch.Start();

        var stealWin = new Window { Title = "pFlow w1 focus steal", Width = 280, Height = 120, Left = 40, Top = 40, Content = new TextBox { Text = "" } };
        stealWin.Show();
        IntPtr stealHwnd = new WindowInteropHelper(stealWin).Handle;
        stealWin.Hide();

        Rectangle controlArea = default;
        HashSet<int>? noise = null;
        int leftovers = 0;
        void CountLeftover(string line) { if (line.EndsWith("live: leftover=1")) Interlocked.Increment(ref leftovers); }
        InsertionLog.Written += CountLeftover;
        const string marker = "pflow w1 fictional clipboard marker";
        string markerStart = "";
        async Task SetMarker(string label)
        {
            await DocsClipboard(marker);
            markerStart = $"{label} before={Native.GetClipboardSequenceNumber()} ownerBefore={ClipboardOwner()}";
        }

        async Task<bool> MarkerReturned()
        {
            RequirePrivateClipboard();
            if (DocsRead(true) == marker) return true;
            Console.WriteLine($"W1_MARKER_MISS {markerStart} after={Native.GetClipboardSequenceNumber()} ownerAfter={ClipboardOwner()} pending={ClipboardLease.Waiting}");
            var clock = Stopwatch.StartNew();
            while (ClipboardLease.Waiting && clock.ElapsedMilliseconds < ClipboardReturn.LimitMs + 400)
                await Task.Delay(100);
            bool restored = DocsRead(true) == marker;
            Console.WriteLine($"W1_MARKER_SETTLED {markerStart} seq={Native.GetClipboardSequenceNumber()} owner={ClipboardOwner()} waitedMs={clock.ElapsedMilliseconds} restored={restored}");
            return restored;
        }

        var release = new Stopwatch();
        long lastAck = 0, longestGap = 0, landedMs = -1;
        var gaps = new List<long>();
        var overlapping = new List<long>();
        bool duringPiece = false;
        var workerGate = longScript == null ? null : (SemaphoreSlim)typeof(Whisper).GetField("parakeetLock", AppFields)!.GetValue(whisper)!;
        ParakeetPieces? recorded = null;
        int losses = harnessArgs.Contains("--fail-twice") ? 2 : harnessArgs.Contains("--fail-once") ? 1 : 0;
        int killed = 0, lostCut = 0;
        ParakeetWorker? lostWorker = null;
        long peakBytes = 0;
        int maxBytes = 0;
        Phase AppPhase() => (Phase)typeof(PFlow.Windows.Program).GetField("phase", AppFields)!.GetValue(app)!;
        bool AppBusy() => ((OperationGate)typeof(PFlow.Windows.Program).GetField("operations", AppFields)!.GetValue(app)!).Busy;
        LiveCursorSession? AppLiveCursor() => (LiveCursorSession?)typeof(PFlow.Windows.Program).GetField("liveCursor", AppFields)!.GetValue(app);
        bool AppPreviewActive() => (bool)typeof(PFlow.Windows.Program).GetField("previewBackupActive", AppFields)!.GetValue(app)!;
        bool AppPromptVisible() => prompt.IsVisible;

        async Task<(bool StartedCursor, int ConfirmedShown, uint MaxChars, int PaintColumns, bool PreviewShown, bool HistoryAdded, string FinalText, bool PromptShown)>
            RunRealAppTake(string label, IntPtr win, string wavPath, bool continuous, string mode,
                Func<LiveCursorSession, Task<bool>>? interrupt = null)
        {
            RequirePrivateClipboard(harnessArgs.Contains("--simulate-sharing-at-take"));
            if (store.Preferences.LiveTextMode != mode) store.Preferences.LiveTextMode = mode;
            int histBefore = store.History.Count;
            byte[] pcm = longScript == null ? Pcm(wavPath) : File.ReadAllBytes(wavPath);
            WaveRecorder.TestAudioPcm = () => pcm;
            WaveRecorder.TestAudioFinished = false;

            await Front(win, label);
            await Task.Delay(250);
            await SetMarker(label);

            bool control = label.EndsWith("-control");
            bool measure = control || label.Contains("-take");
            // Every take starts in the same empty field. Writer sometimes exposes its
            // caret only after the control, so keep the control's screen coordinates.
            var area = control ? CaretArea(win) : measure ? controlArea : System.Drawing.Rectangle.Empty;
            // Never retain browser chrome, including the document address.
            if (measure && label.Contains("Google-Docs")) {
                GetWindowRect(win, out var bounds);
                int top = bounds.Top + (int)(160 * GetDpiForWindow(win) / 96);
                area = System.Drawing.Rectangle.Intersect(area, System.Drawing.Rectangle.FromLTRB(bounds.Left, top, bounds.Right, bounds.Bottom));
                Check("Docs editor sample area", !area.IsEmpty);
            }
            var before = measure ? Frame(area) : [];
            var samples = new List<(int[] Frame, bool Acknowledged)>();
            long nextSample = 0;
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
            long progressAt = 60000;
            while (takeWatch.ElapsedMilliseconds < pcm.Length / 32 + 25000) {
                if (AppPreviewActive() || preview.IsVisible) previewSeen = true;
                activeCursor = AppLiveCursor();
                duringPiece |= workerGate?.CurrentCount == 0;
                if (killed < losses && takeWatch.ElapsedMilliseconds >= 480000 && workerGate?.CurrentCount == 0
                    && Child() is { } child && child != lostWorker && whisper.Pieces is { } job) {
                    if (killed == 0) lostCut = job.Cuts;
                    Check("force losses on the same piece", job.Cuts == lostCut);
                    peakBytes = Math.Max(peakBytes, Peak());
                    lostWorker = child;
                    child.Abort();
                    killed++;
                    Console.WriteLine($"W1_KILL attempt={killed} cut={lostCut} ms={takeWatch.ElapsedMilliseconds}");
                }
                if (activeCursor != null) {
                    if (longScript != null && activeCursor.ConfirmedShownUpdates > confirmedShown) {
                        gaps.Add(takeWatch.ElapsedMilliseconds - lastAck);
                        longestGap = Math.Max(longestGap, gaps[^1]);
                        if (duringPiece) overlapping.Add(gaps[^1]);
                        duringPiece = workerGate?.CurrentCount == 0;
                        lastAck = takeWatch.ElapsedMilliseconds;
                        maxBytes = activeCursor.MaxMarkBytes;
                    }
                    confirmedShown = Math.Max(confirmedShown, activeCursor.ConfirmedShownUpdates);
                    maxChars = Math.Max(maxChars, activeCursor.MaxConfirmedChars);
                    if (activeCursor.UsingCursor) startedCursor = true;
                }
                if (longScript != null && takeWatch.ElapsedMilliseconds >= progressAt) {
                    Console.WriteLine($"W1_PROGRESS {label} ms={takeWatch.ElapsedMilliseconds} shown={confirmedShown} lastMs={lastAck} maxBytes={maxBytes} preview={previewSeen}");
                    progressAt += 60000;
                }
                if (measure && takeWatch.ElapsedMilliseconds >= nextSample && Native.GetForegroundWindow() == win) {
                    samples.Add((Frame(area), activeCursor?.ConfirmedShownUpdates > 0 && activeCursor.IsComposingActive));
                    nextSample = takeWatch.ElapsedMilliseconds + 300;
                }
                if (!midSampled && activeCursor != null && activeCursor.ConfirmedShownUpdates >= 1) {
                    await Task.Delay(250);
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
                    if (measure && Native.GetForegroundWindow() == win && (control || activeCursor?.IsComposingActive == true))
                        samples.Add((Frame(area), activeCursor?.ConfirmedShownUpdates > 0));
                    break;
                }
                await Task.Delay(35);
            }

            if (activeCursor != null) {
                confirmedShown = Math.Max(confirmedShown, activeCursor.ConfirmedShownUpdates);
                maxChars = Math.Max(maxChars, activeCursor.MaxConfirmedChars);
            }
            if (AppPreviewActive() || preview.IsVisible) previewSeen = true;

            if (longScript != null) {
                maxBytes = Math.Max(maxBytes, activeCursor?.MaxMarkBytes ?? 0);
                longestGap = Math.Max(longestGap, takeWatch.ElapsedMilliseconds - lastAck);
                recorded = whisper.Pieces;
                peakBytes = Math.Max(peakBytes, Peak());
                canceled = lateCancel;
            }
            if (canceled) {
                if (!continuous) Native.Send(Person(0xA5, true, true));
                cancelMethod();
                await Task.Delay(250);
                while (AppBusy()) await Task.Delay(30);
                WaveRecorder.TestAudioPcm = null;
                return (startedCursor, confirmedShown, maxChars, maxPaintColumns, previewSeen, false, "", AppPromptVisible());
            }

            RequirePrivateClipboard();
            // On a real desktop, restoring the preview must leave the editor in front.
            bool minimize = label == "hook-13";
            if (minimize) {
                Check("W10 Notepad in front before minimize", preview.IsVisible && Native.GetForegroundWindow() == win);
                ShowWindow(preview.Handle, 7);
                await Task.Delay(100);
                Check("W10 preview minimized with Notepad still in front", IsIconic(preview.Handle) && Native.GetForegroundWindow() == win);
            }
            // Release trigger key (or second tap for continuous) to trigger Program.DelayedFinish -> Program.Finish.
            if (continuous) {
                Native.Send(Person(0xA5, false, true)); await Task.Delay(45);
                release.Restart();
                Native.Send(Person(0xA5, true, true));
            } else {
                Native.Send(Person(0xA5, true, true));
            }

            // A long final insertion is larger than any possible composing mark.
            void ObserveLanding()
            {
                if (longScript == null || landedMs >= 0 || Native.GetForegroundWindow() != win) return;
                try {
                    if (AutomationElement.FocusedElement?.TryGetCurrentPattern(TextPattern.Pattern, out var value) == true) {
                        var range = ((TextPattern)value).DocumentRange;
                        if (range.GetText(LiveCursorState.DefaultMaxBytes + 1).Length > LiveCursorState.DefaultMaxBytes)
                            landedMs = release.ElapsedMilliseconds;
                    }
                } catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException) { }
            }
            var waitEnd = Stopwatch.StartNew();
            while (waitEnd.ElapsedMilliseconds < (longScript == null ? 45000 : 3600000) && (AppBusy() || AppPhase() is Phase.Recording or Phase.Continuous or Phase.Processing or Phase.Inserting)) {
                if (AppPreviewActive() || preview.IsVisible) previewSeen = true;
                if (minimize && Native.GetForegroundWindow() != win) throw new Exception("W10 focus left Notepad");
                if (AppPhase() == Phase.Inserting) ObserveLanding();
                await Task.Delay(50);
            }
            ObserveLanding();
            await Task.Delay(300);
            if (minimize) Check("W10 editor retained focus through delivery", Native.GetForegroundWindow() == win && !IsIconic(preview.Handle));
            WaveRecorder.TestAudioPcm = null;
            if (control && samples.Count > 0) {
                controlArea = area;
                noise = new();
                foreach (var (sample, _) in samples)
                    for (int i = 0; i < sample.Length; i++)
                        if (before[i] != sample[i]) noise.Add(i);
            } else if (measure && !control) {
                bool paired = noise != null && controlArea == area;
                var final = Native.GetForegroundWindow() == win ? Frame(area) : null;
                if (paired && final != null)
                    foreach (var (sample, acknowledged) in samples)
                        if (acknowledged) maxPaintColumns = Math.Max(maxPaintColumns, PaintedColumns(area.Width, before, sample, final, noise!));
                Console.WriteLine($"W1_PAINT {label} frames={samples.Count} paired={paired} columns={maxPaintColumns} area={area} control={controlArea}");
                if (!startedCursor || previewSeen || !Painted(confirmedShown > 0 && maxChars > 0, maxPaintColumns)) {
                    string file = Path.Combine(directory, label);
                    SaveFrame(file + "-before.png", area, before);
                    foreach (int i in new[] { 0, samples.Count / 2, samples.Count - 1 }.Distinct())
                        if (i >= 0 && i < samples.Count) SaveFrame(file + $"-mid{i}.png", area, samples[i].Frame);
                    if (final != null) SaveFrame(file + "-final.png", area, final);
                }
            }
            bool histAdded = store.History.Count > histBefore;
            string finalText = histAdded ? store.History[0].Text : "";
            return (startedCursor, confirmedShown, maxChars, maxPaintColumns, previewSeen, histAdded, finalText, AppPromptVisible());
        }

        async Task RunAppPassLine(string appName, IntPtr win, Func<Task> clearField, Func<Task<string>> readField, Action clickEdit, bool stripTrailingBreak = false)
        {
            Console.WriteLine($"=== W1 APP START {appName} ===");
            await Front(win, appName);
            clickEdit();
            await Task.Delay(600);
            await clearField();
            caretSpacing.OnWindowChanged(win.ToInt64());
            await Tap(0x23, extended: true);

            if (longScript != null) {
                string path = Path.Combine(wavDir, longScript);
                int oldCount = store.History.Count;
                var take = await RunRealAppTake(longScript, win, path + ".pcm", true, LiveTextModes.Show);
                long appDone = release.ElapsedMilliseconds;
                long memory = Environment.WorkingSet / 1048576;
                bool clip = await MarkerReturned();
                string document = await readField();
                long readAt = release.ElapsedMilliseconds;
                if (stripTrailingBreak) document = DocsMatch.TrimSingleTerminator(document);
                static string Words(string text) => string.Join(" ", System.Text.RegularExpressions.Regex.Matches(
                    text.ToLowerInvariant(), "[a-z]+").Select(match => match.Value));
                string[] script = File.ReadAllLines(path + ".txt");
                string expected = Words(string.Join(" ", script)), actual = Words(document);
                bool first = actual.StartsWith(Words(script[0]) + " "), last = actual.EndsWith(" " + Words(script[^1]));
                int duration = (int)(new FileInfo(path + ".pcm").Length / 32);
                bool exact = lateCancel ? document.Length == 0 && store.History.Count == oldCount
                    : take.HistoryAdded && DocsMatch.Exact(document, take.FinalText, true);
                double dispatch = -1;
                if (!lateCancel && File.Exists(Path.Combine(directory, "last-processing-times.json"))) {
                    using var time = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "last-processing-times.json")));
                    dispatch = time.RootElement.GetProperty("releaseToTextMs").GetDouble();
                }
                int wordCount = actual.Length == 0 ? 0 : actual.Split(' ').Length;
                bool parakeet = whisper.FinishedEngine.StartsWith("Parakeet");
                if (!lateCancel) peakBytes = Math.Max(peakBytes, Peak());
                static long P95(List<long> values) => values.Count == 0 ? -1 : values.Order().ElementAt((int)Math.Ceiling(values.Count * .95) - 1);
                long p95 = P95(gaps);
                Console.WriteLine($"W1_OVERLAP gaps={overlapping.Count} max={overlapping.DefaultIfEmpty().Max()} p95={P95(overlapping)}");
                var parts = recorded?.Parts ?? [];
                bool joins = !lateCancel && losses != 2 && CheckJoins(expected.Split(' '), parts.Select(t => Words(t).Split(' ')).ToList());
                Console.WriteLine($"W1_PIECES cuts={recorded?.Cuts} parts={parts.Count} joins={(lateCancel || losses == 2 ? "n/a" : joins.ToString())} p95={p95} peakMiB={peakBytes >> 20}");
                if (!exact) FieldDifference(document, take.FinalText);
                Console.WriteLine($"W1_LONG {appName} duration={duration} cancel={lateCancel} parakeet={parakeet} started={take.StartedCursor} updates={take.ConfirmedShown} lastAckMs={lastAck} longestGapMs={longestGap} maxBytes={maxBytes} preview={take.PreviewShown} exact={exact} first={first} last={last} words={wordCount} scriptWords={expected.Split(' ').Length} dispatchMs={dispatch} landedMs={landedMs} doneMs={appDone} readByMs={readAt} processMiB={memory} clip={clip} leftovers={leftovers}");
                await clearField();
                Check("long take stayed live and cleared cleanly", take.StartedCursor && !take.PreviewShown && !take.PromptShown
                    && maxBytes is > 0 and <= LiveCursorState.DefaultMaxBytes && lastAck >= duration - 5000 && WaveRecorder.TestAudioFinished
                    && exact && clip && leftovers == 0 && killed == losses && (lateCancel || first && last
                        && Math.Abs(wordCount - expected.Split(' ').Length) <= expected.Split(' ').Length * .02
                        && (losses == 2 ? !parakeet && parts.Count == 0 && landedMs >= 0
                            : parakeet && joins && parts.Count > 1 && landedMs is >= 0 and < 10000)));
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
            bool checksPassed = true;
            int cursorTakes = 0, previewTakes = 0, minShown = int.MaxValue, minChars = int.MaxValue, minColumns = int.MaxValue;
            for (int take = 1; take <= 20; take++) {
                if (take > 1) await clearField();
                await Tap(0x23, extended: true);
                bool continuous = take > 10;
                string wav = (take % 2 == 1) ? wav1 : wav2;
                var r = await RunRealAppTake($"{appName}-take{take}", win, wav, continuous, LiveTextModes.Show);
                bool clipOk = await MarkerReturned();
                string expected = r.FinalText;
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
            // Notepad can reorder a burst of Unicode key events before the take even starts.
            if (appName == "Notepad") {
                Check("Notepad Undo seed available", await DocsClipboard(seed));
                Keys(0x11, 0x56);
            } else DocsText(seed);
            await Task.Delay(300);
            string seeded = await readField();
            if (stripTrailingBreak) seeded = DocsMatch.TrimSingleTerminator(seeded);
            Check($"{appName} Undo seed exact before dictation", seeded == seed);
            for (int n = 0; n < 4; n++) await Tap(0x25, extended: true);
            await Task.Delay(250);
            var undoTake = await RunRealAppTake($"{appName}-undo", win, wav1, false, LiveTextModes.Show);
            Check($"{appName} undo setup take inserted", undoTake.StartedCursor && undoTake.HistoryAdded);
            await Front(win, appName);
            Keys(0x11, 0x5A); await Task.Delay(350);
            string afterUndo = await readField();
            if (stripTrailingBreak) afterUndo = DocsMatch.TrimSingleTerminator(afterUndo);
            int diff = 0;
            while (diff < seed.Length && diff < afterUndo.Length && seed[diff] == afterUndo[diff]) diff++;
            Console.WriteLine($"W1_UNDO {appName} firstDifference={(seed == afterUndo ? -1 : diff)} live=on clean={afterUndo == seed} remainingLen={afterUndo.Length} whitespaceOnly={afterUndo.Replace('\u00a0', ' ') == seed}");

            // 3. 3 Cancels (Cancel mid-take while composing: clears composing text, nothing left, nothing delivered).
            for (int c = 1; c <= 3; c++) {
                await clearField();
                DocsText("Keep"); await Task.Delay(250);
                var r = await RunRealAppTake($"{appName}-cancel{c}", win, wavLong, true, LiveTextModes.Show, async _ => {
                    await Task.Delay(100);
                    return true;
                });
                await Task.Delay(200);
                bool clipOk = await MarkerReturned();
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
                bool clipOk = await MarkerReturned();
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
                bool clipOk = await MarkerReturned();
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
                bool clipOk = await MarkerReturned();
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
                bool clipOk = await MarkerReturned();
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
                bool clipOk = await MarkerReturned();
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool ok = r.StartedCursor && r.ConfirmedShown >= 1 && r.PreviewShown && actual == "Gamma" && clipOk;
                Console.WriteLine($"W1_STEAL {appName} {f}/2 cursor={r.StartedCursor} shown={r.ConfirmedShown} preview={r.PreviewShown} clean={actual == "Gamma"} clip={clipOk} ok={ok}");
                checksPassed &= ok;
            }
            bool capsuleOk = true;
            foreach (string gesture in new[] { "left", "right", "right-escape", "drag" }) {
                bool right = gesture is "right" or "right-escape", escape = gesture == "right-escape";
                await clearField();
                if (escape) {
                    DocsText("Keep"); await Task.Delay(250);
                    string initial = await readField();
                    if (stripTrailingBreak) initial = DocsMatch.TrimSingleTerminator(initial);
                    Check($"{appName} Escape seed exact", initial == "Keep");
                }
                // The fixture clears with tagged keys. Send a real End so the previous key test's spacing cannot leak in.
                await Tap(0x23, extended: true);
                int historyBefore = store.History.Count;
                bool stayed = false, menu = false, cleared = false;
                var take = await RunRealAppTake($"{appName}-capsule-{gesture}", win, wavLong, true, LiveTextModes.Show, async cursor => {
                    GetWindowRect(capsule.Handle, out var bounds);
                    int x = (bounds.Left + bounds.Right) / 2, y = (bounds.Top + bounds.Bottom) / 2;
                    GetPhysicalCursorPos(out var previous);
                    Check("capsule under pointer", SetPhysicalCursorPos(x, y) && WindowFromPoint(new ScreenPoint { X = x, Y = y }) == capsule.Handle);
                    int before = cursor.ConfirmedShownUpdates;
                    mouse_event(right ? 8u : 2u, 0, 0, 0, 0);
                    await Task.Delay(80);
                    if (gesture == "drag") {
                        for (int step = 1; step <= 6; step++) {
                            SetPhysicalCursorPos(x + step * 10, y - step * 8);
                            if (step < 6) await Task.Delay(50); // Release on the final move.
                        }
                    }
                    mouse_event(right ? 16u : 4u, 0, 0, 0, 0);
                    await Task.Delay(500);
                    menu = capsule.ContextMenu?.IsOpen == true;
                    stayed = capsule.IsVisible && AppPhase() == Phase.Continuous && cursor.IsComposingActive && Native.GetForegroundWindow() == win;
                    if (gesture == "drag") {
                        GetWindowRect(capsule.Handle, out var moved);
                        using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "settings.json")));
                        var saved = settings.RootElement;
                        bool kept = Math.Abs(moved.Left - bounds.Left - 60) <= 1 && Math.Abs(moved.Top - bounds.Top + 48) <= 1
                            && saved.GetProperty("capsulePositionVersion").GetInt32() == 1
                            && saved.GetProperty("capsuleX").GetDouble() == moved.Left && saved.GetProperty("capsuleY").GetDouble() == moved.Top;
                        Console.WriteLine($"W1_DRAG {appName} dx={moved.Left - bounds.Left} dy={moved.Top - bounds.Top} kept={kept}");
                        stayed &= kept;
                    }
                    if (escape) {
                        await Tap(0x1B);
                        SetPhysicalCursorPos(previous.X, previous.Y);
                        await Task.Delay(250);
                        cleared = !cursor.IsComposingActive && AppPreviewActive();
                        return true; // Cancel to check that Esc cleared the mark and preserved the seed.
                    }
                    SetPhysicalCursorPos(previous.X, previous.Y);
                    await Task.Delay(1500);
                    stayed &= cursor.IsComposingActive && cursor.ConfirmedShownUpdates > before;
                    return false;
                });
                bool clip = await MarkerReturned();
                string text = await readField();
                if (stripTrailingBreak) text = DocsMatch.TrimSingleTerminator(text);
                bool exact = escape ? store.History.Count == historyBefore && text == "Keep"
                    : take.HistoryAdded && DocsMatch.Exact(text, take.FinalText, true);
                bool ok = stayed && !menu && take.PreviewShown == escape && (!escape || cleared) && !take.PromptShown && exact && clip;
                Console.WriteLine($"W1_CAPSULE {appName} gesture={gesture} cleared={cleared} menu={menu} continued={stayed} preview={take.PreviewShown} exact={exact} clip={clip} ok={ok}");
                capsuleOk &= ok;
                if (gesture == "drag") capsule.ResetPosition();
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

        RequirePrivateClipboard();
        var original = System.Windows.Forms.Clipboard.GetDataObject();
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
                        Console.WriteLine($"W1_UNDO_COMPARE {label} mode={mode} cursor={take.StartedCursor} hist={take.HistoryAdded} finalLen={take.FinalText.Length} emptyLen={emptyRaw.Length} beforeLen={beforeUndoRaw.Length} afterRawLen={afterUndoRaw.Length} afterTrimLen={afterUndoTrim.Length}");
                    }
                    await ClearGoogleDoc(docsWin);
                }
                Console.WriteLine("W1_UNDO_COMPARE_DONE");
                return;
            }

            if (Want("notepad") || Want("hooks") || appArg is "behind" or "sound") {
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
                    if (appArg == "sound") {
                        var settings = new SettingsWindow(store, whisper, textModel, keys, () => { }, AppBusy);
                        settings.Show();
                        try {
                            await Task.Delay(300);
                            var sound = Descendants<System.Windows.Controls.CheckBox>(settings).Single(c => c.Content as string == SoundPreference.Label);
                            var picker = Descendants<System.Windows.Controls.ComboBox>(settings).Single(c => c.ItemsSource == RecordingSound.All);
                            Check("sound choices hidden while Off", !picker.IsVisible);
                            sound.IsChecked = true; settings.UpdateLayout();
                            Check("Classic visible while On", picker.IsVisible && picker.SelectedIndex == 0);
                            foreach (int index in new[] { 1, 2, 3, 4, 0 }) {
                                picker.SelectedIndex = index;
                                await Task.Delay(600);
                                Check("sound choice persisted", new StateStore(directory).Preferences.RecordingSound == RecordingSound.All[index].Id);
                            }
                            await ClearNp();
                            var take = await RunRealAppTake("sound", npWin, wav1, false, LiveTextModes.Show);
                            bool clip = await MarkerReturned();
                            bool exact = DocsMatch.Exact(DocsMatch.TrimSingleTerminator(await ReadNp()), take.FinalText, true);
                            Console.WriteLine($"W1_SOUND choices=5 shown={take.ConfirmedShown} exact={exact} clip={clip} leftovers={leftovers}");
                            Check("dictation after changing sound", take.HistoryAdded && take.ConfirmedShown > 0 && !take.PromptShown && exact && clip && leftovers == 0);
                        } finally { settings.Close(); }
                    } else if (appArg == "behind") {
                        var settings = new SettingsWindow(store, whisper, textModel, keys, () => { }, AppBusy);
                        settings.Show();
                        try {
                            await Task.Delay(400);
                            await ClearNp();
                            bool covered = false, cleared = false;
                            var result = await RunRealAppTake("settings-behind", npWin, wavLong, true, LiveTextModes.Show, async cursor => {
                                var handle = new WindowInteropHelper(settings).Handle;
                                GetWindowRect(handle, out var bounds);
                                var point = new ScreenPoint { X = (bounds.Left + bounds.Right) / 2, Y = (bounds.Top + bounds.Bottom) / 2 };
                                covered = settings.IsVisible && GetAncestor(WindowFromPoint(point), 2) == npWin;
                                if (!covered) return true;
                                GetPhysicalCursorPos(out var previous);
                                SetPhysicalCursorPos(point.X, point.Y);
                                mouse_event(2, 0, 0, 0, 0); await Task.Delay(60);
                                mouse_event(4, 0, 0, 0, 0); await Task.Delay(250);
                                SetPhysicalCursorPos(previous.X, previous.Y);
                                cleared = !cursor.IsComposingActive && AppPreviewActive();
                                return false;
                            });
                            bool clip = await MarkerReturned();
                            bool exact = DocsMatch.Exact(DocsMatch.TrimSingleTerminator(await ReadNp()), result.FinalText, true);
                            Console.WriteLine($"W1_BEHIND covered={covered} cleared={cleared} preview={result.PreviewShown} exact={exact} clip={clip} leftovers={leftovers}");
                            Check("Settings behind the editor does not intercept the click", covered && cleared && result.ConfirmedShown > 0
                                && result.PreviewShown && result.HistoryAdded && !result.PromptShown && exact && clip && leftovers == 0);
                        } finally { settings.Close(); }
                    } else if (Want("hooks")) {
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
                    bool termClip = await MarkerReturned();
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
                    bool selClip = await MarkerReturned();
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
                        bool offClip = await MarkerReturned();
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
                    bool unregClip = await MarkerReturned();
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
                    bool addrClip = await MarkerReturned();
                    string addrText = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                    Console.WriteLine($"W1_EXPLORER addressbar cursor={rAddr.StartedCursor} shown={rAddr.ConfirmedShown} chars={rAddr.MaxChars} preview={rAddr.PreviewShown} prompt={rAddr.PromptShown} exact={DocsMatch.Exact(addrText, rAddr.FinalText, true)} clip={addrClip}");
                    Native.Send(Native.Key(0x1B), Native.Key(0x1B, true)); // Esc dismisses address bar edit
                    await Task.Delay(300);
                    Check("Explorer address bar: live at cursor stayed Showing (N3) and delivered cleanly",
                        rAddr.StartedCursor && rAddr.ConfirmedShown > 0 && !rAddr.PreviewShown && !rAddr.PromptShown && rAddr.HistoryAdded
                        && DocsMatch.Exact(addrText, rAddr.FinalText, true) && addrClip);

                    // 8b. Explorer file rename box (click item list -> Home -> F2 -> Backspace -> live dictation)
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
                    bool renameClip = await MarkerReturned();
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
            RequirePrivateClipboard();
            if (original == null) System.Windows.Forms.Clipboard.Clear();
            else await DocsClipboard(original);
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
            using var entry = hklm.OpenSubKey(TextServiceInstallPolicy.RemovalKey);
            Check("Installed apps can remove the registered add-on", entry?.GetValue("DisplayName") as string == "pFlow Live Words" &&
                entry.GetValue("Publisher") as string == UninstallEntry.Publisher &&
                entry.GetValue("UninstallString") as string == TextServiceInstallPolicy.RemovalCommand(helper));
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
            using var session = new LiveCursorSession(host, () => previewShown++, t => previewText = t, () => { });
            var facts = new LiveCursorStartFacts(true, true, true, npWin.ToInt64(), pid, hit!.Value.Report.WindowHandle, hit.Value.Report.ProcessId, true, false, false, false, false, true, false);
            Check("SizeLimit session started at cursor", session.BeginTake(facts, hit.Value.ConnectionId, hit.Value.Report.ContextId));

            const string sentence = "Fictional steady dictation sentence growing toward the live cursor byte ceiling. ";
            string body = "";
            int updates = 0;
            while (body.Length < 20000) {
                body += sentence;
                session.ApplyUpdate(body);
                updates++;
                await Task.Delay(80);
                if (session.Phase != LiveCursorPhase.Showing) break;
            }
            await Task.Delay(250);
            var clearRes = await session.ClearBeforePasteAsync(CancellationToken.None);
            string afterClear = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
            Console.WriteLine($"W1_SIZELIMIT fullBytes={body.Length} maxChars={session.MaxConfirmedChars} updates={updates} confirmed={session.ConfirmedShownUpdates} previewShown={previewShown} fieldLenAfterClear={afterClear.Length} refuse={clearRes.RefuseComposing}");
            Check("SizeLimit kept composing through 20 KB and cleared exactly",
                body.Length >= 20000 && session.ConfirmedShownUpdates == updates
                && session.MaxConfirmedChars <= LiveCursorState.DefaultMaxBytes
                && previewShown == 0 && previewText.Length == 0
                && afterClear.Length == 0 && clearRes.Cleared && !clearRes.RefuseComposing && !session.LeftoverReported);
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
