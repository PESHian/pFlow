using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.Windows;

// --placeholders  W3 (Windows 0.1.29 S4): empty web editors whose UI Automation text is a placeholder, in Edge and
//                 Chrome, on fictional file:// pages: (a) a Tiptap-like contenteditable marked is-editor-empty with a CSS
//                 placeholder, (b) one holding only a zero-width space, (c) one holding only <p><br></p>, (d) a Tiptap-like
//                 one whose placeholder is the very words dictated. Off mode (the finished text pasted or typed at the
//                 end) and Type mode (live words as keys, then the end replace). Every take ends through the app's own
//                 DictationPipeline.Deliver (History, the words in, the Copy card decision) and the card shows as Program
//                 shows it. (a)-(c) must end with the finished text exactly once, no extra space, status Inserted and no
//                 Copy card. (d) follows the Mac rule (orchestrator decisions, S4 and 2026-10-28), in both modes: a field
//                 that reads exactly as it did before is not landed, so the words are there once and the take ends in
//                 History with the Copy card on screen; only a write whose read differs from the start (an Off-mode paste
//                 with a line break, say) lands. Every take keeps its words in History once. It prints what UI Automation
//                 reports (HelpText, whether a ClassName carries the page's class attribute) so the rule's inputs are seen.
internal static partial class Program
{
    static bool placeholdersOnly;

    static readonly (string Variant, string[] Live, string Final)[] PlaceholderTakes = [
        ("tiptap", ["Fictional harbor", "Fictional harbor lights", "Fictional harbor lights glow", "Fictional harbor lights glow softly"], "Fictional harbor lights glow softly."),
        ("zwsp", ["Fictional harbor", "Fictional harbor lights", "Fictional harbor lights glow", "Fictional harbor lights glow softly"], "Fictional harbor lights glow softly."),
        ("brpara", ["Fictional harbor", "Fictional harbor lights", "Fictional harbor lights glow", "Fictional harbor lights glow softly"], "Fictional harbor lights glow softly."),
        ("same", ["Fictional reply", "Fictional reply"], "Fictional reply"),
    ];

    static async Task Placeholders()
    {
        var rig = Rig("placeholders");
        var results = new List<(string Name, bool Good, string Detail)>();
        // The app's own end of a take: DictationPipeline.Deliver saves History, puts the words in (over the live words
        // when this take typed any) and decides the Copy card; the card shows as Program shows it.
        var pipeline = new DictationPipeline(rig.Store, rig.Whisper, rig.Text); var prompt = new PromptCard(rig.Store);
        try {
            foreach (string browser in new[] { "edge", "chrome" })
            foreach (var (variant, live, final) in PlaceholderTakes)
            foreach (string mode in new[] { LiveTextModes.Off, LiveTextModes.TypeInApp }) {
                string name = $"{browser} {variant} {mode}";
                var page = await OpenPlaceholderPage(browser, variant);
                try {
                    var target = InsertionTarget.Capture(); string before = UiaText();
                    Console.WriteLine($"PLACEHOLDER {name}: field={target.Kind} before=[{Visible(before)}] helpText=[{Facts(f => f.Current.HelpText)}] classes=[{ClassFacts()}] emptyEditor={(target.EmptyEditor is { } start ? "yes text=[" + start.Text + "]" : "no")}");
                    string liveSeen = ""; LiveTyping? typing = null;
                    if (mode == LiveTextModes.TypeInApp) {
                        var field = target.LiveField(out string why);
                        var slot = new LiveInlineSlot();
                        var refused = slot.Begin("w3", field, out string detail);
                        Console.WriteLine($"PLACEHOLDER {name}: live typing {(refused == null ? "started" : "refused: " + refused + " (" + (field == null ? why : detail) + ")")}");
                        foreach (string words in live) { if (slot.Reconcile("w3", words) is LiveStop stop) Console.WriteLine($"PLACEHOLDER {name}: typing stopped: {stop}"); await Task.Delay(400); }
                        liveSeen = Shown(page.Window);
                        Console.WriteLine($"PLACEHOLDER {name}: live words shown [{Visible(liveSeen)}]");
                        // As Program.TypingFor: the take's typing goes to the pipeline only when it began.
                        if (refused == null) typing = new LiveTyping(text => slot.Finalize("w3", text), () => slot.Typed("w3"), () => slot.Cancel("w3"), () => slot.Collapse("w3"), () => slot.Selection("w3"));
                    }
                    int historyBefore = rig.Store.History.Count;
                    var delivered = await pipeline.Deliver(new DictationPipeline.Prepared(final, null, TextProcessing.WordCount(final), false), 2, target, rig.Owner.Handle, (_, _) => { }, CancellationToken.None, typing);
                    string status = delivered.Status;
                    if (delivered.Prompt is { } offer) prompt.ShowWords(offer.Text, offer.Reason, rig.Capsule.Handle);
                    await Task.Delay(700);
                    string shown = Shown(page.Window), after = UiaText();
                    // The card as the person sees it: on screen, holding the words; and History holds this take's words once.
                    bool card = delivered.Prompt is { } p && p.Text == final && prompt.IsVisible && prompt.WordsShown && prompt.Words == final;
                    bool history = rig.Store.History.Count == historyBefore + 1 && rig.Store.History[0].Text == final && rig.Store.History[0].InsertionStatus == status;
                    prompt.Dismiss();
                    bool once = shown == final, liveOnce = mode == LiveTextModes.Off || CountOf(liveSeen, "Fictional") == 1;
                    // (d), the Mac rule in both modes (orchestrator 2026-10-28): a field that reads as it did before took nothing,
                    // so the words go to History and the Copy card. Type mode's live typing reads its own keys back through the
                    // placeholder view, where words equal to the placeholder read as the placeholder: it can never see them land,
                    // so Type mode always ends with the card. Off mode lands only when the field's read changed (the placeholder
                    // read carries a line break the typed words do not). The harness's whole-field read is not the live view.
                    bool asBefore = ReadBack.AsBefore(after, before), landedExpected = variant != "same" || mode == LiveTextModes.Off && !asBefore;
                    bool good = once && liveOnce && history && (landedExpected ? status == "Inserted" && !card : status != "Inserted" && card);
                    string detailLine = $"shown [{Visible(shown)}] after=[{Visible(after)}] asBefore={asBefore} status [{status}] card={card} history={history} liveOnce={liveOnce} expected={(landedExpected ? "Inserted, no card" : "History + Copy card")}";
                    Console.WriteLine($"PLACEHOLDER {name}: {detailLine}");
                    results.Add((name, good, detailLine));
                } catch (Exception error) when (error is InvalidOperationException or ElementNotAvailableException or System.Runtime.InteropServices.COMException) {
                    Console.WriteLine($"PLACEHOLDER {name}: refused: {error.GetType().Name}: {error.Message}");
                    results.Add((name, false, "refused: " + error.Message));
                } finally { await ClosePage(browser, page); }
            }
        } finally { prompt.Close(); rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); await rig.Whisper.DisposeAsync(); try { Directory.Delete(rig.Directory, true); } catch (IOException) { } }
        foreach (var result in results) Console.WriteLine($"PLACEHOLDER RESULT {(result.Good ? "good" : "BAD ")} {result.Name}: {result.Detail}");
        foreach (var result in results) Check($"W3 {result.Name}: the finished text exactly once, no extra space, and the outcome the rule gives ({result.Detail})", result.Good);
    }

    /// The field's text as the page itself holds it (no CSS placeholder, zero-width spaces dropped), from the title mirror.
    static string Shown(IntPtr window)
    {
        string title = Title(window); int bar = title.IndexOf(" | ", StringComparison.Ordinal);
        return bar < 0 ? "(no mirror)" : Uri.UnescapeDataString(title[(bar + 3)..]);
    }

    static int CountOf(string text, string part) { int count = 0; for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal)) count++; return count; }

    /// Invisible characters spelled out, so a line break or zero-width space shows in the log.
    static string Visible(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\u200B", "<ZWSP>").Replace("\uFEFF", "<BOM>").Replace("\u00A0", "<NBSP>");

    static string UiaText()
    {
        try { var e = AutomationElement.FocusedElement; return e.TryGetCurrentPattern(TextPattern.Pattern, out var p) ? ((TextPattern)p).DocumentRange.GetText(-1) : "(no text pattern)"; }
        catch (Exception error) { return "(unreadable: " + error.GetType().Name + ")"; }
    }

    static string Facts(Func<AutomationElement, string> read)
    {
        try { return read(AutomationElement.FocusedElement); } catch (Exception error) { return "(unreadable: " + error.GetType().Name + ")"; }
    }

    /// The focused field's ClassName and its first descendants' (raw view): do they carry the page's class attribute?
    static string ClassFacts()
    {
        try {
            var field = AutomationElement.FocusedElement; var list = new List<string> { field.Current.ClassName };
            for (var child = TreeWalker.RawViewWalker.GetFirstChild(field); child != null && list.Count < 6; child = TreeWalker.RawViewWalker.GetNextSibling(child)) list.Add(child.Current.ClassName);
            return string.Join(" / ", list);
        } catch (Exception error) { return "(unreadable: " + error.GetType().Name + ")"; }
    }

    /// A fictional page in a fresh Edge or Chrome window with one empty editor focused (caret where the editor puts it).
    /// The title mirrors the editor's own text (encoded, zero-width spaces dropped). The Tiptap-like editors drop their
    /// empty mark (is-editor-empty, which draws the CSS placeholder) at the first input, as Tiptap does.
    static async Task<(Process Process, IntPtr Window, string Name, string Html)> OpenPlaceholderPage(string browser, string variant)
    {
        string name = "pflow-fictional-placeholder-" + variant + "-" + Guid.NewGuid().ToString("N");
        string html = Path.Combine(root, name + ".html");
        string Tiptap(string placeholder) => "<div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional body' class='tiptap ProseMirror'>"
            + "<p class='is-empty is-editor-empty' data-placeholder='" + placeholder + "'><br class='ProseMirror-trailingBreak'></p></div>";
        string field = variant switch {
            "tiptap" => Tiptap("Write a fictional message"),
            "same" => Tiptap("Fictional reply"),
            "zwsp" => "<div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional body'>&#8203;</div>",
            _ => "<div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional body'><p><br></p></div>"
        };
        File.WriteAllText(html, "<!doctype html><meta charset=utf-8><title>" + name + "</title><style>body{font:16px sans-serif;margin:24px}[contenteditable]{min-height:120px;border:1px solid #888;padding:8px}"
            + "p{margin:0}p.is-editor-empty:first-child::before{content:attr(data-placeholder);color:#888;float:left;height:0;pointer-events:none}</style>"
            + "<p>Fictional compose</p>" + field
            + "<script>var b=document.getElementById('b');function text(){return b.textContent.replace(/\\u200B/g,'');}"
            + "function mark(){var p=b.querySelector('p');if(!p)return;var empty=text().length===0;p.classList.toggle('is-empty',empty);if(p.dataset.placeholder!==undefined)p.classList.toggle('is-editor-empty',empty);}"
            + "function mirror(){document.title='" + name + " | '+encodeURIComponent(text());}"
            + "b.addEventListener('input',function(){mark();mirror();});window.addEventListener('load',function(){b.focus();mirror();});</script>");
        string path = browser == "chrome" ? @"C:\Program Files\Google\Chrome\Application\chrome.exe"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe");
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in new[] { "--user-data-dir=" + Path.Combine(root, (browser == "chrome" ? "chrome" : "edge") + "-fictional-profile-" + name[^8..]), "--no-first-run", "--no-default-browser-check",
            "--disable-background-networking", "--force-renderer-accessibility", "--app=" + new Uri(html).AbsoluteUri })
            start.ArgumentList.Add(arg);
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
}
