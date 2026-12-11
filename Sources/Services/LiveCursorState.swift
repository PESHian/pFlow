import Foundation

/// Pure per-take L3-L6 state machine for live words at the cursor.
/// Forward-only: `off` -> `showing` -> `stopped`. Mirrors `shared/live-cursor/state-table.json`
/// so Windows C# can port the exact same transitions and test rows.
struct LiveCursorState: Equatable {
    static let attachTimeoutMs = 1800
    static let maxAttachBounces = 3
    static let ackTimeoutMs = 1000
    static let clearTimeoutMs = 500
    static let l5ClearHoldMs = 150
    static let maxBytes = 3500

    enum Phase: String, Equatable, Codable {
        case off
        case showing
        case stopped
    }

    enum Action: String, Equatable, Codable {
        case selectSource
        case mark
        case clear
        case clearAndWait
        case recordLeftover
        case restoreSource
        case showPreview
        case updatePreview
        case deliver
        case refuseComposing
        case cancelTake
    }

    enum Event: Equatable {
        case keyDown(liveEnabled: Bool, allowed: Bool)
        case attached
        case attachTimeout
        case update(bytes: Int, seq: Int)
        case ack(seq: Int)
        case ackTimeout
        case appEndedComposition
        case focusChanged
        case userKeyOrClick
        case userKeyOrClickLeftover
        case userKeyOrClickUnconfirmed
        case helperDied
        case releaseReady
        case clearConfirmed
        case clearLeftover
        case clearTimeout
        case cancel
    }

    struct PendingUpdate: Equatable {
        let bytes: Int
        let seq: Int
    }

    private(set) var phase: Phase = .off
    /// True after keyDown(liveEnabled: true, allowed: true) until attach or timeout/stop.
    private(set) var armed = false
    /// True once non-empty marked text has been sent in `.showing` and not yet cleared.
    private(set) var hasMarked = false
    /// True when live stopped after a mark without a confirmed clear (dead or stalled helper).
    private(set) var unconfirmedComposition = false
    /// True once the helper disconnected during this take.
    private(set) var helperDead = false
    /// Pending update received while still armed waiting for attach.
    private(set) var pendingBeforeAttach: PendingUpdate?
    /// Sequence number of the newest mark waiting for an ack.
    private(set) var pendingAckSeq: Int?
    /// True while waiting up to 500 ms for the helper's clear confirmation on release.
    private(set) var awaitingReleaseClear = false

    mutating func handle(_ event: Event) -> [Action] {
        switch event {
        case let .keyDown(liveEnabled, allowed):
            self = LiveCursorState()
            guard liveEnabled else { return [] }
            if allowed {
                armed = true
                return [.selectSource]
            } else {
                phase = .stopped
                return [.showPreview]
            }

        case .attached:
            guard phase == .off, armed else { return [] }
            armed = false
            phase = .showing
            if let pending = pendingBeforeAttach {
                pendingBeforeAttach = nil
                if pending.bytes > Self.maxBytes {
                    phase = .stopped
                    return [.restoreSource, .showPreview]
                }
                hasMarked = pending.bytes > 0
                pendingAckSeq = pending.seq
                return [.mark]
            }
            return []

        case .attachTimeout:
            guard phase == .off, armed else { return [] }
            armed = false
            pendingBeforeAttach = nil
            phase = .stopped
            return [.restoreSource, .showPreview]

        case let .update(bytes, seq):
            switch phase {
            case .off:
                if armed && bytes > 0 { pendingBeforeAttach = PendingUpdate(bytes: bytes, seq: seq) }
                return []
            case .showing:
                guard !awaitingReleaseClear else { return [] }
                if bytes > Self.maxBytes {
                    phase = .stopped
                    hasMarked = false
                    pendingAckSeq = nil
                    return [.clear, .restoreSource, .showPreview]
                }
                hasMarked = bytes > 0
                pendingAckSeq = seq
                return [.mark]
            case .stopped:
                guard !awaitingReleaseClear else { return [] }
                return [.updatePreview]
            }

        case let .ack(seq):
            if phase == .showing, let pending = pendingAckSeq, seq >= pending {
                pendingAckSeq = nil
            }
            return []

        case .ackTimeout:
            guard phase == .showing, !awaitingReleaseClear, pendingAckSeq != nil else { return [] }
            phase = .stopped
            unconfirmedComposition = hasMarked
            hasMarked = false
            pendingAckSeq = nil
            return [.clear, .restoreSource, .showPreview]

        case .appEndedComposition, .focusChanged, .userKeyOrClick:
            guard !awaitingReleaseClear else { return [] }
            if phase == .showing {
                phase = .stopped
                hasMarked = false
                pendingAckSeq = nil
                return [.clear, .restoreSource, .showPreview]
            }
            if phase == .off, armed {
                armed = false
                phase = .stopped
                return [.restoreSource, .showPreview]
            }
            return []

        case .userKeyOrClickLeftover:
            guard !awaitingReleaseClear else { return [] }
            if phase == .showing {
                phase = .stopped
                hasMarked = false
                unconfirmedComposition = false
                pendingAckSeq = nil
                return [.recordLeftover, .restoreSource, .showPreview]
            }
            if phase == .off, armed {
                armed = false
                phase = .stopped
                return [.restoreSource, .showPreview]
            }
            return []

        case .userKeyOrClickUnconfirmed:
            guard !awaitingReleaseClear else { return [] }
            if phase == .showing {
                phase = .stopped
                unconfirmedComposition = hasMarked
                hasMarked = false
                pendingAckSeq = nil
                return [.restoreSource, .showPreview]
            }
            if phase == .off, armed {
                armed = false
                phase = .stopped
                return [.restoreSource, .showPreview]
            }
            return []

        case .helperDied:
            helperDead = true
            if awaitingReleaseClear {
                awaitingReleaseClear = false
                hasMarked = false
                unconfirmedComposition = false
                pendingAckSeq = nil
                phase = .stopped
                return [.restoreSource, .refuseComposing]
            }
            if phase == .showing {
                phase = .stopped
                unconfirmedComposition = hasMarked
                hasMarked = false
                pendingAckSeq = nil
                return [.restoreSource, .showPreview]
            }
            if phase == .off, armed {
                armed = false
                phase = .stopped
                return [.restoreSource, .showPreview]
            }
            return []

        case .releaseReady:
            if phase == .showing {
                if hasMarked {
                    awaitingReleaseClear = true
                    return [.clearAndWait]
                }
                phase = .stopped
                pendingAckSeq = nil
                return [.restoreSource, .deliver]
            }
            if phase == .off, armed {
                armed = false
                phase = .stopped
                return [.restoreSource, .deliver]
            }
            if phase == .stopped, unconfirmedComposition {
                if helperDead {
                    unconfirmedComposition = false
                    return [.refuseComposing]
                }
                awaitingReleaseClear = true
                return [.clearAndWait]
            }
            return [.deliver]

        case .clearConfirmed:
            if awaitingReleaseClear {
                awaitingReleaseClear = false
                hasMarked = false
                unconfirmedComposition = false
                pendingAckSeq = nil
                phase = .stopped
                return [.restoreSource, .deliver]
            }
            if unconfirmedComposition {
                unconfirmedComposition = false
            }
            return []

        case .clearLeftover:
            if awaitingReleaseClear {
                let wasStopped = (phase == .stopped)
                awaitingReleaseClear = false
                hasMarked = false
                unconfirmedComposition = false
                pendingAckSeq = nil
                phase = .stopped
                return wasStopped ? [.recordLeftover, .restoreSource, .deliver] : [.recordLeftover, .restoreSource, .refuseComposing]
            }
            if unconfirmedComposition {
                unconfirmedComposition = false
                return [.recordLeftover]
            }
            return []

        case .clearTimeout:
            guard awaitingReleaseClear else { return [] }
            awaitingReleaseClear = false
            hasMarked = false
            unconfirmedComposition = false
            pendingAckSeq = nil
            phase = .stopped
            return [.restoreSource, .refuseComposing]

        case .cancel:
            if phase == .showing || awaitingReleaseClear {
                let needsClear = hasMarked || awaitingReleaseClear || unconfirmedComposition
                phase = .stopped
                hasMarked = false
                unconfirmedComposition = false
                awaitingReleaseClear = false
                pendingAckSeq = nil
                return needsClear ? [.clear, .restoreSource, .cancelTake] : [.restoreSource, .cancelTake]
            }
            if phase == .off, armed {
                armed = false
                phase = .stopped
                return [.restoreSource, .cancelTake]
            }
            unconfirmedComposition = false
            awaitingReleaseClear = false
            return [.cancelTake]
        }
    }
}
