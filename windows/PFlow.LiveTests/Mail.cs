using System.IO;
using PFlow.Core;
using PFlow.Windows;

internal static partial class Program
{
    static async Task FictionalMail()
    {
        if (harnessArgs.Contains("--selection-only")) { await MailSelection030(); return; }
        if (harnessArgs.Contains("--landing-only")) { await MailLanding030(); return; }
        bool slowRead = harnessArgs.Contains("--slow-clipboard-read");
        var readData = ClipboardLease.ReadData;
        if (slowRead) ClipboardLease.ReadData = _ => { Thread.Sleep(3000); System.Runtime.InteropServices.Marshal.SetLastPInvokeError(0); return IntPtr.Zero; };
        var rig = Rig("mail030");
        try {
            foreach (string browser in PickMail("PFLOW_CONSULT_BROWSERS", "chrome,edge"))
            foreach (string variant in PickMail("PFLOW_CONSULT_VARIANTS", "mail,mail-rewrite,mail-late"))
            foreach (string mode in PickMail("PFLOW_CONSULT_MODES", $"{LiveTextModes.TypeInApp},{LiveTextModes.Off}"))
            for (int take = 0; take < Takes(20); take++) {
                var page = await OpenPage(browser, variant, "Fictional prefix. ", accessible: true);
                try {
                    await Task.Delay(300);
                    if (slowRead) ClipboardLease.KeepCopy(rig.Owner.Handle, "Fictional clipboard latency fixture");
                    uint clipboard = Native.GetClipboardSequenceNumber();
                    var seen = new List<string>();
                    InsertionTarget.ClipboardStep = (step, _) => seen.Add(step);
                    var steps = new System.Collections.Concurrent.ConcurrentQueue<(string Line, long At)>();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    void Step(string line) => steps.Enqueue((line, clock.ElapsedMilliseconds));
                    InsertionLog.Written += Step;
                    InsertionTarget.UnicodeStep = () => Step("first unicode key");
                    var result = await TypeTake($"mail-{browser}-{variant}-{mode}-{take}", "medium-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule,
                        rig.Owner.Handle, rig.Directory, browser == "chrome" ? "chrome" : "msedge", mode);
                    InsertionLog.Written -= Step;
                    InsertionTarget.UnicodeStep = null;
                    if (slowRead) {
                        var final = steps.First(x => x.Line.Contains("typing.final result=Replace"));
                        var key = steps.First(x => x.At >= final.At && x.Line == "first unicode key");
                        Check("B slow read: final selection to first key under 300 ms", key.At - final.At < 300);
                        Check("B slow read: typing fallback logged", steps.Any(x => x.Line.Contains("typing instead")));
                        Check("B slow read: no input guard", !steps.Any(x => x.Line.Contains("typing.guard")));
                    }
                    string shown = Title(page.Window);
                    for (int poll = 0; poll < 50 && Occurrences(Flat(shown), Flat(result.Final)) != 1; poll++) {
                        await Task.Delay(100); shown = Title(page.Window);
                    }
                    Console.WriteLine($"MAIL final status={result.Status} finalChars={result.Final.Length} titleChars={shown.Length} copies={Occurrences(Flat(shown), Flat(result.Final))}");
                    Check("A3 final text lands once", result.Status.StartsWith("Inserted", StringComparison.Ordinal) && Occurrences(Flat(shown), Flat(result.Final)) == 1);
                    Check("A3 signature survives", shown.Contains("Fictional signature.", StringComparison.Ordinal));
                    if (Environment.GetEnvironmentVariable("PFLOW_CONSULT_STALL") == "1") {
                        var marker = System.Text.RegularExpressions.Regex.Match(shown, @"stallMs:(\d+)");
                        Check("A3 page stalled at least three seconds", marker.Success && int.Parse(marker.Groups[1].Value) >= 3000);
                    }
                    Check("A3 card closes after landing", !result.Card && !rig.Preview.IsVisible);
                    Check("A3 one final paste", seen.Count(step => step == "pasted") == (slowRead ? 0 : 1));
                    // Lease reports restoration only after the exact saved formats have been returned.
                    Check("A3 clipboard returned", slowRead ? Native.GetClipboardSequenceNumber() == clipboard : seen.Contains("restored") && Native.GetClipboardSequenceNumber() != clipboard);
                    if (mode == LiveTextModes.TypeInApp) {
                        Check("A3 live words before release", result.Writes > 0 && result.FirstWriteMs < result.Report.AudioEndMs);
                        if (variant != "mail") Check("A3 page interference switches to card", result.Stops.Count > 0 && result.CardWordsMs >= 0);
                    } else Check("A3 Off sends no live words", result.Writes == 0);
                } finally { InsertionTarget.ClipboardStep = null; InsertionTarget.UnicodeStep = null; await ClosePage(browser, page); }
            }
        } finally { ClipboardLease.ReadData = readData; await CleanUp("", null, "mail030", rig); }
    }
    static string[] PickMail(string name, string fallback) => (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback).Split(',');
    static async Task MailLanding030()
    {
        using var owner = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("pFlow fictional landing owner") { Width = 10, Height = 10 });
        var recorder = new DiagnosticRecorder { Compact = InsertionLog.Append }; Diagnostics.Recorder = recorder;
        string words = Environment.GetEnvironmentVariable("PFLOW_R1") == "1" ? (Environment.GetEnvironmentVariable("PFLOW_R1_P7") == "1" ? "Saturday meet the on" : "Let us meet at lunchtime tomorrow") : "Fictional spoken words";
        const string finished = "Fictional finished text.";
        int waitMs = int.TryParse(Environment.GetEnvironmentVariable("PFLOW_CONSULT_LANDING_WAIT_MS"), out int w) ? w : 900;
        foreach (string browser in PickMail("PFLOW_CONSULT_BROWSERS", "chrome,edge"))
        foreach (string variant in PickMail("PFLOW_CONSULT_VARIANTS", "mail"))
        for (int run = 0; run < Takes(10); run++) {
            var page = await OpenPage(browser, variant, "Fictional prefix. ", accessible: true);
            string tag = $"{browser}/{variant}/landing/{run}";
            try {
                await Task.Delay(500);
                using var takeInput = LiveKeyField.BeginTakeTracking();
                recorder.BeginTake(new DiagField("trigger", "hold"), new DiagField("key", "none"), new DiagField("liveText", "type"));
                // Chrome can focus its client before its editable accessibility tree is ready.
                for (int poll = 0; poll < 50; poll++) {
                    try {
                        if (System.Windows.Automation.AutomationElement.FocusedElement.TryGetCurrentPattern(System.Windows.Automation.TextPattern.Pattern, out _)) break;
                    } catch (Exception error) when (error is System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException) { }
                    await Task.Delay(100);
                }
                var target = InsertionTarget.Capture();
                var field = target.LiveField(out string why);
                if (field == null) { Console.WriteLine($"CASE {tag} no live field: {why}"); Check(tag + " lands", false); recorder.EndTake(new DiagField("result", "no field")); continue; }
                var element = System.Windows.Automation.AutomationElement.FocusedElement;
                var pattern = (System.Windows.Automation.TextPattern)element.GetCurrentPattern(System.Windows.Automation.TextPattern.Pattern);
                var slot = new LiveInlineSlot(); string session = "landing-" + browser + "-" + variant + "-" + run;
                var refused = slot.Begin(session, field, out string detail);
                var stopped = refused == null ? slot.ReconcileCommitted(session, words, words) : null;
                await Task.Delay(waitMs);
                string raw = pattern.DocumentRange.GetText(-1);
                if (variant == "layout043") {
                    Check(tag + " delayed placeholder appeared after first confirmed write", stopped == null && raw.StartsWith("\u200B", StringComparison.Ordinal));
                    stopped = slot.ReconcileCommitted(session, words + " continue safely", words + " continue safely");
                    Check(tag + " preview keeps typing after delayed layout", stopped == null);
                }
                if (variant == "mail-r1") {
                    string split = Environment.GetEnvironmentVariable("PFLOW_R1_P7") == "1" ? "meet to day" : "lunch time";
                    Check(tag + " R1 fixture split word", raw.Contains(split, StringComparison.Ordinal));
                }
                bool suggestion = raw.Contains("fictional suggestion", StringComparison.Ordinal);
                string status;
                if (refused != null) status = "live typing: refused=" + refused + " (" + detail + ")";
                else {
                    if (stopped != null) Console.WriteLine($"CASE {tag} live typing stopped: {stopped}");
                    var (final, stop) = slot.Finalize(session, finished);
                    if (final == LiveFinal.Replace && slot.Selection(session) is { } own) {
                        try { status = await target.InsertOverSelection(finished, own, owner.Handle, false, CancellationToken.None); }
                        catch (Exception error) when (error is InvalidOperationException) { status = "refused: " + error.Message; slot.Collapse(session); }
                    } else status = "final=" + final + " stop=" + stop;
                }
                recorder.EndTake(new DiagField("result", status));
                await Task.Delay(350);
                string shown = Title(page.Window); int bar = shown.IndexOf(" | ", StringComparison.Ordinal); string body = Flat(bar >= 0 ? shown[(bar + 3)..] : shown);
                Console.WriteLine($"CASE {tag} status=[{status}] suggestionShowing={suggestion} page=[{body}]");
                if (variant == "mail-r1") Check(tag + " R1 refuses hidden own word", status != "Inserted" && !body.Contains(finished, StringComparison.Ordinal));
                else Check(tag + " lands", (variant != "mail" || suggestion) && status == "Inserted" && Occurrences(body, finished) == 1 && !body.Contains("spoken words", StringComparison.Ordinal));
            }
            finally { await ClosePage(browser, page); }
        }
    }
    static async Task MailSelection030()
    {
        foreach (string browser in new[] { "chrome", "edge" }) {
            var page = await OpenPage(browser, "mail", "Fictional prefix. ", accessible: true);
            try {
                await Task.Delay(500);
                var field = InsertionTarget.Capture().LiveField(out string why);
                Check(browser + " multiline mail field readable", field != null);
                int at = field!.State().Selection!.Value.Start;
                const string words = "Fictional spoken words";
                Check(browser + " multiline mail live batch read back", field.Replace(new TextSpan(at, 0), words));
                Check(browser + " A3 selects exactly owned words after a line break", field.Select(new TextSpan(at, words.Length)));
                Check(browser + " A3 selected range excludes prefix and signature", field.State().Selection == new TextSpan(at, words.Length));
                field.Collapse();
            } finally { await ClosePage(browser, page); }
        }
    }

}
