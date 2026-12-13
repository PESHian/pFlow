import AppKit
import Foundation

enum DeliveryRefusal: String, Equatable, LogReason {
    case password
    case terminalOrRemote
    case focusChanged
    case keysBlocked
    case clipboardUnavailable
    case composing
    case notEditable

    var logName: String { rawValue }
}

enum DeliveryCard: Equatable {
    case copyOnly
    case clipboardPaste
    case clickAndPaste
}

struct DeliveryFacts: Equatable {
    var keyDownApp: pid_t
    var frontApp: pid_t
    /// True only when both key-down and paste-time top-level windows were read and differ.
    var windowChanged: Bool = false
    var password: Bool = false
    var secureInput: Bool = false
    var terminalOrRemote: NoTypePlace? = nil
    var accessibilityOff: Bool = false
    var keysStillHeld: Bool = false
    var clipboardUnavailable: Bool = false
    var composing: Bool = false
    /// Positive OS answer only: false means read-only/disabled; nil (unknown/unreadable) is fine.
    var fieldEditable: Bool? = nil
    var menuOpen: Bool = false
}

struct DeliveryDecision: Equatable {
    let shouldSend: Bool
    let refusal: DeliveryRefusal?
    let card: DeliveryCard?
    let status: String?
    let putWordsOnClipboard: Bool

    static let send = DeliveryDecision(shouldSend: true, refusal: nil, card: nil, status: nil, putWordsOnClipboard: false)
}

/// The single paste-time decision table (identical to Windows PFlow.Core.Delivery).
/// Only refusals 1-7 can refuse a take; unreadable or missing facts always count as fine.
enum Delivery {
    static let keyWaitLimitSeconds: TimeInterval = 2.0
    static let pressPaste = "Press ⌘V"
    static let clickAndPaste = "Click where you want it and press ⌘V"
    static let passwordStatus = "Dictation is off in password fields. Your words are in History."
    static let secureInputStatus = "Another app is blocking keystrokes. Your words are in History."
    static let terminalStatus = "pFlow does not paste into terminals, where a line break would run a command."
    static let remoteStatus = "pFlow does not paste into remote desktop or virtual machine windows."
    static let focusChangedStatus = "Focus changed. Your words are on your clipboard. Press ⌘V."
    static let focusChangedHistoryStatus = "Focus changed. Your text is in History."
    static let keysHeldStatus = "A key stayed held, so pFlow could not paste. Press ⌘V."
    static let accessibilityOffStatus = "Accessibility is off, so pFlow could not paste. Press ⌘V."
    static let keysBlockedStatus = "macOS blocked keyboard input. Press ⌘V."
    static let clipboardStatus = "The clipboard could not be saved. Your text is in History."
    static let composingStatus = "You were still writing with an input method. Press ⌘V."
    static let menuOpenStatus = "A menu was open. Click where you want it and press ⌘V."
    static let notEditableStatus = "That box cannot take text right now. Click where you want it and press ⌘V."

    static func decide(_ facts: DeliveryFacts) -> DeliveryDecision {
        // 1. Password field or Secure Input
        if facts.password || facts.secureInput {
            return refuse(.password, .copyOnly, facts.password ? passwordStatus : secureInputStatus, putWords: false)
        }
        // 2. Terminal or remote viewer
        if let place = facts.terminalOrRemote {
            return refuse(.terminalOrRemote, .copyOnly, place == .terminal ? terminalStatus : remoteStatus, putWords: false)
        }
        let canUseClipboard = !facts.clipboardUnavailable
        // 3. Switched app or top-level window
        if facts.frontApp != facts.keyDownApp || facts.windowChanged {
            return refuse(.focusChanged, canUseClipboard ? .clipboardPaste : .copyOnly,
                          canUseClipboard ? focusChangedStatus : focusChangedHistoryStatus, putWords: canUseClipboard)
        }
        // 4. Keys cannot be sent (Accessibility off, key held past 2 s)
        if facts.accessibilityOff || facts.keysStillHeld {
            let status = facts.accessibilityOff ? accessibilityOffStatus : keysHeldStatus
            return refuse(.keysBlocked, canUseClipboard ? .clipboardPaste : .copyOnly, status, putWords: canUseClipboard)
        }
        // 5. Clipboard cannot be borrowed whole
        if facts.clipboardUnavailable {
            return refuse(.clipboardUnavailable, .copyOnly, clipboardStatus, putWords: false)
        }
        // 6. Input method positively mid-word
        if facts.composing {
            return refuse(.composing, .clipboardPaste, composingStatus, putWords: true)
        }
        // 7. Positively read-only/disabled or menu open
        if facts.fieldEditable == false || facts.menuOpen {
            let status = facts.menuOpen ? menuOpenStatus : notEditableStatus
            return refuse(.notEditable, .clickAndPaste, status, putWords: true)
        }
        return .send
    }

    static func shouldKeepOnRefusal(_ decision: DeliveryDecision, keepClipboard: Bool) -> Bool {
        decision.putWordsOnClipboard || (keepClipboard && decision.refusal != .clipboardUnavailable)
    }

    static func sendFailed(clipboardAvailable: Bool = true) -> DeliveryDecision {
        refuse(.keysBlocked, clipboardAvailable ? .clipboardPaste : .copyOnly, keysBlockedStatus, putWords: clipboardAvailable)
    }

    /// Splits a status sentence so the card never repeats "Press ⌘V" or "Click where you want it".
    static func cardLines(status: String, card: DeliveryCard) -> (reason: String, hint: String?) {
        let stripped = status
            .replacingOccurrences(of: " Click where you want it and press ⌘V.", with: "")
            .replacingOccurrences(of: " Your words are on your clipboard. Press ⌘V.", with: "")
            .replacingOccurrences(of: " Press ⌘V.", with: "")
            .trimmingCharacters(in: .whitespaces)
        switch card {
        case .copyOnly:
            return (stripped.isEmpty ? status : stripped, nil)
        case .clipboardPaste:
            return (stripped.isEmpty ? status : stripped, "Your words are on your clipboard. Press ⌘V.")
        case .clickAndPaste:
            return (stripped.isEmpty ? status : stripped, clickAndPaste + ".")
        }
    }

    private static func refuse(_ refusal: DeliveryRefusal, _ card: DeliveryCard, _ status: String, putWords: Bool) -> DeliveryDecision {
        DeliveryDecision(shouldSend: false, refusal: refusal, card: card, status: status, putWordsOnClipboard: putWords)
    }
}

/// Step A clipboard put-back with chained hold across consecutive takes.
/// Put-back happens when the pasted text is seen in the field or after 2.0 s (3.0 s for
/// multiple lines), only while pFlow still owns the pasteboard. A second take arriving
/// during that wait adopts the waiting take's saved copy and never snapshots pFlow's own paste.
@MainActor
final class ClipboardHold {
    static let singleLineWait: TimeInterval = 2.0
    static let multiLineWait: TimeInterval = 3.0
    static let pollInterval: TimeInterval = 0.05

    struct Saved {
        let items: [[NSPasteboard.PasteboardType: Data]]
    }

    struct Lease {
        let saved: Saved
        fileprivate let adoptedFrom: Pending?
    }

    fileprivate struct Pending {
        let saved: Saved?
        let keepUnpadded: (text: String, formatted: NSAttributedString?)?
        let changeCount: Int
        let sessionID: String
        let padded: String
        let beforeRead: String?
        let readField: @MainActor () -> String?
        let onDone: (() -> Void)?
        var remaining: TimeInterval
        var task: Task<Void, Never>?
    }

    private let pasteboard: NSPasteboard
    private let singleLineTimeout: TimeInterval
    private let multiLineTimeout: TimeInterval
    private let pollStep: TimeInterval
    private let sleep: (TimeInterval) async -> Void
    private var pending: Pending?

    init(pasteboard: NSPasteboard = .general,
         singleLineTimeout: TimeInterval = ClipboardHold.singleLineWait,
         multiLineTimeout: TimeInterval = ClipboardHold.multiLineWait,
         pollStep: TimeInterval = ClipboardHold.pollInterval,
         sleep: @escaping (TimeInterval) async -> Void = { seconds in
             try? await Task.sleep(for: .milliseconds(Int((seconds * 1000).rounded())))
         }) {
        self.pasteboard = pasteboard
        self.singleLineTimeout = singleLineTimeout
        self.multiLineTimeout = multiLineTimeout
        self.pollStep = pollStep
        self.sleep = sleep
    }

    var hasPending: Bool { pending != nil }

    #if DEBUG
    // VM evidence only. Never expose pasteboard contents or session identifiers.
    private(set) var putBackReport = "none"
    #endif

    static func waitDuration(for text: String, singleLine: TimeInterval = singleLineWait, multiLine: TimeInterval = multiLineWait) -> TimeInterval {
        text.contains(where: { $0 == "\n" || $0 == "\r" }) ? multiLine : singleLine
    }

    /// Pure timer-only hint: true only when we had a non-nil pre-paste read, the field changed,
    /// and the occurrence count of the pasted tail strictly increased. Never a delivery verdict.
    static func pasteSeenSinceBefore(before: String?, after: String?, pasted: String) -> Bool {
        guard let before, let after, before != after else { return false }
        let trimmed = pasted.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return false }
        let needle = String(trimmed.suffix(min(trimmed.count, 32)))
        guard !needle.isEmpty else { return false }
        return occurrences(of: needle, in: after) > occurrences(of: needle, in: before)
    }

    private static func occurrences(of needle: String, in haystack: String) -> Int {
        var count = 0
        var start = haystack.startIndex
        while let range = haystack.range(of: needle, range: start..<haystack.endIndex) {
            count += 1
            start = range.upperBound
        }
        return count
    }

    /// Acquires the saved copy for a take. If a prior take's put-back is still waiting and
    /// pFlow still owns the pasteboard, adopts its saved copy without snapshotting pFlow's paste.
    /// If this take never pastes, `releaseWithoutPaste(_:)` returns the waiting hold so the earlier
    /// take's saved copy still goes back. Returns nil only when `keepCopy` is false and the
    /// clipboard could not be saved whole.
    func acquire(keepCopy: Bool) -> Lease? {
        if var active = pending {
            active.task?.cancel()
            active.task = nil
            pending = nil
            if PasteboardSnapshot.isOwned(pasteboard, change: active.changeCount, session: active.sessionID) {
                let saved = keepCopy ? Saved(items: []) : (active.saved ?? Saved(items: []))
                return Lease(saved: saved, adoptedFrom: active)
            }
        }
        if keepCopy { return Lease(saved: Saved(items: []), adoptedFrom: nil) }
        let count = pasteboard.changeCount
        guard let items = PasteboardSnapshot.capture(pasteboard), pasteboard.changeCount == count else {
            return nil
        }
        return Lease(saved: Saved(items: items), adoptedFrom: nil)
    }

    /// Returns an adopted waiting hold if a take exits before pasting (refused, cancelled, or write failed).
    /// Only re-arms while pFlow still owns the prior take's temporary pasteboard, keeping its original deadline.
    func releaseWithoutPaste(_ lease: Lease) {
        guard let prior = lease.adoptedFrom else { return }
        guard PasteboardSnapshot.isOwned(pasteboard, change: prior.changeCount, session: prior.sessionID) else {
            prior.onDone?()
            return
        }
        startPending(prior)
    }

    /// Restores the saved copy directly after a failed clipboard write that already emptied the board.
    func restoreSavedAfterFailedWrite(_ lease: Lease, keepCopy: Bool) {
        let target: Saved? = keepCopy ? lease.adoptedFrom?.saved : (lease.adoptedFrom?.saved ?? lease.saved)
        guard let target else { return }
        PasteboardSnapshot.restore(target.items, to: pasteboard)
    }

    /// Schedules Step A put-back (or unpadded keep-copy replacement) after Cmd+V has been sent.
    func schedulePutBack(saved: Saved?, keepCopy: Bool, unpadded: String, unpaddedFormatted: NSAttributedString?,
                         padded: String, changeCount: Int, sessionID: String, beforeRead: String?,
                         readField: @escaping @MainActor () -> String?, onDone: (() -> Void)? = nil) {
        pending?.task?.cancel()
        pending = nil

        #if DEBUG
        putBackReport = "paste=\(changeCount) " + (keepCopy ? "keep-copy" : "pending")
        #endif
        let needsKeepUnpadded = keepCopy && padded != unpadded
        if keepCopy && !needsKeepUnpadded {
            onDone?()
            return
        }

        let limit = Self.waitDuration(for: padded, singleLine: singleLineTimeout, multiLine: multiLineTimeout)
        let keepPayload: (String, NSAttributedString?)? = needsKeepUnpadded ? (unpadded, unpaddedFormatted) : nil
        let restorePayload: Saved? = keepCopy ? nil : saved

        let entry = Pending(
            saved: restorePayload,
            keepUnpadded: keepPayload,
            changeCount: changeCount,
            sessionID: sessionID,
            padded: padded,
            beforeRead: beforeRead,
            readField: readField,
            onDone: onDone,
            remaining: limit,
            task: nil
        )
        startPending(entry)
    }

    private func startPending(_ initial: Pending) {
        var entry = initial
        let sessionID = entry.sessionID
        let changeCount = entry.changeCount
        let beforeRead = entry.beforeRead
        let readField = entry.readField
        let padded = entry.padded
        let onDone = entry.onDone

        let task = Task { @MainActor [weak self] in
            guard let self else { return }
            while let current = self.pending, current.sessionID == sessionID, current.remaining > 0 {
                guard !Task.isCancelled else { return }
                guard PasteboardSnapshot.isOwned(self.pasteboard, change: changeCount, session: sessionID) else {
                    #if DEBUG
                    self.putBackReport = "paste=\(changeCount) check=\(self.pasteboard.changeCount) skipped-not-owner"
                    #endif
                    self.clearIfCurrent(sessionID: sessionID)
                    onDone?()
                    return
                }
                if beforeRead != nil, Self.pasteSeenSinceBefore(before: beforeRead, after: readField(), pasted: padded) {
                    break
                }
                let step = min(self.pollStep, current.remaining)
                await self.sleep(step)
                guard !Task.isCancelled else { return }
                if var updated = self.pending, updated.sessionID == sessionID {
                    updated.remaining = max(0, updated.remaining - step)
                    self.pending = updated
                }
            }
            guard !Task.isCancelled else { return }
            self.finish(sessionID: sessionID)
            onDone?()
        }
        entry.task = task
        pending = entry
    }

    /// Immediately puts back a pending hold on app quit (only while still owned).
    func flushNow() {
        guard let active = pending else { return }
        active.task?.cancel()
        finish(sessionID: active.sessionID)
    }

    private func clearIfCurrent(sessionID: String) {
        if pending?.sessionID == sessionID { pending = nil }
    }

    private func finish(sessionID: String) {
        guard let active = pending, active.sessionID == sessionID else { return }
        pending = nil
        #if DEBUG
        let counts = "paste=\(active.changeCount) check=\(pasteboard.changeCount)"
        #endif
        guard PasteboardSnapshot.isOwned(pasteboard, change: active.changeCount, session: active.sessionID) else {
            #if DEBUG
            putBackReport = counts + " skipped-not-owner"
            #endif
            return
        }
        if let saved = active.saved {
            let restored = PasteboardSnapshot.restoreIfOwned(saved.items, to: pasteboard, change: active.changeCount, session: active.sessionID)
            #if DEBUG
            putBackReport = counts + (restored ? " put-back" : " restore-failed")
            #endif
        } else if let kept = active.keepUnpadded {
            let item = TextInjector.clipboardItem(text: kept.text, formatted: kept.formatted, sessionID: UUID().uuidString, private: false)
            let written = item.flatMap { PasteboardSnapshot.write([$0], to: pasteboard) }
            #if DEBUG
            putBackReport = counts + (written == nil ? " keep-failed" : " kept-unpadded")
            #endif
        }
    }
}
