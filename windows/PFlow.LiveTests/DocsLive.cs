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
        var pipeline = new DictationPipeline(store, whisper, new LocalTextModel(directory, PackageAssets));
        IntPtr chromeWindow = IntPtr.Zero;
        foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"))) {
            if (!Process.GetProcessById(window.Current.ProcessId).ProcessName.Equals("chrome", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (AutomationElement page in window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)))
                if (page.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && ((ValuePattern)pattern).Current.Value.StartsWith("https://docs.google.com/document/", StringComparison.Ordinal)) chromeWindow = new IntPtr(window.Current.NativeWindowHandle);
        }
        if (chromeWindow == IntPtr.Zero) throw new Exception("No throwaway Docs window");
        try {
            await whisper.Prewarm();
            string[] takes = ["short-1.wav", "short-2.wav", "short-3.wav", "short-4.wav", "medium-1.wav", "medium-2.wav", "medium-3.wav", "medium-4.wav", "latency-long.wav", "latency-long.wav"];
            int index = 0;
            foreach (string audio in takes.Concat(new[] { "latency-long.wav", "latency-long.wav", "latency-long.wav" })) {
                int take = ++index; bool guard = take > takes.Length;
                Front(chromeWindow); await Task.Delay(400);
                SetCursorPos(650, 372); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(400);
                Keys(0x11, 0x41); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(250);
                System.Windows.Forms.Clipboard.SetDataObject("pflow fictional clipboard marker", true, 20, 25);
                using var watch = LiveKeyField.BeginTakeTracking();
                var target = InsertionTarget.Capture();
                for (int retry = 0; retry < 4 && !target.StandIn; retry++) { await Task.Delay(300); target = InsertionTarget.Capture(); }
                var slot = new LiveInlineSlot(); var field = target.LiveField(out string why);
                bool started = slot.Begin(take.ToString(), field) == null;
                Console.WriteLine($"DOCS {take} standIn={target.StandIn} started={started} method={field?.Method}");
                if (!target.StandIn || !started) throw new Exception("Docs field did not start");
                int liveLength = 0; bool acted = false;
                var report = await FeedTake(take.ToString(), audio, LiveTextModes.TypeInApp, false, whisper, store, preview, capsule,
                    eachBlock: () => {
                        liveLength = Math.Max(liveLength, (field as IBlindLiveTextField)?.TypedText.Length ?? 0);
                        if (guard && !acted && liveLength > 0) {
                            acted = true;
                            if (take == 11) Native.Send(Person(0x58, false), Person(0x58, true));
                            if (take == 12) { SetCursorPos(620, 372); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); }
                            if (take == 13) SetForegroundWindow(owner.Handle);
                        }
                    }, typed: (text, committed) => slot.ReconcileCommitted(take.ToString(), text, committed), showCard: false);
                string file = Path.Combine(root, audio);
                string beforeFinish = "";
                if (guard && take != 13) { Keys(0x11, 0x41); Keys(0x11, 0x43); await Task.Delay(250); beforeFinish = System.Windows.Forms.Clipboard.GetText(); Keys(0x27); }
                System.Windows.Forms.Clipboard.SetDataObject("pflow fictional clipboard marker", true, 20, 25);
                var timer = Stopwatch.StartNew();
                var result = await pipeline.Run(file, report.AudioMs / 1000, target, directory, owner.Handle, (_, _) => {}, default, report.LiveWords,
                    new LiveTyping(text => slot.Finalize(take.ToString(), text), () => slot.Typed(take.ToString()), () => slot.Cancel(take.ToString()), () => slot.Collapse(take.ToString()), () => slot.Selection(take.ToString())));
                bool clipboard = System.Windows.Forms.Clipboard.GetText() == "pflow fictional clipboard marker";
                Front(chromeWindow); await Task.Delay(200);
                Keys(0x11, 0x41); Keys(0x11, 0x43); await Task.Delay(250);
                string actual = System.Windows.Forms.Clipboard.GetText(), final = store.History[0].Text;
                Keys(0x27);
                bool exact = guard ? (take == 13 || actual == beforeFinish) : BlindLive.Matches(actual.TrimEnd('\r', '\n'), final);
                bool pass = liveLength > 0 && exact && clipboard && (result.Prompt != null) == guard;
                Console.WriteLine($"DOCS {take} liveLength={liveLength} finalLength={final.Length} actualLength={actual.Length} exact={exact} clipboard={clipboard} card={result.Prompt != null} releaseMs={timer.ElapsedMilliseconds} passed={pass}");
                preview.Clear();
                if (!pass) throw new Exception("Docs acceptance failed at " + take);
            }
        } finally {
            preview.Close(); capsule.Close();
            if (original != null) System.Windows.Forms.Clipboard.SetDataObject(original, true, 20, 25);
        }
    }
}
