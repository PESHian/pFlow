using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.Windows;

internal static partial class Program
{
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, IntPtr extra);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    static async Task<bool> DocsClipboard(object value)
    {
        var timer = Stopwatch.StartNew();
        do {
            try { System.Windows.Forms.Clipboard.SetDataObject(value, true, 1, 10); return true; }
            catch (ExternalException) { await Task.Delay(100); }
        } while (timer.ElapsedMilliseconds < 5000);
        GetWindowThreadProcessId(GetOpenClipboardWindow(), out uint id);
        string holder = "unknown";
        try { holder = Process.GetProcessById((int)id).ProcessName; } catch (ArgumentException) { }
        Console.WriteLine($"HARNESS fail clipboardBusyMs={timer.ElapsedMilliseconds} holder={holder}");
        if (holder.Equals("pFlow", StringComparison.OrdinalIgnoreCase) || holder.Equals("pFlowDev", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Product finding: pFlow holds clipboard");
        throw new Exception("Harness clipboard unavailable; no take skipped");
    }
    static string DocsRead(bool allowEmpty = false)
    {
        var timer = Stopwatch.StartNew();
        while (true) {
            try { string text = System.Windows.Forms.Clipboard.GetText(); if (allowEmpty || text.Length > 0 || timer.ElapsedMilliseconds >= 5000) return text; Thread.Sleep(100); }
            catch (ExternalException) when (timer.ElapsedMilliseconds < 5000) { Thread.Sleep(100); }
        }
    }
    static async Task<string> DocsSnapshot()
    {
        await DocsClipboard("pflow snapshot sentinel");
        Keys(0x11, 0x41); await Task.Delay(150); Keys(0x11, 0x43); await Task.Delay(1200);
        string value = DocsRead(true); Keys(0x27); await Task.Delay(200);
        return value == "pflow snapshot sentinel" ? "" : value;
    }
    static async Task<bool> DocsMode(IntPtr window, string from, string to)
    {
        var rootElement = AutomationElement.FromHandle(window);
        AutomationElement? mode = null;
        foreach (AutomationElement button in rootElement.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))) {
            if (button.Current.Name == from || button.Current.Name.StartsWith(from + " mode", StringComparison.OrdinalIgnoreCase)) { mode = button; break; }
        }
        if (mode == null) return false;
        var box = mode.Current.BoundingRectangle;
        SetCursorPos((int)(box.X + box.Width / 2), (int)(box.Y + box.Height / 2)); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(500);
        foreach (AutomationElement item in rootElement.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition)) {
            if (item.Current.Name == to || item.Current.Name.StartsWith(to + "\n", StringComparison.Ordinal) || item.Current.Name.StartsWith(to + " ", StringComparison.Ordinal)) {
                box = item.Current.BoundingRectangle;
                if (box.IsEmpty || box.Width <= 0 || box.Height <= 0) continue;
                SetCursorPos((int)(box.X + 10), (int)(box.Y + 10)); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero);
                await Task.Delay(800); return true;
            }
        }
        Keys(0x1B); return false;
    }
    static void DocsText(string text) => Native.Send(Native.UnicodeText(text));
    static async Task DocsLive()
    {
        string directory = Path.Combine(root, "docs-fictional"); Directory.CreateDirectory(directory);
        var store = new StateStore(directory);
        store.Preferences.Language = "en"; store.Preferences.CopyDictationToClipboard = false;
        store.Preferences.LiveTextMode = LiveTextModes.TypeInApp; store.Preferences.Cleanup = false;
        store.Preferences.Paragraphs = false; store.Preferences.Templates.Clear(); store.Preferences.ActiveTemplateId = null;
        await using var whisper = new Whisper(directory, PackageAssets);
        var capsule = new Capsule(store); var preview = new LivePreview(store);
        using var owner = new HwndSource(new HwndSourceParameters("pFlow fictional Docs owner") { Width = 10, Height = 10 });
        var original = System.Windows.Forms.Clipboard.GetDataObject();
        double modelMs = 0, insertMs = 0, recognitionMs = 0;
        var pipeline = new DictationPipeline(store, whisper, new LocalTextModel(directory, PackageAssets)) { Timing = (name, ms) => { if (name == "recognitionMs") recognitionMs += ms; if (name == "reportMs") modelMs += ms; if (name == "insertionMs") insertMs += ms; } };
        IntPtr chromeWindow = Process.GetProcessesByName("chrome").Select(p => p.MainWindowHandle).First(h => h != IntPtr.Zero);
        if (!harnessArgs.Contains("--docs-reuse")) {
            Front(chromeWindow); await Task.Delay(500); Keys(0x11, 0x54); await Task.Delay(500);
            DocsText("https://docs.google.com/document/create"); Keys(0x0D); await Task.Delay(12000);
        }
        chromeWindow = IntPtr.Zero;
        foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"))) {
            if (!Process.GetProcessById(window.Current.ProcessId).ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (AutomationElement page in window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)))
                if (page.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && ((ValuePattern)pattern).Current.Value.StartsWith("https://docs.google.com/document/", StringComparison.Ordinal)) chromeWindow = new IntPtr(window.Current.NativeWindowHandle);
        }
        if (chromeWindow == IntPtr.Zero) throw new Exception("No throwaway Docs window");
        try {
            if (harnessArgs.Contains("--docs-verify-middle")) {
                await Front(chromeWindow, "fictional Docs verification"); await Task.Delay(500); SetCursorPos(650, 372); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(400);
                Keys(0x11, 0x41); await Task.Delay(200); Keys(0x11, 0x43); await Task.Delay(1500);
                string observed = DocsRead(), expected = "The fictional garden is quiet. " + store.History[0].Text + " The fictional lantern is blue.";
                bool exact = BlindLive.Matches(Normalize(observed).TrimEnd('\n'), Normalize(expected).TrimEnd('\n'));
                Console.WriteLine($"MIDVERIFY 21 actualLength={observed.Length} expectedLength={expected.Length} exact={exact}"); Keys(0x27); return;
            }
            await whisper.Prewarm();
            string[] takes = ["short-1.wav", "short-2.wav", "short-3.wav", "short-4.wav", "medium-1.wav", "medium-2.wav", "medium-3.wav", "medium-4.wav", "docs-long.wav", "docs-long.wav"];
            // Resume skips completed takes; each iteration awaits both recognition and delivery before clipboard setup.
            int index = int.Parse(harnessArgs.FirstOrDefault(a => a.StartsWith("--docs-start="))?.Split('=')[1] ?? "0");
            string longFile = Path.Combine(root, "docs-long.wav");
            byte[] source = File.ReadAllBytes(Path.Combine(root, "latency-long.wav"));
            int dataAt = 12;
            while (System.Text.Encoding.ASCII.GetString(source, dataAt, 4) != "data") {
                int chunk = BitConverter.ToInt32(source, dataAt + 4); dataAt += 8 + chunk + (chunk & 1);
            }
            int pcmBytes = BitConverter.ToInt32(source, dataAt + 4), longBytes = pcmBytes * 4;
            using (var output = new BinaryWriter(File.Create(longFile))) {
                output.Write("RIFF"u8); output.Write(36 + longBytes); output.Write("WAVEfmt "u8); output.Write(16);
                output.Write((short)1); output.Write((short)1); output.Write(16000); output.Write(32000);
                output.Write((short)2); output.Write((short)16); output.Write("data"u8); output.Write(longBytes);
                for (int repeat = 0; repeat < 4; repeat++) output.Write(source, dataAt + 8, pcmBytes);
            }
            foreach (string audio in takes.Concat(new[] { "short-1.wav", "short-1.wav", "short-1.wav", "medium-1.wav", "short-2.wav", "short-3.wav", "short-1.wav", "short-2.wav", "docs-long.wav", "medium-2.wav", "short-4.wav", "short-2.wav", "short-3.wav", "short-4.wav", "medium-1.wav", "medium-2.wav", "short-1.wav", "medium-1.wav", "short-1.wav", "short-2.wav", "short-3.wav", "short-1.wav", "short-1.wav", "short-3.wav", "short-3.wav", "short-3.wav", "short-3.wav", "short-3.wav", "short-3.wav" }).Skip(index)) {
                int take = ++index;
                string? only = harnessArgs.FirstOrDefault(a => a.StartsWith("--docs-only="));
                if (take == 1) Console.WriteLine($"HARNESS requested={only?.Split('=')[1].Split(',').Length ?? 39}");
                if (only != null && !only.Split('=')[1].Split(',').Contains(take.ToString())) continue;
                bool comment = take == 33; bool guard = take is >= 11 and <= 13; bool template = take is 14 or 20, middle = take is 15 or 21, off = take is 16 or 22, regression = take is 17 or 18 or >= 23 and <= 26 or 33; bool drift = take is 27 or 31 or >= 34; bool viewOnly = take == 32; bool refusal = guard || drift || viewOnly;
                modelMs = insertMs = recognitionMs = 0;
                LiveKeyField.BlindEnabled = !off;
                store.Preferences.CopyDictationToClipboard = take is >= 28 and <= 31 or >= 34 and <= 36;
                store.Preferences.Templates.Clear(); store.Preferences.ActiveTemplateId = null;
                if (template) { var notes = DictationTemplate.GeneralNotes(); store.Preferences.Templates.Add(notes); store.Preferences.ActiveTemplateId = notes.Id; store.Preferences.UseLocalAI = true; }
                Front(chromeWindow); await Task.Delay(400);
                if (regression && !comment) {
                    string fixture = Path.Combine(root, $"fictional-{take}.html");
                    File.WriteAllText(fixture, take is 17 or 23 or 24
                        ? "<html><body style='padding:100px'><textarea aria-label='Fictional compose' style='width:800px;height:400px'></textarea></body></html>"
                        : "<html><body style='padding:100px'><div role='textbox' aria-label='Fictional chat' contenteditable='true' style='width:800px;height:400px;border:1px solid'></div></body></html>");
                    Keys(0x11, 0x54); await Task.Delay(400); DocsText(new Uri(fixture).AbsoluteUri); Keys(0x0D); await Task.Delay(1500);
                }
                SetCursorPos(650, regression && !comment ? 300 : 372); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(400);
                Keys(0x11, 0x41); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(250);
                if (!await DocsClipboard("pflow fictional clipboard marker")) continue;
                const string prefix = "The fictional garden is quiet. ", suffix = " The fictional lantern is blue.";
                if (middle) { DocsText(prefix + suffix); for (int n = 0; n < suffix.Length; n++) Keys(0x25); }
                if (comment) { Keys(0x11, 0x12, 0x4D); await Task.Delay(800); }
                if (viewOnly && !await DocsMode(chromeWindow, "Editing", "Viewing")) { throw new Exception("View-only mode unavailable; acceptance not run"); }
                if (viewOnly) { SetCursorPos(650, 372); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(300); }
                string initialSnapshot = take >= 34 ? await DocsSnapshot() : "";
                var batchClock = Stopwatch.StartNew(); var batches = new List<(long Ms, int Count)>(); long driftAt = -1;
                using var watch = LiveKeyField.BeginTakeTracking();
                var target = InsertionTarget.Capture();
                for (int retry = 0; retry < 4 && !target.StandIn; retry++) { await Task.Delay(300); target = InsertionTarget.Capture(); }
                var slot = new LiveInlineSlot(); var field = target.LiveField(out string why);
                bool started = off ? field == null : slot.Begin(take.ToString(), field) == null;
                Console.WriteLine($"DOCS {take} standIn={target.StandIn} started={started} method={field?.Method}");
                if (!viewOnly && (target.StandIn == regression || !started || (regression && field?.Method != "keys"))) throw new Exception("Docs field did not start");
                int liveLength = 0; bool acted = false, liveProven = false, proofAttempted = false;
                var report = await FeedTake(take.ToString(), audio, LiveTextModes.TypeInApp, false, whisper, store, preview, capsule,
                    eachBlock: () => {
                        liveLength = Math.Max(liveLength, (field as IBlindLiveTextField)?.TypedText.Length ?? 0);
                        if (!proofAttempted && !off && field is IBlindLiveTextField && liveLength > 0) {
                            proofAttempted = true;
                            string expectedLive = (field as IBlindLiveTextField)?.TypedText ?? "";
                            for (int n = 0; n < expectedLive.Length; n++) Keys(0x10, 0x25);
                            Keys(0x11, 0x43); Thread.Sleep(500);
                            liveProven = BlindLive.Matches(DocsRead(), expectedLive);
                            Keys(0x27);
                            Console.WriteLine($"LIVEPROOF {take} copiedTail={liveProven} chars={expectedLive.Length} beforeRelease=yes");
                        }
                        if (guard && !acted && liveLength > 0) {
                            acted = true;
                            if (take == 11) Native.Send(Person(0x58, false), Person(0x58, true));
                            if (take == 12) { SetCursorPos(620, 372); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); }
                            if (take == 13) SetForegroundWindow(owner.Handle);
                        }
                    }, typed: (text, committed) => { int prior = (field as IBlindLiveTextField)?.TypedText.Length ?? 0; slot.ReconcileCommitted(take.ToString(), text, committed); int delta = ((field as IBlindLiveTextField)?.TypedText.Length ?? 0) - prior; if (delta > 0) batches.Add((batchClock.ElapsedMilliseconds, delta)); if (regression && slot.Typed(take.ToString())) liveLength = Math.Max(liveLength, text.Length); }, showCard: false);
                string file = Path.Combine(root, audio);
                string beforeFinish = "";
                string liveSnapshot = take >= 34 ? await DocsSnapshot() : "";
                bool seenBefore = (field as IBlindLiveTextField)?.PersonActedDuringTake() ?? false;
                if (drift) { driftAt = batchClock.ElapsedMilliseconds; Keys(0x10, 0x25); DocsText("z"); }
                bool seenAfter = (field as IBlindLiveTextField)?.PersonActedDuringTake() ?? false;
                string driftSnapshot = take >= 34 ? await DocsSnapshot() : "";
                if (take >= 34) Console.WriteLine($"DIAG {take} keep={store.Preferences.CopyDictationToClipboard} before={initialSnapshot.Length} live={liveSnapshot.Length} drift={driftSnapshot.Length} watchBefore={seenBefore} watchAfter={seenAfter}");
                if (regression) liveProven = liveLength > 0;
                if (refusal) { if (take == 13) { Front(chromeWindow); await Task.Delay(200); } beforeFinish = await DocsSnapshot(); if (take == 13) SetForegroundWindow(owner.Handle); }
                if (!await DocsClipboard("pflow fictional clipboard marker")) continue;
                var timer = Stopwatch.StartNew();
                var result = await pipeline.Run(file, report.AudioMs / 1000, target, directory, owner.Handle, (_, _) => {}, default, report.LiveWords,
                    new LiveTyping(text => slot.Finalize(take.ToString(), text), () => slot.Typed(take.ToString()), () => slot.Cancel(take.ToString()), () => slot.Collapse(take.ToString()), () => slot.Selection(take.ToString())));
                long releaseMs = (long)(timer.ElapsedMilliseconds + report.StopMs);
                bool clipboard = DocsRead() == (store.Preferences.CopyDictationToClipboard && !refusal ? store.History[0].Text : "pflow fictional clipboard marker");
                Front(chromeWindow); await Task.Delay(200);
                Keys(0x11, 0x43); await Task.Delay(300);
                bool noSelection = DocsRead() == (store.Preferences.CopyDictationToClipboard && !refusal ? store.History[0].Text : "pflow fictional clipboard marker");
                Console.WriteLine($"SELECTION {take} none={noSelection}");
                Keys(0x11, 0x41); await Task.Delay(100); Keys(0x11, 0x43); await Task.Delay(250);
                await Task.Delay(1000); string actual = DocsRead(viewOnly), final = store.History[0].Text;
                Keys(0x27);
                // Includes window-switch take 13: switching back must reveal exactly the pre-release document.
                if (take >= 34) { Console.WriteLine($"DIAG {take} after={actual.Length} beforeFinish={beforeFinish.Length} postDriftBatches={batches.Count(b => b.Ms >= driftAt)}"); foreach (var b in batches) Console.WriteLine($"BATCH {take} relativeMs={b.Ms-driftAt} chars={b.Count}"); }
                bool exact = refusal ? (actual == beforeFinish) : BlindLive.Matches(Normalize(actual).TrimEnd('\n'), Normalize(middle ? prefix + final + suffix : final).TrimEnd('\n'));
                bool pass = (viewOnly || (off ? liveLength == 0 : liveLength > 0)) && (viewOnly || off || liveProven) && (!template || !result.TemplateNeedsDownload) && noSelection && exact && (take is not (9 or 10) || TextProcessing.WordCount(final) >= 80) && clipboard && (result.Prompt != null) == refusal;
                Console.WriteLine($"DOCS {take} liveLength={liveLength} finalLength={final.Length} finalWords={TextProcessing.WordCount(final)} actualLength={actual.Length} beforeLength={beforeFinish.Length} exact={exact} clipboard={clipboard} card={result.Prompt != null} releaseMs={releaseMs} recognitionMs={recognitionMs:F0} drainMs={report.StopMs:F0} modelMs={modelMs:F0} insertMs={insertMs:F0} template={template} templateNeedsDownload={result.TemplateNeedsDownload} lineBreaks={final.Count(c => c == '\n')} middle={middle} off={off} passed={pass}");
                // A new real Chrome copy after landing must remain ours during the former pending-copy window.
                Keys(0x11, 0x4C); await Task.Delay(300); DocsText("pflow fictional new manual marker"); await Task.Delay(300); Keys(0x11, 0x41); Keys(0x11, 0x43); await Task.Delay(500);
                bool manualEstablished = DocsRead() == "pflow fictional new manual marker";
                Console.WriteLine($"MANUALCOPY {take} established={manualEstablished} length={DocsRead().Length}"); Keys(0x1B);
                await Task.Delay(1200);
                bool manualSurvived = DocsRead() == "pflow fictional new manual marker";
                Console.WriteLine($"MANUALCOPY {take} survived={manualSurvived}");
                if (manualEstablished && !manualSurvived) throw new Exception("Product finding: manual Chrome copy overwritten");
                if (viewOnly) await DocsMode(chromeWindow, "Viewing", "Editing");
                preview.Clear();
                if (comment) { Keys(0x1B); await Task.Delay(300); }
                if (regression && !comment) { Keys(0x11, 0x57); await Task.Delay(500); }
                if (!pass) throw new Exception("Docs acceptance failed at " + take);
            }
        } finally {
            preview.Close(); capsule.Close();
            LiveKeyField.BlindEnabled = true;
            if (original != null) await DocsClipboard(original);
        }
    }
}
