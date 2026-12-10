namespace PFlow.Windows;

/// The whole-recording recognition failed; the message is the one shown to the person.
internal sealed class RecognitionFailure(string message, Exception? inner) : IOException(message, inner);

// The same recognition and dictionary path runs in the app and portable wiring tests.
internal sealed partial class DictationPipeline
{
    internal Action<string, double>? Timing { get; init; }
    async Task<T> Measure<T>(string name, Func<Task<T>> action)
    {
        var clock = Stopwatch.StartNew();
        try { return await action(); } finally { Timing?.Invoke(name, clock.Elapsed.TotalMilliseconds); }
    }
    internal const string CopyFailed = "Inserted, but it could not be copied to the clipboard. Copy it from History.";
    /// `Prompt` carries the words for pFlow's "couldn't type this" card, with the
    /// reason line, whenever the words did not go into the app (one rule: InsertionPrompt.Offer).
    internal readonly record struct Result(string Status, string? Notice, (string Text, string Reason)? Prompt = null, bool TemplateNeedsDownload = false);
    internal readonly record struct Prepared(string Text, string? Rtf, int SpokenWords, bool ReportUnavailable, bool TemplateNeedsDownload = false);
    internal async Task<Prepared> Prepare(string audio, double seconds, string folder, Action<Phase, string?> state, CancellationToken cancel, Func<CancellationToken, Task<string?>>? pieces = null)
    {
        state(Phase.Processing, "Transcribing");
        string raw;
        string listener = whisper.SelectedEngine();
        using (var transcription = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
            // The worker reports progress about once a second and SpeechWorker ends one that goes
            // quiet (StallLimit), so a slow processor is never cut off while it is still working.
            // This outer limit only bounds the whole wait: ten times the recording plus two minutes.
            transcription.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(seconds * 10 + 120, 120, 3600)));
            try { raw = await Measure("recognitionMs", () => SpeechListeners.WholeTake(listener, pieces,
                token => whisper.Transcribe(audio, store.Preferences.Language, store.Preferences.RecognitionTerms, token), transcription.Token)); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new RecognitionFailure("Transcription took too long. Try a shorter recording.", null); }
            catch (Exception error) when (error is not OperationCanceledException) { throw new RecognitionFailure(error.Message, error); }
        }
        string engine = listener == SpeechListeners.Parakeet ? whisper.FinishedEngine : "Whisper small";
        InsertionLog.Record(engine.StartsWith("Parakeet", StringComparison.Ordinal) ? "take listener: parakeet" : "take listener: whisper");
        return await Shape(raw, folder, state, cancel, engine.StartsWith("Parakeet", StringComparison.Ordinal));
    }
    /// Dictionary, cleanup (the rule-based one: fillers, capitals and spacing), paragraphs and
    /// templates, once, on the whole take's words. The local text model only sorts sentences into a
    /// report template's sections and judges ambiguous dictionary occurrences.
    internal async Task<Prepared> Shape(string raw, string folder, Action<Phase, string?> state, CancellationToken cancel, bool parakeet = false)
    {
        var preferences = store.Preferences;
        bool localReady = preferences.UseLocalAI && textModel.FilesPresent;
        string recognized = USSpelling.Finish(raw, preferences.Language, preferences.DictionaryReplacements.SelectMany(x => new[] { x.Heard, x.Replacement }).Concat(preferences.RecognitionTerms));
        string text = await DictionarySpelling.Resolve(recognized, preferences.DictionaryReplacements,
            localReady ? (source, candidates, token) => textModel.DictionaryChoices(source, candidates, folder, token) : null, cancel, parakeet: parakeet, log: InsertionLog.Record);
        var spoken = TemplateCommand.Parse(text, preferences.Templates);
        if (spoken != null) text = spoken.Text;
        if (preferences.Cleanup) text = TextProcessing.RemoveFillers(text, preferences.DictionaryTerms, preferences.Language);
        if (preferences.Paragraphs) text = TextProcessing.Paragraphs(text);
        var template = spoken?.Template ?? preferences.Templates.FirstOrDefault(x => x.Id == preferences.ActiveTemplateId);
        InsertionLog.Record("take template: " + (spoken != null ? "spoken command" : template != null ? "saved default" : "none"));
        bool needsDownload = template?.NeedsAI == true && !textModel.FilesPresent;
        if (string.IsNullOrWhiteSpace(text)) return new Prepared("", null, 0, false, needsDownload);
        bool unavailable = template?.NeedsAI == true;
        string? rtf = null;
        if (template != null && localReady && template.NeedsAI) {
            state(Phase.Processing, "Formatting");
            using var formatting = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            formatting.CancelAfter(TimeSpan.FromMinutes(3));
            try {
                var report = await Measure("reportMs", () => textModel.Report(text, template, folder, formatting.Token));
                if (report != null) { text = report.Value.Text; rtf = report.Value.Rtf; unavailable = false; }
            } catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
            catch (Exception error) when (error is not OperationCanceledException) { InsertionLog.Record("report formatting failed: " + error.GetType().Name); }
        }
        else if (template != null && !template.NeedsAI) { var formatted = RichText.Render(text, template); text = formatted.Text; rtf = formatted.Rtf; }
        cancel.ThrowIfCancellationRequested();
        return new Prepared(text, rtf, TextProcessing.WordCount(raw), unavailable, needsDownload);
    }
}
