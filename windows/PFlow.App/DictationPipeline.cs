namespace PFlow.Windows;

// One path for a stopped microphone recording and the native fictional-audio fixture.
internal sealed partial class DictationPipeline(StateStore store, Whisper whisper, LocalTextModel textModel)
{
    internal async Task<Result> Run(string audio, double seconds, IInsertionTarget originalTarget, string folder,
        IntPtr owner, Action<Phase, string?> state, CancellationToken cancel, string? liveWords = null, LiveTyping? typing = null, Func<CancellationToken, Task<string?>>? pieces = null)
    {
        using var capture = ClipboardLease.BeginCapture((store.Preferences.CopyDictationToClipboard && originalTarget is not InsertionTarget { StandIn: true }) || originalTarget is not InsertionTarget || !originalTarget.CanInsert);
        Prepared prepared;
        try { prepared = await Prepare(audio, seconds, folder, state, cancel, pieces); }
        catch (RecognitionFailure error) when (LiveTake.Recoverable(liveWords) is { } kept) {
            // Recognition of the whole take failed after live words appeared: keep them, say so, type nothing more.
            bool typed = typing?.Typed() == true;
            string status = typed ? LiveInlineText.KeptTyped : LiveTake.KeptStatus;
            store.Add(new Transcript(Guid.NewGuid(), kept, DateTimeOffset.Now, seconds, "Windows default microphone", TextProcessing.WordCount(kept),
                originalTarget.ApplicationName, originalTarget.ApplicationId, status));
            state(Phase.Failed, status);
            return new Result(status, status + " " + error.Message, Card(kept, status, typed));
        }
        return await Deliver(prepared, seconds, originalTarget, owner, state, cancel, typing, capture);
    }
    /// Saves one History entry and puts the finished text in once: over the
    /// words typed live when this take typed any, otherwise the normal way.
    internal async Task<Result> Deliver(Prepared prepared, double seconds, IInsertionTarget originalTarget,
        IntPtr owner, Action<Phase, string?> state, CancellationToken cancel, LiveTyping? typing = null, ClipboardCapture<ClipboardLease>? capture = null)
    {
        cancel.ThrowIfCancellationRequested();
        var preferences = store.Preferences;
        string text = prepared.Text; string? rtf = prepared.Rtf; bool unavailable = prepared.ReportUnavailable;
        // A take that ends with no words takes its live words back out.
        if (typing != null && string.IsNullOrWhiteSpace(text)) { typing.Cancel(); typing = null; }
        var entry = new Transcript(Guid.NewGuid(), text, DateTimeOffset.Now, seconds, "Windows default microphone", prepared.SpokenWords, originalTarget.ApplicationName, originalTarget.ApplicationId, originalTarget.CanInsert ? "Pending insertion" : InsertionTarget.SavedToHistory);
        var history = Stopwatch.StartNew(); store.Add(entry); Timing?.Invoke("historySaveMs", history.Elapsed.TotalMilliseconds);
        if (originalTarget.CanInsert) state(Phase.Inserting, null);
        string? result = null; bool kept = false;
        using var localCapture = capture == null ? ClipboardLease.BeginCapture((preferences.CopyDictationToClipboard && originalTarget is not InsertionTarget { StandIn: true }) || originalTarget is not InsertionTarget || !originalTarget.CanInsert) : null;
        using var readyClipboard = originalTarget is InsertionTarget target && target.CanInsert
            ? await ClipboardLease.Ready(owner, preferences.CopyDictationToClipboard && !target.StandIn, (!target.StandIn && (typing?.Typed() == true || target.CanType(text))), capture ?? localCapture, cancel) : null;
        if (originalTarget is InsertionTarget real && real.CanInsert) {
            real.ClipboardPrepared = true; real.PreparedClipboard = readyClipboard;
            if (ClipboardCapture<ClipboardLease>.Choose(preferences.CopyDictationToClipboard && !real.StandIn, readyClipboard != null, (!real.StandIn && (typing?.Typed() == true || real.CanType(text)))) == ClipboardCapture<ClipboardLease>.Landing.Refuse) {
                result = typing?.Typed() == true ? LiveInlineText.LiveLeft : "The clipboard could not be saved. Your text is in History.";
                typing = null;
            }
        }
        if (typing != null) {
            // Plain text replaces the provisional words once; styles cannot be set through a text range.
            var clock = Stopwatch.StartNew(); var (final, stop) = typing.Finalize(text); Timing?.Invoke("insertionMs", clock.Elapsed.TotalMilliseconds);
            if (final == LiveFinal.Applied) {
                InsertionTarget.Landing?.Invoke(true);
                result = rtf != null ? InsertionTarget.PlainOnly : "Inserted";
                // The finished words only, once; the live words never touch the clipboard.
                if (preferences.CopyDictationToClipboard) {
                    try { ClipboardLease.KeepCopy(owner, text); }
                    catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { result = CopyFailed; }
                }
            }
            else if (final == LiveFinal.Kept) { result = LiveInlineText.Kept(stop ?? LiveStop.Uncertain); kept = true; }
            else if (final == LiveFinal.Left) result = LiveInlineText.LiveLeft;
            else if (final == LiveFinal.Replace) {
                // pFlow's own live words are selected: the finished text goes over them through the normal checked path.
                // Without pFlow's own words to hold the selection to, nothing goes over it.
                var write = new SelectionWrite();
                try { result = typing.Selection?.Invoke() is { } own ? await Measure("insertionMs", () => originalTarget.InsertOverSelection(text, own, owner, preferences.CopyDictationToClipboard, cancel, null, write)) : "The field changed. Your text is in History."; }
                catch (Exception error) when (error is not OperationCanceledException) { result = error.Message; InsertionLog.Record("replace failed: " + InsertionLog.Reason(error)); }
                finally {
                    // Only an unwritten selection is still ours. Confirmation and clipboard restore can outlast a person's next selection.
                    bool collapsed = write.Written || (typing.Collapse?.Invoke() ?? true);
                    if (!collapsed) InsertionLog.Record("live typing final: selection could not be ended");
                }
                if (result == "Inserted" && rtf != null) result = InsertionTarget.PlainOnly;
                if (InsertionPrompt.Needed(result, false)) {
                    // Nothing went over the live words: the selection ends without a key, the words stay, the card offers the text.
                    InsertionLog.Record("live typing final: replace refused (" + result + "); live words left");
                    result = LiveInlineText.LiveLeft;
                }
            }
        }
        if (result == null) {
            try { result = await Measure("insertionMs", () => originalTarget.Insert(text, owner, preferences.CopyDictationToClipboard, cancel, rtf)); }
            catch (Exception error) when (error is not OperationCanceledException) { result = error.Message; InsertionLog.Record("insert failed: " + InsertionLog.Reason(error)); }
        } else InsertionLog.Record("live typing final: " + result);
        int index = store.History.FindIndex(x => x.Id == entry.Id);
        if (index >= 0) { store.History[index] = entry with { InsertionStatus = result }; store.Write("history.json", store.History); }
        // Words typed or pasted without a check went in the way a person's typing would: a done take, not a failure.
        bool inserted = result.StartsWith("Inserted", StringComparison.Ordinal) || InsertionTarget.WentInUnchecked(result);
        // A write that went out but could not be read back is nearly always in the field already (web
        // boxes read back late): no balloon and no card for it; the History status says to check.
        bool unconfirmed = result.StartsWith(InsertionTarget.Unconfirmed, StringComparison.Ordinal);
        state(inserted ? Phase.Inserted : kept || unconfirmed || result is InsertionTarget.SavedToHistory or InsertionTarget.Unreachable ? Phase.Saved : Phase.Failed, result);
        // Anything short of a done take is said every time; words that never went in are shown in the card to copy.
        string? notice = !inserted ? unconfirmed ? null : result : unavailable ? "The template did not run. Your words were inserted as plain dictation." : null;
        return new Result(result, notice, unconfirmed ? null : Card(text, result, kept), prepared.TemplateNeedsDownload);
    }
    /// The Copy card for a take, or null (one rule: InsertionPrompt.Offer); when it shows, the log says why (no words).
    static (string Text, string Reason)? Card(string text, string status, bool typedLive)
    {
        var offer = InsertionPrompt.Offer(text, status, typedLive);
        if (offer != null) InsertionLog.Record("card shown: " + InsertionPrompt.Reason(status));
        return offer;
    }
}

/// One take's live typing, as the pipeline sees it at the end of the take.
internal sealed record LiveTyping(Func<string, (LiveFinal Result, LiveStop? Stop)> Finalize, Func<bool> Typed, Func<(LiveCancel Result, LiveStop? Stop)> Cancel, Func<bool>? Collapse = null, Func<OwnedWords?>? Selection = null);
