using System.Security.Cryptography;

namespace PFlow.Windows;

/// Drives one take's live-at-cursor session over a single UI-thread TSF connection.
/// Counts confirmed-shown marks, re-checks unconfirmed clears at release, and falls back to preview on any fault.
internal sealed class LiveCursorSession : IDisposable
{
    enum HookClearOutcome { None, Cleared, Leftover }

    readonly ICursorChannel channel;
    readonly LiveCursorState state = new();
    int previousCut;
    InsertionTarget? target;
    bool terminal, firstDraft;
    readonly LiveChannelTracker tracker = new();
    readonly Dictionary<uint, bool> markEmptyBySeq = new();
    readonly object sync = new();
    readonly Action onShowPreview;
    readonly Action<string> onUpdatePreview;
    readonly Action onHidePreview;
    readonly Action<string>? log;
    readonly int clearTimeoutMs;
    readonly int ackTimeoutMs;

    long targetConnectionId;
    uint targetPid;
    long targetWindow;
    uint targetContextId;
    ulong takeToken;
    string lastText = "", lastMark = "";
    int updatesSent;
    int confirmedShownUpdates;
    uint maxConfirmedChars;
    bool usingCursor;
    bool anyClearConfirmed;
    bool leftoverLogged;
    bool hookClearInProgress;
    HookClearOutcome hookClearResult;
    bool disposed;

    Timer? ackTimer;
    ManualResetEventSlim? hookClearWait;
    TaskCompletionSource<bool>? releaseClearWait;

    internal bool UsingCursor { get { lock (sync) return usingCursor; } }
    internal bool IsComposingActive { get { lock (sync) return state.Phase == LiveCursorPhase.Showing && state.HasMarked; } }
    internal LiveCursorPhase Phase { get { lock (sync) return state.Phase; } }
    internal int UpdatesSent { get { lock (sync) return updatesSent; } }
    internal int ConfirmedShownUpdates { get { lock (sync) return confirmedShownUpdates; } }
    internal int MaxMarkBytes { get; private set; }
    internal uint MaxConfirmedChars { get { lock (sync) return maxConfirmedChars; } }
    internal bool LeftoverReported { get { lock (sync) return tracker.LeftoverReported; } }

    internal LiveCursorSession(
        ICursorChannel channel,
        Action onShowPreview,
        Action<string> onUpdatePreview,
        Action onHidePreview,
        int ackTimeoutMs = LiveCursorState.AckTimeoutMs,
        int clearTimeoutMs = LiveCursorState.ClearTimeoutMs,
        Action<string>? log = null)
    {
        this.channel = channel;
        this.onShowPreview = () => { if (target?.PasswordSeen != true) onShowPreview(); };
        this.onUpdatePreview = text => { if (target?.PasswordSeen != true) onUpdatePreview(text); };
        this.onHidePreview = onHidePreview;
        this.log = log;
        this.ackTimeoutMs = ackTimeoutMs;
        this.clearTimeoutMs = clearTimeoutMs;

        channel.FocusReceived += OnFocusReceived;
        channel.AckReceived += OnAckReceived;
        channel.TerminatedReceived += OnTerminatedReceived;
        channel.ClientDisconnected += OnClientDisconnected;
    }

    internal bool BeginTake(LiveCursorStartFacts facts, long connectionId = 0, uint contextId = 0,
        InsertionTarget? destination = null)
    {
        bool allowed = LiveCursorPolicy.CanShowAtCursor(facts) && connectionId != 0 && destination?.Remote != true;
        bool live = facts.LiveEnabled && !facts.IsPassword;
        bool showBackup = false;
        lock (sync) {
            firstDraft = true;
            target = destination;
            if (target != null) target.FocusChannel = channel;
            if (target != null && facts.IsPassword) target.PasswordSeen = true;
            terminal = target != null && target.StartedAt.Key != PasteKey.None;
            // Terminal composition requires a confirmed visible mark and a clean shell probe for this host.
            if (terminal)
                allowed = TerminalText.Draft(live, target!.StartedAt.Qualified, allowed, facts.IsPassword,
                    target.Remote, !facts.StartChecksPassed, target.StartedAt.Key != PasteKey.Manual) == TerminalDraft.Mark;
            targetConnectionId = allowed ? connectionId : 0;
            targetPid = facts.FrontPid;
            targetWindow = facts.FrontWindow;
            targetContextId = contextId;
            lastText = lastMark = "";
            previousCut = 0;
            updatesSent = 0;
            confirmedShownUpdates = 0;
            MaxMarkBytes = 0;
            maxConfirmedChars = 0;
            anyClearConfirmed = false;
            leftoverLogged = false;
            hookClearInProgress = false;
            hookClearResult = HookClearOutcome.None;
            markEmptyBySeq.Clear();
            takeToken = NextTakeToken();
            tracker.BeginTake(takeToken);

            var actions = state.Handle(LiveCursorEvent.KeyDown(live, allowed));
            if (actions.Contains(LiveCursorAction.SelectSource)) {
                state.Handle(LiveCursorEvent.Attached());
                usingCursor = true;
            } else {
                usingCursor = false;
                showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            }
        }
        if (usingCursor) target?.StartCaretRead();
        if (showBackup) onShowPreview();
        else onHidePreview();
        return usingCursor;
    }

    internal void ApplyUpdate(string text)
    {
        // UI Automation can wait on the editor. Never hold the hook lock during that call.
        if (firstDraft && UsingCursor && text.Length > 0) {
            firstDraft = false;
            if (target?.CanMarkFirstDraft() == false) OnPersonInputInHook(0);
            else target?.RememberCaret();
        }
        bool sendMark, updateBackup;
        long connId = 0;
        uint seq = 0;
        ulong token = 0;

        lock (sync) {
            if (disposed || hookClearInProgress) return;
            lastText = text;
            var shown = terminal ? TerminalText.Mark(text, previousCut) : LiveCursorState.Shown(text, previousCut);
            previousCut = shown.Cut;
            seq = tracker.EnqueueUpdate(shown.Text);
            var actions = state.Handle(LiveCursorEvent.Update(System.Text.Encoding.UTF8.GetByteCount(shown.Text), (int)seq));
            sendMark = actions.Contains(LiveCursorAction.Mark);
            updateBackup = actions.Contains(LiveCursorAction.UpdatePreview);
            connId = targetConnectionId; token = takeToken;
            if (sendMark) {
                lastMark = shown.Text;
                updatesSent++;
                markEmptyBySeq[seq] = shown.Text.Length == 0;
                ArmAckTimerLocked();
            }
        }

        if (sendMark) {
            if (tracker.TryTakePending(out uint latestSeq, out string latestText)) {
                MaxMarkBytes = Math.Max(MaxMarkBytes, System.Text.Encoding.UTF8.GetByteCount(latestText));
                channel.FocusState.Mark(connId, targetContextId, token, latestSeq);
                if (!channel.SendMark(connId, token, latestSeq, latestText))
                    HandleTransportFailure();
            }
        } else if (updateBackup) {
            onUpdatePreview(text);
        }
    }

    /// Synchronous hook-clear before CallNextHookEx; if unconfirmed in time, release checks again (S4).
    internal bool OnPersonInputInHook(int timeoutMs = LiveCursorState.L5ClearHoldMs)
    {
        long connId;
        uint seq;
        ulong token;
        ManualResetEventSlim? waiter;
        string snapshot;

        lock (sync) {
            if (disposed || state.Phase != LiveCursorPhase.Showing || state.AwaitingReleaseClear || hookClearInProgress)
                return false;
            if (!state.HasMarked) {
                state.Handle(LiveCursorEvent.UserKeyOrClick(clearConfirmed: true));
                StopAckTimerLocked();
                snapshot = lastText;
                waiter = null;
                connId = 0; token = 0; seq = 0;
            } else {
                connId = targetConnectionId;
                token = takeToken;
                seq = tracker.NextSequence();
                snapshot = lastText;
                waiter = new ManualResetEventSlim(false);
                hookClearWait = waiter;
                hookClearInProgress = true;
                hookClearResult = HookClearOutcome.None;
                StopAckTimerLocked();
                log?.Invoke("live: stop=hook");
            }
        }

        if (waiter != null) {
            try {
                if (channel.SendClear(connId, token, seq))
                    waiter.Wait(timeoutMs);
            } finally {
                lock (sync) {
                    if (ReferenceEquals(hookClearWait, waiter)) hookClearWait = null;
                    hookClearInProgress = false;
                    if (state.Phase == LiveCursorPhase.Showing) {
                        var ev = hookClearResult switch {
                            HookClearOutcome.Cleared => LiveCursorEvent.UserKeyOrClick(clearConfirmed: true),
                            HookClearOutcome.Leftover => LiveCursorEvent.UserKeyOrClickLeftover(),
                            _ => LiveCursorEvent.UserKeyOrClickUnconfirmed()
                        };
                        var actions = state.Handle(ev);
                        if (actions.Contains(LiveCursorAction.RecordLeftover)) RecordLeftoverLocked();
                    }
                }
                waiter.Dispose();
            }
        }

        onShowPreview();
        if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        return true;
    }

    /// Clears any open or unconfirmed composition before the final paste; leftover delivers once, open timeout triggers refusal 6.
    internal async Task<LiveReleaseClear> ClearBeforePasteAsync(CancellationToken cancel)
    {
        long connId;
        uint seq;
        ulong token;
        TaskCompletionSource<bool> tcs;
        bool acknowledged;
        lock (sync) {
            var actions = state.Handle(LiveCursorEvent.ReleaseReady());
            StopAckTimerLocked();
            if (!actions.Contains(LiveCursorAction.ClearAndWait))
                return new LiveReleaseClear(actions.Contains(LiveCursorAction.RefuseComposing), TakeReleaseLeftoverLocked(), anyClearConfirmed, updatesSent, confirmedShownUpdates);

            acknowledged = tracker.LastAckedSeq == tracker.LastSentSeq;
            connId = targetConnectionId;
            token = takeToken;
            seq = tracker.NextSequence();
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            releaseClearWait = tcs;
        }

        bool confirmed = false;
        if (channel.SendClear(connId, token, seq)) {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeoutCts.CancelAfter(clearTimeoutMs);
            try {
                confirmed = await tcs.Task.WaitAsync(timeoutCts.Token);
            } catch (OperationCanceledException) {
                cancel.ThrowIfCancellationRequested();
                confirmed = false;
            }
        }

        lock (sync) {
            if (ReferenceEquals(releaseClearWait, tcs)) releaseClearWait = null;
            if (confirmed) {
                if (acknowledged && target != null && !tracker.LeftoverReported) target.ClearedDraft = lastMark;
                anyClearConfirmed = true;
                if (tracker.LeftoverReported) state.Handle(LiveCursorEvent.ClearLeftover());
                else state.Handle(LiveCursorEvent.ClearConfirmed());
                return new LiveReleaseClear(false, TakeReleaseLeftoverLocked(), true, updatesSent, confirmedShownUpdates);
            }
            var actions = state.Handle(LiveCursorEvent.ClearTimeout());
            bool refuse = actions.Contains(LiveCursorAction.RefuseComposing);
            return new LiveReleaseClear(refuse, TakeReleaseLeftoverLocked(), anyClearConfirmed && !refuse, updatesSent, confirmedShownUpdates);
        }
    }

    internal void CancelTake(int waitMs = 150)
    {
        long connId = 0;
        uint seq = 0;
        ulong token = 0;
        bool needClear = false;
        ManualResetEventSlim? waiter = null;

        lock (sync) {
            if (disposed) return;
            var actions = state.Handle(LiveCursorEvent.Cancel());
            StopAckTimerLocked();
            releaseClearWait?.TrySetResult(false);
            releaseClearWait = null;
            if (actions.Contains(LiveCursorAction.Clear)) {
                needClear = true;
                connId = targetConnectionId;
                token = takeToken;
                seq = tracker.NextSequence();
                waiter = new ManualResetEventSlim(false);
                hookClearWait = waiter;
            }
        }

        if (needClear && waiter != null) {
            try {
                if (channel.SendClear(connId, token, seq)) waiter.Wait(waitMs);
            } finally {
                lock (sync) { if (ReferenceEquals(hookClearWait, waiter)) hookClearWait = null; }
                waiter.Dispose();
            }
        }
    }

    void HandleTransportFailure()
    {
        bool showBackup = false;
        string snapshot = "";
        lock (sync) {
            if (disposed) return;
            StopAckTimerLocked();
            var actions = state.Handle(LiveCursorEvent.HelperDied());
            if (actions.Contains(LiveCursorAction.RefuseComposing))
                releaseClearWait?.TrySetResult(false);
            hookClearWait?.Set();
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            snapshot = lastText;
            if (showBackup) log?.Invoke("live: stop=disconnect");
        }
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
    }

    void OnFocusReceived(long connId, TextServiceFocusReport report)
    {
        bool needClear = false, showBackup = false;
        long clearConn = 0;
        uint seq = 0;
        ulong token = 0;
        string snapshot = "";

        lock (sync) {
            if (disposed) return;
            if (report.HasFocus && report.IsPassword && target != null) {
                target.PasswordSeen = true;
                onHidePreview();
            }
            if (state.Phase != LiveCursorPhase.Showing || state.AwaitingReleaseClear || hookClearInProgress) return;
            bool sameConn = connId == targetConnectionId;
            bool sameWindow = targetWindow == 0 || report.WindowHandle == 0 || report.WindowHandle == targetWindow;
            bool sameContext = targetContextId == 0 || report.ContextId == 0 || report.ContextId == targetContextId;
            // A thread without keyboard focus cannot stop an active take.
            if (!sameConn && !report.HasFocus) return;
            if (sameConn && report.HasFocus && report.ProcessId == targetPid && sameWindow && sameContext && report.CanCompose && !report.IsPassword) {
                if (targetContextId == 0 && report.ContextId != 0) targetContextId = report.ContextId;
                return;
            }
            var actions = state.Handle(LiveCursorEvent.FocusChanged(clearConfirmed: false));
            StopAckTimerLocked();
            needClear = actions.Contains(LiveCursorAction.Clear);
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            clearConn = targetConnectionId; token = takeToken; seq = tracker.NextSequence();
            snapshot = lastText;
            log?.Invoke($"live: stop=focus sameConn={sameConn} sameWin={sameWindow} sameCtx={sameContext} canComp={report.CanCompose} flags={(uint)report.Flags} ctx={report.ContextId}/{targetContextId}");
        }

        if (needClear) channel.SendClear(clearConn, token, seq);
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
    }

    void OnAckReceived(long connId, TextServiceAck ack)
    {
        bool needClear = false, showBackup = false;
        long clearConn = 0;
        uint clearSeq = 0;
        ulong token = 0;
        string snapshot = "";

        lock (sync) {
            if (disposed || connId != targetConnectionId) return;
            if (!tracker.AcceptAck(ack)) return;
            if (ack.Cleared) {
                anyClearConfirmed = true;
                if (hookClearInProgress) {
                    hookClearResult = ack.Leftover ? HookClearOutcome.Leftover : HookClearOutcome.Cleared;
                    hookClearWait?.Set();
                    return;
                }
                if (!state.AwaitingReleaseClear) {
                    var clearActions = ack.Leftover ? state.Handle(LiveCursorEvent.ClearLeftover()) : state.Handle(LiveCursorEvent.ClearConfirmed());
                    if (clearActions.Contains(LiveCursorAction.RecordLeftover)) RecordLeftoverLocked();
                }
                hookClearWait?.Set();
                releaseClearWait?.TrySetResult(true);
                return;
            }
            bool wasEmpty = TakeMarkEmptyLocked(ack.Sequence);
            if (ack.Ok && ack.Composing && (ack.CharCount > 0 || wasEmpty)) {
                if (ack.CharCount > 0) {
                    confirmedShownUpdates++;
                    if (ack.CharCount > maxConfirmedChars) maxConfirmedChars = ack.CharCount;
                }
                state.Handle(LiveCursorEvent.Ack((int)ack.Sequence));
                if (state.PendingAckSeq == null) StopAckTimerLocked();
                return;
            }
            // S3: a Mark reply without Ok|Composing (or zero chars) counts as not shown -> Stopped + preview.
            var actions = state.Handle(LiveCursorEvent.MarkFailed());
            StopAckTimerLocked();
            needClear = actions.Contains(LiveCursorAction.Clear);
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            clearConn = targetConnectionId; token = takeToken; clearSeq = tracker.NextSequence();
            snapshot = lastText;
            log?.Invoke($"live: stop=markfail flags={(uint)ack.Flags} chars={ack.CharCount}");
        }

        if (needClear) channel.SendClear(clearConn, token, clearSeq);
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
    }

    void OnTerminatedReceived(long connId, TextServiceTerminated term)
    {
        bool showBackup = false;
        string snapshot = "";
        lock (sync) {
            if (disposed || connId != targetConnectionId) return;
            if (!tracker.AcceptTerminated(term)) return;
            anyClearConfirmed = true;
            if (state.AwaitingReleaseClear) {
                releaseClearWait?.TrySetResult(true);
                return;
            }
            if (hookClearInProgress) {
                hookClearResult = term.Leftover ? HookClearOutcome.Leftover : HookClearOutcome.Cleared;
                hookClearWait?.Set();
                return;
            }
            if (hookClearWait != null) {
                hookClearWait.Set();
                return;
            }
            var actions = term.Leftover
                ? state.Handle(state.Phase == LiveCursorPhase.Stopped ? LiveCursorEvent.ClearLeftover() : LiveCursorEvent.LeftoverReported())
                : state.Handle(LiveCursorEvent.AppEndedComposition(clearConfirmed: true));
            if (actions.Contains(LiveCursorAction.RecordLeftover)) RecordLeftoverLocked();
            StopAckTimerLocked();
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            snapshot = lastText;
            log?.Invoke("live: stop=term leftover=" + (term.Leftover ? 1 : 0));
        }
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
    }

    void OnClientDisconnected(long connId)
    {
        lock (sync) {
            if (disposed || connId != targetConnectionId) return;
        }
        HandleTransportFailure();
    }

    void ArmAckTimerLocked()
    {
        ackTimer ??= new Timer(_ => OnAckTimerElapsed(), null, Timeout.Infinite, Timeout.Infinite);
        ackTimer.Change(ackTimeoutMs, Timeout.Infinite);
    }

    void StopAckTimerLocked() => ackTimer?.Change(Timeout.Infinite, Timeout.Infinite);

    void OnAckTimerElapsed()
    {
        bool needClear = false, showBackup = false;
        long connId = 0;
        uint seq = 0;
        ulong token = 0;
        string snapshot = "";

        lock (sync) {
            if (disposed) return;
            var actions = state.Handle(LiveCursorEvent.AckTimeout());
            if (actions.Count == 0) return;
            needClear = actions.Contains(LiveCursorAction.Clear);
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            connId = targetConnectionId; token = takeToken; seq = tracker.NextSequence();
            snapshot = lastText;
            log?.Invoke("live: stop=acktimeout");
        }

        if (needClear) channel.SendClear(connId, token, seq);
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
    }

    void RecordLeftoverLocked()
    {
        if (leftoverLogged || log == null) return;
        leftoverLogged = true;
        log("live: leftover=1");
    }

    bool TakeReleaseLeftoverLocked()
    {
        if (!tracker.LeftoverReported || leftoverLogged) return false;
        RecordLeftoverLocked();
        return true;
    }

    bool TakeMarkEmptyLocked(uint seq)
    {
        bool empty = markEmptyBySeq.TryGetValue(seq, out bool e) && e;
        if (markEmptyBySeq.Count > 0) {
            var stale = markEmptyBySeq.Keys.Where(k => k <= seq).ToArray();
            foreach (uint k in stale) markEmptyBySeq.Remove(k);
        }
        return empty;
    }

    static ulong NextTakeToken()
    {
        Span<byte> bytes = stackalloc byte[8];
        ulong token = 0;
        while (token == 0) {
            RandomNumberGenerator.Fill(bytes);
            token = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        }
        return token;
    }

    public void Dispose()
    {
        lock (sync) {
            if (disposed) return;
            disposed = true;
            ackTimer?.Dispose();
            ackTimer = null;
            releaseClearWait?.TrySetResult(false);
            hookClearWait?.Set();
            tracker.EndTake();
        }
        channel.FocusReceived -= OnFocusReceived;
        channel.AckReceived -= OnAckReceived;
        channel.TerminatedReceived -= OnTerminatedReceived;
        channel.ClientDisconnected -= OnClientDisconnected;
    }
}
