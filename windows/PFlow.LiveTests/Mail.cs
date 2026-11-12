using System.IO;
using PFlow.Core;
using PFlow.Windows;

internal static partial class Program
{
    static async Task FictionalMail()
    {
        if (harnessArgs.Contains("--selection-only")) { await MailSelection030(); return; }
        var rig = Rig("mail030");
        try {
            foreach (string browser in new[] { "chrome", "edge" })
            foreach (string variant in new[] { "mail", "mail-rewrite", "mail-late" })
            foreach (string mode in new[] { LiveTextModes.TypeInApp, LiveTextModes.Off })
            for (int take = 0; take < Takes(20); take++) {
                var page = await OpenPage(browser, variant, "Fictional prefix. ", accessible: true);
                try {
                    await Task.Delay(300);
                    uint clipboard = Native.GetClipboardSequenceNumber();
                    var seen = new List<string>();
                    InsertionTarget.ClipboardStep = (step, _) => seen.Add(step);
                    var result = await TypeTake($"mail-{browser}-{variant}-{mode}-{take}", "medium-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule,
                        rig.Owner.Handle, rig.Directory, browser == "chrome" ? "chrome" : "msedge", mode);
                    string shown = Title(page.Window);
                    Check("A3 final text lands once", result.Status.StartsWith("Inserted", StringComparison.Ordinal) && Occurrences(Flat(shown), Flat(result.Final)) == 1);
                    Check("A3 signature survives", shown.Contains("Fictional signature.", StringComparison.Ordinal));
                    Check("A3 card closes after landing", !result.Card && !rig.Preview.IsVisible);
                    Check("A3 one final paste", seen.Count(step => step == "pasted") == 1);
                    // Lease reports restoration only after the exact saved formats have been returned.
                    Check("A3 clipboard returned", seen.Contains("restored") && Native.GetClipboardSequenceNumber() != clipboard);
                    if (mode == LiveTextModes.TypeInApp) {
                        Check("A3 live words before release", result.Writes > 0 && result.FirstWriteMs < result.Report.AudioEndMs);
                        if (variant != "mail") Check("A3 page interference switches to card", result.Stops.Count > 0 && result.CardWordsMs >= 0);
                    } else Check("A3 Off sends no live words", result.Writes == 0);
                } finally { InsertionTarget.ClipboardStep = null; await ClosePage(browser, page); }
            }
        } finally { await CleanUp("", null, "mail030", rig); }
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
