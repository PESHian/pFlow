namespace PFlow.Windows;

internal readonly record struct DeliveryResult(bool Sent, string Status, DeliveryCard? Card = null, string? PromptReason = null);

// Kept separate so portable fixtures run the production delivery decision and paste path.
internal sealed partial class InsertionTarget
{
    public async Task<DeliveryResult> DeliverTake(string text, IntPtr clipboardOwner, bool keepClipboard, CaretSpacing spacing, Func<bool> triggerKeyDown, CancellationToken cancel, string? rtf = null)
    {
        cancel.ThrowIfCancellationRequested();
        bool keysStillHeld = await WaitForKeysUp(triggerKeyDown, cancel);
        var lease = TryTakeLease(clipboardOwner, keepClipboard);
        var facts = ReadPasteFacts(keysStillHeld, clipboardUnavailable: lease == null);
        var decision = Delivery.Decide(facts);
        if (!decision.ShouldSend) {
            lease?.Dispose();
            Log("refused: " + decision.Refusal + " (" + decision.Status + ")");
            DeliveryCard card = decision.Card ?? DeliveryCard.CopyOnly;
            string promptReason = decision.PromptReason ?? decision.Status!;
            if (decision.PutWordsOnClipboard) {
                try { ClipboardLease.KeepCopy(clipboardOwner, text); }
                catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) {
                    card = DeliveryCard.CopyOnly;
                    promptReason = decision.Status!;
                }
            }
            return new DeliveryResult(false, decision.Status!, card, promptReason);
        }

        long frontWindow = facts.FrontWindow ?? 0;
        spacing.OnWindowChanged(frontWindow);
        var (readable, emptyEditor) = ReadCaretForSpacing();
        var (paddedText, paddedRtf) = InsertionSpacing.PrepareForDelivery(text, rtf, readable, emptyEditor, spacing.State);
        return await PasteOnce(lease!, text, paddedText, paddedRtf, keepClipboard, spacing, frontWindow, cancel);
    }

    ClipboardLease? TryTakeLease(IntPtr owner, bool keep)
    {
        if (ClipboardPrepared) {
            var prepared = PreparedClipboard;
            PreparedClipboard = null;
            return prepared;
        }
        try { return new ClipboardLease(owner, !keep); }
        catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { return null; }
    }

    async Task<DeliveryResult> PasteOnce(ClipboardLease lease, string unpadded, string padded, string? paddedRtf, bool keepClipboard, CaretSpacing spacing, long frontWindow, CancellationToken cancel)
    {
        using var clipboardLifetime = lease;
        try {
            lease.Put(padded, paddedRtf);
        } catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) {
            Log("refused: clipboard put failed (" + error.Message + ")");
            return new DeliveryResult(false, Delivery.ClipboardStatus, DeliveryCard.CopyOnly, Delivery.ClipboardStatus);
        }

        ClipboardStep?.Invoke("put", lease.InstalledSequence);
        cancel.ThrowIfCancellationRequested();
        try {
            lease.DispatchPaste();
        } catch (InvalidOperationException error) {
            if (error.Message.Contains("clipboard changed", StringComparison.OrdinalIgnoreCase)) {
                Log("refused: clipboard changed before paste");
                return new DeliveryResult(false, Delivery.ClipboardStatus, DeliveryCard.CopyOnly, Delivery.ClipboardStatus);
            }
            Log("refused: SendInput failed (" + error.Message + ")");
            var failed = Delivery.SendFailed(clipboardAvailable: true);
            lease.KeepUnpadded(unpadded);
            return new DeliveryResult(false, failed.Status!, failed.Card, failed.PromptReason);
        }

        ClipboardStep?.Invoke("pasted", lease.InstalledSequence);
        spacing.OnPasted(padded, frontWindow);
        Landing?.Invoke(true);
        bool busy = false;
        IntPtr app = PasteTargetWindow();
        try {
            await WaitAfterPaste(app, isBusy => busy = isBusy);
            Log("pasted" + (busy ? " (app busy; deferred restore)" : ""));
            return new DeliveryResult(true, "Inserted");
        } finally {
            ClipboardStep?.Invoke("restore", lease.InstalledSequence);
            switch (ClipboardReturn.After(keepClipboard, busy)) {
                case ClipboardReturn.Plan.KeepWords:
                    if (padded != unpadded) lease.KeepUnpadded(unpadded);
                    else lease.Keep();
                    break;
                case ClipboardReturn.Plan.WhenAppAnswers:
                    lease.Defer(() => Answers(app, ClipboardReturn.AskWaitMs));
                    break;
                default:
                    bool restored = lease.Restore();
                    for (int i = 0; !restored && i < 10; i++) { await Task.Delay(50); restored = lease.Restore(); }
                    ClipboardStep?.Invoke("restored", lease.InstalledSequence);
                    break;
            }
        }
    }
}
