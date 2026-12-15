global using System.Diagnostics;
global using PFlow.Core;
using PFlow.Windows;

if (args is ["--inventory", var stage, var version, ..]) {
    PackageInventory.Check(stage, Version.Parse(version), args.ElementAtOrDefault(3));
    return;
}
if (args is ["--closing-fixture", var phase]) { await CloseChecks.Fixture(phase); return; }
if (args is ["--closing-processes"]) { await CloseChecks.Processes(); return; }
await CloseChecks.RunChecks();
await TakePowerChecks.Run();
await PFlow.Windows.Program.CheckQuit();
var root = Path.Combine(Path.GetTempPath(), "pflow-pipeline-" + Guid.NewGuid());
try {
    await RecoveryChecks.Run(root);
    await NoteChecks.Run(root);
    await ListenerSession.CheckContract(root);
    await ListenerSession.CheckChoices(root);
    string data = Path.Combine(root, "login");
    string marker = Path.Combine(data, "login-on");
    LoginChoice.Remember(data, root, null);
    if (!Directory.Exists(data) || File.Exists(marker)) throw new Exception("keep Off without a profile");
    LoginChoice.Remember(data, root, "\"" + Path.Combine(root, "pFlow.exe") + "\"");
    if (!File.Exists(marker)) throw new Exception("keep On after uninstall");
    LoginChoice.Remember(data, root, null);
    if (File.Exists(marker)) throw new Exception("clear stale On");
    LoginChoice.Remember(data, root, "other.exe");
    if (File.Exists(marker)) throw new Exception("do not claim another program");
    if (!LoginChoice.Disabled(new byte[] { 3 }) || !LoginChoice.Disabled(new byte[] { 7 }) ||
        LoginChoice.Disabled(new byte[] { 2 }) || LoginChoice.Disabled(null)) throw new Exception("Windows startup override");
    Console.WriteLine("Login choices passed");
    PreviousChecks.Run(Path.Combine(root, "retention"));
    if (args.Contains("--retention-only")) return;
    if (args.Contains("--delivery-only")) { await DeliveryChecks.Run(root); await LiveCursorPipelineChecks.Run(root); return; }
    foreach (bool primary in new[] { true, false }) {
        var store = new StateStore(Path.Combine(root, primary.ToString()));
        store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
        store.Preferences.UseLocalAI = true; store.Preferences.Templates.Clear();
        store.Preferences.DictionaryReplacements = [new() { Heard = "wicks", Replacement = "Wix" }, new() { Heard = "Senten", Replacement = "Sinton" }];
        var whisper = new Whisper { FinishedEngine = primary ? "Parakeet v3" : "Whisper small" };
        var model = new LocalTextModel();
        var pipeline = new DictationPipeline(store, whisper, model);
        int pieces = 0;
        var result = await pipeline.Prepare("fictional.wav", 3, root, (_, _) => {}, default,
            _ => { pieces++; return Task.FromResult<string?>("stale live text"); });
        string expected = primary ? "Candle wicks. Wix login. Sinton." : "Candle Wix. Wix login. Sinton.";
        if (result.Text != expected || whisper.Calls != 1 || pieces != 0 || model.Calls != (primary ? 0 : 1))
            throw new Exception($"Pipeline routing failed: primary={primary}, text={result.Text}, calls={model.Calls}");
    }
    foreach (bool ready in new[] { false, true }) foreach (bool enabled in new[] { false, true }) {
        var store = new StateStore(Path.Combine(root, "template-" + ready + enabled));
        store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false; store.Preferences.UseLocalAI = enabled;
        var model = new LocalTextModel { Ready = ready };
        var pipeline = new DictationPipeline(store, new Whisper(), model);
        var result = await pipeline.Shape("Template notes. Call Sam about the roof.", root, (_, _) => {}, default);
        if (result.Text != (ready && enabled ? "Notes: Call Sam about the roof." : "Call Sam about the roof.")
            || model.ReportCalls != (ready && enabled ? 1 : 0)
            || result.TemplateOutcome != (ready && enabled ? TemplateTakeOutcome.Succeeded : TemplateTakeOutcome.SpokenDidNotRun)) throw new Exception("Template readiness or command routing failed");
        if (!ready && (!store.TakeTemplateDownloadNotice() || new StateStore(store.DirectoryPath).TakeTemplateDownloadNotice())) throw new Exception("Template download notice must be once");
        var empty = await pipeline.Shape("Template notes.", root, (_, _) => {}, default);
        if (empty.Text.Contains("Template", StringComparison.OrdinalIgnoreCase)) throw new Exception("Command-only take leaked command");
    }
    {
        var store = new StateStore(Path.Combine(root, "failed-report"));
        store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
        var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel { FailReport = true });
        var result = await pipeline.Shape("Template notes. Call Sam about the roof.", root, (_, _) => {}, default);
        if (result.Text != "Call Sam about the roof." || result.TemplateOutcome != TemplateTakeOutcome.SpokenDidNotRun) throw new Exception("Failed report lost the take");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        try { await pipeline.Shape("Template notes. Call Sam.", root, (_, _) => {}, canceled.Token); throw new Exception("Canceled report completed"); }
        catch (OperationCanceledException) { }
    }
    await DeliveryChecks.Run(root);
    await LiveCursorPipelineChecks.Run(root);
    int routingChecks = 0;
    foreach (bool updated in new[] { false, true }) {
        var store = new StateStore(Path.Combine(root, "ordinary-" + updated));
        store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
        foreach (string name in new[] { "Notes", "Report", "Email", "Follow-up report", "Notes from site", "Notes about weather" }) store.Preferences.Templates.Add(new() { Name = name });
        store.Preferences.Templates.Add(new() { Name = "Use of force report", VoiceTriggers = ["force"] });
        store.Preferences.Templates.Add(new() { Name = "Sam's notes" });
        store.SavePreferences(); if (updated) store = new StateStore(store.DirectoryPath);
        var model = new LocalTextModel(); var pipeline = new DictationPipeline(store, new Whisper(), model);
        foreach (string source in new[] { "Template up on the wall needs updating.", "Template from Monday is fine.", "Template about the roof is done.", "Template from last week is outdated.", "Template of the month goes to Sam.", "Template up.", "Template general.", "Template general call Sam about the roof.", "Template-general settings apply.", "Template-notes are in the drawer.", "Use General notes. Call Sam about the roof.", "Use force. Call Sam about the roof.", "Template of the month goes to Sam.", "Template's notes are in the drawer.", "Use the notes from Monday to call Sam.", "This is a report on the roof.", "Write this as an email to Sam about the roof.", "Use notes from Tuesday.", "Please format this as a report about rain.", "This is an email from Sam." }) {
            var result = await pipeline.Shape(source, root, (_, detail) => { if (detail == "Formatting") throw new Exception("Unexpected formatting"); }, default);
            if (result.Text != source || result.Rtf != null || result.TemplateOutcome != TemplateTakeOutcome.None || model.ReportCalls != 0 || InsertionLog.Last != "take template: none") throw new Exception("Ordinary narration selected template");
            routingChecks++;
        }
        store.Preferences.ActiveTemplateId = store.Preferences.Templates[0].Id;
        var saved = await pipeline.Shape("Call Sam about the roof.", root, (_, _) => {}, default);
        if (model.ReportCalls != 1 || saved.Rtf == null || InsertionLog.Last != "take template: saved default") throw new Exception("Saved default lost");
        var spoken = await pipeline.Shape("Template General notes. Call Sam about the roof.", root, (_, _) => {}, default);
        if (model.ReportCalls != 2 || InsertionLog.Last != "take template: spoken command") throw new Exception("Spoken choice lost");
        routingChecks += 2;
        store.Preferences.ActiveTemplateId = Guid.NewGuid(); store.SavePreferences(); store = new StateStore(store.DirectoryPath);
        if (store.Preferences.ActiveTemplateId != null) throw new Exception("Stale default not cleared"); routingChecks++;
    }
    Console.WriteLine($"pipeline: {routingChecks} fresh/update ordinary, saved, spoken and stale routing checks PASS");
    Console.WriteLine("pipeline: report failure keeps words and cancellation stays canceled PASS");
    Console.WriteLine("pipeline: spoken template stripped with model missing/off/ready; download notice once PASS");
    Console.WriteLine("pipeline: Parakeet and actual-fallback routing PASS");
} finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

namespace PFlow.Windows {
    // Only external workers and rendering are faked. Prepare, Shape, SpeechListeners
    // and DictionarySpelling above are the exact production implementations.

    internal sealed class Whisper {
        internal string FinishedEngine { get; set; } = "";
        internal ParakeetPieces? BeginPieces(string language, CancellationToken cancel) => null;
        internal string? Audio, Language;
        internal FinalAttempts Finals { get; } = new();
        internal Func<CancellationToken, Task<string>>? Final;
        internal int Calls;
        internal Func<string> SelectedEngine { get; init; } = () => SpeechListeners.Parakeet;
        internal Whisper(string? root = null) { }
        internal bool SmallFailed => false;
        internal bool BaseDamaged { get; set; }
        internal bool LiveModelReady => true;
        internal bool BaseOnly { get; init; }
        internal string? SmallDirectory { get; init; }
        internal string? ParakeetDirectory { get; init; }
        internal static bool FailLoad;
        internal bool Disposed;
        internal Task LoadChoice(CancellationToken token) => FailLoad ? Task.FromException(new IOException()) : Task.CompletedTask;
        internal void Abort() { }
        internal ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
        internal Task<string> Transcribe(string audio, string language, IEnumerable<string> terms, CancellationToken cancel) {
            Calls++; Audio = audio; Language = language; if (Final != null) return Final(cancel); return Task.FromResult("Candle wicks. WIX login. Senten.");
        }
    }
    internal sealed class LocalTextModel {
        internal bool Supported { get; init; } = true;
        internal bool Ready { get; init; } = true;
        internal bool FilesPresent => Supported && Ready;
        internal bool FailAvailability;
        internal TextModelAvailability Availability(Preferences preferences) => FailAvailability ? throw new IOException() : new(Supported, FilesPresent, preferences.UseLocalAI);
        internal int ReportCalls;
        internal bool FailReport { get; set; }
        internal int Calls;
        internal Task<IReadOnlyDictionary<int, string>> DictionaryChoices(string source, IReadOnlyList<DictionarySpelling.Candidate> candidates, string folder, CancellationToken cancel) {
            Calls++; return Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>());
        }
        internal Task<(string Text, string Rtf)?> Report(string text, DictationTemplate template, string folder, CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            ReportCalls++; if (FailReport) throw new IOException("Fictional failed worker"); return Task.FromResult<(string Text, string Rtf)?>(($"Notes: {text}", "fictional RTF"));
        }
    }
    internal static class RichText { internal static (string Text, string Rtf) Render(string text, DictationTemplate template) => (template.Name + "\n" + text, "fictional " + template.Name); }
    internal static class InsertionLog { internal static string? Last; internal static string Length(string value) => value.Length.ToString(); internal static string Reason(Exception error) => error.GetType().Name; internal static void Record(string line) { Last = line; } }
}
