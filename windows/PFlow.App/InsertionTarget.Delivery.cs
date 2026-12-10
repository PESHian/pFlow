using System.Windows.Automation;

namespace PFlow.Windows;

internal readonly record struct DeliveryResult(bool Sent, string Status, DeliveryCard? Card = null, string? PromptReason = null);

internal sealed class SelectionWrite { internal bool Written; }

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

    // No text or caret read, no typed fallback, same guarded paste as an unreadable WeakField.
    internal async Task<string> DeliverStandIn(string text, IntPtr owner, bool keep, CancellationToken cancel, string? rtf = null)
    {
        Validate();
        var lease = Lease(owner, keep);
        bool busy = false;
        IntPtr app = control != IntPtr.Zero ? control : foreground;
        return await Paste(lease, text, rtf, keep, "path=PasteOnly standIn=yes", async () => {
            await Task.Delay(300);
            busy = !Answers(app, ReadBack.AnswerMs);
            if (!busy) await Task.Delay(500);
            return busy ? Pasted + BusyNote : Pasted;
        }, () => busy, () => Answers(app, ClipboardReturn.AskWaitMs), cancel, null, null);
    }
    SelectionWrite? selectionWrite;
    ClipboardLease Lease(IntPtr owner, bool keep) {
        if (!ClipboardPrepared) return new ClipboardLease(owner, !keep);
        var lease = PreparedClipboard; PreparedClipboard = null;
        return lease ?? throw new InvalidOperationException("The clipboard could not be saved. Your text is in History.");
    }
    /// The end of a take with live words in a browser field: pFlow's own words are selected (LiveKeyField,
    /// no keys). The same field, read again now, with that selection, takes the finished text the 0.1.27
    /// way (typed, or pasted with line breaks), checked against what it then shows.
    public async Task<string> InsertOverSelection(string text, OwnedWords own, IntPtr clipboardOwner, bool keepClipboard, CancellationToken cancel, string? rtf = null, SelectionWrite? write = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (standIn && BlindFinish != null) return await BlindFinish(text, clipboardOwner, keepClipboard, cancel);
        var now = Capture();
        if (!SameWindow(now) || !now.runtimeId.SequenceEqual(runtimeId)) throw new InvalidOperationException("Focus changed. Your text is in History.");
        if (now.cut) { now.Log("replace refused: " + FieldRead.CutReason); throw new InvalidOperationException("The field changed. Your text is in History."); }
        if (!now.readable || now.placeholder || now.weak != null || now.length == 0) throw new InvalidOperationException("The field changed. Your text is in History.");
        // Every check of the delivery (Validate, the last one right before the first key) holds the selection to pFlow's own words.
        now.own = own;
        now.selectionWrite = write;
        now.ClipboardPrepared = ClipboardPrepared;
        now.PreparedClipboard = PreparedClipboard;
        PreparedClipboard = null;
        // W3: the field began this take as an empty editor's placeholder or it did not; the words now in it do not change that.
        now.emptyEditor = EmptyEditor; now.emptyEditorRead = true;
        now.Log("over pFlow's selection: field " + InsertionLog.Length(now.before) + ", selection at " + now.start + "+" + now.length
            + (now.start > 0 && char.IsWhiteSpace(now.before[now.start - 1]) ? ", space before" : "") + (char.IsWhiteSpace(now.before[now.start]) ? ", starts with a space" : ""));
        try { return await now.Deliver(text, clipboardOwner, keepClipboard, cancel, rtf); }
        catch (Exception error) when (error is not OperationCanceledException) { now.Log("refused: " + error.Message); throw; }
    }
    async Task<string> Deliver(string text, IntPtr clipboardOwner, bool keepClipboard, CancellationToken cancel, string? rtf)
    {
        if (Win32 || own != null) Validate();
        if (start > before.Length || start + length > before.Length) throw new InvalidOperationException("The text selection could not be checked. Your text is in History.");
        if (EmptyEditor != null) Log("the field began as an empty editor's placeholder");
        string words = text, readBefore = before; string? richWords = rtf;
        var payload = Prepare(State, text, rtf, EmptyEditor);
        text = payload.Text; rtf = payload.Rtf; string expected = payload.Expected;
        // ValuePattern avoids the clipboard for plain Win32 controls that expose it.
        if (rtf == null && !keepClipboard && Win32 && element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && !((ValuePattern)value).Current.IsReadOnly) {
            Log("path=value field " + InsertionLog.Length(before) + " -> expected " + InsertionLog.Length(expected));
            bool applied = ApplyPlainValue(element, (ValuePattern)value, expected, start + text.Length, ValidateFocus);
            Log(applied ? "confirmed" : "not confirmed: field reads " + InsertionLog.Length(Read()));
            if (applied) Landing?.Invoke(true);
            return applied ? "Inserted" : Unmatched(before, Read());
        }
        // Typed keystrokes turn a line break into Enter, which sends the message in chat apps and
        // web forms: only Win32 controls, or text without a line break, are typed. The rest is pasted.
        bool typeable = own != null || TypingSafe(Win32, text);
        if (rtf == null && !keepClipboard && typeable && Win32) return await TypeUnicode(text, expected, cancel);
        ClipboardLease lease;
        try { lease = Lease(clipboardOwner, keepClipboard); }
        catch (InvalidOperationException error) when (!keepClipboard && typeable) {
            // Unsupported clipboard formats never block plain dictation or change the clipboard.
            Log("clipboard not saved (" + error.Message + "); typing instead");
            Validate();
            string fallback = await TypeFallback(text, expected, cancel);
            return fallback == "Inserted" && rtf != null ? PlainOnly : fallback;
        }
        bool busy = false; IntPtr app = control != IntPtr.Zero ? control : foreground;
        return await Paste(lease, text, rtf, keepClipboard, "path=clipboard keep=" + keepClipboard + " rich=" + (rtf != null) + " field " + InsertionLog.Length(before) + " -> expected " + InsertionLog.Length(expected),
            async () => { var (status, late) = await Confirm(expected, ReadBack.PasteMs, pasted: true, beforeText: readBefore); busy = late; return status; }, () => busy, () => Answers(app, ClipboardReturn.AskWaitMs), cancel, !Win32 && own == null ? () => {
                var current = ValidatePaste(); readBefore = current.Text;
                var latest = Prepare(current, words, richWords, EmptyEditor);
                expected = latest.Expected;
                return latest;
            } : null, typeable ? async current => {
                string status = await TypeFallback(current, expected, cancel);
                return status == "Inserted" && richWords != null ? PlainOnly : status;
            } : null);
    }
    async Task<string> TypeFallback(string text, string expected, CancellationToken cancel)
    {
        bool flattened = own != null && !Win32 && !TypingSafe(false, text);
        if (flattened) {
            text = OneLine(text);
            expected = EditorPlaceholder.Seen(State, EmptyEditor).Inserted(text);
        }
        // ReadBack requires a change. Already-finished owned words need no write.
        if (own != null && ReadBack.Shows(before, expected, EmptyEditor != null) != null) {
            Validate(); cancel.ThrowIfCancellationRequested(); Ready(keys: true);
            Landing?.Invoke(true);
            return flattened ? "Inserted. Line breaks arrived as spaces." : "Inserted";
        }
        string status = await TypeUnicode(text, expected, cancel);
        return flattened && status == "Inserted" ? "Inserted. Line breaks arrived as spaces." : status;
    }
    internal readonly record struct Payload(string Text, string? Rtf, string Expected);
    /// The text to write and the field's expected text afterwards (one rule: InsertionSpacing.Prepare; W3: no space next
    /// to an empty editor's placeholder, and then the words are all of the field).
    internal static Payload Prepare(FieldState destination, string text, string? rtf = null, EditorPlaceholder.Start? emptyEditor = null)
    {
        var (padded, paddedRtf, expected) = InsertionSpacing.Prepare(destination, text, rtf, emptyEditor);
        return new(padded, paddedRtf, expected);
    }
    /// The text on one line for a box pFlow cannot see: every run of line
    /// breaks, with the spaces around it, becomes one space.
    internal static string OneLine(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text.Replace("\r\n", "\n").Replace('\r', '\n'), "[ \t]*\n+[ \t]*", " ").Trim();
    internal static bool TypingSafe(bool win32, string text) => win32 || (!text.Contains('\n') && !text.Contains('\r'));
}
