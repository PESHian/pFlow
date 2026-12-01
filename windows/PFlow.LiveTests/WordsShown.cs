using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using PFlow.Core;
using PFlow.Windows;

// W029 S1 on the VM (Windows 0.1.29).
// --cards       W9: Off-mode takes through the real pipeline and insertion paths (no audio: the finished text is
//               given) into Notepad, a RichEdit field, a Chrome textarea, an Edge contenteditable, an Edge box
//               that shows every write 1.5 s late (a slow app), and VS Code's editor and Find box when VS Code is
//               installed (VsCode.cs). One-line takes are typed, two-line takes pasted.
//               Pass: no card where the field shows the finished text exactly once; every card has a field without it.
// --live-shown  W10 + W4b: Type-mode takes from fictional audio (TypeTake, as Program runs them) into Notepad, a
//               RichEdit field, a Chrome textarea, an Edge contenteditable, a button pFlow cannot type into, and
//               VS Code's editor and Find box (an Electron app) when VS Code is installed. Pass: live words visible
//               somewhere (typed into the app, or in the card by the one rule, LiveWordsPlace) before the key is
//               released, in every take; in VS Code also the W9 rule on what landed (read where pFlow does not read).
// Both: --cpus N is the slow computer (the harness, the fixtures and the speech worker on the first N cores,
// with N busy threads beside them). --takes N (or PFLOW_TAKES) sets the takes per target (20 for --cards, 5 for
// --live-shown). --no-looks (or PFLOW_NO_LOOKS=1) runs --live-shown without the W4b looks: the 0.1.28 start rate.
internal static partial class Program
{
    static bool cardsOnly, liveShownOnly;
    static int Takes(int fallback)
    {
        int at = Array.IndexOf(harnessArgs, "--takes");
        string? value = at >= 0 && at + 1 < harnessArgs.Length ? harnessArgs[at + 1] : Environment.GetEnvironmentVariable("PFLOW_TAKES");
        return int.TryParse(value, out int n) && n > 0 ? n : fallback;
    }

    /// The slow computer: everything that matters on the first `cpus` cores, and as many busy threads beside it.
    sealed class SlowComputer : IDisposable
    {
        readonly CancellationTokenSource stop = new();
        public readonly int Cpus;
        public SlowComputer(int cpus) { Cpus = cpus; for (int i = 0; i < cpus; i++) new Thread(() => { while (!stop.IsCancellationRequested) { } }) { IsBackground = true }.Start(); Pin(); }
        public void Pin()
        {
            var mask = (IntPtr)((1L << Cpus) - 1);
            foreach (string name in new[] { "chrome", "msedge", "notepad", "Code", "PFlow.LiveTests", "pflow-whisper", "pflow-whisper-avx2" })
                foreach (var p in Process.GetProcessesByName(name)) { try { p.ProcessorAffinity = mask; } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        }
        public void Dispose() => stop.Cancel();
    }
    static SlowComputer? Slow(string[] args)
    {
        int at = Array.IndexOf(args, "--cpus");
        return at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int cpus) ? new SlowComputer(cpus) : null;
    }
    static string[] harnessArgs = [];

    sealed record CardTally(string Target) { public int Takes, Cards, CardsWithWords, CardsWithout, NoCardMissing, NotAField, ClipboardCards; public List<string> Statuses = []; public List<long> DeliverMs = []; }

    static async Task Cards()
    {
        var rig = Rig("cards");
        using var slow = Slow(harnessArgs);
        string directory = rig.Directory, name = "pflow-fictional-cards-" + Guid.NewGuid().ToString("N"), file = Path.Combine(directory, name + ".txt");
        File.WriteAllText(file, "Fictional prefix. ");
        string hostDir = Path.Combine(directory, "pflow-fictional-host-" + Guid.NewGuid().ToString("N")[..8]); hostDirectory = hostDir;
        AutomationElement? notepad = null; var tallies = new List<CardTally>();
        var pipeline = new DictationPipeline(rig.Store, rig.Whisper, rig.Text);
        int n = Takes(20);
        try {
            Console.WriteLine($"CARDS slow={(slow == null ? "no" : slow.Cpus + " cpus")} takes per target {n}");
            if (!VsCodeOnly) {
                var start = new ProcessStartInfo("notepad.exe") { UseShellExecute = true }; start.ArgumentList.Add(file); Process.Start(start);
                notepad = await WindowWith(name); var notepadEdit = await Editor(notepad);
                await StartHost(hostDir); var host = await WindowWith(Path.GetFileName(hostDir) + " host"); var rich = Named(host, "Fictional rich");
                slow?.Pin();
                await CardTakes("notepad", n, async () => { await Place(notepad, notepadEdit); End(notepadEdit); }, () => Task.FromResult(Read(notepadEdit)), pipeline, rig, tallies, "notepad");
                await CardTakes("richedit", n, async () => { await Place(host, rich); End(rich); }, async () => (await AskHost(hostDir)).rich, pipeline, rig, tallies, null);
                foreach (var (browser, variant) in new[] { ("chrome", "textarea"), ("edge", "body"), ("edge", "late") }) {
                    var page = await OpenPage(browser, variant, "Fictional prefix.", accessible: true);
                    slow?.Pin();
                    try {
                        await CardTakes(browser + "-" + variant, n, async () => { for (int i = 0; i < 5 && Native.GetForegroundWindow() != page.Window; i++) { Front(page.Window); await Task.Delay(300); } },
                            () => { string title = Title(page.Window); return Task.FromResult(title.Length > page.Name.Length + 3 ? title[(page.Name.Length + 3)..] : ""); }, pipeline, rig, tallies, browser == "chrome" ? "chrome" : "msedge");
                    } finally { await ClosePage(browser, page); }
                }
            }
            await VsCodeTargets("Fictional prefix.", slow, (label, focus, read) => CardTakes(label, n, focus, read, pipeline, rig, tallies, "Code"));
        } finally { await CleanUp(hostDir, notepad, name, rig); }
        foreach (var t in tallies) {
            Console.WriteLine($"CARDS total {t.Target}: takes={t.Takes} cards={t.Cards} cardsWithWordsOnce={t.CardsWithWords} cardsWithoutWords={t.CardsWithout} noCardButMissing={t.NoCardMissing} statuses=[{string.Join(" | ", t.Statuses.Distinct())}]");
            Check($"W9 {t.Target}: no Copy card where the field shows the finished text once ({t.CardsWithWords} of {t.Takes})", t.CardsWithWords == 0);
            Check($"W9 {t.Target}: every card that showed has a field without the words ({t.CardsWithout} of {t.Cards})", t.CardsWithout == t.Cards);
        }
    }

    /// `n` Off-mode takes into one target: the finished text through DictationPipeline.Deliver (the real History
    /// entry and insertion), then the field read after the app had time to show a late write. `pasteOnly`: every take
    /// two lines (pasted).
    static async Task CardTakes(string label, int n, Func<Task> focus, Func<Task<string>> read, DictationPipeline pipeline,
        (StateStore Store, Whisper Whisper, LocalTextModel Text, LivePreview Preview, Capsule Capsule, System.Windows.Interop.HwndSource Owner, string Directory) rig, List<CardTally> tallies, string? app, bool pasteOnly = false)
    {
        var tally = new CardTally(label); tallies.Add(tally);
        for (int i = 0; i < n; i++) {
            await focus();
            string text = i % 2 == 0 && !pasteOnly ? $"Fictional lantern {label} {i} glows over the harbor." : $"Fictional lantern {label} {i} glows.\nThe second line {i} waits.";
            string before = Flat(await read());
            var target = InsertionTarget.Capture();
            if (app != null && !string.Equals(target.ApplicationName, app, StringComparison.OrdinalIgnoreCase)) { Console.WriteLine($"CARDS {label} {i}: focus was in {target.ApplicationName}, take skipped"); continue; }
            var clock = Stopwatch.StartNew();
            var result = await pipeline.Deliver(new DictationPipeline.Prepared(text, null, TextProcessing.WordCount(text), false), 2, target, rig.Owner.Handle, (_, _) => { }, CancellationToken.None);
            long took = clock.ElapsedMilliseconds;
            await Task.Delay(2500);
            string after = Flat(await read()), words = Flat(text);
            int added = Occurrences(after, words) - Occurrences(before, words);
            bool card = result.Prompt != null;
            tally.Takes++; tally.DeliverMs.Add(took); tally.Statuses.Add(result.Status.Length > 60 ? result.Status[..60] : result.Status);
            if (card) {
                tally.Cards++; if (added == 1) tally.CardsWithWords++; if (added == 0) tally.CardsWithout++;
                if (!target.CanInsert) tally.NotAField++; // focus was on something pFlow cannot type into
                if (result.Status.Contains("clipboard", StringComparison.OrdinalIgnoreCase)) tally.ClipboardCards++;
            }
            else if (added != 1) tally.NoCardMissing++;
            Console.WriteLine($"CARDS {label} {i}: path={(text.Contains('\n') ? "paste" : "type/value")} status=[{result.Status}] card={card} wordsAdded={added} deliverMs={took}");
        }
    }

    sealed record ShownTally(string Target) { public int Takes, Started, StartedAfterLook, StartedLate, VisibleBeforeRelease, InCard, Cards, Read, CardsWithWords, NoCardMissing, Twice; }

    static async Task LiveShown()
    {
        bool part9Notepad = harnessArgs.Contains("--part9-notepad");
        var rig = Rig("live-shown");
        using var slow = Slow(harnessArgs);
        if (slow != null) SpeechWorker.LogicalProcessors = slow.Cpus;
        string directory = rig.Directory, name = "pflow-fictional-shown-" + Guid.NewGuid().ToString("N"), file = Path.Combine(directory, name + ".txt");
        File.WriteAllText(file, "Fictional prefix. ");
        string hostDir = Path.Combine(directory, "pflow-fictional-host-" + Guid.NewGuid().ToString("N")[..8]); hostDirectory = hostDir;
        AutomationElement? notepad = null; var tallies = new List<ShownTally>(); int n = Takes(5);
        string[] audios = ["medium-1.wav", "medium-2.wav", "medium-3.wav", "medium-4.wav", "medium-5.wav"]; int turn = 0;
        try {
            await rig.Whisper.Prewarm(); slow?.Pin();
            Console.WriteLine($"SHOWN engine '{rig.Whisper.EngineDescription}' slow={(slow == null ? "no" : slow.Cpus + " cpus")} looks={(NoLooks ? "off (0.1.28)" : "on")} takes per target {n}");
            // `read` (VS Code): what the field holds, read where pFlow does not read it, so the take's words are counted there.
            async Task Run(string label, Func<Task> focus, string? app, Func<Task<string>>? read = null)
            {
                var tally = new ShownTally(label); tallies.Add(tally);
                for (int i = 0; i < n; i++) {
                    await focus(); slow?.Pin();
                    string before = read == null ? "" : Flat(await read());
                    var r = await TypeTake($"{label}-{i}", audios[turn++ % audios.Length], rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, app);
                    tally.Takes++;
                    if (r.Typed || r.LateBegin || r.LookBegin) tally.Started++;
                    if (r.LookBegin) tally.StartedAfterLook++;
                    if (r.LateBegin) tally.StartedLate++;
                    if (r.CardWordsMs >= 0) tally.InCard++;
                    bool visible = r.FirstWriteMs >= 0 && r.FirstWriteMs < r.Report.AudioEndMs || r.CardWordsMs >= 0 && r.CardWordsMs < r.Report.AudioEndMs;
                    if (visible) tally.VisibleBeforeRelease++;
                    if (r.Card) tally.Cards++;
                    string landed = "";
                    if (read != null) {
                        await Task.Delay(2500);
                        string words = Flat(r.Final), after = Flat(await read());
                        int added = words.Length == 0 ? 0 : Occurrences(after, words) - Occurrences(before, words);
                        tally.Read++; if (r.Card && added == 1) tally.CardsWithWords++; if (!r.Card && added != 1) tally.NoCardMissing++; if (added > 1) tally.Twice++;
                        landed = $" wordsAdded={added}";
                    }
                    Console.WriteLine($"SHOWN {label}-{i}: typed={r.Typed} look={r.LookBegin} late={r.LateBegin} refused={r.Refused ?? "-"} field=[{r.FieldWhy}] firstWrite={r.FirstWriteMs:F0}ms cardWords={r.CardWordsMs:F0}ms note=[{r.CardNote}] release={r.Report.AudioEndMs:F0}ms visible={visible} stops={string.Join(",", r.Stops)} status=[{r.Status}] card={r.Card}{landed}");
                }
            }
            if (!VsCodeOnly) {
                var start = new ProcessStartInfo("notepad.exe") { UseShellExecute = true }; start.ArgumentList.Add(file); Process.Start(start);
                notepad = await WindowWith(name); var notepadEdit = await Editor(notepad);
                await StartHost(hostDir); var host = await WindowWith(Path.GetFileName(hostDir) + " host");
                var rich = Named(host, "Fictional rich"); var button = Named(host, "Fictional button");
                await Run("notepad", async () => { await Place(notepad, notepadEdit); End(notepadEdit); }, "notepad", () => Task.FromResult(Read(notepadEdit)));
                if (!part9Notepad) {
                await Run("richedit", async () => { await Place(host, rich); End(rich); }, null);
                await Run("button", async () => { await Place(host, button); }, null);
                foreach (var (browser, variant) in new[] { ("chrome", "textarea"), ("edge", "body") }) {
                    var page = await OpenPage(browser, variant, "Fictional prefix.");
                    try { await Run(browser + "-" + variant, async () => { for (int i = 0; i < 5 && Native.GetForegroundWindow() != page.Window; i++) { Front(page.Window); await Task.Delay(300); } }, browser == "chrome" ? "chrome" : "msedge"); }
                    finally { await ClosePage(browser, page); }
                }
            }
            }
            if (!part9Notepad) await VsCodeTargets("Fictional prefix.", slow, (label, focus, read) => Run(label, focus, "Code", read));
        } finally { await CleanUp(hostDir, notepad, name, rig); }
        foreach (var t in tallies)
            Console.WriteLine($"SHOWN total {t.Target}: takes={t.Takes} typingStarted={t.Started} (afterLook={t.StartedAfterLook}, late={t.StartedLate}) inCard={t.InCard} visibleBeforeRelease={t.VisibleBeforeRelease} cards={t.Cards}"
                + (t.Read > 0 ? $" read={t.Read} cardsWithWordsOnce={t.CardsWithWords} noCardButMissing={t.NoCardMissing} wordsTwice={t.Twice}" : ""));
        foreach (var t in tallies) {
            if (part9Notepad) Check("A4 ten Notepad takes typed and landed once", t.Takes == 10 && t.Started == 10 && t.Cards == 0 && t.Read == 10 && t.NoCardMissing == 0 && t.Twice == 0);
            Check($"W10 {t.Target}: live words visible somewhere before the key is released in every take ({t.VisibleBeforeRelease}/{t.Takes})", t.VisibleBeforeRelease == t.Takes);
            if (t.Read > 0) Check($"W9 rule in {t.Target}: the words landed once with no card, or a card and the field without them ({t.CardsWithWords} wrong cards, {t.NoCardMissing} missing, {t.Twice} twice, of {t.Read})", t.CardsWithWords == 0 && t.NoCardMissing == 0 && t.Twice == 0);
        }
    }

    /// After a run, whether it passed or stopped: every step runs, and one that fails is printed, never thrown, so
    /// the run reports its own first error (an error thrown here would replace it). A host never started is skipped.
    static async Task CleanUp(string hostDir, AutomationElement? notepad, string name,
        (StateStore Store, Whisper Whisper, LocalTextModel Text, LivePreview Preview, Capsule Capsule, System.Windows.Interop.HwndSource Owner, string Directory) rig)
    {
        async Task Quietly(string step, Func<Task> work)
        {
            try { await work(); } catch (Exception error) { Console.WriteLine($"CLEANUP {step} failed: {error.GetType().Name} (the run's own result stands)"); }
        }
        await Quietly("host", () => { if (Directory.Exists(hostDir)) QuitHost(hostDir); return Task.CompletedTask; });
        if (notepad != null) await Quietly("notepad tab", () => CloseOurNotepadTab(notepad, name));
        await Quietly("windows", () => { rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); return Task.CompletedTask; });
        await Quietly("speech worker", async () => await rig.Whisper.DisposeAsync());
        await Quietly("folder", async () => { await Task.Delay(500); try { Directory.Delete(rig.Directory, true); } catch (IOException) { } });
    }

    static bool NoLooks => harnessArgs.Contains("--no-looks") || Environment.GetEnvironmentVariable("PFLOW_NO_LOOKS") == "1";
}
