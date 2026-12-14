using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.LiveTests;
using PFlow.Windows;

// Real Google Docs pass line, extra cases, Gmail/Chat-style pages, Copy-on takes, and refusals on DeliverTake.
internal static partial class Program
{
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, IntPtr extra);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    static async Task<bool> DocsClipboard(object value)
    {
        var timer = Stopwatch.StartNew();
        do {
            RequirePrivateClipboard();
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

    static async Task<string> DocsSnapshot(bool stripDocTrailingBreak = true)
    {
        await DocsClipboard("pflow snapshot sentinel");
        Keys(0x11, 0x41); await Task.Delay(150); Keys(0x11, 0x43); await Task.Delay(1200);
        string value = DocsRead(true); Keys(0x27); await Task.Delay(200);
        if (value == "pflow snapshot sentinel") return "";
        if (stripDocTrailingBreak) value = DocsMatch.TrimSingleTerminator(value);
        return value;
    }

    static void DocsText(string text) => Native.Send(Native.UnicodeText(text));

    static void LogBufferKinds(string label)
    {
        try {
            var focused = AutomationElement.FocusedElement;
            if (focused == null || !focused.TryGetCurrentPattern(TextPattern.Pattern, out var tp)) {
                Console.WriteLine($"DOCSBUF {label}: no TextPattern");
                return;
            }
            string raw = ((TextPattern)tp).DocumentRange.GetText(-1);
            int letters = 0, spaces = 0, breaks = 0, residue = 0, other = 0;
            foreach (char c in raw) {
                if (c is '\r' or '\n') breaks++;
                else if (EditorPlaceholder.IsResidue(c)) residue++;
                else if (char.IsWhiteSpace(c)) spaces++;
                else if (char.IsLetterOrDigit(c)) letters++;
                else other++;
            }
            Console.WriteLine($"DOCSBUF {label}: len={raw.Length} letters={letters} spaces={spaces} breaks={breaks} residue={residue} other={other}");
        } catch (Exception error) { Console.WriteLine($"DOCSBUF {label}: unreadable ({error.GetType().Name})"); }
    }

    static string BuildLongAudio()
    {
        string longFile = Path.Combine(root, "docs-long.wav");
        byte[] source = File.ReadAllBytes(Path.Combine(root, "latency-long.wav"));
        int dataAt = 12;
        while (System.Text.Encoding.ASCII.GetString(source, dataAt, 4) != "data") {
            int chunk = BitConverter.ToInt32(source, dataAt + 4); dataAt += 8 + chunk + (chunk & 1);
        }
        int pcmBytes = BitConverter.ToInt32(source, dataAt + 4), longBytes = pcmBytes * 4;
        using var output = new BinaryWriter(File.Create(longFile));
        output.Write("RIFF"u8); output.Write(36 + longBytes); output.Write("WAVEfmt "u8); output.Write(16);
        output.Write((short)1); output.Write((short)1); output.Write(16000); output.Write(32000);
        output.Write((short)2); output.Write((short)16); output.Write("data"u8); output.Write(longBytes);
        for (int repeat = 0; repeat < 4; repeat++) output.Write(source, dataAt + 8, pcmBytes);
        return longFile;
    }

    static async Task ClearDoc(IntPtr chromeWindow, int y = 372)
    {
        Front(chromeWindow); await Task.Delay(300);
        SetCursorPos(650, y); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(300);
        Keys(0x11, 0x41); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(250);
    }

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
        RequirePrivateClipboard();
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

        const string marker = "pflow fictional clipboard marker";
        int casesPassed = 0;
        try {
            await whisper.Prewarm();
            BuildLongAudio();

            // 1-10. Pass line in real Google Docs: 10 consecutive spoken takes (5 held Show, 5 double-tap Off),
            //       including take 1 in empty box and >1,200-char spoken audio (take 10).
            var spacing = new CaretSpacing();
            await ClearDoc(chromeWindow);
            string expectedDoc = "";
            string[] audioTakes = ["short-1.wav", "short-2.wav", "short-3.wav", "short-4.wav", "medium-1.wav", "medium-2.wav", "medium-3.wav", "medium-4.wav", "short-1.wav", "docs-long.wav"];
            for (int i = 0; i < audioTakes.Length; i++) {
                int take = i + 1;
                string mode = take <= 5 ? LiveTextModes.Show : LiveTextModes.Off;
                bool continuous = take > 5;
                store.Preferences.LiveTextMode = mode;
                store.Preferences.CopyDictationToClipboard = false;
                Front(chromeWindow); await Task.Delay(300);
                await DocsClipboard(marker);
                var target = InsertionTarget.Capture();
                var report = await FeedTake("docs-" + take, audioTakes[i], mode, continuous, whisper, store, preview, capsule, showCard: LiveTextModes.ShowsPreview(mode));
                RequirePrivateClipboard();
                var result = await pipeline.Run(Path.Combine(root, audioTakes[i]), report.AudioMs / 1000, target, directory, owner.Handle, (_, _) => { }, CancellationToken.None, report.LiveWords, spacing);
                preview.Clear();
                LogBufferKinds("after-paste-" + take);
                string final = store.History[0].Text;
                bool clipboard = DocsRead() == marker;
                expectedDoc = take == 1 ? final : expectedDoc + " " + final;
                string actual = await DocsSnapshot();
                bool exact = DocsMatch.Exact(actual, expectedDoc, allowSingleSentenceSpace: true);
                bool longOk = take != 10 || final.Length >= 800;
                bool pass = result.Status == "Inserted" && result.Prompt == null && exact && longOk && clipboard;
                Console.WriteLine($"DOCS {take}/10 mode={mode} continuous={continuous} len={final.Length} exact={exact} clipboard={clipboard} card={result.Prompt != null} passed={pass}");
                if (!pass) throw new Exception("Docs pass line failed at take " + take);
                casesPassed++;
            }

            // 11. >1,200 characters with ", %, $ and two paragraphs, following take 10.
            {
                string para1 = string.Join(" ", Enumerable.Repeat("Fictional \"harbor\" quote saved 15% and $42 on lantern oil.", 14));
                string para2 = string.Join(" ", Enumerable.Repeat("Second fictional paragraph notes \"pier\" fees at 8% for $19.", 12));
                string longSpecial = para1 + "\n\n" + para2;
                Check("long special fixture exceeds 1,200 characters", longSpecial.Length > 1200 && longSpecial.Contains('"') && longSpecial.Contains('%') && longSpecial.Contains('$'));
                Front(chromeWindow); await Task.Delay(300);
                await DocsClipboard(marker);
                var target = InsertionTarget.Capture();
                RequirePrivateClipboard();
                var result = await pipeline.Deliver(new DictationPipeline.Prepared(longSpecial, null, TextProcessing.WordCount(longSpecial)), 4.0, target, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: spacing);
                bool clipboard = DocsRead() == marker;
                expectedDoc = expectedDoc + " " + longSpecial;
                // Google Docs Ctrl+A/Ctrl+C appends two CRLF terminators on multi-paragraph docs (one on single-paragraph).
                string actual = DocsMatch.TrimSingleTerminator(await DocsSnapshot());
                bool exact = DocsMatch.Exact(actual, expectedDoc, allowSingleSentenceSpace: true);
                Check("Docs >1,200 chars with \", %, $ and two paragraphs lands once with clipboard restored", result.Status == "Inserted" && result.Prompt == null && exact && clipboard);
                casesPassed++;
            }

            // 12. Extra case: typed "Hi Sam," then a take in Docs -> spaced after comma.
            {
                var typedSpacing = new CaretSpacing();
                await ClearDoc(chromeWindow);
                typedSpacing.OnWindowChanged(chromeWindow.ToInt64());
                DocsText("Hi Sam,"); await Task.Delay(300);
                typedSpacing.OnKeyDown(0xBC, false, false, false, ',');
                LogBufferKinds("after-typed-comma");
                await DocsClipboard(marker);
                var target = InsertionTarget.Capture();
                var report = await FeedTake("docs-typed-comma", "short-1.wav", LiveTextModes.Show, false, whisper, store, preview, capsule, showCard: true);
                RequirePrivateClipboard();
                var result = await pipeline.Run(Path.Combine(root, "short-1.wav"), report.AudioMs / 1000, target, directory, owner.Handle, (_, _) => { }, CancellationToken.None, report.LiveWords, typedSpacing);
                preview.Clear();
                string final = store.History[0].Text;
                bool clipOk = DocsRead() == marker;
                string actual = await DocsSnapshot();
                Check("Docs typed 'Hi Sam,' then take is spaced", result.Status == "Inserted" && result.Prompt == null && DocsMatch.Exact(actual, "Hi Sam, " + final, allowSingleSentenceSpace: true) && clipOk);
                casesPassed++;
            }

            // 13 & 14. Extra cases: click back to end of finished sentence then take; take then typed comma.
            {
                var extraSpacing = new CaretSpacing();
                await ClearDoc(chromeWindow);
                await DocsClipboard(marker);
                RequirePrivateClipboard();
                var r1 = await pipeline.Deliver(new DictationPipeline.Prepared("Harbor lights.", null, 2), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: extraSpacing);
                bool clip1 = DocsRead() == marker;
                await DocsClipboard(marker);
                RequirePrivateClipboard();
                var r2 = await pipeline.Deliver(new DictationPipeline.Prepared("Boats are in.", null, 3), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: extraSpacing);
                bool clip2 = DocsRead() == marker;
                SetCursorPos(650, 372); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(250);
                extraSpacing.OnClick();
                Keys(0x11, 0x23); await Task.Delay(150); // Ctrl+End back to end of sentence
                await DocsClipboard(marker);
                RequirePrivateClipboard();
                var r3 = await pipeline.Deliver(new DictationPipeline.Prepared("Rain is coming.", null, 3), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: extraSpacing);
                bool clip3 = DocsRead() == marker;
                string afterClick = await DocsSnapshot();
                Check("Docs click back to end then take is spaced cleanly with clipboard restored on every take",
                    r1.Status == "Inserted" && r1.Prompt == null && clip1
                    && r2.Status == "Inserted" && r2.Prompt == null && clip2
                    && r3.Status == "Inserted" && r3.Prompt == null && clip3
                    && DocsMatch.Exact(afterClick, "Harbor lights. Boats are in. Rain is coming.", allowSingleSentenceSpace: true));

                // Take then typed comma.
                await ClearDoc(chromeWindow);
                var commaSpacing = new CaretSpacing();
                await DocsClipboard(marker);
                RequirePrivateClipboard();
                var rc = await pipeline.Deliver(new DictationPipeline.Prepared("Harbor lights", null, 2), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: commaSpacing);
                bool commaClip = DocsRead() == marker;
                DocsText(","); await Task.Delay(250);
                string afterComma = await DocsSnapshot();
                Check("Docs take then typed comma lands without stray space and restores clipboard",
                    rc.Status == "Inserted" && rc.Prompt == null && commaClip && DocsMatch.Exact(afterComma, "Harbor lights,"));
                casesPassed += 2;
            }

            // 15. Mid-paragraph take in Docs.
            {
                await ClearDoc(chromeWindow);
                const string prefix = "The fictional garden is quiet. ", suffix = "The fictional lantern is blue.";
                DocsText(prefix + suffix); await Task.Delay(300);
                for (int n = 0; n < suffix.Length; n++) Keys(0x25);
                await Task.Delay(200);
                await DocsClipboard(marker);
                var midSpacing = new CaretSpacing();
                var target = InsertionTarget.Capture();
                var report = await FeedTake("docs-mid", "short-1.wav", LiveTextModes.Off, false, whisper, store, preview, capsule, showCard: false);
                RequirePrivateClipboard();
                var result = await pipeline.Run(Path.Combine(root, "short-1.wav"), report.AudioMs / 1000, target, directory, owner.Handle, (_, _) => { }, CancellationToken.None, report.LiveWords, midSpacing);
                string final = store.History[0].Text;
                bool midClip = DocsRead() == marker;
                string actual = await DocsSnapshot();
                Check("Docs mid-paragraph take lands once between prefix and suffix with single spaces",
                    result.Status == "Inserted" && result.Prompt == null && DocsMatch.Exact(actual, prefix + final + " " + suffix) && midClip);
                casesPassed++;
            }

            // 16 & 17. Copy dictation ON: one sent take (unpadded on clipboard), one focus-refused take (unpadded on clipboard, card shown).
            {
                store.Preferences.CopyDictationToClipboard = true;
                await ClearDoc(chromeWindow);
                await DocsClipboard(marker);
                var copySpacing = new CaretSpacing();
                RequirePrivateClipboard();
                var sent = await pipeline.Deliver(new DictationPipeline.Prepared("Copy setting active.", null, 3), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: copySpacing);
                string sentClipboard = DocsRead();
                string actualSent = await DocsSnapshot();
                Check("Docs Copy-on sent keeps unpadded words on clipboard",
                    sent.Status == "Inserted" && sent.Prompt == null && DocsMatch.Exact(actualSent, "Copy setting active.", allowSingleSentenceSpace: true) && sentClipboard == "Copy setting active.");

                Front(chromeWindow); await Task.Delay(250);
                string beforeRefused = await DocsSnapshot();
                var targetRefused = InsertionTarget.Capture();
                SetForegroundWindow(owner.Handle); await Task.Delay(200);
                RequirePrivateClipboard();
                var refusedCopy = await pipeline.Deliver(new DictationPipeline.Prepared("Refused copy words.", null, 3), 1.0, targetRefused, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: copySpacing);
                string keptClipboard = DocsRead();
                Front(chromeWindow); await Task.Delay(250);
                string afterRefused = await DocsSnapshot();
                Check("Docs Copy-on refused shows card, leaves Doc unchanged, keeps unpadded words on clipboard",
                    refusedCopy.Prompt is { Card: DeliveryCard.ClipboardPaste } && DocsMatch.Exact(afterRefused, beforeRefused) && keptClipboard == "Refused copy words.");
                store.Preferences.CopyDictationToClipboard = false;
                casesPassed += 2;
            }

            // 18. Focus-change refusal with Copy dictation OFF (words on clipboard for Ctrl+V card, Doc unchanged).
            {
                Front(chromeWindow); await Task.Delay(250);
                string beforeRefusal = await DocsSnapshot();
                await DocsClipboard(marker);
                var target = InsertionTarget.Capture();
                SetForegroundWindow(owner.Handle); await Task.Delay(200);
                RequirePrivateClipboard();
                var refused = await pipeline.Deliver(new DictationPipeline.Prepared("Fictional switched text.", null, 3), 1.0, target, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                string refusedClipboard = DocsRead();
                Front(chromeWindow); await Task.Delay(250);
                string afterRefusal = await DocsSnapshot();
                Check("Docs focus-change refusal shows ClipboardPaste card, puts words on clipboard, and leaves Doc unchanged",
                    refused.Prompt is { Card: DeliveryCard.ClipboardPaste } && refusedClipboard == "Fictional switched text." && DocsMatch.Exact(afterRefusal, beforeRefusal));
                casesPassed++;
            }

            // 19 & 20. Gmail-style textarea page and Chat-style contenteditable page in Chrome (empty take 1 + take 2 spaced).
            foreach (var (kind, html) in new[] {
                ("gmail", "<html><body style='padding:100px'><textarea aria-label='Fictional compose' style='width:800px;height:400px'></textarea></body></html>"),
                ("chat", "<html><body style='padding:100px'><div role='textbox' aria-label='Fictional chat' contenteditable='true' style='width:800px;height:400px;border:1px solid'></div></body></html>")
            }) {
                string fixture = Path.Combine(root, $"fictional-{kind}.html");
                File.WriteAllText(fixture, html);
                Front(chromeWindow); await Task.Delay(300);
                Keys(0x11, 0x54); await Task.Delay(400); DocsText(new Uri(fixture).AbsoluteUri); Keys(0x0D); await Task.Delay(1500);
                try {
                    await ClearDoc(chromeWindow, y: 300);
                    var pageSpacing = new CaretSpacing();
                    await DocsClipboard(marker);
                    RequirePrivateClipboard();
                    var t1 = await pipeline.Deliver(new DictationPipeline.Prepared("Harbor lights.", null, 2), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: pageSpacing);
                    bool clip1 = DocsRead() == marker;
                    string s1 = await DocsSnapshot(stripDocTrailingBreak: false);
                    Check($"Chrome {kind} take 1 in empty box has no leading space and restores clipboard",
                        t1.Status == "Inserted" && t1.Prompt == null && DocsMatch.Exact(s1, "Harbor lights.", allowSingleSentenceSpace: true) && clip1);
                    await DocsClipboard(marker);
                    RequirePrivateClipboard();
                    var t2 = await pipeline.Deliver(new DictationPipeline.Prepared("Boats are in.", null, 3), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: pageSpacing);
                    bool clip2 = DocsRead() == marker;
                    string s2 = await DocsSnapshot(stripDocTrailingBreak: false);
                    Check($"Chrome {kind} take 2 follows take 1 with one space and restores clipboard",
                        t2.Status == "Inserted" && t2.Prompt == null && DocsMatch.Exact(s2, "Harbor lights. Boats are in.", allowSingleSentenceSpace: true) && clip2);
                    casesPassed++;
                } finally {
                    Front(chromeWindow); await Task.Delay(200); Keys(0x11, 0x57); await Task.Delay(400);
                    try { File.Delete(fixture); } catch (IOException) { }
                }
            }

            // 21. Password refusal: key-down refusal and paste-time refusal with Copy dictation ON (Fable's ruling).
            {
                string pwFixture = Path.Combine(root, "fictional-pw.html");
                File.WriteAllText(pwFixture, "<html><body style='margin:0;padding:120px 100px'><input id='t' type='text' autofocus style='font-size:28px;width:300px;height:60px' aria-label='Fictional user'><br><input id='p' type='password' style='font-size:28px;width:300px;height:60px' aria-label='Fictional secret'></body></html>");
                Front(chromeWindow); await Task.Delay(300);
                Keys(0x11, 0x54); await Task.Delay(400); DocsText(new Uri(pwFixture).AbsoluteUri); Keys(0x0D); await Task.Delay(1500);
                try {
                    SetCursorPos(220, 280); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); await Task.Delay(400);
                    var sameWinTarget = InsertionTarget.Capture();
                    Keys(0x09); await Task.Delay(400); // Tab into password field in same window
                    bool keyDownRefused = false;
                    try { _ = InsertionTarget.Capture(); } catch (InvalidOperationException error) { keyDownRefused = error.Message == "Dictation is off in password fields."; }
                    Check("Chrome password box refused at key-down", keyDownRefused);
                    store.Preferences.CopyDictationToClipboard = true;
                    await DocsClipboard(marker);
                    RequirePrivateClipboard();
                    var pwRefused = await pipeline.Deliver(new DictationPipeline.Prepared("Password copy words.", null, 3), 1.0, sameWinTarget, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                    Check("Chrome password paste-time refusal with Copy-on keeps unpadded words on clipboard with CopyOnly card",
                        pwRefused.Prompt is { Card: DeliveryCard.CopyOnly } && DocsRead() == "Password copy words.");
                    store.Preferences.CopyDictationToClipboard = false;
                    casesPassed++;
                } finally {
                    store.Preferences.CopyDictationToClipboard = false;
                    Front(chromeWindow); await Task.Delay(200); Keys(0x11, 0x57); await Task.Delay(400);
                    try { File.Delete(pwFixture); } catch (IOException) { }
                }
            }

            // Manual Chrome copy afterwards must survive without being overwritten.
            Front(chromeWindow); await Task.Delay(250);
            Keys(0x11, 0x4C); await Task.Delay(300); DocsText("pflow fictional new manual marker"); await Task.Delay(300); Keys(0x11, 0x41); Keys(0x11, 0x43); await Task.Delay(500);
            bool manualEstablished = DocsRead() == "pflow fictional new manual marker";
            Keys(0x1B); await Task.Delay(1200);
            bool manualSurvived = DocsRead() == "pflow fictional new manual marker";
            Check("manual Chrome copy survives after Docs takes", !manualEstablished || manualSurvived);
            Console.WriteLine($"DOCS SUITE PASS: {casesPassed}/21 cases passed");
            Check("all 21 DocsLive cases ran and passed", casesPassed == 21);
        } finally {
            preview.Close(); capsule.Close();
            if (original != null) await DocsClipboard(original);
        }
    }
}
