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
    Func<IntPtr, object?, bool?> ReadEditable);

// Kept separate so portable fixtures run the production delivery decision and paste path.
internal sealed partial class InsertionTarget
{
    internal static Action<string, IntPtr>? NotTakenCard { get; set; }
    internal static Action? CloseNotTakenCard { get; set; }

    internal DeliveryFacts ReadPasteFacts(bool keysStillHeld, bool clipboardUnavailable, bool checkComposing = true)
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
        bool composing = checkComposing && SafeRead(() => p.IsComposing(ctrl), false);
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

    public async Task<DeliveryResult> DeliverTake(string text, IntPtr clipboardOwner, bool keepClipboard, CaretSpacing spacing, Func<bool> triggerKeyDown, CancellationToken cancel, string? rtf = null)
    {
        cancel.ThrowIfCancellationRequested();
        var lease = TryTakeLease(clipboardOwner, keepClipboard);
        var preFacts = ReadPasteFacts(keysStillHeld: false, clipboardUnavailable: lease == null, checkComposing: false);
        var preDecision = Delivery.Decide(preFacts);
        if (!preDecision.ShouldSend) {
            lease?.Dispose();
            return FinishRefusal(preDecision, text, clipboardOwner, keepClipboard);
        }

        long frontWindow = preFacts.FrontWindow ?? 0;
        spacing.OnWindowChanged(frontWindow);
        var (readable, emptyEditor) = ReadCaretForSpacing();
        var prepared = InsertionSpacing.PrepareForDelivery(text, rtf, readable, emptyEditor, spacing.State, SpacingFactMode.Watched);
        Log(prepared.LogSummary());

        using var clipboardLifetime = lease!;
        // Step B: offer goes on as soon as the text is ready, before the key wait.
        // Kept copies (Copy dictation on) are written up front, whole and unpadded, never lazily.
        try {
            if (keepClipboard)
                lease!.Put(prepared.Text, prepared.Rtf);
            else
                lease!.PutDelayed(
                    prepared.Text, prepared.Rtf, processId,
                    showNotTakenCard: () => NotTakenCard?.Invoke(text, foreground),
                    closeNotTakenCard: () => CloseNotTakenCard?.Invoke());
        } catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) {
            Log("refused: clipboard put failed (" + error.Message + ")");
            return new DeliveryResult(false, Delivery.ClipboardStatus, DeliveryCard.CopyOnly);
        }
        ClipboardStep?.Invoke("put", lease!.InstalledSequence);

        bool keysStillHeld = await WaitForKeysUp(triggerKeyDown, cancel);
        var facts = ReadPasteFacts(keysStillHeld, clipboardUnavailable: false);
        var decision = Delivery.Decide(facts);
        if (!decision.ShouldSend) {
            Log("refused: " + decision.Refusal + " (" + decision.Status + ")");
            DeliveryCard card = decision.Card ?? DeliveryCard.CopyOnly;
            if (Delivery.ShouldKeepOnRefusal(decision, keepClipboard)) {
                lease.KeepUnpadded(text);
            } else {
                lease.RestoreWithRule(PutBackRule.StepATimer);
            }
            return new DeliveryResult(false, decision.Status!, card);
        }

        frontWindow = facts.FrontWindow ?? frontWindow;
        return await PasteOnce(lease, text, prepared.Text, keepClipboard, spacing, frontWindow, cancel);
    }

    DeliveryResult FinishRefusal(DeliveryDecision decision, string text, IntPtr clipboardOwner, bool keepClipboard)
    {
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

    async Task<DeliveryResult> PasteOnce(ClipboardLease lease, string unpadded, string padded, bool keepClipboard, CaretSpacing spacing, long frontWindow, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        // Step B: set "key sent" before sending the paste key.
        lease.MarkKeySent(Environment.TickCount64);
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
        PutBackRule earlyRule = PutBackRule.None;
        bool EarlyRestoreReady()
        {
            if (keepClipboard || !lease.IsLazy) return false;
            var step = lease.StepLazy(Environment.TickCount64);
            if (!step.RestoreNow) return false;
            earlyRule = step.Rule;
            return true;
        }

        try {
            await WaitAfterPaste(app, isBusy => busy = isBusy, EarlyRestoreReady);
            Log("pasted" + (busy ? " (app busy; deferred restore)" : ""));
            return new DeliveryResult(true, "Inserted");
        } finally {
            ClipboardStep?.Invoke("restore", lease.InstalledSequence);
            if (keepClipboard) {
                if (padded != unpadded) lease.KeepUnpadded(unpadded);
                else lease.Keep();
                Log("clipboard put-back: rule=kept");
            } else if (earlyRule != PutBackRule.None) {
                await RestoreNow(lease, earlyRule);
            } else if (busy) {
                lease.Defer(() => Answers(app, ClipboardReturn.AskWaitMs));
            } else if (lease.IsLazy) {
                lease.MarkStepAReady();
                var step = lease.StepLazy(Environment.TickCount64);
                if (step.RestoreNow) await RestoreNow(lease, step.Rule);
                // Otherwise no read has arrived yet: leave lease in Pending so 5 s card / later read / 30 s put-back run cleanly.
            } else {
                await RestoreNow(lease, PutBackRule.StepATimer);
            }
        }
    }

    static async Task RestoreNow(ClipboardLease lease, PutBackRule rule)
    {
        bool restored = lease.RestoreWithRule(rule);
        for (int i = 0; !restored && i < 10; i++) {
            await Task.Delay(50);
            restored = lease.RestoreWithRule(rule);
        }
        ClipboardStep?.Invoke("restored", lease.InstalledSequence);
    }
}
