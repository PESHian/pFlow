namespace PFlow.Core;

public readonly record struct LiveReleaseClear(bool RefuseComposing, bool Leftover, bool Cleared, int UpdatesSent, int ConfirmedShown = 0);

public enum LiveCursorPhase { Off, Showing, Stopped }

public enum LiveCursorAction
{
    SelectSource,
    Mark,
    Clear,
    ClearAndWait,
    RestoreSource,
    ShowPreview,
    UpdatePreview,
    Deliver,
    RefuseComposing,
    CancelTake,
    RecordLeftover
}

public readonly record struct LiveCursorEvent(
    LiveCursorEventKind Kind,
    bool LiveEnabled = false,
    bool Allowed = false,
    int Bytes = 0,
    int Seq = 0,
    bool ClearConfirmedFlag = true)
{
    public static LiveCursorEvent KeyDown(bool liveEnabled, bool allowed) => new(LiveCursorEventKind.KeyDown, LiveEnabled: liveEnabled, Allowed: allowed);
    public static LiveCursorEvent Attached() => new(LiveCursorEventKind.Attached);
    public static LiveCursorEvent AttachTimeout() => new(LiveCursorEventKind.AttachTimeout);
    public static LiveCursorEvent Update(int bytes, int seq) => new(LiveCursorEventKind.Update, Bytes: bytes, Seq: seq);
    public static LiveCursorEvent Ack(int seq) => new(LiveCursorEventKind.Ack, Seq: seq);
    public static LiveCursorEvent MarkFailed() => new(LiveCursorEventKind.MarkFailed);
    public static LiveCursorEvent AckTimeout() => new(LiveCursorEventKind.AckTimeout);
    public static LiveCursorEvent AppEndedComposition(bool clearConfirmed = true) => new(LiveCursorEventKind.AppEndedComposition, ClearConfirmedFlag: clearConfirmed);
    public static LiveCursorEvent FocusChanged(bool clearConfirmed = true) => new(LiveCursorEventKind.FocusChanged, ClearConfirmedFlag: clearConfirmed);
    public static LiveCursorEvent UserKeyOrClick(bool clearConfirmed = true) => new(LiveCursorEventKind.UserKeyOrClick, ClearConfirmedFlag: clearConfirmed);
    public static LiveCursorEvent UserKeyOrClickLeftover() => new(LiveCursorEventKind.UserKeyOrClickLeftover);
    public static LiveCursorEvent UserKeyOrClickUnconfirmed() => new(LiveCursorEventKind.UserKeyOrClickUnconfirmed);
    public static LiveCursorEvent LeftoverReported() => new(LiveCursorEventKind.LeftoverReported);
    public static LiveCursorEvent ClearLeftover() => new(LiveCursorEventKind.ClearLeftover);
    public static LiveCursorEvent HelperDied() => new(LiveCursorEventKind.HelperDied);
    public static LiveCursorEvent ReleaseReady() => new(LiveCursorEventKind.ReleaseReady);
    public static LiveCursorEvent ClearConfirmed() => new(LiveCursorEventKind.ClearConfirmed);
    public static LiveCursorEvent ClearTimeout() => new(LiveCursorEventKind.ClearTimeout);
    public static LiveCursorEvent Cancel() => new(LiveCursorEventKind.Cancel);
}

public enum LiveCursorEventKind
{
    KeyDown,
    Attached,
    AttachTimeout,
    Update,
    Ack,
    MarkFailed,
    AckTimeout,
    AppEndedComposition,
    FocusChanged,
    UserKeyOrClick,
    UserKeyOrClickLeftover,
    UserKeyOrClickUnconfirmed,
    LeftoverReported,
    ClearLeftover,
    HelperDied,
    ReleaseReady,
    ClearConfirmed,
    ClearTimeout,
    Cancel
}

/// Pure per-take L3-L6 live-cursor state machine (forward-only: Off -> Showing -> Stopped).
/// Matches `shared/live-cursor/state-table.json` and Mac `LiveCursorState.swift`.
public sealed class LiveCursorState
{
    public const int AttachTimeoutMs = 1800;
    public const int AckTimeoutMs = 1000;
    public const int ClearTimeoutMs = 500;
    public const int L5ClearHoldMs = 150;
    public const int DefaultMaxBytes = 3500;

    readonly int maxBytes;

    public LiveCursorState(int maxBytes = DefaultMaxBytes) => this.maxBytes = maxBytes;

    public LiveCursorPhase Phase { get; private set; } = LiveCursorPhase.Off;
    public bool Armed { get; private set; }
    public bool HasMarked { get; private set; }
    public int? PendingAckSeq { get; private set; }
    public bool AwaitingReleaseClear { get; private set; }
    public bool UnconfirmedClear { get; private set; }
    public bool StrandedComposition { get; private set; }

    (int Bytes, int Seq)? pendingBeforeAttach;

    void Reset()
    {
        Phase = LiveCursorPhase.Off;
        Armed = false;
        HasMarked = false;
        PendingAckSeq = null;
        AwaitingReleaseClear = false;
        UnconfirmedClear = false;
        StrandedComposition = false;
        pendingBeforeAttach = null;
    }

    public IReadOnlyList<LiveCursorAction> Handle(LiveCursorEvent ev)
    {
        switch (ev.Kind) {
            case LiveCursorEventKind.KeyDown:
                Reset();
                if (!ev.LiveEnabled) return [];
                if (ev.Allowed) {
                    Armed = true;
                    return [LiveCursorAction.SelectSource];
                }
                Phase = LiveCursorPhase.Stopped;
                return [LiveCursorAction.ShowPreview];

            case LiveCursorEventKind.Attached:
                if (Phase != LiveCursorPhase.Off || !Armed) return [];
                Armed = false;
                Phase = LiveCursorPhase.Showing;
                if (pendingBeforeAttach is { } pending) {
                    pendingBeforeAttach = null;
                    if (pending.Bytes > maxBytes) {
                        Phase = LiveCursorPhase.Stopped;
                        return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                    }
                    HasMarked = pending.Bytes > 0;
                    PendingAckSeq = pending.Seq;
                    return [LiveCursorAction.Mark];
                }
                return [];

            case LiveCursorEventKind.AttachTimeout:
                if (Phase != LiveCursorPhase.Off || !Armed) return [];
                Armed = false;
                pendingBeforeAttach = null;
                Phase = LiveCursorPhase.Stopped;
                return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];

            case LiveCursorEventKind.Update:
                switch (Phase) {
                    case LiveCursorPhase.Off:
                        if (Armed && ev.Bytes > 0) pendingBeforeAttach = (ev.Bytes, ev.Seq);
                        return [];
                    case LiveCursorPhase.Showing:
                        if (AwaitingReleaseClear) return [];
                        if (ev.Bytes > maxBytes) {
                            Phase = LiveCursorPhase.Stopped;
                            UnconfirmedClear = HasMarked;
                            HasMarked = false;
                            PendingAckSeq = null;
                            return [LiveCursorAction.Clear, LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                        }
                        HasMarked = ev.Bytes > 0;
                        PendingAckSeq = ev.Seq;
                        return [LiveCursorAction.Mark];
                    default:
                        return [LiveCursorAction.UpdatePreview];
                }

            case LiveCursorEventKind.Ack:
                if (Phase == LiveCursorPhase.Showing && PendingAckSeq is int pendingSeq && ev.Seq >= pendingSeq)
                    PendingAckSeq = null;
                return [];

            case LiveCursorEventKind.MarkFailed:
                if (Phase != LiveCursorPhase.Showing || AwaitingReleaseClear) return [];
                Phase = LiveCursorPhase.Stopped;
                UnconfirmedClear = HasMarked;
                HasMarked = false;
                PendingAckSeq = null;
                return [LiveCursorAction.Clear, LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];

            case LiveCursorEventKind.AckTimeout:
                if (Phase != LiveCursorPhase.Showing || AwaitingReleaseClear || PendingAckSeq == null) return [];
                Phase = LiveCursorPhase.Stopped;
                UnconfirmedClear = HasMarked;
                HasMarked = false;
                PendingAckSeq = null;
                return [LiveCursorAction.Clear, LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];

            case LiveCursorEventKind.AppEndedComposition:
            case LiveCursorEventKind.FocusChanged:
            case LiveCursorEventKind.UserKeyOrClick:
                if (AwaitingReleaseClear) return [];
                if (Phase == LiveCursorPhase.Showing) {
                    Phase = LiveCursorPhase.Stopped;
                    if (!ev.ClearConfirmedFlag) UnconfirmedClear = HasMarked;
                    HasMarked = false;
                    PendingAckSeq = null;
                    return [LiveCursorAction.Clear, LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                if (Phase == LiveCursorPhase.Off && Armed) {
                    Armed = false;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                if (UnconfirmedClear) {
                    UnconfirmedClear = false;
                    StrandedComposition = true;
                }
                return [];

            case LiveCursorEventKind.UserKeyOrClickLeftover:
                if (AwaitingReleaseClear) return [];
                if (Phase == LiveCursorPhase.Showing) {
                    Phase = LiveCursorPhase.Stopped;
                    HasMarked = false;
                    UnconfirmedClear = false;
                    StrandedComposition = false;
                    PendingAckSeq = null;
                    return [LiveCursorAction.RecordLeftover, LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                if (Phase == LiveCursorPhase.Off && Armed) {
                    Armed = false;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                return [];

            case LiveCursorEventKind.UserKeyOrClickUnconfirmed:
                if (AwaitingReleaseClear) return [];
                if (Phase == LiveCursorPhase.Showing) {
                    Phase = LiveCursorPhase.Stopped;
                    UnconfirmedClear = HasMarked;
                    HasMarked = false;
                    PendingAckSeq = null;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                if (Phase == LiveCursorPhase.Off && Armed) {
                    Armed = false;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                return [];

            case LiveCursorEventKind.ClearLeftover:
                if (!AwaitingReleaseClear) {
                    bool wasUnconfirmed = UnconfirmedClear;
                    UnconfirmedClear = false;
                    StrandedComposition = false;
                    return wasUnconfirmed ? [LiveCursorAction.RecordLeftover] : [];
                }
                AwaitingReleaseClear = false;
                UnconfirmedClear = false;
                StrandedComposition = false;
                HasMarked = false;
                PendingAckSeq = null;
                Phase = LiveCursorPhase.Stopped;
                return [LiveCursorAction.RecordLeftover, LiveCursorAction.RestoreSource, LiveCursorAction.Deliver];

            case LiveCursorEventKind.LeftoverReported:
                if (AwaitingReleaseClear) {
                    AwaitingReleaseClear = false;
                    UnconfirmedClear = false;
                    StrandedComposition = false;
                    HasMarked = false;
                    PendingAckSeq = null;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.Deliver];
                }
                if (Phase == LiveCursorPhase.Showing) {
                    Phase = LiveCursorPhase.Stopped;
                    HasMarked = false;
                    UnconfirmedClear = false;
                    StrandedComposition = false;
                    PendingAckSeq = null;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                if (Phase == LiveCursorPhase.Off && Armed) {
                    Armed = false;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                UnconfirmedClear = false;
                StrandedComposition = false;
                return [];

            case LiveCursorEventKind.HelperDied:
                if (AwaitingReleaseClear) {
                    AwaitingReleaseClear = false;
                    UnconfirmedClear = false;
                    HasMarked = false;
                    PendingAckSeq = null;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.RefuseComposing];
                }
                if (Phase == LiveCursorPhase.Showing) {
                    Phase = LiveCursorPhase.Stopped;
                    StrandedComposition = HasMarked;
                    HasMarked = false;
                    PendingAckSeq = null;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                if (Phase == LiveCursorPhase.Off && Armed) {
                    Armed = false;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview];
                }
                if (UnconfirmedClear) {
                    UnconfirmedClear = false;
                    StrandedComposition = true;
                }
                return [];

            case LiveCursorEventKind.ReleaseReady:
                if (Phase == LiveCursorPhase.Showing) {
                    if (HasMarked) {
                        AwaitingReleaseClear = true;
                        return [LiveCursorAction.ClearAndWait];
                    }
                    Phase = LiveCursorPhase.Stopped;
                    PendingAckSeq = null;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.Deliver];
                }
                if (Phase == LiveCursorPhase.Off && Armed) {
                    Armed = false;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.Deliver];
                }
                if (StrandedComposition) {
                    StrandedComposition = false;
                    return [LiveCursorAction.RefuseComposing];
                }
                if (UnconfirmedClear) {
                    AwaitingReleaseClear = true;
                    return [LiveCursorAction.ClearAndWait];
                }
                return [LiveCursorAction.Deliver];

            case LiveCursorEventKind.ClearConfirmed:
                if (!AwaitingReleaseClear) {
                    UnconfirmedClear = false;
                    return [];
                }
                AwaitingReleaseClear = false;
                UnconfirmedClear = false;
                HasMarked = false;
                PendingAckSeq = null;
                Phase = LiveCursorPhase.Stopped;
                return [LiveCursorAction.RestoreSource, LiveCursorAction.Deliver];

            case LiveCursorEventKind.ClearTimeout:
                if (!AwaitingReleaseClear) return [];
                AwaitingReleaseClear = false;
                UnconfirmedClear = false;
                HasMarked = false;
                PendingAckSeq = null;
                Phase = LiveCursorPhase.Stopped;
                return [LiveCursorAction.RestoreSource, LiveCursorAction.RefuseComposing];

            case LiveCursorEventKind.Cancel:
                if (Phase == LiveCursorPhase.Showing) {
                    bool needsClear = HasMarked || AwaitingReleaseClear;
                    Phase = LiveCursorPhase.Stopped;
                    HasMarked = false;
                    AwaitingReleaseClear = false;
                    PendingAckSeq = null;
                    return needsClear
                        ? [LiveCursorAction.Clear, LiveCursorAction.RestoreSource, LiveCursorAction.CancelTake]
                        : [LiveCursorAction.RestoreSource, LiveCursorAction.CancelTake];
                }
                if (Phase == LiveCursorPhase.Off && Armed) {
                    Armed = false;
                    Phase = LiveCursorPhase.Stopped;
                    return [LiveCursorAction.RestoreSource, LiveCursorAction.CancelTake];
                }
                AwaitingReleaseClear = false;
                UnconfirmedClear = false;
                return [LiveCursorAction.CancelTake];

            default:
                return [];
        }
    }
}

public sealed record LiveCursorStartFacts(
    bool LiveEnabled,
    bool ServiceRegistered,
    bool HasFocusReport,
    long FrontWindow,
    uint FrontPid,
    long FocusWindow,
    uint FocusPid,
    bool CanCompose,
    bool IsPassword,
    bool HasSelection,
    bool OtherComposing,
    bool ReadOnly,
    bool StartChecksPassed,
    bool ImeComposing);

/// Rule L2: live at the cursor only when every precondition holds; otherwise the backup preview.
public static class LiveCursorPolicy
{
    public static bool CanShowAtCursor(LiveCursorStartFacts f) =>
        f.LiveEnabled
        && f.ServiceRegistered
        && f.HasFocusReport
        && f.StartChecksPassed
        && f.FrontPid > 0
        && f.FocusPid == f.FrontPid
        && (f.FrontWindow == 0 || f.FocusWindow == 0 || f.FocusWindow == f.FrontWindow)
        && f.CanCompose
        && !f.IsPassword
        && !f.HasSelection
        && !f.OtherComposing
        && !f.ReadOnly
        && !f.ImeComposing;
}
