using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.Windows;

// Preview-only takes as Program runs them, with the diagnostic recorder listening.
internal static partial class Program
{
    static bool diagTakesOnly, troubleshootingOnly;
    static readonly string[] FixtureWords = ["Saturday", "market", "square", "stalls", "honey", "pottery", "Ellis", "fountain", "samples", "plum", "bakery", "cousin", "Ruth", "jars", "Morgan", "tomato", "storm", "folding", "shed"];

    sealed class TypeResult
    {
        public double CaptureMs = -1;
        public string Status = "", Final = "", Section = "";
        public bool Card;
        public TakeReport Report = new();
    }

    static async Task<TypeResult> TypeTake(string name, string audio, Whisper whisper, StateStore store, LocalTextModel textModel, LivePreview preview, Capsule capsule, IntPtr owner, string directory, string? expectApp = null, string mode = LiveTextModes.Show, CaretSpacing? spacing = null)
    {
        var result = new TypeResult();
        var recorder = Diagnostics.Recorder;
        if (mode == LiveTextModes.Off) preview.Clear();
        recorder.BeginTake(new DiagField("trigger", "hold"), new DiagField("key", store.Preferences.ActivationKey), new DiagField("liveText", mode));
        var captureClock = Stopwatch.StartNew();
        var target = InsertionTarget.Capture();
        result.CaptureMs = captureClock.Elapsed.TotalMilliseconds;
        if (expectApp != null && !string.Equals(target.ApplicationName, expectApp, StringComparison.OrdinalIgnoreCase)) {
            recorder.EndTake(new DiagField("result", "wrong window"));
            Check($"{name}: the take starts in {expectApp} (focus was in {target.ApplicationName})", false);
        }
        InsertionLog.Record("take: app=" + target.LogName + " field=" + target.Kind + " live=" + mode);
        recorder.Event("capture.detail", DiagnosticEnvironment.Take(target));
        result.Report = await FeedTake(name, audio, mode, false, whisper, store, preview, capsule, showCard: LiveTextModes.ShowsPreview(mode));
        InsertionLog.Record("live: windows=" + result.Report.Windows);
        string wav = Path.Combine(directory, name + ".wav"); File.Copy(Path.Combine(root, audio), wav, true);
        var timing = new Dictionary<string, double>();
        var pipeline = new DictationPipeline(store, whisper, textModel) { Timing = (key, ms) => timing[key] = ms };
        var final = Stopwatch.StartNew();
        DictationPipeline.Result run;
        try {
            RequirePrivateClipboard();
            run = await pipeline.Run(wav, result.Report.AudioMs / 1000, target, directory, owner, (_, _) => { }, CancellationToken.None, result.Report.LiveWords,
                spacing ?? new CaretSpacing(), null, result.Report.FinishedPieces);
        } catch (RecognitionFailure error) {
            InsertionLog.Record("take failed: " + InsertionLog.Reason(error));
            recorder.EndTake(new DiagField("result", "failed"), new DiagField("reason", PrivateLog.Reason(error)));
            result.Status = "failed: " + error.Message; result.Report.FinalMs = final.Elapsed.TotalMilliseconds;
            string failed = recorder.Recent();
            int at = failed.LastIndexOf("\n[take ", StringComparison.Ordinal);
            result.Section = at >= 0 ? failed[at..] : failed;
            return result;
        }
        result.Report.FinalMs = final.Elapsed.TotalMilliseconds;
        preview.Clear();
        result.Status = run.Status; result.Final = store.History.Count > 0 ? store.History[0].Text : ""; result.Card = run.Prompt != null;
        InsertionLog.Record("take done: " + (result.Report.AudioMs / 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s, status=" + run.Status);
        recorder.EndTake([new DiagField("result", run.Status), .. timing.Select(t => new DiagField(t.Key, t.Value))]);
        string recent = recorder.Recent();
        int takeAt = recent.LastIndexOf("\n[take ", StringComparison.Ordinal);
        result.Section = takeAt >= 0 ? recent[takeAt..] : recent;
        return result;
    }

    static string Flat(string text) => Regex.Replace(text.Replace('\u00A0', ' '), @"\s+", " ").Trim();
    const nuint PersonTag = Native.PersonInputTag;
    static Native.Input PersonKey(ushort key, bool up = false) => new() { Type = 1, Data = new() { Keyboard = new() { Vk = key, Flags = up ? Native.KEYEVENTF_KEYUP : 0, Extra = PersonTag } } };
    static Native.Input PersonMouse(uint flags) => new() { Type = 0, Data = new() { Mouse = new() { Flags = flags, Extra = PersonTag } } };
    static bool WholeWords(string part, string spoken) => part.Length == 0 || spoken.StartsWith(part, StringComparison.Ordinal) && (part.Length == spoken.Length || spoken[part.Length] == ' ');

    static async Task<(Process Process, IntPtr Window, string Name, string Html)> OpenPage(string browser, string variant, string prefix, bool accessible = false)
    {
        string launchStamp = Path.Combine(root, "fixture-browser-launch.utc");
        if (File.Exists(launchStamp) && DateTime.TryParse(File.ReadAllText(launchStamp), null, System.Globalization.DateTimeStyles.RoundtripKind, out var lastLaunch)) {
            int spacing = int.TryParse(Environment.GetEnvironmentVariable("PFLOW_FIXTURE_LAUNCH_SPACING_SECONDS"), out int configured) && configured >= 0 ? configured : 76;
            var wait = lastLaunch.AddSeconds(spacing) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) { Console.WriteLine($"Fixture launch spacing: {wait.TotalSeconds:0} seconds"); await Task.Delay(wait); }
        }
        File.WriteAllText(launchStamp, DateTime.UtcNow.ToString("O"));
        string name = "pflow-fictional-live-" + variant + "-" + Guid.NewGuid().ToString("N");
        string html = Path.Combine(root, name + ".html");
        string field = variant switch {
            "password" => "<input id=b type=password aria-label='Fictional secret'>",
            "textarea" => "<textarea id=b aria-label='Fictional area' rows=6 cols=60>" + prefix + "</textarea>",
            "input" => "<input id=b type=text aria-label='Fictional line' size=80 value='" + prefix + "'>",
            "readonly" => "<textarea id=b readonly aria-label='Fictional readonly' rows=4 cols=60>" + prefix + "</textarea>",
            _ => "<div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional body'>" + prefix + "</div>"
        };
        File.WriteAllText(html, "<!doctype html><meta charset=utf-8><title>" + name + "</title><style>body{font:16px sans-serif;margin:24px}[contenteditable]{min-height:120px;border:1px solid #888;padding:8px}</style>"
            + "<p>Fictional compose</p>" + field
            + "<script>var b=document.getElementById('b');function mirror(){var t=b.type==='password'?('len:'+b.value.length):(b.value!==undefined?b.value:b.innerText);document.title='" + name + " | '+t.replace(/\\s+/g,' ');}"
            + "function end(){b.focus();if(b.setSelectionRange){b.setSelectionRange(b.value.length,b.value.length);}else{var r=document.createRange();r.selectNodeContents(b);r.collapse(false);var s=getSelection();s.removeAllRanges();s.addRange(r);}}"
            + "b.addEventListener('input',mirror);window.addEventListener('load',function(){end();mirror();});</script>");
        string path = browser == "chrome" ? @"C:\Program Files\Google\Chrome\Application\chrome.exe"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe");
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in new[] { "--user-data-dir=" + Path.Combine(root, (browser == "chrome" ? "chrome" : "edge") + "-fictional-profile-" + name[^8..]), "--no-first-run", "--no-default-browser-check", "--disable-background-networking", "--app=" + new Uri(html).AbsoluteUri })
            start.ArgumentList.Add(arg);
        if (accessible) start.ArgumentList.Add("--force-renderer-accessibility");
        var process = Process.Start(start)!;
        string image = browser == "chrome" ? "chrome" : "msedge";
        IntPtr window = IntPtr.Zero;
        for (int i = 0; i < 150 && window == IntPtr.Zero; i++) {
            await Task.Delay(100);
            foreach (var p in Process.GetProcessesByName(image)) { try { if (p.MainWindowTitle.Contains(name)) window = p.MainWindowHandle; } catch { } }
        }
        Check(browser + " " + variant + ": the window appeared", window != IntPtr.Zero);
        await Task.Delay(1500);
        Front(window); await Task.Delay(700);
        return (process, window, name, html);
    }

    [DllImport("user32.dll")] static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    static void Front(IntPtr window)
    {
        SwitchToThisWindow(window, true);
        uint foregroundThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _), me = GetCurrentThreadId();
        bool attached = foregroundThread != me && AttachThreadInput(me, foregroundThread, true);
        try { SetForegroundWindow(window); } finally { if (attached) AttachThreadInput(me, foregroundThread, false); }
    }

    static string Title(IntPtr window) { var text = new System.Text.StringBuilder(8192); GetWindowText(window, text, text.Capacity); return text.ToString(); }

    static async Task ClosePage(string browser, (Process Process, IntPtr Window, string Name, string Html) page)
    {
        try { page.Process.CloseMainWindow(); } catch { }
        foreach (var p in Process.GetProcessesByName(browser == "chrome" ? "chrome" : "msedge")) { try { if (p.MainWindowTitle.Contains(page.Name)) p.CloseMainWindow(); } catch { } }
        await Task.Delay(800);
        try { File.Delete(page.Html); } catch { }
        string profile = Path.Combine(root, (browser == "chrome" ? "chrome" : "edge") + "-fictional-profile-" + page.Name[^8..]);
        for (int i = 0; i < 20 && Directory.Exists(profile); i++) { try { Directory.Delete(profile, true); } catch (IOException) { await Task.Delay(500); } catch (UnauthorizedAccessException) { await Task.Delay(500); } }
    }

    static (StateStore Store, Whisper Whisper, LocalTextModel Text, LivePreview Preview, Capsule Capsule, HwndSource Owner, string Directory) Rig(string label)
    {
        string directory = Path.Combine(root, label + "-fictional-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var store = new StateStore(directory); store.Preferences.Language = "en"; store.Preferences.LiveTextMode = LiveTextModes.Show; store.Preferences.CopyDictationToClipboard = false;
        var recorder = new DiagnosticRecorder { Compact = InsertionLog.Append }; Diagnostics.Recorder = recorder;
        return (store, new Whisper(directory, PackageAssets), new LocalTextModel(directory, PackageAssets), new LivePreview(store), new Capsule(store),
            new HwndSource(new HwndSourceParameters("pFlow fictional " + label + " owner") { Width = 10, Height = 10 }), directory);
    }

    static async Task DiagTakes()
    {
        var rig = Rig("diag");
        var log = TroubleshootingLog.Start(rig.Directory, true, Diagnostics.Recorder); InsertionLog.Log = log;
        string? notepadName = null; AutomationElement? notepad = null;
        try {
            await rig.Whisper.Prewarm();
            notepadName = "pflow-fictional-diag-" + Guid.NewGuid().ToString("N"); string file = Path.Combine(rig.Directory, notepadName + ".txt");
            File.WriteAllText(file, "Fictional prefix. ");
            var start = new ProcessStartInfo("notepad.exe") { UseShellExecute = true }; start.ArgumentList.Add(file); Process.Start(start);
            notepad = await WindowWith(notepadName); var edit = await Editor(notepad);
            await Place(notepad, edit); End(edit);
            var n = await TypeTake("diag-notepad", "medium-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, "Notepad");
            Check("Notepad: take inserted", n.Status == "Inserted");
            await CloseOurNotepadTab(notepad, notepadName); notepad = null;
            var page = await OpenPage("edge", "body", "Fictional prefix.");
            try {
                var e = await TypeTake("diag-edge", "medium-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, "msedge");
                Check("Edge: take inserted", e.Status == "Inserted");
            } finally { await ClosePage("edge", page); }
            string saved = Path.Combine(root, "diag-log-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() + ".txt");
            TroubleshootingSave.ShowInExplorer = false;
            TroubleshootingSave.Write(saved, log, rig.Whisper, rig.Store, rig.Store.Preferences.ActivationKey);
            string report = File.ReadAllText(saved);
            Check("saved log has PC facts, log lines, and both takes",
                report.StartsWith("pFlow troubleshooting log", StringComparison.Ordinal) && report.Contains("pflow.version:") && report.Contains("windows.build:") && report.Contains("settings.liveText:")
                && report.Contains("[log]") && log.Lines().Count > 0 && Regex.Matches(report, @"\[take \d+").Count == 2 && report.Contains(" live.window "));
            string user = Environment.UserName, machine = Environment.MachineName;
            int fixtureHits = FixtureWords.Count(word => Regex.IsMatch(report, @"\b" + word + @"\b", RegexOptions.IgnoreCase));
            Check("saved log holds no fixture word, path, account or computer name",
                fixtureHits == 0 && !report.Contains(@":\") && !report.Contains(@"\Users")
                && !Regex.IsMatch(report, @"\b" + Regex.Escape(user) + @"\b") && !report.Contains(machine, StringComparison.OrdinalIgnoreCase) && !report.Contains("pflow-fictional"));
            var again = log.Switch(false);
            Check("off deletes log files and recorder takes at once", !Directory.Exists(log.Folder) && Diagnostics.Recorder.TakeCount == 0 && Diagnostics.Recorder.Chars == 0);
            await again;
            Check("nothing left after second delete", !Directory.Exists(log.Folder) && Diagnostics.Recorder.TakeCount == 0);
        } finally {
            InsertionLog.Log = null; TroubleshootingSave.ShowInExplorer = true;
            if (notepad != null && notepadName != null) await CloseOurNotepadTab(notepad, notepadName);
            rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); await rig.Whisper.DisposeAsync(); try { Directory.Delete(rig.Directory, true); } catch (IOException) { }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadKeyboardLayout(string id, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] static extern bool UnloadKeyboardLayout(IntPtr layout);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

    static async Task Troubleshooting()
    {
        string directory = Path.Combine(root, "troubleshooting-fictional-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            foreach (string theme in new[] { "light", "dark" })
            foreach (double width in new[] { 420.0, 900.0 }) {
                string tag = $"{theme} {width:F0}: ";
                var store = new StateStore(directory); store.Preferences.Theme = theme; store.Preferences.TroubleshootingLog = false; store.SavePreferences();
                var recorder = new DiagnosticRecorder { Compact = InsertionLog.Append }; Diagnostics.Recorder = recorder;
                var log = TroubleshootingLog.Start(directory, false, recorder); InsertionLog.Log = log;
                var whisper = new Whisper(directory, PackageAssets);
                using var hook = new KeyboardHook(_ => { }) { Enabled = false };
                var settings = new SettingsWindow(store, whisper, new LocalTextModel(directory, PackageAssets), hook, () => { }, () => false) { Width = width, Height = 760 };
                try {
                    settings.Show(); settings.Activate(); await Task.Delay(400);
                    var page = Descendants<System.Windows.Controls.ScrollViewer>(settings).First(x => x.Content is System.Windows.Controls.StackPanel);
                    var heading = Descendants<System.Windows.Controls.TextBlock>(settings).First(t => t.Text == "TROUBLESHOOTING");
                    page.ScrollToVerticalOffset(page.VerticalOffset + heading.TranslatePoint(new System.Windows.Point(0, 0), page).Y - 12); settings.UpdateLayout(); await Task.Delay(300);
                    var window = AutomationElement.FromHandle(new WindowInteropHelper(settings).Handle);
                    var toggle = window.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox), new PropertyCondition(AutomationElement.NameProperty, TroubleshootingSave.Title)));
                    bool SaveShown() => Descendants<System.Windows.Controls.Button>(settings).Any(b => b.Content as string == TroubleshootingSave.ButtonLabel && b.IsVisible);
                    bool NoteSays(bool on) => Descendants<System.Windows.Controls.TextBlock>(settings).Any(t => t.Text == TroubleshootingSave.Note(on) && t.IsVisible);
                    Check(tag + "off by default", toggle != null && ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.Off && NoteSays(false) && !SaveShown() && !Directory.Exists(log.Folder));
                    ShootWindow(settings, Path.Combine(root, $"troubleshooting-off-{theme}-{width:F0}.png"), theme == "light");
                    ((TogglePattern)toggle!.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); settings.UpdateLayout(); await Task.Delay(300);
                    InsertionLog.Record("take: app=notepad field=Edit/Edit/Win32 live=off copy=False");
                    Check(tag + "on saves log and shows Save button", store.Preferences.TroubleshootingLog && log.Lines().Count == 1 && NoteSays(true) && SaveShown());
                    ShootWindow(settings, Path.Combine(root, $"troubleshooting-on-{theme}-{width:F0}.png"), theme == "light");
                    ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); settings.UpdateLayout(); await Task.Delay(300);
                    Check(tag + "off again clears log", !Directory.Exists(log.Folder) && recorder.Chars == 0 && !SaveShown() && !store.Preferences.TroubleshootingLog);
                    await Task.Delay(TroubleshootingLog.ClearAgainAfter + TimeSpan.FromMilliseconds(500));
                    Check(tag + "still gone after second delete", !Directory.Exists(log.Folder));
                } finally { settings.Close(); await whisper.DisposeAsync(); InsertionLog.Log = null; }
            }
        } finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    static void ShootWindow(System.Windows.Window window, string path, bool light)
    {
        var content = (System.Windows.FrameworkElement)window.Content;
        int width = (int)Math.Ceiling(content.ActualWidth), height = (int)Math.Ceiling(content.ActualHeight);
        var scene = new System.Windows.Media.DrawingVisual();
        using (var dc = scene.RenderOpen()) {
            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(light ? System.Windows.Media.Color.FromRgb(0xF0, 0xF0, 0xF0) : System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x24)), null, new System.Windows.Rect(0, 0, width, height));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(content) { Stretch = System.Windows.Media.Stretch.None }, null, new System.Windows.Rect(0, 0, width, height));
        }
        var shot = new System.Windows.Media.Imaging.RenderTargetBitmap(width * 2, height * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32); shot.Render(scene);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
        using var file = File.Create(path); png.Save(file);
    }
}
