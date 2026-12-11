using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.LiveTests;
using PFlow.Windows;
using TriggerAction = PFlow.Core.TriggerAction;

// W1 real-app pass line: live words at the cursor over the installed TSF speech text service.
internal static partial class Program
{
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out W1Rect rect);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);
    [StructLayout(LayoutKind.Sequential)] struct W1Rect { public int Left, Top, Right, Bottom; }

    static async Task W1PassLine()
    {
        string appArg = "all";
        for (int i = 0; i < harnessArgs.Length - 1; i++)
            if (harnessArgs[i] == "--app") appArg = harnessArgs[i + 1].ToLowerInvariant();
        string assets = Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "pFlow", "engine"))
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "pFlow")
            : PackageAssets;
        string wavDir = Directory.Exists(@"C:\pflow-w1") ? @"C:\pflow-w1" : root;
        string wav1 = File.Exists(Path.Combine(wavDir, "take1.wav")) ? Path.Combine(wavDir, "take1.wav") : Path.Combine(root, "short-fictional.wav");
        string wav2 = File.Exists(Path.Combine(wavDir, "take2.wav")) ? Path.Combine(wavDir, "take2.wav") : Path.Combine(root, "short-fictional.wav");
        string wavLong = File.Exists(Path.Combine(wavDir, "take_live.wav")) ? Path.Combine(wavDir, "take_live.wav") : wav1;

        string directory = Path.Combine(root, "w1-passline-fictional");
        Directory.CreateDirectory(directory);
        var store = new StateStore(directory);
        store.Preferences.Language = "en";
        store.Preferences.CopyDictationToClipboard = false;
        store.Preferences.LiveTextMode = LiveTextModes.Show;
        store.Preferences.Cleanup = false;
        store.Preferences.Paragraphs = false;
        store.Preferences.Templates.Clear();
        store.Preferences.ActiveTemplateId = null;
        store.Preferences.ActivationKey = "rightAlt";

        await using var whisper = new Whisper(directory, assets);
        await whisper.Prewarm();
        var capsule = new Capsule(store);
        var preview = new LivePreview(store);
        using var owner = new HwndSource(new HwndSourceParameters("pFlow w1 owner") { Width = 10, Height = 10 });
        var stealWin = new Window { Title = "pFlow w1 focus steal", Width = 280, Height = 120, Left = 40, Top = 40, Content = new TextBox { Text = "" } };
        stealWin.Show();
        IntPtr stealHwnd = new WindowInteropHelper(stealWin).Handle;
        stealWin.Hide();

        var original = System.Windows.Forms.Clipboard.GetDataObject();
        var pipeline = new DictationPipeline(store, whisper, new LocalTextModel(directory, assets));
        using var textServiceHost = new TextServiceHost();
        textServiceHost.Start();

        var spacing = new CaretSpacing();
        LiveCursorSession? activeLive = null;
        var triggerEvents = new Queue<TriggerAction>();
        KeyboardHook.PersonTag = PersonTag;
        using var keys = new KeyboardHook(act => triggerEvents.Enqueue(act), "rightAlt") { Enabled = true };
        using var spacingWatch = new SpacingWatch(
            (vk, ctrl, alt, win, typed) => spacing.OnKeyDown(vk, ctrl, alt, win, typed),
            () => spacing.OnClick(),
            k => keys.IsActivationKey(k),
            () => activeLive?.OnPersonInputInHook(150));
        spacingWatch.AddOwnWindow(capsule.Handle);
        spacingWatch.AddOwnWindow(new WindowInteropHelper(preview).EnsureHandle());
        spacingWatch.AddOwnWindow(owner.Handle);
        spacingWatch.Start();

        const string marker = "pflow w1 fictional clipboard marker";
        static Bitmap CaptureEditRegion(IntPtr hwnd)
        {
            GetWindowRect(hwnd, out var r);
            int x = r.Left + 8;
            int y = r.Top + 40;
            int w = Math.Max(80, (r.Right - r.Left) - 16);
            int h = Math.Max(80, (r.Bottom - r.Top) - 52);
            var bmp = new Bitmap(w, h);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
            return bmp;
        }

        static int DiffPixels(Bitmap a, Bitmap b)
        {
            int w = Math.Min(a.Width, b.Width), h = Math.Min(a.Height, b.Height), diff = 0;
            for (int y = 0; y < h; y += 3)
                for (int x = 0; x < w; x += 3)
                    if (a.GetPixel(x, y).ToArgb() != b.GetPixel(x, y).ToArgb()) diff++;
            return diff;
        }

        async Task<TriggerAction> WaitTrigger(int timeoutMs = 2000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs) {
                if (triggerEvents.Count > 0) return triggerEvents.Dequeue();
                await Task.Delay(15);
            }
            return TriggerAction.None;
        }

        async Task<(bool StartedCursor, int Updates, int ChangedPixels, bool PreviewShown, DictationPipeline.Result? Delivery, string FinalText)>
            RunLiveTake(string label, IntPtr win, string wavPath, bool continuous, string mode,
                        Func<LiveCursorSession, Task<bool>>? interrupt = null)
        {
            store.Preferences.LiveTextMode = mode;
            triggerEvents.Clear();
            await Front(win, label);
            await Task.Delay(250);
            await DocsClipboard(marker);

            // Drive real KeyboardHook with real SendInput Right Alt (held or double-tap).
            if (continuous) {
                Native.Send(Person(0xA5, false, true)); await Task.Delay(45);
                Native.Send(Person(0xA5, true, true)); await Task.Delay(90);
                Native.Send(Person(0xA5, false, true)); await Task.Delay(45);
                Native.Send(Person(0xA5, true, true));
                var got = await WaitTrigger();
                while (got == TriggerAction.Start || got == TriggerAction.Stop) got = await WaitTrigger(500);
                Check(label + " double-tap triggered Continuous", got == TriggerAction.Continuous);
            } else {
                Native.Send(Person(0xA5, false, true));
                var got = await WaitTrigger();
                Check(label + " hold triggered Start", got == TriggerAction.Start);
            }

            bool previewShown = false;
            bool startedCursor = false;
            var target = InsertionTarget.Capture();
            LiveCursorSession? liveSession = null;
            bool liveOn = LiveTextModes.ShowsPreview(mode);
            if (liveOn) {
                var (startOk, imeComp) = target.CheckLiveCursorStart();
                bool serviceReg = textServiceHost.IsRegistered;
                TextServiceFocusReport? focusReport = serviceReg
                    ? textServiceHost.QueryFocus(target.ProcessId, target.Foreground.ToInt64(), waitMs: 60)
                    : null;
                var cursorFacts = new LiveCursorStartFacts(
                    LiveEnabled: liveOn,
                    ServiceRegistered: serviceReg,
                    HasFocusReport: focusReport != null,
                    FrontWindow: target.Foreground.ToInt64(),
                    FrontPid: target.ProcessId,
                    FocusWindow: focusReport?.WindowHandle ?? 0,
                    FocusPid: focusReport?.ProcessId ?? 0,
                    CanCompose: focusReport?.CanCompose ?? false,
                    IsPassword: focusReport?.IsPassword ?? false,
                    HasSelection: focusReport?.HasSelection ?? false,
                    OtherComposing: focusReport?.OtherComposing ?? false,
                    ReadOnly: focusReport?.ReadOnly ?? false,
                    StartChecksPassed: startOk,
                    ImeComposing: imeComp);
                liveSession = new LiveCursorSession(
                    textServiceHost,
                    onShowPreview: () => preview.Dispatcher.InvokeAsync(() => {
                        previewShown = true;
                        preview.Begin();
                        preview.Reveal(capsule.Handle);
                    }),
                    onUpdatePreview: text => preview.Dispatcher.InvokeAsync(() => {
                        if (previewShown) { preview.ShowText(text); preview.Reveal(capsule.Handle); }
                    }),
                    onHidePreview: () => preview.Dispatcher.InvokeAsync(() => {
                        previewShown = false;
                        preview.Clear();
                    }));
                activeLive = liveSession;
                startedCursor = liveSession.BeginTake(cursorFacts);
                Console.WriteLine($"LOG live: start={(startedCursor ? "cursor" : "preview")} reg={(serviceReg ? 1 : 0)} focus={(focusReport != null ? 1 : 0)}");
            }

            using var beforeBmp = CaptureEditRegion(win);
            int maxChangedPixels = 0;
            int maxAckChars = 0;
            bool midSampled = false;
            bool canceled = false;
            Action<uint, TextServiceAck> onAckObs = (_, ack) => {
                if (ack.Composing && ack.CharCount > maxAckChars) maxAckChars = (int)ack.CharCount;
            };
            textServiceHost.AckReceived += onAckObs;

            var pcm = Pcm(wavPath);
            var reconciler = new LiveTranscriptReconciler();
            var live = new LiveRecognizer((uint)Random.Shared.Next(1, int.MaxValue), whisper, "en",
                update => preview.Dispatcher.InvokeAsync(() => {
                    long? acc = reconciler.LastSequence;
                    bool changed = reconciler.Apply(update);
                    if (reconciler.LastSequence == acc) return;
                    if (changed && liveSession != null) liveSession.ApplyUpdate(reconciler.Text);
                }),
                () => preview.Dispatcher.InvokeAsync(() => { preview.SetNote("Live words stopped"); }),
                vocabulary: store.Preferences.DictionaryTerms,
                liveEnabled: LiveTextModes.ShowsPreview(mode));
            reconciler.Begin(live.SessionName);
            preview.Begin();
            capsule.Set(continuous ? PFlow.Core.Phase.Continuous : PFlow.Core.Phase.Recording);
            try {
                live.Start();

                var clock = Stopwatch.StartNew();
            for (int at = 0; at < pcm.Length; at += 3200) {
                int count = Math.Min(3200, pcm.Length - at);
                double due = (at + count) / 32.0;
                while (clock.Elapsed.TotalMilliseconds < due) await Task.Delay(Math.Max(1, (int)(due - clock.Elapsed.TotalMilliseconds)));
                live.Append(pcm[at..(at + count)]);
                if (!midSampled && liveSession != null && liveSession.UpdatesSent >= 1) {
                    await Task.Delay(250);
                    using var midBmp = CaptureEditRegion(win);
                    maxChangedPixels = Math.Max(maxChangedPixels, DiffPixels(beforeBmp, midBmp));
                    if (preview.IsVisible && startedCursor) previewShown = true;
                    midSampled = true;
                    if (interrupt != null) {
                        canceled = await interrupt(liveSession);
                        if (canceled) break;
                    }
                }
            }

            if (liveSession != null && liveSession.UpdatesSent >= 1 && maxChangedPixels < 20 && !canceled) {
                await Task.Delay(150);
                using var midBmp = CaptureEditRegion(win);
                maxChangedPixels = Math.Max(maxChangedPixels, DiffPixels(beforeBmp, midBmp));
                if (preview.IsVisible && startedCursor) previewShown = true;
                if (!midSampled && interrupt != null) canceled = await interrupt(liveSession);
                midSampled = true;
            }

            if (canceled) {
                if (!continuous) Native.Send(Person(0xA5, true, true));
                keys.Reset();
                await live.Stop();
                liveSession?.CancelTake();
                liveSession?.Dispose();
                activeLive = null;
                preview.Clear();
                capsule.Set(PFlow.Core.Phase.Idle);
                await Task.Delay(150);
                return (startedCursor, liveSession?.UpdatesSent ?? 0, maxChangedPixels, previewShown, null, "");
            }

            // Stop take via real Right Alt release or stop tap.
            triggerEvents.Clear();
            if (continuous) {
                Native.Send(Person(0xA5, false, true)); await Task.Delay(45);
                Native.Send(Person(0xA5, true, true));
                var stopGot = await WaitTrigger();
                Check(label + " stop tap triggered Stop", stopGot == TriggerAction.Stop);
            } else {
                Native.Send(Person(0xA5, true, true));
                var stopGot = await WaitTrigger();
                Check(label + " release triggered Stop", stopGot == TriggerAction.Stop);
            }

            string liveWords = await live.Stop();
            Func<CancellationToken, Task<LiveReleaseClear>>? liveClear = liveSession != null
                ? c => liveSession.ClearBeforePasteAsync(c)
                : null;
            var result = await pipeline.Run(wavPath, pcm.Length / 32000.0, target, directory, owner.Handle, (_, _) => { }, CancellationToken.None, liveWords, spacing, liveClear: liveClear);
            int updates = liveSession?.UpdatesSent ?? 0;
            liveSession?.Dispose();
            activeLive = null;
            preview.Clear();
            capsule.Set(PFlow.Core.Phase.Idle);
            string final = store.History.Count > 0 ? store.History[0].Text : "";
            Console.WriteLine($"  W1_ACK {label} maxAckChars={maxAckChars} midPixels={maxChangedPixels}");
            return (startedCursor, updates, maxChangedPixels, previewShown, result, final);
            } finally {
                textServiceHost.AckReceived -= onAckObs;
            }
        }

        async Task RunAppPassLine(string appName, IntPtr win, Func<Task> clearField, Func<Task<string>> readField, Action clickEdit, bool stripTrailingBreak = false)
        {
            Console.WriteLine($"=== W1 APP START {appName} ===");
            await Front(win, appName);
            clickEdit();
            await Task.Delay(600);
            await clearField();
            spacing.OnWindowChanged(win.ToInt64());

            // 1. 20 takes in a row with live words on (10 held, 10 double-tap).
            string expected = "";
            int cursorTakes = 0, minPixels = int.MaxValue, minUpdates = int.MaxValue;
            for (int take = 1; take <= 20; take++) {
                bool continuous = take > 10;
                string wav = (take % 2 == 1) ? wav1 : wav2;
                var r = await RunLiveTake($"{appName}-take{take}", win, wav, continuous, LiveTextModes.Show);
                bool clipOk = DocsRead() == marker;
                expected = take == 1 ? r.FinalText : expected + " " + r.FinalText;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool exact = DocsMatch.Exact(actual, expected, allowSingleSentenceSpace: true);
                bool ok = r.StartedCursor && r.Updates >= 1 && r.ChangedPixels >= 10 && !r.PreviewShown
                    && r.Delivery?.Status == "Inserted" && r.Delivery?.Prompt == null && exact && clipOk;
                if (r.StartedCursor) cursorTakes++;
                minPixels = Math.Min(minPixels, r.ChangedPixels);
                minUpdates = Math.Min(minUpdates, r.Updates);
                Console.WriteLine($"W1_TAKE {appName} {take}/20 held={!continuous} cursor={r.StartedCursor} updates={r.Updates} midPixels={r.ChangedPixels} preview={r.PreviewShown} exact={exact} clip={clipOk} ok={ok}");
                if (!ok) {
                    Console.WriteLine($"W1_FAIL {appName} {take}/20 status={r.Delivery?.Status} actLen={actual.Length} expLen={expected.Length}");
                    throw new Exception($"W1 take failed in {appName} at take {take}");
                }
            }
            Check($"{appName}: 20/20 live-at-cursor takes passed (cursor={cursorTakes}/20 minUpdates={minUpdates} minMidPixels={minPixels})", true);

            // 2. One Undo recorded per app (honest observation).
            await clearField();
            spacing.OnWindowChanged(win.ToInt64());
            var undoTake = await RunLiveTake($"{appName}-undo", win, wav1, false, LiveTextModes.Show);
            Check($"{appName} undo setup take inserted", undoTake.StartedCursor && undoTake.Delivery?.Status == "Inserted");
            await Front(win, appName);
            Keys(0x11, 0x5A); await Task.Delay(350);
            string afterUndo = await readField();
            if (stripTrailingBreak) afterUndo = DocsMatch.TrimSingleTerminator(afterUndo);
            Console.WriteLine($"W1_UNDO {appName} clean={afterUndo.Length == 0} remainingLen={afterUndo.Length}");

            // 3. 3 Cancels (Cancel mid-take while composing: clears composing text, nothing left, nothing delivered).
            for (int c = 1; c <= 3; c++) {
                await clearField();
                DocsText("Keep"); await Task.Delay(250);
                var r = await RunLiveTake($"{appName}-cancel{c}", win, wavLong, true, LiveTextModes.Show, async session => {
                    session.CancelTake();
                    await Task.Delay(150);
                    return true;
                });
                await Task.Delay(200);
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool ok = r.StartedCursor && r.Updates >= 1 && actual == "Keep" && clipOk;
                Console.WriteLine($"W1_CANCEL {appName} {c}/3 cursor={r.StartedCursor} updates={r.Updates} clean={actual == "Keep"} clip={clipOk} ok={ok}");
                Check($"{appName}: cancel {c}/3 leaves field untouched", ok);
            }

            // 4. 2 Mid-take clicks (hook clears composing words before click acts, opens preview, zero composing committed).
            for (int k = 1; k <= 2; k++) {
                await clearField();
                DocsText("Alpha"); await Task.Delay(250);
                var r = await RunLiveTake($"{appName}-click{k}", win, wavLong, true, LiveTextModes.Show, async session => {
                    clickEdit();
                    await Task.Delay(250);
                    return true;
                });
                await Task.Delay(200);
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool ok = r.StartedCursor && r.Updates >= 1 && r.PreviewShown && actual == "Alpha" && clipOk;
                Console.WriteLine($"W1_CLICK {appName} {k}/2 cursor={r.StartedCursor} updates={r.Updates} previewOpened={r.PreviewShown} clean={actual == "Alpha"} clip={clipOk} ok={ok}");
                Check($"{appName}: mid-take click {k}/2 cleared before acting", ok);
            }

            // 5. 2 Mid-take typed keys (hook clears composing words before 'x' acts, opens preview, field is exactly "Betax").
            for (int k = 1; k <= 2; k++) {
                await clearField();
                DocsText("Beta"); await Task.Delay(250);
                var r = await RunLiveTake($"{appName}-key{k}", win, wavLong, true, LiveTextModes.Show, async session => {
                    Native.Send(Person(0x58, false)); await Task.Delay(30);
                    Native.Send(Person(0x58, true));
                    await Task.Delay(250);
                    return true;
                });
                await Task.Delay(200);
                bool clipOk = DocsRead() == marker;
                string actual = await readField();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                bool ok = r.StartedCursor && r.Updates >= 1 && r.PreviewShown && actual == "Betax" && clipOk;
                Console.WriteLine($"W1_KEY {appName} {k}/2 cursor={r.StartedCursor} updates={r.Updates} previewOpened={r.PreviewShown} clean={actual == "Betax"} clip={clipOk} ok={ok}");
                Check($"{appName}: mid-take key {k}/2 cleared before acting", ok);
            }

            // 6. 2 Focus steals (switching window clears composing words, opens preview, field is exactly "Gamma").
            for (int f = 1; f <= 2; f++) {
                await clearField();
                DocsText("Gamma"); await Task.Delay(250);
                var r = await RunLiveTake($"{appName}-steal{f}", win, wavLong, true, LiveTextModes.Show, async session => {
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
                bool ok = r.StartedCursor && r.Updates >= 1 && r.PreviewShown && actual == "Gamma" && clipOk;
                Console.WriteLine($"W1_STEAL {appName} {f}/2 cursor={r.StartedCursor} updates={r.Updates} previewOpened={r.PreviewShown} clean={actual == "Gamma"} clip={clipOk} ok={ok}");
                Check($"{appName}: focus steal {f}/2 cleared cleanly", ok);
            }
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

        try {
            bool Want(string name) => appArg == "all" || appArg == name;

            if (Want("notepad")) {
                string npFile = Path.Combine(directory, "w1-notepad.txt");
                File.WriteAllText(npFile, "");
                foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(true); p.WaitForExit(2000); } catch { } }
                var np = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{npFile}\"") { UseShellExecute = false })!;
                IntPtr npWin = IntPtr.Zero;
                for (int i = 0; i < 60 && npWin == IntPtr.Zero; i++) {
                    await Task.Delay(200);
                    foreach (var p in Process.GetProcessesByName("Notepad"))
                        if (p.MainWindowHandle != IntPtr.Zero) { npWin = p.MainWindowHandle; break; }
                }
                Check("Notepad window opened", npWin != IntPtr.Zero);
                var npDoc = AutomationElement.FromHandle(npWin).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                try {
                    ShowWindow(npWin, 3);
                    await Task.Delay(300);
                    await Front(npWin, "Notepad");
                    npDoc?.SetFocus();
                    await Task.Delay(400);
                    async Task ClearNp() { await Front(npWin, "Notepad"); npDoc?.SetFocus(); await Task.Delay(80); Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(180); }
                    async Task<string> ReadNp() { await Front(npWin, "Notepad"); npDoc?.SetFocus(); await Task.Delay(60); return await DocsSnapshot(stripDocTrailingBreak: false); }
                    await RunAppPassLine("Notepad", npWin, ClearNp, ReadNp, () => ClickWindowCenter(npWin, 0.50, 0.55), stripTrailingBreak: true);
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
                var proc = Process.Start(new ProcessStartInfo(browser, $"--user-data-dir=\"{profile}\" --no-first-run --new-window \"file:///{htmlPath.Replace('\\', '/')}\"") { UseShellExecute = false })!;
                IntPtr webWin = IntPtr.Zero;
                for (int i = 0; i < 60 && webWin == IntPtr.Zero; i++) {
                    await Task.Delay(250);
                    foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(browser)))
                        if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains("W0 Test", StringComparison.OrdinalIgnoreCase)) { webWin = p.MainWindowHandle; break; }
                }
                Check("Web testpage window opened", webWin != IntPtr.Zero);
                try {
                    ShowWindow(webWin, 3);
                    await Task.Delay(300);
                    await Front(webWin, "Web testpage");
                    await Task.Delay(600);
                    if (Want("textarea")) {
                        void ClickTa() => ClickElementOrCenter(webWin, "ta", 0.25, 0.25);
                        async Task ClearTa() { await Front(webWin, "textarea"); ClickTa(); await Task.Delay(120); Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(180); }
                        async Task<string> ReadTa() { await Front(webWin, "textarea"); return await DocsSnapshot(stripDocTrailingBreak: false); }
                        await RunAppPassLine("Web-textarea", webWin, ClearTa, ReadTa, ClickTa);
                    }
                    if (Want("contenteditable")) {
                        void ClickCe() => ClickElementOrCenter(webWin, "ce", 0.25, 0.52);
                        async Task ClearCe() { await Front(webWin, "contenteditable"); ClickCe(); await Task.Delay(120); Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(180); }
                        async Task<string> ReadCe() { await Front(webWin, "contenteditable"); return await DocsSnapshot(stripDocTrailingBreak: true); }
                        await RunAppPassLine("Web-contenteditable", webWin, ClearCe, ReadCe, ClickCe, stripTrailingBreak: true);
                    }
                } finally {
                    PostMessage(webWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(400);
                    Kill(proc);
                    try { Directory.Delete(profile, true); } catch { }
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
                    ShowWindow(win, 3);
                    await Task.Delay(3000);
                    await Front(win, "VS Code");
                    Keys(0x11, 0x31); await Task.Delay(300);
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
                    ShowWindow(writer.Window, 3);
                    await Task.Delay(300);
                    await Front(writer.Window, "LibreOffice Writer");
                    await Task.Delay(600);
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
                ShowWindow(docsWin, 3);
                await Task.Delay(300);
                await RunAppPassLine(appLabel, docsWin, () => ClearDoc(docsWin), () => DocsSnapshot(stripDocTrailingBreak: true), () => ClickWindowCenter(docsWin, 0.50, 0.42), stripTrailingBreak: true);
                await ClearDoc(docsWin);
            }

            if (appArg == "backups") {
                Console.WriteLine("=== W1 BACKUPS & LIVE OFF ===");
                // 1. Password box in Chrome
                string pwHtml = Path.Combine(directory, "w1-password.html");
                File.WriteAllText(pwHtml, "<!doctype html><html><head><title>W1 Password Test</title></head><body style='margin:40px'><input id='pwd' type='password' autofocus style='width:600px;height:80px;font-size:28px'></body></html>");
                string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
                string profile = Path.Combine(directory, "pw-profile-" + Guid.NewGuid().ToString("N")[..6]);
                Directory.CreateDirectory(profile);
                var proc = Process.Start(new ProcessStartInfo(chrome, $"--user-data-dir=\"{profile}\" --no-first-run --new-window \"file:///{pwHtml.Replace('\\', '/')}\"") { UseShellExecute = false })!;
                IntPtr webWin = IntPtr.Zero;
                for (int i = 0; i < 60 && webWin == IntPtr.Zero; i++) {
                    await Task.Delay(250);
                    foreach (var p in Process.GetProcessesByName("chrome"))
                        if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains("W1 Password Test", StringComparison.OrdinalIgnoreCase)) { webWin = p.MainWindowHandle; break; }
                }
                Check("Password testpage opened", webWin != IntPtr.Zero);
                try {
                    ShowWindow(webWin, 3);
                    await Task.Delay(400);
                    await Front(webWin, "Password box");
                    ClickElementOrCenter(webWin, "pwd", 0.15, 0.18);
                    await Task.Delay(500);
                    IntPtr pwFront = Native.GetForegroundWindow();
                    Native.GetWindowThreadProcessId(pwFront, out uint pwPid);
                    var pwFocus = textServiceHost.QueryFocus(pwPid, pwFront.ToInt64(), waitMs: 250);
                    bool captureRefused = false;
                    try { InsertionTarget.Capture(); }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)) { captureRefused = true; }
                    bool tsfPassword = pwFocus?.IsPassword == true;
                    Console.WriteLine($"W1_BACKUP password captureRefused={captureRefused} tsfIsPassword={tsfPassword} focusPresent={pwFocus != null}");
                    Check("Backup password: refused at capture and TSF reports IsPassword", captureRefused && tsfPassword);
                } finally {
                    PostMessage(webWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(400);
                    Kill(proc); try { Directory.Delete(profile, true); } catch { }
                }

                // 2. Windows Terminal (wt.exe)
                var wt = Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true });
                IntPtr wtWin = IntPtr.Zero;
                for (int i = 0; i < 40 && wtWin == IntPtr.Zero; i++) {
                    await Task.Delay(250);
                    foreach (var p in Process.GetProcessesByName("WindowsTerminal"))
                        if (p.MainWindowHandle != IntPtr.Zero) { wtWin = p.MainWindowHandle; break; }
                }
                Check("Windows Terminal opened", wtWin != IntPtr.Zero);
                try {
                    await Front(wtWin, "Windows Terminal");
                    await Task.Delay(600);
                    var rTerm = await RunLiveTake("backup-terminal", wtWin, wav1, false, LiveTextModes.Show);
                    bool termCard = rTerm.Delivery?.Prompt is { Card: DeliveryCard.CopyOnly };
                    bool termClip = DocsRead() == marker;
                    Console.WriteLine($"W1_BACKUP terminal cursor={rTerm.StartedCursor} preview={rTerm.PreviewShown} card={rTerm.Delivery?.Prompt?.Card} clipRestored={termClip}");
                    Check("Backup terminal: used preview and held slice 1a CopyOnly refusal", !rTerm.StartedCursor && rTerm.PreviewShown && termCard && termClip);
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
                    await Front(npWin, "Notepad selection");
                    npBakDoc?.SetFocus(); await Task.Delay(300);
                    DocsText("Replace this"); await Task.Delay(200);
                    Keys(0x11, 0x41); await Task.Delay(200);
                    var rSel = await RunLiveTake("backup-selection", npWin, wav1, false, LiveTextModes.Show);
                    bool selClip = DocsRead() == marker;
                    string selActual = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                    Console.WriteLine($"W1_BACKUP selection cursor={rSel.StartedCursor} preview={rSel.PreviewShown} replaced={DocsMatch.Exact(selActual, rSel.FinalText, true)} clip={selClip}");
                    Check("Backup selection: used preview and replaced selection once", !rSel.StartedCursor && rSel.PreviewShown && DocsMatch.Exact(selActual, rSel.FinalText, true) && selClip);

                    // Live text Off (3 takes)
                    npBakDoc?.SetFocus(); await Task.Delay(100);
                    Keys(0x11, 0x41); await Task.Delay(80); Native.Send(Person(8, false), Person(8, true)); await Task.Delay(180);
                    spacing.OnClick();
                    string offExp = "";
                    for (int t = 1; t <= 3; t++) {
                        var rOff = await RunLiveTake($"live-off-{t}", npWin, t % 2 == 1 ? wav1 : wav2, t == 3, LiveTextModes.Off);
                        bool offClip = DocsRead() == marker;
                        offExp = t == 1 ? rOff.FinalText : offExp + " " + rOff.FinalText;
                        string offAct = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                        bool ok = !rOff.StartedCursor && rOff.Updates == 0 && !rOff.PreviewShown && rOff.Delivery?.Status == "Inserted" && DocsMatch.Exact(offAct, offExp, true) && offClip;
                        Console.WriteLine($"W1_OFF {t}/3 updates={rOff.Updates} preview={rOff.PreviewShown} exact={DocsMatch.Exact(offAct, offExp, true)} clip={offClip} ok={ok}");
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
                    await Front(npWin, "Notepad unregistered");
                    npUnregDoc?.SetFocus(); await Task.Delay(300);
                    var rUnreg = await RunLiveTake("backup-unregistered", npWin, wav1, false, LiveTextModes.Show);
                    bool unregClip = DocsRead() == marker;
                    string unregActual = DocsMatch.TrimSingleTerminator(await DocsSnapshot(false));
                    Console.WriteLine($"W1_BACKUP unregistered cursor={rUnreg.StartedCursor} preview={rUnreg.PreviewShown} exact={DocsMatch.Exact(unregActual, rUnreg.FinalText, true)} clip={unregClip}");
                    Check("Backup unregistered: used preview and delivered cleanly", !rUnreg.StartedCursor && rUnreg.PreviewShown && rUnreg.Delivery?.Status == "Inserted" && DocsMatch.Exact(unregActual, rUnreg.FinalText, true) && unregClip);
                } finally {
                    PostMessage(npWin, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(300);
                    foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(); } catch { } }
                }
            }

            Console.WriteLine("W1_PASSLINE_ALL_OK");
        } finally {
            KeyboardHook.PersonTag = 0;
            stealWin.Close();
            preview.Close();
            capsule.Close();
            if (original != null) await DocsClipboard(original);
        }
    }
}
