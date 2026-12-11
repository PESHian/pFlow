namespace PFlow.Windows;

internal readonly record struct DeliveryResult(bool Sent, string Status, DeliveryCard? Card = null);

internal sealed record PasteProbes(
    Func<IntPtr> GetForegroundWindow,
    Func<IntPtr, uint> GetWindowProcessId,
    Func<IntPtr, IntPtr> FocusedControl,
    Func<object?> FocusedElement,
    Func<object?, bool> IsUiaPassword,
    Func<IntPtr, bool> IsStylePassword,
    Func<IntPtr, IntPtr, bool> IsMsaaPassword,
    Func<IntPtr, string> ClassName,
    Func<uint, string> ProcessName,
    Func<object?, string?> FocusedClassName,
    Func<uint, bool> TargetAboveUs,
    Func<IntPtr, bool> IsComposing,
    Func<IntPtr, bool> MenuOpen,
    Func<IntPtr, object?, bool?> ReadEditable,
    Func<IntPtr, bool>? IsNonTextEditComposing = null);

// Kept separate so portable fixtures run the production delivery decision and paste path.
internal sealed partial class InsertionTarget
{
    internal DeliveryFacts ReadPasteFacts(bool keysStillHeld, bool clipboardUnavailable, bool forceComposing = false, bool ownCompositionCleared = false)
    {
        var p = Probes;
        IntPtr front = p.GetForegroundWindow();
        uint frontPid = p.GetWindowProcessId(front);
        IntPtr ctrl = SafeRead(() => p.FocusedControl(front), IntPtr.Zero);
        object? focused = SafeRead<object?>(() => p.FocusedElement(), null);
        bool password = SafeRead(() => p.IsUiaPassword(focused), false)
            || SafeRead(() => p.IsStylePassword(ctrl), false)
            || SafeRead(() => p.IsMsaaPassword(front, ctrl), false);
        string? noType = SafeRead(() => NoTypePlaces.Refusal(
            p.ClassName(front),
            p.ClassName(ctrl),
            p.ProcessName(frontPid),
            SafeRead<string?>(() => p.FocusedClassName(focused), null)), null);
        bool elevated = p.TargetAboveUs(frontPid);
        bool composing = forceComposing || SafeRead(() =>
            ownCompositionCleared && p.IsNonTextEditComposing != null
                ? p.IsNonTextEditComposing(ctrl)
                : p.IsComposing(ctrl), false);
        bool menuOpen = SafeRead(() => p.MenuOpen(front), false);
        bool? editable = SafeRead(() => p.ReadEditable(ctrl, focused), null);
        return new DeliveryFacts(
            KeyDownApp: processId,
            KeyDownWindow: foreground != IntPtr.Zero ? foreground.ToInt64() : null,
            FrontApp: frontPid,
            FrontWindow: front != IntPtr.Zero ? front.ToInt64() : null,
            Password: password,
            TerminalOrRemoteReason: noType,
            Elevated: elevated,
            AccessibilityOff: false,
            KeysStillHeld: keysStillHeld,
            ClipboardUnavailable: clipboardUnavailable,
            Composing: composing,
            FieldEditable: editable,
            MenuOpen: menuOpen);
    }

    static T SafeRead<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception error) when (error is not OperationCanceledException) { return fallback; }
    }

    public async Task<DeliveryResult> DeliverTake(string text, IntPtr clipboardOwner, bool keepClipboard, CaretSpacing spacing, Func<bool> triggerKeyDown, CancellationToken cancel, string? rtf = null, Func<CancellationToken, Task<LiveReleaseClear>>? liveClear = null)
    {
        cancel.ThrowIfCancellationRequested();
        bool keysStillHeld = await WaitForKeysUp(triggerKeyDown, cancel);
        bool forceComposing = false;
        bool ownCompositionCleared = false;
        if (liveClear != null) {
            var cleared = await liveClear(cancel);
            if (cleared.Leftover) Log("live: leftover=1");
            forceComposing = cleared.RefuseComposing;
            ownCompositionCleared = cleared.Cleared && !forceComposing;
        }
        var lease = TryTakeLease(clipboardOwner, keepClipboard);
        var facts = ReadPasteFacts(keysStillHeld, clipboardUnavailable: lease == null, forceComposing: forceComposing, ownCompositionCleared: ownCompositionCleared);
        var decision = Delivery.Decide(facts);
        if (!decision.ShouldSend) {
            lease?.Dispose();
            Log("refused: " + decision.Refusal + " (" + decision.Status + ")");
            DeliveryCard card = decision.Card ?? DeliveryCard.CopyOnly;
            if (Delivery.ShouldKeepOnRefusal(decision, keepClipboard)) {
                try { ClipboardLease.KeepCopy(clipboardOwner, text); }
                catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) {
                    card = DeliveryCard.CopyOnly;
                }
            }
            return new DeliveryResult(false, decision.Status!, card);
        }

        long frontWindow = facts.FrontWindow ?? 0;
        spacing.OnWindowChanged(frontWindow);
        var (readable, emptyEditor) = ReadCaretForSpacing();
        var prepared = InsertionSpacing.PrepareForDelivery(text, rtf, readable, emptyEditor, spacing.State, SpacingFactMode.Watched);
        Log(prepared.LogSummary());
        return await PasteOnce(lease!, text, prepared.Text, prepared.Rtf, keepClipboard, spacing, frontWindow, cancel);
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
            return new DeliveryResult(false, Delivery.ClipboardStatus, DeliveryCard.CopyOnly);
        }

        ClipboardStep?.Invoke("put", lease.InstalledSequence);
        cancel.ThrowIfCancellationRequested();
        try {
            lease.DispatchPaste();
        } catch (InvalidOperationException error) {
            if (error.Message.Contains("clipboard changed", StringComparison.OrdinalIgnoreCase)) {
                Log("refused: clipboard changed before paste");
                return new DeliveryResult(false, Delivery.ClipboardStatus, DeliveryCard.CopyOnly);
            }
            Log("refused: SendInput failed (" + error.Message + ")");
            var failed = Delivery.SendFailed(clipboardAvailable: true);
            lease.KeepUnpadded(unpadded);
            return new DeliveryResult(false, failed.Status!, failed.Card);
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
