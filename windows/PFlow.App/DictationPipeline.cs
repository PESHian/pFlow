namespace PFlow.Windows;

internal sealed partial class DictationPipeline(StateStore store, Whisper whisper, LocalTextModel textModel)
{
    internal async Task<Result> Run(string audio, double seconds, IInsertionTarget originalTarget, string folder,
        IntPtr owner, Action<Phase, string?> state, CancellationToken cancel, string? liveWords = null,
        CaretSpacing? spacing = null, Func<bool>? triggerKeyDown = null, Func<CancellationToken, Task<string?>>? pieces = null)
    {
        using var capture = ClipboardLease.BeginCapture(store.Preferences.CopyDictationToClipboard || originalTarget is not InsertionTarget);
        Prepared prepared;
        try { prepared = await Prepare(audio, seconds, folder, state, cancel, pieces); }
        catch (RecognitionFailure error) when (LiveTake.Recoverable(liveWords) is { } kept) {
            string status = LiveTake.KeptStatus;
            store.Add(new Transcript(Guid.NewGuid(), kept, DateTimeOffset.Now, seconds, "Windows default microphone", TextProcessing.WordCount(kept),
                originalTarget.ApplicationName, originalTarget.ApplicationId, status));
            state(Phase.Failed, status);
            return new Result(status, status + " " + error.Message, new PromptOffer(kept, status, DeliveryCard.CopyOnly));
        }
        return await Deliver(prepared, seconds, originalTarget, owner, state, cancel, capture, spacing, triggerKeyDown);
    }

    internal async Task<Result> Deliver(Prepared prepared, double seconds, IInsertionTarget originalTarget,
        IntPtr owner, Action<Phase, string?> state, CancellationToken cancel,
        ClipboardCapture<ClipboardLease>? capture = null, CaretSpacing? spacing = null, Func<bool>? triggerKeyDown = null)
    {
        cancel.ThrowIfCancellationRequested();
        var preferences = store.Preferences;
        string text = prepared.Text; string? rtf = prepared.Rtf; bool unavailable = prepared.ReportUnavailable;
        var entry = new Transcript(Guid.NewGuid(), text, DateTimeOffset.Now, seconds, "Windows default microphone", prepared.SpokenWords, originalTarget.ApplicationName, originalTarget.ApplicationId, "Pending insertion");
        var history = Stopwatch.StartNew(); store.Add(entry); Timing?.Invoke("historySaveMs", history.Elapsed.TotalMilliseconds);
        if (string.IsNullOrWhiteSpace(text)) {
            UpdateHistory(entry, "Inserted");
            state(Phase.Inserted, "Inserted");
            return new Result("Inserted", null, null, prepared.TemplateNeedsDownload);
        }
        state(Phase.Inserting, null);
        using var localCapture = capture == null ? ClipboardLease.BeginCapture(preferences.CopyDictationToClipboard || originalTarget is not InsertionTarget) : null;
        using var readyClipboard = originalTarget is InsertionTarget
            ? await ClipboardLease.Ready(owner, preferences.CopyDictationToClipboard, typeable: false, capture ?? localCapture, cancel) : null;
        if (originalTarget is InsertionTarget real) {
            real.ClipboardPrepared = true;
            real.PreparedClipboard = readyClipboard;
        }
        DeliveryResult delivery;
        try {
            delivery = await Measure("insertionMs", () => originalTarget.DeliverTake(text, owner, preferences.CopyDictationToClipboard, spacing ?? new CaretSpacing(), triggerKeyDown ?? (() => false), cancel, rtf));
        } catch (Exception error) when (error is not OperationCanceledException) {
            InsertionLog.Record("insert failed: " + InsertionLog.Reason(error));
            delivery = new DeliveryResult(false, error.Message, DeliveryCard.CopyOnly, error.Message);
        }
        UpdateHistory(entry, delivery.Status);
        state(delivery.Sent ? Phase.Inserted : Phase.Saved, delivery.Status);
        PromptOffer? offer = !delivery.Sent && !string.IsNullOrWhiteSpace(text)
            ? new PromptOffer(text, delivery.PromptReason ?? delivery.Status, delivery.Card ?? DeliveryCard.CopyOnly)
            : null;
        if (offer != null) InsertionLog.Record("card shown: " + InsertionPrompt.Reason(offer.Value.Reason));
        string? notice = !delivery.Sent ? null : unavailable ? "The template did not run. Your words were inserted as plain dictation." : null;
        return new Result(delivery.Status, notice, offer, prepared.TemplateNeedsDownload);
    }

    void UpdateHistory(Transcript entry, string status)
    {
        int index = store.History.FindIndex(x => x.Id == entry.Id);
        if (index >= 0) { store.History[index] = entry with { InsertionStatus = status }; store.Write("history.json", store.History); }
    }
}
