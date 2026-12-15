namespace PFlow.Windows;

internal readonly record struct DeliveryResult(bool Sent, string Status, DeliveryCard? Card = null, PasteKey Terminal = PasteKey.None);

internal enum PasteKey { None, Manual, CtrlV, CtrlShiftV, ShiftInsert, NoHint }

internal readonly record struct TerminalHost(string Kind, PasteKey Key, bool Qualified);

internal static class TerminalPaste
{
    // Qualify a host only after visible composition and a clean shell probe.
    internal static TerminalHost Identify(string window, string control, string app, string? element)
    {
        if (NoTypePlaces.Refusal(window, control, app, element) != NoTypePlaces.Terminal) return default;
        if (window.Equals("CASCADIA_HOSTING_WINDOW_CLASS", StringComparison.OrdinalIgnoreCase)
            || app.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase)) return new("WindowsTerminal", PasteKey.CtrlShiftV, false);
        if (window.Equals("mintty", StringComparison.OrdinalIgnoreCase)
            || app.Equals("mintty", StringComparison.OrdinalIgnoreCase)) return new("mintty", PasteKey.ShiftInsert, false);
        if (element?.Split(' ').Contains("xterm-helper-textarea", StringComparer.OrdinalIgnoreCase) == true)
            return app.ToLowerInvariant() switch {
                "code" => new("Code", PasteKey.CtrlV, false),
                "cursor" => new("Cursor", PasteKey.CtrlV, false),
                "vscodium" => new("VSCodium", PasteKey.CtrlV, false),
                "windsurf" => new("Windsurf", PasteKey.CtrlV, false),
                _ => new("xterm", PasteKey.Manual, false)
            };
        return new(window == "ConsoleWindowClass" ? "console" : "other", PasteKey.Manual, false);
    }

    internal static ushort[] Keys(PasteKey key) => key switch {
        PasteKey.None or PasteKey.CtrlV => [0x11, 0x56],
        PasteKey.CtrlShiftV => [0x11, 0x10, 0x56],
        PasteKey.ShiftInsert => [0x10, 0x2D],
        _ => throw new InvalidOperationException()
    };

    internal static string? Hint(PasteKey key) => key switch {
        PasteKey.Manual => "Use the terminal’s Paste menu when it is safe.",
        PasteKey.None or PasteKey.NoHint => null,
        _ => "Check the prompt first. To paste, press " + (key switch {
            PasteKey.CtrlShiftV => "Ctrl+Shift+V", PasteKey.ShiftInsert => "Shift+Insert", _ => "Ctrl+V"
        }) + "."
    };
}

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
    Func<IntPtr, bool>? IsNonTextEditComposing = null,
    Func<object?, bool>? IsEditor = null);

// Kept separate so portable fixtures run the production delivery decision and paste path.
internal sealed partial class InsertionTarget
{
    internal TerminalHost StartedAt { get; init; }
    TerminalHost firstDraftTerminal;
    internal volatile bool PasswordSeen;
    internal bool Remote { get; init; }

    internal ILiveTextChannel? FocusChannel;
    internal string? ClearedDraft;
    (long Window, uint Process, string Field, int At, int Size, int Hash)? beforeMark;

    internal void RememberCaret()
    {
        if (PasswordSeen || Remote) return;
        var (field, placeholder) = ReadCaretForSpacing(beforeMark: true);
        if (field is not { Length: 0, Secure: false, Element.Length: > 0 }) return;
        var seen = EditorPlaceholder.Seen(field, placeholder);
        beforeMark = (seen.Window, seen.Process, seen.Element, seen.Start, seen.Text.Length, seen.Text.GetHashCode());
    }

    // A matching suffix alone might be the same sentence dictated twice.
    FieldState WithoutClearedDraft(FieldState field)
    {
        if (beforeMark is not { } prior || ClearedDraft is not { Length: > 0 } draft ||
            field.Window != prior.Window || field.Process != prior.Process || field.Element != prior.Field ||
            field.Length != 0 || field.Text.Length != prior.Size + draft.Length ||
            !field.Text.AsSpan(prior.At, draft.Length).SequenceEqual(draft)) return field;
        string original = field.Text.Remove(prior.At, draft.Length);
        if (original.GetHashCode() != prior.Hash) return field;
        Log("spacing: ignored cleared draft");
        return field with { Text = original, Start = prior.At };
    }

    // Browser accessibility ranges can outlive the composition, even across takes.
    bool Composing(PasteProbes p, IntPtr ctrl, IntPtr front, uint pid)
    {
        long start = Environment.TickCount64;
        var hit = SafeRead(() => FocusChannel?.QueryFocus(pid, front.ToInt64()), null);
        if (hit?.Report is { HasFocus: true, ContextId: > 0 } report &&
            report.ReceivedAtMs >= start && report.ProcessId == pid && report.WindowHandle == front.ToInt64() &&
            p.GetForegroundWindow() == front) {
            if (report.OtherComposing) return true;
            if (report.CanCompose && p.IsNonTextEditComposing != null) return p.IsNonTextEditComposing(ctrl);
        }
        return p.IsComposing(ctrl);
    }

    // A cold Code window may expose only a pane until the accessibility tree wakes up.
    internal bool CanMarkFirstDraft()
    {
        if (ApplicationId.ToLowerInvariant() is not ("code" or "cursor" or "vscodium" or "windsurf")) return true;
        var p = Probes;
        return SafeRead(() => {
            if (p.GetForegroundWindow() != foreground) return false;
            var field = p.FocusedElement();
            if (field == null) return false;
            if (p.IsUiaPassword(field)) { PasswordSeen = true; return false; }
            var host = TerminalPaste.Identify("", "", ApplicationId, p.FocusedClassName(field));
            if (host.Key != PasteKey.None) {
                firstDraftTerminal = host;
                Log("terminal=" + host.Kind + " before first mark");
                return host.Qualified;
            }
            return p.IsEditor?.Invoke(field) == true;
        }, false);
    }

    DeliveryFacts ReadPasteFacts(out TerminalHost host, bool keysStillHeld, bool clipboardUnavailable, bool forceComposing = false)
    {
        var p = Probes;
        IntPtr front = p.GetForegroundWindow();
        uint frontPid = p.GetWindowProcessId(front);
        IntPtr ctrl = SafeRead(() => p.FocusedControl(front), IntPtr.Zero);
        object? focused = SafeRead<object?>(() => p.FocusedElement(), null);
        bool password = SafeRead(() => p.IsUiaPassword(focused), false)
            || SafeRead(() => p.IsStylePassword(ctrl), false)
            || SafeRead(() => p.IsMsaaPassword(front, ctrl), false);
        string window = SafeRead(() => p.ClassName(front), "");
        string control = SafeRead(() => p.ClassName(ctrl), "");
        string app = SafeRead(() => p.ProcessName(frontPid), "");
        string? element = SafeRead<string?>(() => p.FocusedClassName(focused), null);
        host = TerminalPaste.Identify(window, control, app, element);
        string? noType = Remote || NoTypePlaces.Refusal(window, control, app, element) == NoTypePlaces.Remote
            ? NoTypePlaces.Remote : null;

        bool elevated = p.TargetAboveUs(frontPid);
        bool composing = forceComposing || SafeRead(() => Composing(p, ctrl, front, frontPid), false);
        bool menuOpen = SafeRead(() => p.MenuOpen(front), false);
        // In a terminal UIA's read-only document is scrollback. Still check the window is enabled.
        var field = host.Key is PasteKey.CtrlShiftV or PasteKey.ShiftInsert ? null : focused;
        bool? editable = SafeRead(() => p.ReadEditable(ctrl, field), null);
        return new DeliveryFacts(
            KeyDownApp: processId,
            KeyDownWindow: foreground != IntPtr.Zero ? foreground.ToInt64() : null,
            FrontApp: frontPid,
            FrontWindow: front != IntPtr.Zero ? front.ToInt64() : null,
            Password: password || PasswordSeen,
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
        LiveReleaseClear cleared = default;
        if (liveClear != null) {
            cleared = await liveClear(cancel);
            forceComposing = cleared.RefuseComposing;
        }
        var lease = TryTakeLease(clipboardOwner, keepClipboard);
        var facts = ReadPasteFacts(out var host, keysStillHeld, clipboardUnavailable: lease == null, forceComposing: forceComposing);
        var decision = Delivery.Decide(facts);
        // In one window (e.g. editor and terminal) the focused field at release decides.
        var origin = firstDraftTerminal.Key == PasteKey.None ? StartedAt : firstDraftTerminal;
        if (origin.Key != PasteKey.None && (decision.Refusal == DeliveryRefusal.FocusChanged || facts.TerminalOrRemoteReason != null))
            host = origin;
        var key = host.Key;
        if (key != PasteKey.None) {
            Log("terminal=" + host.Kind);
            bool safe = TerminalText.CanPaste(key != PasteKey.Manual, facts.Password, facts.TerminalOrRemoteReason != null,
                !decision.ShouldSend, cancel.IsCancellationRequested, cleared);
            if (safe && TerminalText.Payload(text) is { } line)
                return await PasteOnce(lease!, line, line, null, keepClipboard, spacing, facts.FrontWindow ?? 0, cancel, key);

            lease?.Dispose();
            if (keepClipboard && !facts.ClipboardUnavailable
                && TerminalText.Payload(text) is { } copy) {
                try { ClipboardLease.KeepCopy(clipboardOwner, copy); }
                catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { }
            }
            string reason = decision.Refusal switch {
                DeliveryRefusal.Password or DeliveryRefusal.TerminalOrRemote or DeliveryRefusal.ClipboardUnavailable => decision.Status!,
                DeliveryRefusal.KeysBlocked when facts.Elevated => NoTypePlaces.Elevated,
                DeliveryRefusal.FocusChanged => "Focus changed. Your text is in History.",
                _ => NoTypePlaces.Terminal
            };
            Log("terminal refused=" + (decision.Refusal?.ToString() ??
                (!TerminalText.ClearConfirmed(cleared) ? "clear" : key == PasteKey.Manual ? "manual" : "empty")));
            return new(false, reason, DeliveryCard.CopyOnly,
                !TerminalText.ClearConfirmed(cleared) || facts.Password || facts.TerminalOrRemoteReason != null ? PasteKey.NoHint : key);
        }
        if (!decision.ShouldSend) {
            lease?.Dispose();
            Log("refused: " + decision.Refusal + " (" + decision.Status + ")");
            DeliveryCard card = decision.Card ?? DeliveryCard.CopyOnly;
            if (!facts.ClipboardUnavailable && Delivery.ShouldKeepOnRefusal(decision, keepClipboard)) {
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
        if (readable != null)
            readable = WithoutClearedDraft(readable);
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

    async Task<DeliveryResult> PasteOnce(ClipboardLease lease, string unpadded, string padded, string? paddedRtf, bool keepClipboard, CaretSpacing spacing, long frontWindow, CancellationToken cancel, PasteKey key = PasteKey.None)
    {
        using var clipboardLifetime = lease;
        try {
            lease.Put(padded, paddedRtf);
        } catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) {
            Log("refused: clipboard put failed (" + error.GetType().Name + ")");
            return new DeliveryResult(false, Delivery.ClipboardStatus, DeliveryCard.CopyOnly, key);
        }

        ClipboardStep?.Invoke("put", lease.InstalledSequence);
        cancel.ThrowIfCancellationRequested();
        try {
            lease.DispatchPaste(key);
            if (key != PasteKey.None) Log("terminal sent=" + key);
        } catch (InvalidOperationException error) {
            if (error.Message.Contains("clipboard changed", StringComparison.OrdinalIgnoreCase)) {
                Log("refused: clipboard changed before paste");
                return new DeliveryResult(false, Delivery.ClipboardStatus, DeliveryCard.CopyOnly, key);
            }
            Log("refused: SendInput failed (" + error.GetType().Name + ")");
            if (key != PasteKey.None)
                return new(false, "Check whether your words are there before you paste.", DeliveryCard.CopyOnly, PasteKey.NoHint);
            var failed = Delivery.SendFailed(clipboardAvailable: true);
            lease.KeepUnpadded(unpadded);
            return new DeliveryResult(false, failed.Status!, failed.Card);
        }

        ClipboardStep?.Invoke("pasted", lease.InstalledSequence);
        if (key == PasteKey.None) spacing.OnPasted(padded, frontWindow);
        Landing?.Invoke(true);
        bool busy = false;
        IntPtr app = PasteTargetWindow();
        try {
            await WaitAfterPaste(app, isBusy => busy = isBusy);
            Log("pasted" + (busy ? " (app busy; deferred restore)" : ""));
            return new DeliveryResult(true, key == PasteKey.None ? "Inserted" : "Pasted into the app");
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
