import AppKit
import Carbon
import CryptoKit
import Foundation

/// Installs/updates the bundled `pFlow Dictation` input method into `~/Library/Input Methods`
/// when its version or executable SHA-256 changes, registers it with TIS, and handles keyboard
/// source selection/restoration.
enum InputMethodInstall {
    static var embedded: URL { InputMethodWire.embedded(in: Bundle.main.bundleURL) }
    static var installed: URL {
        URL(fileURLWithPath: NSHomeDirectory())
            .appendingPathComponent("Library/Input Methods", isDirectory: true)
            .appendingPathComponent(InputMethodWire.bundleName, isDirectory: true)
    }
    static let keyboardSettings = URL(string: "x-apple.systempreferences:com.apple.Keyboard-Settings.extension")!
    static let abcSourceID = KeyboardRestore.abcSourceID

    /// Copies or updates the helper bundle if needed, registers it, and launches it if enabled.
    static func ensure() {
        let fm = FileManager.default
        guard fm.fileExists(atPath: embedded.path) else { return }
        if fingerprint(installed) != fingerprint(embedded) {
            for app in NSRunningApplication.runningApplications(withBundleIdentifier: InputMethodWire.sourceID) {
                app.terminate()
            }
            try? fm.createDirectory(at: installed.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? fm.removeItem(at: installed)
            do {
                try fm.copyItem(at: embedded, to: installed)
                ReasonLog.note("input method installed or updated")
            } catch {
                ReasonLog.note("input method could not be installed")
                return
            }
        }
        TISRegisterInputSource(installed as CFURL)
        launch()
    }

    static func launch() {
        guard enabled,
              NSRunningApplication.runningApplications(withBundleIdentifier: InputMethodWire.sourceID).isEmpty,
              FileManager.default.fileExists(atPath: installed.path) else { return }
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = false
        configuration.addsToRecentItems = false
        NSWorkspace.shared.openApplication(at: installed, configuration: configuration) { _, _ in }
    }

    static func fingerprint(_ bundle: URL) -> String? {
        guard let info = NSDictionary(contentsOf: bundle.appendingPathComponent("Contents/Info.plist")),
              let name = info["CFBundleExecutable"] as? String,
              let data = try? Data(contentsOf: bundle.appendingPathComponent("Contents/MacOS").appendingPathComponent(name)) else { return nil }
        let digest = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        return "\(info["CFBundleVersion"] ?? "")-\(digest)"
    }

    static func sources(id: String, enabledOnly: Bool) -> [TISInputSource] {
        KeyboardRestore.sources(id: id, enabledOnly: enabledOnly)
    }

    static func source(id: String, enabledOnly: Bool) -> TISInputSource? {
        KeyboardRestore.source(id: id, enabledOnly: enabledOnly)
    }

    static var enabled: Bool { source(id: InputMethodWire.sourceID, enabledOnly: true) != nil }

    static func currentSourceID() -> String? { KeyboardRestore.currentSourceID() }

    @discardableResult
    static func select(_ id: String) -> Bool { KeyboardRestore.select(id) }

    /// Delegates to the single shared `KeyboardRestore` rule.
    @discardableResult
    static func restoreKeyboard(preferred: String?) -> Bool {
        KeyboardRestore.restore(preferred: preferred) != nil
    }
}

/// Word-free metrics for the current or most recent live-cursor take.
struct LiveCursorMetrics: Equatable {
    var phase: LiveCursorState.Phase = .off
    var attached = false
    var updateCount = 0
    var ackCount = 0
    var maxMarkedLength = 0
    var clearConfirmed: Bool?
    var keyboardRestoredMs: Double?
    var interruptedReason: String?
    var leftoverCount = 0
    var attachBounces = 0
}

/// Interface used by `RecordingCoordinator` so unit tests can substitute a fake live-cursor driver.
@MainActor
protocol LiveCursorProviding: AnyObject {
    var isInputMethodEnabled: Bool { get }
    var metrics: LiveCursorMetrics { get }
    var onFallbackToPreview: ((String) -> Void)? { get set }

    /// Begins a take. Returns `true` if backup preview should show immediately (e.g. L2 disallowed).
    func beginTake(takeID: String, liveEnabled: Bool, allowed: Bool, targetBundleID: String?) -> Bool
    /// Feeds the latest live transcript update during recording.
    func updateText(_ text: String)
    /// Called on Release once finished text is ready and keys are up (L6).
    /// Returns `true` if ready to proceed to slice 2a's single paste, `false` to refuse with Refusal 6 (`composing`).
    func prepareForDelivery() async -> Bool
    /// Called on Cancel or any early exit (short tap, recognition error, start failure).
    func endTake(clearMarked: Bool)
}

/// Default no-op live-cursor provider for unit tests that do not test input-method live cursor;
/// behaves as "input method not enabled", routing live updates to the backup preview.
@MainActor
final class DisabledLiveCursor: LiveCursorProviding {
    var isInputMethodEnabled: Bool { false }
    var metrics = LiveCursorMetrics()
    var onFallbackToPreview: ((String) -> Void)?

    func beginTake(takeID: String, liveEnabled: Bool, allowed: Bool, targetBundleID: String?) -> Bool {
        liveEnabled
    }
    func updateText(_ text: String) { onFallbackToPreview?(text) }
    func prepareForDelivery() async -> Bool { true }
    func endTake(clearMarked: Bool) {}
}

/// pFlow's side of the private Unix socket channel to `pFlow Dictation`, driving `LiveCursorState`.
@MainActor
final class InputMethodLink: LiveCursorProviding {
    static let shared = InputMethodLink()

    /// Overridable hooks for deterministic unit tests without live TIS/sockets.
    struct Hooks {
        var guardActive: () -> Bool = { PersonInput.shared.guardsLiveWords }
        var isEnabled: () -> Bool = { InputMethodInstall.enabled }
        var currentSourceID: () -> String? = { KeyboardRestore.currentSourceID() }
        var selectOurSource: () -> Bool = { KeyboardRestore.select(InputMethodWire.sourceID) }
        var selectSource: (String) -> Bool = { KeyboardRestore.select($0) }
        var restoreKeyboard: (String?) -> Bool = { KeyboardRestore.restore(preferred: $0) != nil }
        var saveRestoreSource: (String?) -> Void = { id in
            if let id, !id.isEmpty, !InputMethodWire.allOwnSourceIDs.contains(id) {
                UserDefaults.standard.set(id, forKey: InputMethodWire.restoreKey)
            }
        }
        var clearRestoreSource: () -> Void = {
            UserDefaults.standard.removeObject(forKey: InputMethodWire.restoreKey)
        }
        var launchHelper: () -> Void = { InputMethodInstall.launch() }
        var uptime: () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }
        var attachTimeout: Duration = .milliseconds(LiveCursorState.attachTimeoutMs)
        var maxAttachBounces: Int = 3
        var firstBounceDelay: Duration = .milliseconds(350)
        var bounceInterval: Duration = .milliseconds(400)
        var bounceGap: Duration = .milliseconds(50)
        var ackTimeout: Duration = .milliseconds(LiveCursorState.ackTimeoutMs)
        var clearTimeout: Duration = .milliseconds(LiveCursorState.clearTimeoutMs)
        var tapClearTimeoutMs: Int = 150
        var watchdogDelay: Duration = .seconds(1)
    }

    /// Lock-protected state shared between MainActor, `PersonInput`'s event-tap thread,
    /// and the socket `readLoop` thread so L5 can synchronously clear marked text (<=150 ms)
    /// before Chromium/Electron sees a click or key-down — without ever blocking MainActor.
    enum TapClearOutcome: Equatable {
        case cleared
        case appKept(markedLength: Int)
        case noAnswer
    }

    private struct TapClearState {
        var peerFD: Int32 = -1
        var activeTakeID: String?
        /// Set the moment a clear is requested for a take (by tap, release, cancel, or stop).
        /// Once set, no further `.mark` messages can ever be sent for this take.
        var clearedTakeID: String?
        var showingMarked = false
        var waitingTakeID: String?
        var clearResult: TapClearOutcome?
        var clearSem: DispatchSemaphore?
        var activationKey: ActivationKey = .rightCommand
        var tapClearTimeoutMs: Int = LiveCursorState.l5ClearHoldMs
        var sendSyncOverride: ((InputMethodWire.Message) -> Bool)?
    }

    private nonisolated let tapLock = NSLock()
    private nonisolated let sendLock = NSLock()
    private nonisolated(unsafe) var tapState = TapClearState()
    private nonisolated(unsafe) var livePeerFD: Int32 = -1

    /// Zero-hop lock read for `PersonInput`'s event tap: true ONLY while live words are showing.
    nonisolated var isShowingMarkedForTap: Bool {
        tapLock.withLock { tapState.showingMarked }
    }

    var hooks = Hooks() {
        didSet {
            let ms = hooks.tapClearTimeoutMs
            tapLock.withLock { tapState.tapClearTimeoutMs = ms }
        }
    }
    var onFallbackToPreview: ((String) -> Void)?
    private(set) var connected = false
    private(set) var metrics = LiveCursorMetrics()

    /// For tests: override message transport instead of a real socket.
    var sendOverride: ((InputMethodWire.Message) -> Bool)? {
        didSet {
            let fn = sendOverride
            tapLock.withLock { tapState.sendSyncOverride = fn }
        }
    }

    private var listener: Int32 = -1
    private var peer: Int32 = -1

    private var state = LiveCursorState()
    private var takeID: String?
    private var targetBundle: String?
    private var previousSource: String?
    private var selectTime: TimeInterval = 0
    private var attachStart: TimeInterval = 0
    private var attachDeadline: TimeInterval = 0
    private var latestText = ""
    private var cut = 0
    private var seq = 0
    private var lastReply = 0
    private var lastEmptyUpdate = 0
    private var emptyMarks = 0
    private var sourceSelected = false
    private var beginSent = false

    private var guardTask: Task<Void, Never>?
    private var attachTask: Task<Void, Never>?
    private var ackTask: Task<Void, Never>?
    private var watchdogTask: Task<Void, Never>?
    private var clearContinuation: CheckedContinuation<Bool, Never>?
    private var clearTimeoutTask: Task<Void, Never>?
    private var focusObserver: NSObjectProtocol?

    var isInputMethodEnabled: Bool { hooks.isEnabled() }
    var currentPhaseForTesting: LiveCursorState.Phase { state.phase }

    init() {
        focusObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didActivateApplicationNotification,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            let app = notification.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication
            let bundle = app?.bundleIdentifier
            MainActor.assumeIsolated {
                self?.frontmostAppChanged(bundleID: bundle)
            }
        }
    }

    // MARK: LiveCursorProviding

    func beginTake(takeID: String, liveEnabled: Bool, allowed: Bool, targetBundleID: String?) -> Bool {
        cleanupTakeTimers()
        self.takeID = takeID
        self.targetBundle = targetBundleID
        self.latestText = ""
        cut = 0
        self.seq = 0
        lastReply = 0
        lastEmptyUpdate = 0
        emptyMarks = 0
        self.sourceSelected = false
        self.beginSent = false
        self.previousSource = nil
        self.metrics = LiveCursorMetrics()
        tapLock.withLock {
            tapState.clearedTakeID = nil
            tapState.waitingTakeID = nil
            tapState.clearResult = nil
            tapState.clearSem = nil
        }

        let enabled = hooks.isEnabled()
        let effectiveAllowed = allowed && targetBundleID != nil && enabled && hooks.guardActive()
        if liveEnabled && effectiveAllowed {
            guardTask = Task { [weak self] in
                while !Task.isCancelled {
                    do { try await Task.sleep(for: .milliseconds(40)) } catch { return }
                    guard let self, self.takeID == takeID, self.checkGuard() else { return }
                }
            }
        }
        if liveEnabled && !effectiveAllowed {
            if !allowed { metrics.interruptedReason = "excluded" }
            else if targetBundleID == nil { metrics.interruptedReason = "noTarget" }
            else { metrics.interruptedReason = enabled ? "guardLost" : "disabled" }
            ReasonLog.noteLine("live-cursor: disallowed allowed=\(allowed) hasBundle=\(targetBundleID != nil) enabled=\(enabled)")
        }
        let actions = state.handle(.keyDown(liveEnabled: liveEnabled, allowed: effectiveAllowed))
        metrics.phase = state.phase
        syncTapState()
        execute(actions)
        return actions.contains(.showPreview)
    }

    func updateText(_ text: String) {
        guard let activeTake = takeID else { return }
        if text.isEmpty && seq == 0 { return }
        latestText = text
        if state.phase == .showing && !metrics.attached { return }
        // If the event tap already claimed a clear for this take before MainActor processed
        // finishTapUserInput, never send another `.mark`; route straight to backup preview.
        if tapLock.withLock({ tapState.clearedTakeID == activeTake }) {
            onFallbackToPreview?(latestText)
            return
        }
        seq += 1
        let actions = state.handle(.update(bytes: text.utf8.count, seq: seq))
        metrics.phase = state.phase
        syncTapState()
        execute(actions)
    }

    func prepareForDelivery() async -> Bool {
        guard let activeTake = takeID else { return true }
        let actions = state.handle(.releaseReady)
        metrics.phase = state.phase
        if actions.contains(.clearAndWait) {
            markTakeCleared(activeTake)
            syncTapState()
            return await waitForClearConfirmation(takeID: activeTake)
        }
        syncTapState()
        execute(actions)
        finishTakeSession(activeTake)
        return !actions.contains(.refuseComposing)
    }

    func endTake(clearMarked: Bool) {
        guard let activeTake = takeID else {
            if sourceSelected { restoreKeyboardNow() }
            return
        }
        markTakeCleared(activeTake)
        let actions = state.handle(.cancel)
        metrics.phase = state.phase
        syncTapState()
        if clearMarked && actions.contains(.clear) {
            _ = transmit(.init(.clear, take: activeTake))
        }
        if actions.contains(.restoreSource) || sourceSelected {
            restoreKeyboardNow()
        }
        resolveClearWait(false)
        finishTakeSession(activeTake)
    }

    func setActivationKey(_ key: ActivationKey) {
        tapLock.withLock { tapState.activationKey = key }
    }

    private func markTakeCleared(_ take: String) {
        tapLock.withLock {
            tapState.clearedTakeID = take
            tapState.showingMarked = false
        }
    }

    private func syncTapState() {
        let active = takeID
        let baseShowing = (state.phase == .showing && state.hasMarked && !state.awaitingReleaseClear)
        let fd = peer
        tapLock.withLock {
            tapState.activeTakeID = active
            tapState.showingMarked = baseShowing && (tapState.clearedTakeID != active)
            tapState.peerFD = fd
        }
    }

    /// L5 synchronous pre-event clear called on `PersonInput`'s event-tap thread BEFORE
    /// releasing the user's first key-down or mouse-down to the target app.
    /// Waits at most 150 ms for `.cleared` from the helper (signaled directly by `readLoop`).
    @discardableResult
    nonisolated func clearBeforeUserInputSync(kind: String, keyCode: Int64?) -> Bool {
        let claimed: (take: String, sem: DispatchSemaphore, timeoutMs: Int, sendFn: ((InputMethodWire.Message) -> Bool)?)? = tapLock.withLock {
            guard tapState.showingMarked, let take = tapState.activeTakeID, tapState.clearedTakeID != take else { return nil }
            if kind == "key", let keyCode, !tapState.activationKey.isModifier, Int64(tapState.activationKey.keyCode) == keyCode {
                return nil
            }
            // The moment a clear is requested, no further `.mark` may be sent for this take.
            tapState.clearedTakeID = take
            tapState.showingMarked = false
            tapState.waitingTakeID = take
            tapState.clearResult = nil
            let sem = DispatchSemaphore(value: 0)
            tapState.clearSem = sem
            return (take, sem, tapState.tapClearTimeoutMs, tapState.sendSyncOverride)
        }
        guard let claimed else { return false }

        let msg = InputMethodWire.Message(.clear, take: claimed.take)
        let sent: Bool
        if let sendFn = claimed.sendFn {
            sent = sendFn(msg)
        } else {
            sent = sendOnLiveFD(msg)
        }

        if sent {
            _ = claimed.sem.wait(timeout: .now() + .milliseconds(claimed.timeoutMs))
        }

        let outcome: TapClearOutcome = tapLock.withLock {
            let r = tapState.clearResult ?? .noAnswer
            if tapState.waitingTakeID == claimed.take {
                tapState.waitingTakeID = nil
                tapState.clearSem = nil
            }
            return r
        }

        DispatchQueue.main.async { [weak self] in
            self?.finishTapUserInput(kind: kind, takeID: claimed.take, outcome: outcome)
        }
        return outcome == .cleared
    }

    /// Signals a waiting `clearBeforeUserInputSync` directly from `readLoop` (or tests)
    /// without going through MainActor.
    nonisolated func signalTapClearIfWaiting(takeID: String?, outcome: TapClearOutcome) {
        tapLock.withLock {
            guard let waiting = tapState.waitingTakeID, takeID == nil || waiting == takeID else { return }
            tapState.clearResult = outcome
            tapState.clearSem?.signal()
        }
    }

    private func finishTapUserInput(kind: String, takeID clearedTake: String, outcome: TapClearOutcome) {
        guard self.takeID == clearedTake else { return }
        guard state.phase == .showing || state.armed else { return }
        metrics.interruptedReason = kind
        let event: LiveCursorState.Event
        switch outcome {
        case .cleared:
            event = .userKeyOrClick
        case let .appKept(markedLen):
            event = .userKeyOrClickLeftover
            ReasonLog.noteLine("live-cursor: leftover=1 reason=\(kind) marked=\(markedLen)")
        case .noAnswer:
            ReasonLog.note("live-cursor: clear noAnswer=1")
            event = .userKeyOrClickUnconfirmed
        }
        let actions = state.handle(event)
        metrics.phase = state.phase
        syncTapState()
        execute(actions, skipClear: true)
    }

    // MARK: Incoming events (socket or tests)

    func receive(_ message: InputMethodWire.Message) {
        guard let activeTake = takeID, message.take == activeTake else { return }
        switch message.kind {
        case .attached:
            if let helperAt = message.at, attachDeadline > 0, helperAt > attachDeadline {
                return
            }
            let replacing = state.phase == .showing && metrics.ackCount == 0 && !state.awaitingReleaseClear
            guard state.armed || replacing else { return }
            attachTask?.cancel()
            // The deadline is for finding a client. The person may pause
            // indefinitely before there is a first draft to acknowledge.
            let actions = state.handle(.attached)
            metrics.phase = state.phase
            metrics.attached = true
            ReasonLog.noteLine("live-cursor: attached ms=\(Int((hooks.uptime() - attachStart) * 1000))")
            syncTapState()
            execute(actions)
            if replacing && !latestText.isEmpty { updateText(latestText) }

        case .marked:
            guard state.phase == .showing, !state.awaitingReleaseClear,
                  let s = message.seq, s > lastReply, s <= seq else { return }
            lastReply = s
            // A failed attempt with no bound client is not a successful
            // mark. Two empty replies still warrant the backup.
            if message.ok == true { _ = state.handle(.ack(seq: s)) }
            if state.pendingAckSeq == nil {
                ackTask?.cancel()
                ackTask = nil
            }
            guard s > lastEmptyUpdate else { return }
            if let len = message.markedLength, len > 0 {
                guard message.ok == true else { return }
                if metrics.ackCount == 0 {
                    attachTask?.cancel()
                    ReasonLog.noteLine("live-cursor: seen in target length=\(len)")
                }
                emptyMarks = 0
                metrics.ackCount += 1
                metrics.maxMarkedLength = max(metrics.maxMarkedLength, len)
            } else {
                emptyMarks += 1
                if emptyMarks == 1 && metrics.ackCount == 0 && s == seq {
                    // A single-word take may produce no further drafts. Ask
                    // once more unless a newer update gets there first.
                    let delay = hooks.ackTimeout
                    attachTask = Task { [weak self] in
                        do { try await Task.sleep(for: delay) } catch { return }
                        guard let self, self.takeID == activeTake, self.seq == s,
                              self.state.phase == .showing, !self.state.awaitingReleaseClear else { return }
                        self.updateText(self.latestText)
                    }
                } else if emptyMarks >= 2 {
                    if metrics.ackCount == 0 {
                        retryUnconfirmed(message.ok == true ? "emptyMark" : "noClient")
                    } else {
                        stopUnconfirmed("emptyMark")
                    }
                }
            }

        case .cleared:
            let ok = message.ok == true
            ReasonLog.noteLine("live-cursor: clear ok=\(ok) length=\(message.markedLength ?? -1)")
            metrics.clearConfirmed = ok
            if ok {
                let actions = state.handle(.clearConfirmed)
                metrics.phase = state.phase
                syncTapState()
                if actions.contains(.restoreSource) { restoreKeyboardNow() }
                if actions.contains(.deliver) { resolveClearWait(true) }
            } else {
                let actions = state.handle(.clearLeftover)
                metrics.phase = state.phase
                syncTapState()
                if actions.contains(.recordLeftover) {
                    metrics.leftoverCount += 1
                    ReasonLog.noteLine("live-cursor: leftover=1 reason=release marked=\(message.markedLength ?? -1)")
                }
                if actions.contains(.restoreSource) { restoreKeyboardNow() }
                if actions.contains(.deliver) {
                    resolveClearWait(true)
                } else if actions.contains(.refuseComposing) {
                    resolveClearWait(false)
                }
            }

        case .interrupted:
            let reason = message.reason ?? "other"
            metrics.interruptedReason = reason
            let event: LiveCursorState.Event
            switch reason {
            case "key", "click": event = .userKeyOrClick
            case "clientChanged": event = .focusChanged
            default: event = .appEndedComposition
            }
            let actions = state.handle(event)
            metrics.phase = state.phase
            syncTapState()
            // Helper already cleared synchronously on key/click/appCommit/deactivate; avoid redundant clear.
            execute(actions, skipClear: true)

        default:
            break
        }
    }

    private func retryUnconfirmed(_ reason: String) {
        guard let takeID, state.phase == .showing, !state.awaitingReleaseClear else { return }
        ReasonLog.noteLine("live-cursor: retry reason=\(reason) ms=\(Int((hooks.uptime() - attachStart) * 1000))")
        guard hooks.uptime() < attachDeadline else {
            stopUnconfirmed(reason)
            return
        }
        metrics.attached = false
        lastReply = seq
        emptyMarks = 0
        ackTask?.cancel()
        ackTask = nil
        startAttachLoop(takeID: takeID)
    }

    private func stopUnconfirmed(_ reason: String) {
        guard state.phase == .showing, !state.awaitingReleaseClear else { return }
        metrics.interruptedReason = reason
        // With a mark in flight, keep the existing release-time clear check.
        let actions = state.handle(state.pendingAckSeq == nil ? .appEndedComposition : .ackTimeout)
        metrics.phase = state.phase
        syncTapState()
        execute(actions)
    }

    func frontmostAppChanged(bundleID: String?) {
        guard takeID != nil, let targetBundle, let bundleID, bundleID != targetBundle else { return }
        guard state.phase == .showing || state.armed else { return }
        metrics.interruptedReason = "focusChanged"
        let actions = state.handle(.focusChanged)
        metrics.phase = state.phase
        syncTapState()
        execute(actions)
    }

    /// Fallback L5 hook from `PersonInput` for apps/events where `clearBeforeUserInputSync`
    /// did not already stop the take (e.g., while armed before any mark).
    func userInputObserved(kind: String, keyCode: Int64?, activationKey: ActivationKey) {
        guard let active = takeID, state.phase == .showing || state.armed else { return }
        if tapLock.withLock({ tapState.clearedTakeID == active }) { return }
        if let keyCode, !activationKey.isModifier, Int64(activationKey.keyCode) == keyCode { return }
        markTakeCleared(active)
        metrics.interruptedReason = kind
        let actions = state.handle(.userKeyOrClick)
        metrics.phase = state.phase
        syncTapState()
        execute(actions)
    }

    func helperDisconnected() {
        connected = false
        signalTapClearIfWaiting(takeID: nil, outcome: .noAnswer)
        guard takeID != nil else {
            syncTapState()
            return
        }
        metrics.interruptedReason = "helperDied"
        let actions = state.handle(.helperDied)
        metrics.phase = state.phase
        syncTapState()
        if actions.contains(.restoreSource) || sourceSelected {
            restoreKeyboardNow()
        }
        if actions.contains(.refuseComposing) {
            ReasonLog.note("live-cursor: clear disconnected=1")
            resolveClearWait(false)
            return
        }
        if actions.contains(.showPreview) {
            showBackup()
        }
    }

    private func showBackup() {
        // Never interpolate an arbitrary string supplied by the helper.
        let reason = metrics.interruptedReason ?? "other"
        switch reason {
        case "key", "click", "guardLost", "focusChanged", "helperDied", "appCommit", "deactivated",
             "clientChanged", "attachTimeout", "ackTimeout", "selectFailed", "excluded", "noTarget", "disabled",
             "unconfirmedMark", "emptyMark", "bindingLost", "noClient":
            ReasonLog.noteLine("live-cursor: preview reason=\(reason)")
        default: ReasonLog.note("live-cursor: preview reason=other")
        }
        onFallbackToPreview?(latestText)
    }

    // MARK: Action execution

    private func execute(_ actions: [LiveCursorState.Action], skipClear: Bool = false) {
        for action in actions {
            switch action {
            case .selectSource:
                selectSourceForTake()
            case .mark:
                sendMark()
            case .clear:
                if let activeTake = takeID {
                    markTakeCleared(activeTake)
                    if !skipClear {
                        _ = transmit(.init(.clear, take: activeTake))
                    }
                }
            case .recordLeftover:
                metrics.leftoverCount += 1
            case .restoreSource:
                restoreKeyboardNow()
            case .showPreview:
                showBackup()
            case .updatePreview:
                onFallbackToPreview?(latestText)
            case .clearAndWait, .deliver, .refuseComposing, .cancelTake:
                break
            }
        }
    }

    private func selectSourceForTake() {
        guard let activeTake = takeID, let bundle = targetBundle else { return }
        let current = hooks.currentSourceID()
        if let current, !InputMethodWire.allOwnSourceIDs.contains(current) {
            previousSource = current
        } else {
            previousSource = UserDefaults.standard.string(forKey: InputMethodWire.restoreKey) ?? KeyboardRestore.underlyingLayoutID()
        }
        hooks.saveRestoreSource(previousSource)
        hooks.launchHelper()
        selectTime = hooks.uptime()
        let timeoutSec = Double(hooks.attachTimeout.components.seconds) + Double(hooks.attachTimeout.components.attoseconds) / 1e18
        attachStart = selectTime
        attachDeadline = selectTime + timeoutSec
        sendBeginIfConnected()
        if hooks.selectOurSource() {
            sourceSelected = true
            ReasonLog.note("live-cursor: selected input method")
            startAttachLoop(takeID: activeTake)
        } else {
            ReasonLog.note("live-cursor: select input method failed")
            metrics.interruptedReason = "selectFailed"
            let fallbackActions = state.handle(.attachTimeout)
            metrics.phase = state.phase
            syncTapState()
            execute(fallbackActions)
        }
    }

    private func sendBeginIfConnected() {
        guard !beginSent, let activeTake = takeID, let bundle = targetBundle else { return }
        if transmit(.init(.begin, take: activeTake, bundle: bundle, source: previousSource, at: selectTime)) {
            beginSent = true
        }
    }

    private func checkGuard() -> Bool {
        guard hooks.guardActive() else {
            userInputObserved(kind: "guardLost", keyCode: nil, activationKey: .rightCommand)
            return false
        }
        return true
    }

    private func sendMark() {
        guard checkGuard() else { return }
        guard let activeTake = takeID else { return }
        // Atomic check against tap clear claim: once clear is requested, never send another mark.
        guard tapLock.withLock({ tapState.clearedTakeID != activeTake }) else {
            onFallbackToPreview?(latestText)
            return
        }
        let currentSeq = seq
        if latestText.isEmpty {
            lastEmptyUpdate = currentSeq
            emptyMarks = 0
        }
        metrics.updateCount += 1
        let draft = LiveCursorState.shown(latestText, prevCut: cut)
        cut = draft.cut
        let sent = transmit(.init(.mark, take: activeTake, text: draft.text, seq: currentSeq))
        if !sent {
            helperDisconnected()
            return
        }
        startAckTimer(takeID: activeTake)
    }

    private var waitingForClient: Bool {
        state.armed || (state.phase == .showing && !metrics.attached && !state.awaitingReleaseClear)
    }

    /// Waits up to 1.8 s (`hooks.attachTimeout`) for the target app to activate `pFlow Dictation`,
    /// performing up to 3 re-select bounces when macOS holds back `activateServer` after a restore.
    /// The backup preview stays hidden until this wait ends.
    private func startAttachLoop(takeID: String) {
        attachTask?.cancel()
        let remaining = max(0, attachDeadline - hooks.uptime())
        let maxBounces = hooks.maxAttachBounces
        let firstBounce = state.armed ? hooks.firstBounceDelay : .zero
        let interval = hooks.bounceInterval
        let gap = hooks.bounceGap
        let deadline = ContinuousClock.now + .seconds(remaining)
        let used = metrics.attachBounces
        attachTask = Task { @MainActor [weak self] in
            var bouncesDone = used
            var nextBounceAt = ContinuousClock.now + firstBounce
            while !Task.isCancelled {
                guard let self, self.takeID == takeID, self.waitingForClient else { return }
                let now = ContinuousClock.now
                if now >= deadline { break }
                if bouncesDone < maxBounces && now < nextBounceAt {
                    let target = min(nextBounceAt, deadline)
                    try? await Task.sleep(until: target, clock: .continuous)
                    continue
                }
                if bouncesDone < maxBounces && ContinuousClock.now + gap < deadline {
                    // Never fight a manual keyboard switch by the user.
                    guard self.hooks.currentSourceID() == InputMethodWire.sourceID else {
                        let rem = deadline - ContinuousClock.now
                        if rem > .zero { try? await Task.sleep(for: rem) }
                        break
                    }
                    bouncesDone += 1
                    self.metrics.attachBounces = bouncesDone
                    // Pause binding during the brief deselect gap so any flushed stale activateServer
                    // triggered by leaving our source is ignored until we re-select our source.
                    _ = self.transmit(.init(.rebind, take: takeID, at: 1e15))
                    if let prev = self.previousSource, !InputMethodWire.allOwnSourceIDs.contains(prev) {
                        _ = self.hooks.selectSource(prev)
                    } else {
                        _ = self.hooks.restoreKeyboard(self.previousSource)
                    }
                    try? await Task.sleep(for: gap)
                    guard !Task.isCancelled, self.takeID == takeID, self.waitingForClient else { return }
                    self.selectTime = self.hooks.uptime()
                    _ = self.transmit(.init(.rebind, take: takeID, at: self.selectTime))
                    if self.hooks.selectOurSource() {
                        self.sourceSelected = true
                        ReasonLog.noteLine("live-cursor: attach re-select bounce \(bouncesDone)/\(maxBounces)")
                    }
                    nextBounceAt = ContinuousClock.now + interval
                    continue
                }
                let rem = deadline - ContinuousClock.now
                if rem > .zero { try? await Task.sleep(for: rem) }
                break
            }
            guard !Task.isCancelled, let self, self.takeID == takeID, self.waitingForClient else { return }
            if self.state.phase == .showing {
                self.stopUnconfirmed("unconfirmedMark")
                return
            }
            ReasonLog.noteLine("live-cursor: attach timeout after \(bouncesDone) bounces")
            self.metrics.interruptedReason = "attachTimeout"
            let actions = self.state.handle(.attachTimeout)
            self.metrics.phase = self.state.phase
            self.syncTapState()
            self.execute(actions)
        }
    }

    private func startAckTimer(takeID: String) {
        // More drafts must not indefinitely postpone the first reply.
        guard state.pendingAckSeq != nil, metrics.ackCount > 0 || ackTask == nil else { return }
        ackTask?.cancel()
        let timeout = hooks.ackTimeout
        ackTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: timeout)
            guard !Task.isCancelled, let self, self.takeID == takeID else { return }
            if self.metrics.ackCount == 0 {
                self.retryUnconfirmed("ackTimeout")
                return
            }
            self.metrics.interruptedReason = "ackTimeout"
            let actions = self.state.handle(.ackTimeout)
            self.metrics.phase = self.state.phase
            self.execute(actions)
        }
    }

    private func waitForClearConfirmation(takeID: String) async -> Bool {
        let timeout = hooks.clearTimeout
        let confirmed: Bool = await withCheckedContinuation { continuation in
            self.clearContinuation = continuation
            let sent = self.transmit(.init(.clear, take: takeID))
            if !sent {
                let actions = self.state.handle(.helperDied)
                self.metrics.phase = self.state.phase
                if actions.contains(.restoreSource) { self.restoreKeyboardNow() }
                ReasonLog.note("live-cursor: clear sendFailed=1")
                self.resolveClearWait(false)
                return
            }
            self.clearTimeoutTask?.cancel()
            self.clearTimeoutTask = Task { @MainActor [weak self] in
                try? await Task.sleep(for: timeout)
                guard !Task.isCancelled, let self, self.takeID == takeID else { return }
                let actions = self.state.handle(.clearTimeout)
                self.metrics.phase = self.state.phase
                if actions.contains(.restoreSource) { self.restoreKeyboardNow() }
                ReasonLog.note("live-cursor: clear timeout=1")
                self.metrics.clearConfirmed = false
                self.resolveClearWait(false)
            }
        }
        finishTakeSession(takeID)
        return confirmed
    }

    private func resolveClearWait(_ confirmed: Bool) {
        clearTimeoutTask?.cancel()
        clearTimeoutTask = nil
        if let cont = clearContinuation {
            clearContinuation = nil
            cont.resume(returning: confirmed)
        }
    }

    private func restoreKeyboardNow() {
        let start = hooks.uptime()
        if sourceSelected || hooks.currentSourceID() == InputMethodWire.sourceID {
            _ = hooks.restoreKeyboard(previousSource)
            metrics.keyboardRestoredMs = (hooks.uptime() - start) * 1000.0
        }
        sourceSelected = false
        hooks.clearRestoreSource()
    }

    private func finishTakeSession(_ activeTake: String) {
        cleanupTakeTimers()
        _ = transmit(.init(.end, take: activeTake))
        if sourceSelected || hooks.currentSourceID() == InputMethodWire.sourceID {
            restoreKeyboardNow()
        }
        let savedPrev = previousSource
        takeID = nil
        targetBundle = nil
        beginSent = false
        attachDeadline = 0
        syncTapState()
        schedulePostTakeWatchdog(preferredSource: savedPrev)
    }

    /// Layer 2 restore: 1 s after a take ends, verify our input source is not left selected.
    private func schedulePostTakeWatchdog(preferredSource: String?) {
        watchdogTask?.cancel()
        let delay = hooks.watchdogDelay
        watchdogTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: delay)
            guard !Task.isCancelled, let self, self.takeID == nil else { return }
            if self.hooks.currentSourceID() == InputMethodWire.sourceID {
                _ = self.hooks.restoreKeyboard(preferredSource)
                ReasonLog.note("post-take watchdog restored keyboard")
            }
        }
    }

    private func cleanupTakeTimers() {
        guardTask?.cancel()
        attachTask?.cancel()
        attachTask = nil
        ackTask?.cancel()
        ackTask = nil
        clearTimeoutTask?.cancel()
        clearTimeoutTask = nil
    }

    // MARK: Unix socket server

    func start() {
        guard listener < 0 else { return }
        let fm = FileManager.default
        try? fm.createDirectory(at: InputMethodWire.folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        unlink(InputMethodWire.socketPath)
        let fd = Darwin.socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0, var addr = InputMethodWire.address(InputMethodWire.socketPath) else {
            if fd >= 0 { close(fd) }
            return
        }
        let bound = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_un>.size))
            }
        } == 0
        guard bound, Darwin.listen(fd, 2) == 0 else {
            close(fd)
            ReasonLog.note("input method channel could not open")
            return
        }
        chmod(InputMethodWire.socketPath, 0o600)
        listener = fd
        let requirement = InputMethodWire.requirement(ofBundle: InputMethodInstall.embedded)
        let thread = Thread { [weak self] in
            while true {
                let client = Darwin.accept(fd, nil, nil)
                if client < 0 { continue }
                guard let requirement,
                      let code = InputMethodWire.peerCode(client),
                      InputMethodWire.satisfies(code, requirement) else {
                    close(client)
                    DispatchQueue.main.async { ReasonLog.note("input method channel refused unverified peer") }
                    continue
                }
                var on: Int32 = 1
                setsockopt(client, SOL_SOCKET, SO_NOSIGPIPE, &on, socklen_t(MemoryLayout<Int32>.size))
                DispatchQueue.main.async { self?.adopt(client) }
                Thread.detachNewThread { self?.readLoop(client) }
            }
        }
        thread.start()
    }

    private nonisolated func sendOnLiveFD(_ message: InputMethodWire.Message) -> Bool {
        sendLock.withLock {
            guard livePeerFD >= 0 else { return false }
            return InputMethodWire.send(message, on: livePeerFD)
        }
    }

    private func transmit(_ message: InputMethodWire.Message) -> Bool {
        if let sendOverride { return sendOverride(message) }
        return sendOnLiveFD(message)
    }

    private func adopt(_ fd: Int32) {
        let oldFD: Int32 = sendLock.withLock {
            let old = livePeerFD
            livePeerFD = fd
            return old
        }
        if oldFD >= 0, oldFD != fd { close(oldFD) }
        peer = fd
        connected = true
        syncTapState()
        ReasonLog.note("input method connected")
        sendBeginIfConnected()
    }

    nonisolated private func readLoop(_ fd: Int32) {
        var chunk = [UInt8](repeating: 0, count: 65536)
        var pending = Data()
        while true {
            let n = recv(fd, &chunk, chunk.count, 0)
            if n <= 0 { break }
            pending.append(chunk, count: n)
            guard let messages = InputMethodWire.unframe(&pending) else { break }
            for message in messages {
                if message.kind == .cleared {
                    let outcome: TapClearOutcome = (message.ok == true)
                        ? .cleared
                        : .appKept(markedLength: message.markedLength ?? 0)
                    signalTapClearIfWaiting(takeID: message.take, outcome: outcome)
                }
                DispatchQueue.main.async { [weak self] in self?.receive(message) }
            }
        }
        signalTapClearIfWaiting(takeID: nil, outcome: .noAnswer)
        DispatchQueue.main.async { [weak self] in
            guard let self else { close(fd); return }
            let closedCurrent: Bool = self.sendLock.withLock {
                if self.livePeerFD == fd {
                    self.livePeerFD = -1
                    close(fd)
                    return true
                }
                return false
            }
            if !closedCurrent {
                close(fd)
                return
            }
            self.peer = -1
            self.helperDisconnected()
            ReasonLog.note("input method disconnected")
        }
    }
}
