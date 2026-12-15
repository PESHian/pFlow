namespace PFlow.Windows;

/// The whole-recording recognition failed; the message is the one shown to the person.
internal sealed class RecognitionFailure(string message, Exception? inner, bool retryable) : IOException(message, inner)
{
    internal bool Retryable => retryable;
}

// A completed empty answer is evidence against retry, even if another listener crashes.
internal sealed class FinalAttempts
{
    bool attempted, answered;
    internal void Starting() => attempted = true;
    internal bool AllFailed => attempted && !answered;

    internal async Task<(string Text, T Metrics)> Whisper<T>(Func<Task<(string Text, T Metrics)>> request)
    {
        attempted = true;
        var result = await request();
        answered = true;
        if (string.IsNullOrWhiteSpace(result.Text)) throw new IOException("No speech was found. Check the microphone and try again.");
        return result;
    }

    internal void GpuEmpty() => answered = true;

    internal Task<(string Text, double Ms)> ParakeetRequest(Func<Task<(string Text, double Ms)>> request)
    {
        attempted = true;
        return request();
    }

    internal async Task<string?> Parakeet(ParakeetPieces? pieces, long samples, Func<Task<string?>> whole,
        Action<string> log, CancellationToken cancel)
    {
        var text = await ParakeetPieces.FinishRecording(pieces, samples, whole, log, cancel);
        if (text != null) answered = true;
        return text;
    }
}

// The same recognition and dictionary path runs in the app and portable wiring tests.
internal sealed partial class DictationPipeline
{
    internal Action<string, double>? Timing { get; init; }
    async Task<T> Measure<T>(string name, Func<Task<T>> action)
    {
        var clock = Stopwatch.StartNew();
        try { return await action(); } finally { Timing?.Invoke(name, clock.Elapsed.TotalMilliseconds); }
    }
    internal readonly record struct PromptOffer(string Text, string Reason, DeliveryCard Card = DeliveryCard.CopyOnly, PasteKey Terminal = PasteKey.None);
    internal readonly record struct Result(string Status, string? Notice, PromptOffer? Prompt = null);
    internal readonly record struct Prepared(string Text, string? Rtf, int SpokenWords, TemplateTakeOutcome TemplateOutcome = TemplateTakeOutcome.None);
    internal async Task<Prepared> Prepare(string audio, double seconds, string folder, Action<Phase, string?> state, CancellationToken cancel, Func<CancellationToken, Task<string?>>? pieces = null)
    {
        cancel.ThrowIfCancellationRequested();
        state(Phase.Processing, "Transcribing");
        var preferences = snapshot ?? store.Preferences;
        string raw;
        string listener = whisper.SelectedEngine();
        using (var transcription = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
            // The worker reports progress about once a second and SpeechWorker ends one that goes
            // quiet (StallLimit), so a slow processor is never cut off while it is still working.
            // This outer limit only bounds the whole wait: ten times the recording plus two minutes.
            transcription.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(seconds * 10 + 120, 120, 3600)));
            try { raw = await Measure("recognitionMs", () => SpeechListeners.WholeTake(listener, pieces,
                token => {
                    // Checking or loading a listener can fail before its first request.
                    whisper.Finals.Starting();
                    return whisper.Transcribe(audio, preferences.Language, preferences.RecognitionTerms, token);
                }, transcription.Token)); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new RecognitionFailure("Transcription took too long. Try a shorter recording.", null, whisper.Finals.AllFailed); }
            catch (Exception error) when (error is not OperationCanceledException) { cancel.ThrowIfCancellationRequested(); throw new RecognitionFailure(error.Message, error, whisper.Finals.AllFailed); }
        }
        raw = ListenerNotes.Filter(raw, preferences);
        if (raw.Length == 0) throw new RecognitionFailure("No speech was found. Check the microphone and try again.", null, false);
        string engine = listener == SpeechListeners.Parakeet ? whisper.FinishedEngine : listener == SpeechListeners.Base ? "Whisper Base" : "Whisper small";
        InsertionLog.Record(engine.StartsWith("Parakeet", StringComparison.Ordinal) ? "take listener: parakeet" : "take listener: whisper");
        try { return await Shape(raw, folder, state, cancel, engine.StartsWith("Parakeet", StringComparison.Ordinal)); }
        catch (Exception e) when (snapshot != null && e is not OperationCanceledException) {
            cancel.ThrowIfCancellationRequested();
            return new Prepared(raw, null, TextProcessing.WordCount(raw), TemplateTakeOutcome.SavedReadyFailed);
        }
    }
    /// Dictionary, cleanup (the rule-based one: fillers, capitals and spacing), paragraphs and
    /// templates, once, on the whole take's words. The local text model only sorts sentences into a
    /// report template's sections and judges ambiguous dictionary occurrences.
    internal async Task<Prepared> Shape(string raw, string folder, Action<Phase, string?> state, CancellationToken cancel, bool parakeet = false)
    {
        var preferences = snapshot ?? store.Preferences;
        var availability = textModel.Availability(preferences);
        string recognized = USSpelling.Finish(raw, preferences.Language, preferences.DictionaryReplacements.SelectMany(x => new[] { x.Heard, x.Replacement }).Concat(preferences.RecognitionTerms));
        string text = await DictionarySpelling.Resolve(recognized, preferences.DictionaryReplacements,
            availability.Ready ? (source, candidates, token) => textModel.DictionaryChoices(source, candidates, folder, token) : null, cancel, parakeet: parakeet, log: InsertionLog.Record);
        var spoken = TemplateCommand.Parse(text, preferences.Templates);
        if (spoken != null) text = spoken.Text;
        if (preferences.Cleanup) text = TextProcessing.RemoveFillers(text, preferences.DictionaryTerms, preferences.Language);
        if (preferences.Paragraphs) text = TextProcessing.Paragraphs(text);
        var template = spoken?.Template ?? preferences.Templates.FirstOrDefault(x => x.Id == preferences.ActiveTemplateId);
        InsertionLog.Record("take template: " + (spoken != null ? "spoken command" : template != null ? "saved default" : "none"));
        if (string.IsNullOrWhiteSpace(text)) return new Prepared("", null, 0, TemplateTakeOutcome.None);
        bool modelSucceeded = false;
        string? rtf = null;
        if (template != null && template.NeedsAI && TemplateAvailability.CanChoose(template, availability)) {
            state(Phase.Processing, "Formatting");
            using var formatting = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            formatting.CancelAfter(TimeSpan.FromMinutes(3));
            try {
                var report = await Measure("reportMs", () => textModel.Report(text, template, folder, formatting.Token));
                if (report != null) { text = report.Value.Text; rtf = report.Value.Rtf; modelSucceeded = true; }
            } catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
            catch (Exception error) when (error is not OperationCanceledException) { InsertionLog.Record("report formatting failed: " + error.GetType().Name); }
        } else if (template != null && !template.NeedsAI) {
            var formatted = RichText.Render(text, template);
            text = formatted.Text;
            rtf = formatted.Rtf;
        }
        var templateOutcome = TemplateAvailability.Outcome(template, availability, spoken != null, modelSucceeded);
        cancel.ThrowIfCancellationRequested();
        return new Prepared(text, rtf, TextProcessing.WordCount(raw), templateOutcome);
    }
}
