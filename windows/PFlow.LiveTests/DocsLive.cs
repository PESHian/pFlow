using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.Windows;

// Real Google Docs pass line on the Windows VM (Slice 1a: preview-only live words, single guarded paste).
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

    static void DocsText(string text) => Native.Send(Native.UnicodeText(text));

    static async Task DocsLive()
    {
        string directory = Path.Combine(root, "docs-fictional"); Directory.CreateDirectory(directory);
        var store = new StateStore(directory);
        store.Preferences.Language = "en"; store.Preferences.CopyDictationToClipboard = false;
        store.Preferences.LiveTextMode = LiveTextModes.Show; store.Preferences.Cleanup = false;
        store.Preferences.Paragraphs = false; store.Preferences.Templates.Clear(); store.Preferences.ActiveTemplateId = null;
        await using var whisper = new Whisper(directory, PackageAssets);
        var capsule = new Capsule(store); var preview = new LivePreview(store);
        using var owner = new HwndSource(new HwndSourceParameters("pFlow fictional Docs owner") { Width = 10, Height = 10 });
        var original = System.Windows.Forms.Clipboard.GetDataObject();
        var pipeline = new DictationPipeline(store, whisper, new LocalTextModel(directory, PackageAssets));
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
            await whisper.Prewarm();
            var spacing = new CaretSpacing();
            Front(chromeWindow); await Task.Delay(400);
            SetCursorPos(650, 372); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(400);
            Keys(0x11, 0x41); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(250);
            string expectedDoc = "";
            string[] takes = ["short-1.wav", "short-2.wav", "short-3.wav", "short-4.wav", "medium-1.wav", "medium-2.wav", "medium-3.wav", "medium-4.wav", "short-1.wav", "short-2.wav"];
            const string marker = "pflow fictional clipboard marker";
            for (int i = 0; i < takes.Length; i++) {
                int take = i + 1;
                string mode = take <= 5 ? LiveTextModes.Show : LiveTextModes.Off;
                store.Preferences.LiveTextMode = mode;
                store.Preferences.CopyDictationToClipboard = false;
                Front(chromeWindow); await Task.Delay(300);
                if (!await DocsClipboard(marker)) continue;
                var target = InsertionTarget.Capture();
                var report = await FeedTake("docs-" + take, takes[i], mode, take > 5, whisper, store, preview, capsule, showCard: LiveTextModes.ShowsPreview(mode));
                var result = await pipeline.Run(Path.Combine(root, takes[i]), report.AudioMs / 1000, target, directory, owner.Handle, (_, _) => { }, CancellationToken.None, report.LiveWords, spacing);
                preview.Clear();
                string final = store.History[0].Text;
                bool clipboard = DocsRead() == marker;
                expectedDoc = string.IsNullOrEmpty(expectedDoc) ? final : expectedDoc + " " + final;
                string actual = await DocsSnapshot();
                bool exact = Flat(actual) == Flat(expectedDoc);
                bool pass = result.Status == "Inserted" && result.Prompt == null && exact && clipboard;
                Console.WriteLine($"DOCS {take}/10 mode={mode} status=[{result.Status}] exact={exact} clipboard={clipboard} card={result.Prompt != null} passed={pass}");
                if (!pass) throw new Exception("Docs pass line failed at take " + take);
            }
            // Refusal: focus switches mid-take to our own owner window -> card, Docs unchanged.
            Front(chromeWindow); await Task.Delay(300);
            string beforeRefusal = await DocsSnapshot();
            if (await DocsClipboard(marker)) {
                var target = InsertionTarget.Capture();
                SetForegroundWindow(owner.Handle); await Task.Delay(200);
                var refused = await pipeline.Deliver(new DictationPipeline.Prepared("Fictional switched text.", null, 3, false), 1.0, target, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: spacing);
                Front(chromeWindow); await Task.Delay(300);
                string afterRefusal = await DocsSnapshot();
                Check("Docs focus-change refusal shows ClipboardPaste card and leaves Doc unchanged",
                    refused.Prompt is { Card: DeliveryCard.ClipboardPaste } && Flat(afterRefusal) == Flat(beforeRefusal));
            }
        } finally {
            preview.Close(); capsule.Close();
            if (original != null) await DocsClipboard(original);
        }
    }
}
