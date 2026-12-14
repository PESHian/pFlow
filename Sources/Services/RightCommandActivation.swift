import Foundation

/// Hold the activation key to dictate, double-tap for continuous recording, tap again to finish.
/// Matches Windows (`Trigger` + `TakeStart.StopWaitMs` + `TakeStart.MinimumMs`):
/// - Every release starts the short stop-wait (`stopWait`, 310 ms) with the mic open.
/// - Any press inside the wait takes the stop back and continues the same take
///   (double-tap enters continuous mode; re-press after a hold keeps recording).
/// - A solo tap under `minimumDuration` (300 ms) that no press follows does nothing.
/// - A press while recognizing or delivering is ignored.
struct RightCommandActivation {
    enum State: Equatable { case idle, recording, waitingToStop, continuous, processing, inserting }
    enum Effect: Equatable { case start, waitToStop, continueTake, finish, discardTooShort, cancel }

    private(set) var state: State = .idle
    private(set) var isDown = false
    private var firstPressedAt: TimeInterval = 0
    private var pressedAt: TimeInterval = 0
    private var releasedAt: TimeInterval = 0
    private var wasShortTap = false
    private var continuedTake = false
    private var stopTap = false

    static let doubleTapWindow: TimeInterval = 0.300
    static let stopWait: TimeInterval = 0.310
    static let minimumDuration: TimeInterval = 0.300

    init() {}

    mutating func press(at time: TimeInterval) -> [Effect] {
        guard !isDown else { return [] }
        switch state {
        case .idle:
            isDown = true
            firstPressedAt = time
            pressedAt = time
            wasShortTap = false
            continuedTake = false
            stopTap = false
            state = .recording
            return [.start]
        case .waitingToStop:
            isDown = true
            pressedAt = time
            if time - releasedAt <= Self.stopWait {
                continuedTake = true
                if wasShortTap && time - releasedAt <= Self.doubleTapWindow {
                    state = .continuous
                } else {
                    state = .recording
                }
                return [.continueTake]
            }
            // Wait already expired before this press arrived.
            let expired = expireStopWait(at: time)
            if state == .idle {
                // Previous tap was too short and discarded; start fresh on this press.
                firstPressedAt = time
                wasShortTap = false
                continuedTake = false
                stopTap = false
                state = .recording
                return expired + [.start]
            }
            // Previous take moved into processing; ignore this press.
            isDown = false
            return expired
        case .continuous:
            isDown = true
            pressedAt = time
            stopTap = true
            return []
        case .recording, .processing, .inserting:
            // Press while recognizing or delivering is ignored.
            return []
        }
    }

    mutating func release(at time: TimeInterval) -> [Effect] {
        guard isDown else { return [] }
        isDown = false
        switch state {
        case .recording:
            releasedAt = time
            wasShortTap = (time - pressedAt) <= Self.doubleTapWindow
            state = .waitingToStop
            return [.waitToStop]
        case .continuous:
            guard stopTap else { return [] }
            stopTap = false
            releasedAt = time
            wasShortTap = false
            state = .waitingToStop
            return [.waitToStop]
        default:
            return []
        }
    }

    mutating func expireStopWait(at time: TimeInterval) -> [Effect] {
        guard state == .waitingToStop, time - releasedAt >= Self.stopWait else { return [] }
        if !continuedTake && (releasedAt - firstPressedAt) < Self.minimumDuration {
            state = .idle
            return [.discardTooShort]
        }
        state = .processing
        return [.finish]
    }

    mutating func recoverRelease(keyIsDown: Bool, at time: TimeInterval) -> [Effect] {
        guard isDown, !keyIsDown else { return [] }
        return release(at: time)
    }

    mutating func interrupt() -> [Effect] {
        let active = state == .recording || state == .waitingToStop || state == .continuous
        if active { state = .idle }
        stopTap = false
        return active ? [.cancel] : []
    }

    mutating func reset() { self = RightCommandActivation() }
    mutating func beginInsertion() { if state == .processing { state = .inserting } }
    mutating func complete() { state = .idle }
    mutating func reconcileIdle(isBusy: Bool) {
        if !isBusy, !isDown { state = .idle }
    }
}
