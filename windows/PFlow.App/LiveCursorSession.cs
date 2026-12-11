using System.Security.Cryptography;

namespace PFlow.Windows;

/// Drives one take's live-at-cursor session over the TSF pipe channel.
/// Keeps preview hidden while composing; any interruption or fault falls back to preview.
internal sealed class LiveCursorSession : IDisposable
{
    readonly ILiveTextChannel channel;
    readonly LiveCursorState state;
    readonly LiveChannelTracker tracker = new();
    readonly object sync = new();
    readonly Action onShowPreview;
    readonly Action<string> onUpdatePreview;
    readonly Action onHidePreview;
    readonly int clearTimeoutMs;
    readonly int ackTimeoutMs;

    uint targetPid;
    long targetWindow;
    ulong takeToken;
    string lastText = "";
    int updatesSent;
    bool usingCursor;
    bool disposed;

    Timer? ackTimer;
    ManualResetEventSlim? hookClearWait;
    TaskCompletionSource<bool>? releaseClearWait;

    internal bool UsingCursor { get { lock (sync) return usingCursor; } }
    internal bool IsComposingActive { get { lock (sync) return state.Phase == LiveCursorPhase.Showing && state.HasMarked; } }
    internal LiveCursorPhase Phase { get { lock (sync) return state.Phase; } }
    internal int UpdatesSent { get { lock (sync) return updatesSent; } }
    internal bool LeftoverReported { get { lock (sync) return tracker.LeftoverReported; } }

    internal LiveCursorSession(
        ILiveTextChannel channel,
        Action onShowPreview,
        Action<string> onUpdatePreview,
        Action onHidePreview,
        int maxBytes = int.MaxValue,
        int ackTimeoutMs = LiveCursorState.AckTimeoutMs,
        int clearTimeoutMs = LiveCursorState.ClearTimeoutMs)
    {
        this.channel = channel;
        this.onShowPreview = onShowPreview;
        this.onUpdatePreview = onUpdatePreview;
        this.onHidePreview = onHidePreview;
        this.ackTimeoutMs = ackTimeoutMs;
        this.clearTimeoutMs = clearTimeoutMs;
        state = new LiveCursorState(maxBytes);

        channel.FocusReceived += OnFocusReceived;
        channel.AckReceived += OnAckReceived;
        channel.TerminatedReceived += OnTerminatedReceived;
        channel.ClientDisconnected += OnClientDisconnected;
    }

    internal bool BeginTake(LiveCursorStartFacts facts)
    {
        bool allowed = LiveCursorPolicy.CanShowAtCursor(facts);
        bool showBackup = false;
        lock (sync) {
            targetPid = facts.FrontPid;
            targetWindow = facts.FrontWindow;
            lastText = "";
            updatesSent = 0;
            takeToken = NextTakeToken();
            tracker.BeginTake(takeToken);

            var actions = state.Handle(LiveCursorEvent.KeyDown(facts.LiveEnabled, allowed));
            if (actions.Contains(LiveCursorAction.SelectSource)) {
                // Speech-category TIP is already attached in-process; enter Showing immediately.
                state.Handle(LiveCursorEvent.Attached());
                usingCursor = true;
            } else {
                usingCursor = false;
                showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            }
        }
        if (showBackup) onShowPreview();
        else onHidePreview();
        return usingCursor;
    }

    internal void ApplyUpdate(string text)
    {
        bool sendMark = false, sendClear = false, showBackup = false, updateBackup = false;
        uint seq = 0, pid = 0;
        ulong token = 0;
        int utf8Bytes = System.Text.Encoding.UTF8.GetByteCount(text);

        lock (sync) {
            if (disposed) return;
            lastText = text;
            if (state.Phase == LiveCursorPhase.Showing && utf8Bytes > TextServiceProtocol.MaxMarkUtf8Bytes) {
                // Frame cap guard: fall back cleanly to backup preview.
                var fallback = state.Handle(LiveCursorEvent.AckTimeout());
                sendClear = fallback.Contains(LiveCursorAction.Clear);
                showBackup = fallback.Contains(LiveCursorAction.ShowPreview);
                seq = tracker.NextSequence();
                pid = targetPid; token = takeToken;
                StopAckTimerLocked();
            } else {
                seq = tracker.EnqueueUpdate(text);
                var actions = state.Handle(LiveCursorEvent.Update(utf8Bytes, (int)seq));
                sendMark = actions.Contains(LiveCursorAction.Mark);
                sendClear = actions.Contains(LiveCursorAction.Clear);
                showBackup = actions.Contains(LiveCursorAction.ShowPreview);
                updateBackup = actions.Contains(LiveCursorAction.UpdatePreview);
                pid = targetPid; token = takeToken;
                if (sendMark) {
                    updatesSent++;
                    ArmAckTimerLocked();
                } else if (sendClear) {
                    StopAckTimerLocked();
                }
            }
        }

        if (sendMark) {
            if (tracker.TryTakePending(out uint latestSeq, out string latestText)) {
                if (!channel.SendMark(pid, token, latestSeq, latestText))
                    HandleTransportFailure();
            }
        } else if (sendClear) {
            channel.SendClear(pid, token, seq);
        }
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(text)) onUpdatePreview(text);
        } else if (updateBackup) {
            onUpdatePreview(text);
        }
    }

    /// Synchronous hook-clear before CallNextHookEx so a mid-take key or click acts on a clean field.
    internal bool OnPersonInputInHook(int timeoutMs = 150)
    {
        uint pid, seq;
        ulong token;
        ManualResetEventSlim waiter;
        string snapshot;

        lock (sync) {
            if (disposed || state.Phase != LiveCursorPhase.Showing || state.AwaitingReleaseClear)
                return false;
            if (!state.HasMarked) {
                state.Handle(LiveCursorEvent.UserKeyOrClick());
                StopAckTimerLocked();
                snapshot = lastText;
                waiter = null!;
                pid = 0; token = 0; seq = 0;
            } else {
                pid = targetPid;
                token = takeToken;
                seq = tracker.NextSequence();
                snapshot = lastText;
                waiter = new ManualResetEventSlim(false);
                hookClearWait = waiter;
                state.Handle(LiveCursorEvent.UserKeyOrClick());
                StopAckTimerLocked();
            }
        }

        if (waiter != null) {
            try {
                if (channel.SendClear(pid, token, seq))
                    waiter.Wait(timeoutMs);
            } finally {
                lock (sync) {
                    if (ReferenceEquals(hookClearWait, waiter)) hookClearWait = null;
                }
                waiter.Dispose();
            }
        }

        onShowPreview();
        if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        return true;
    }

    /// Clears any open composition before the final paste; missing confirmation triggers refusal 6.
    internal async Task<LiveReleaseClear> ClearBeforePasteAsync(CancellationToken cancel)
    {
        uint pid, seq;
        ulong token;
        TaskCompletionSource<bool> tcs;
        lock (sync) {
            var actions = state.Handle(LiveCursorEvent.ReleaseReady());
            StopAckTimerLocked();
            if (!actions.Contains(LiveCursorAction.ClearAndWait))
                return new LiveReleaseClear(actions.Contains(LiveCursorAction.RefuseComposing), tracker.LeftoverReported, false, updatesSent);

            pid = targetPid;
            token = takeToken;
            seq = tracker.NextSequence();
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            releaseClearWait = tcs;
        }

        bool confirmed = false;
        if (channel.SendClear(pid, token, seq)) {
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
                state.Handle(LiveCursorEvent.ClearConfirmed());
                return new LiveReleaseClear(false, tracker.LeftoverReported, true, updatesSent);
            }
            var actions = state.Handle(LiveCursorEvent.ClearTimeout());
            bool refuse = actions.Contains(LiveCursorAction.RefuseComposing);
            return new LiveReleaseClear(refuse, tracker.LeftoverReported, false, updatesSent);
        }
    }

    internal void CancelTake(int waitMs = 150)
    {
        uint pid = 0, seq = 0;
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
                pid = targetPid;
                token = takeToken;
                seq = tracker.NextSequence();
                waiter = new ManualResetEventSlim(false);
                hookClearWait = waiter;
            }
        }

        if (needClear && waiter != null) {
            try {
                if (channel.SendClear(pid, token, seq)) waiter.Wait(waitMs);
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
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            snapshot = lastText;
        }
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
    }

    void OnFocusReceived(uint pid, TextServiceFocusReport report)
    {
        bool needClear = false, showBackup = false;
        uint clearPid = 0, seq = 0;
        ulong token = 0;
        string snapshot = "";

        lock (sync) {
            if (disposed || state.Phase != LiveCursorPhase.Showing || state.AwaitingReleaseClear) return;
            bool sameApp = pid == targetPid && (targetWindow == 0 || report.WindowHandle == 0 || report.WindowHandle == targetWindow);
            if (sameApp && report.CanCompose) return;
            var actions = state.Handle(LiveCursorEvent.FocusChanged());
            StopAckTimerLocked();
            needClear = actions.Contains(LiveCursorAction.Clear);
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            clearPid = targetPid; token = takeToken; seq = tracker.NextSequence();
            snapshot = lastText;
        }

        if (needClear) channel.SendClear(clearPid, token, seq);
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
    }

    void OnAckReceived(uint pid, TextServiceAck ack)
    {
        lock (sync) {
            if (disposed || pid != targetPid) return;
            if (!tracker.AcceptAck(ack)) return;
            state.Handle(LiveCursorEvent.Ack((int)ack.Sequence));
            if (state.PendingAckSeq == null) StopAckTimerLocked();
            if (ack.Cleared) {
                if (!state.AwaitingReleaseClear) state.Handle(LiveCursorEvent.ClearConfirmed());
                hookClearWait?.Set();
                releaseClearWait?.TrySetResult(true);
            }
        }
    }

    void OnTerminatedReceived(uint pid, TextServiceTerminated term)
    {
        bool showBackup = false;
        string snapshot = "";
        lock (sync) {
            if (disposed || pid != targetPid) return;
            if (!tracker.AcceptTerminated(term)) return;
            if (state.AwaitingReleaseClear) {
                releaseClearWait?.TrySetResult(true);
                return;
            }
            if (hookClearWait != null) {
                hookClearWait.Set();
                return;
            }
            var actions = state.Handle(LiveCursorEvent.AppEndedComposition());
            StopAckTimerLocked();
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            snapshot = lastText;
        }
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
    }

    void OnClientDisconnected(uint pid)
    {
        lock (sync) {
            if (disposed || pid != targetPid) return;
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
        uint pid = 0, seq = 0;
        ulong token = 0;
        string snapshot = "";

        lock (sync) {
            if (disposed) return;
            var actions = state.Handle(LiveCursorEvent.AckTimeout());
            if (actions.Count == 0) return;
            needClear = actions.Contains(LiveCursorAction.Clear);
            showBackup = actions.Contains(LiveCursorAction.ShowPreview);
            pid = targetPid; token = takeToken; seq = tracker.NextSequence();
            snapshot = lastText;
        }

        if (needClear) channel.SendClear(pid, token, seq);
        if (showBackup) {
            onShowPreview();
            if (!string.IsNullOrEmpty(snapshot)) onUpdatePreview(snapshot);
        }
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
