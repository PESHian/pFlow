import AppKit
import Carbon
import CoreGraphics

/// Watches the person's key presses and clicks without changing or holding any event,
/// to track open input-method compositions and the character kind immediately before the caret
/// (`CaretSpacing`, no typed characters are ever stored). pFlow's own synthetic ⌘V events
/// carry `SyntheticKeys.marker` and are ignored.
final class PersonInput: @unchecked Sendable {
    static let shared = PersonInput()

    private enum State { case off, starting, on }

    private let lock = NSLock()
    private var tracker = CompositionTracker()
    /// Spacing fact tracker (Watched mode: updated from real typed characters and clicks outside pFlow).
    let spacing = CaretSpacing()
    /// Returns screen rects (top-left primary-display CGEvent coordinates) of pFlow's visible windows.
    /// Clicks inside pFlow's own capsule/card do not reset the spacing fact.
    var ownVisibleWindowRects: () -> [CGRect] = {
        DispatchQueue.main.syncIfNeeded {
            guard let primaryHeight = (NSScreen.screens.first(where: { $0.frame.origin == .zero }) ?? NSScreen.main)?.frame.height else {
                return []
            }
            return NSApp.windows
                .filter { $0.isVisible && !$0.ignoresMouseEvents }
                .map { CGRect(x: $0.frame.minX, y: primaryHeight - $0.frame.maxY, width: $0.frame.width, height: $0.frame.height) }
        }
    }

    var launcherForTesting: ((PersonInput) -> Void)?
    var healthForTesting: (() -> Bool)?
    /// Fired synchronously on the event-tap thread BEFORE a real user key-down or click
    /// (outside pFlow's own windows) is passed through untouched to the target app (L5).
    /// Must never block the main thread and must return within 150 ms.
    var beforeUserInput: ((String, Int64?) -> Void)?
    /// Fired on main queue on real user key-down or click outside pFlow's own windows (L5).
    var onUserInput: ((String, Int64?) -> Void)?
    private(set) var stops = 0
    private(set) var windowLookups = 0
    private let isTrusted: () -> Bool
    private(set) var followsTrust: Bool?

    init(isTrusted: @escaping () -> Bool = { AXIsProcessTrusted() }) {
        self.isTrusted = isTrusted
    }
    private var tap: CFMachPort?
    private var runLoop: CFRunLoop?
    private var state = State.off
    private var watchingOverride: Bool?

    static func now() -> UInt64 { clock_gettime_nsec_np(CLOCK_UPTIME_RAW) }

    var watching: Bool {
        let (override, healthy) = lock.withLock { () -> (Bool?, Bool) in
            guard state == .on else { return (watchingOverride, false) }
            guard let tap else { return (watchingOverride, healthForTesting?() ?? false) }
            return (watchingOverride, CFMachPortIsValid(tap) && CGEvent.tapIsEnabled(tap: tap))
        }
        if let override { return override }
        return healthy && isTrusted()
    }

    func compositionSnapshot(sourceID: String?) -> (composing: Bool, at: UInt64) {
        let now = Self.now()
        return (lock.withLock { tracker.snapshot(at: now, sourceID: sourceID) }, now)
    }

    func composing(since snapshot: (composing: Bool, at: UInt64), sourceID: String?) -> Bool {
        lock.withLock { tracker.composing(snapshot: snapshot.composing, takeStart: snapshot.at, sourceID: sourceID) }
    }

    var trackerForTesting: CompositionTracker { lock.withLock { tracker } }

    func follow(trusted: Bool) {
        followsTrust = trusted
        if trusted { start() } else { stop() }
    }

    func start() {
        guard isTrusted() else { return }
        let current = lock.withLock { state }
        if current == .starting || (current == .on && watching) { return }
        if current == .on { stop() }
        lock.withLock { state = .starting }
        if let launcherForTesting { launcherForTesting(self); return }
        let thread = Thread { [weak self] in self?.run() }
        thread.name = "pFlow person input"
        thread.qualityOfService = .userInteractive
        thread.start()
    }

    func stop() {
        lock.withLock {
            if let tap {
                CGEvent.tapEnable(tap: tap, enable: false)
                CFMachPortInvalidate(tap)
            }
            if let runLoop { CFRunLoopStop(runLoop) }
            tap = nil
            runLoop = nil
            state = .off
            stops += 1
        }
    }

    func markRunningForTesting() { lock.withLock { state = .on } }

    #if DEBUG
    func invalidateTapForTesting() {
        lock.withLock { if let tap { CFMachPortInvalidate(tap) } }
    }
    #endif

    func overrideWatching(_ value: Bool?) { lock.withLock { watchingOverride = value } }

    /// Records one key press or click for composition tracking and spacing classification (character dropped immediately).
    func record(keyCode: Int64?, flags: CGEventFlags = [], typedChar: Character? = nil,
                clickCommits: Bool = true, clickPoint: CGPoint? = nil, at time: UInt64 = PersonInput.now()) {
        if let keyCode {
            beforeUserInput?("key", keyCode)
            let shortcut = !flags.intersection([.maskCommand, .maskControl]).isEmpty
            lock.withLock { tracker.key(keyCode, shortcut: shortcut, at: time) }
            spacing.onKeyDown(keyCode: keyCode,
                              command: flags.contains(.maskCommand),
                              control: flags.contains(.maskControl),
                              typedChar: typedChar)
            if let notify = onUserInput {
                DispatchQueue.main.async { notify("key", keyCode) }
            }
        } else {
            lock.withLock { tracker.click(commits: clickCommits, at: time) }
            var outsideOwnWindow = true
            if let clickPoint {
                let ownRects = ownVisibleWindowRects()
                outsideOwnWindow = !CaretSpacing.clickInOwnWindow(clickPoint, ownVisibleWindows: ownRects)
                if outsideOwnWindow {
                    beforeUserInput?("click", nil)
                    spacing.onClick()
                }
            } else {
                beforeUserInput?("click", nil)
                spacing.onClick()
            }
            if outsideOwnWindow, let notify = onUserInput {
                DispatchQueue.main.async { notify("click", nil) }
            }
        }
    }

    func stampSource(at time: UInt64, source: String) {
        lock.withLock { tracker.stamp(at: time, source: source) }
    }

    func clickCommits(at point: CGPoint) -> Bool {
        guard lock.withLock({ tracker.mayBeComposing }) else { return true }
        lock.withLock { windowLookups += 1 }
        let windows = (CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]]) ?? []
        return Self.clickCommits(at: point, windows: windows)
    }

    static func clickCommits(at point: CGPoint, windows: [[String: Any]]) -> Bool {
        for window in windows {
            guard let bounds = window[kCGWindowBounds as String] as? [String: Any],
                  let rect = CGRect(dictionaryRepresentation: bounds as CFDictionary), rect.contains(point) else { continue }
            let layer = window[kCGWindowLayer as String] as? Int ?? 0
            let pid = window[kCGWindowOwnerPID as String] as? pid_t ?? 0
            return layer == 0 && !isInputMethod(pid)
        }
        return true
    }

    static func isInputMethod(_ pid: pid_t) -> Bool {
        guard let app = NSRunningApplication(processIdentifier: pid) else { return false }
        let id = app.bundleIdentifier?.lowercased() ?? ""
        let path = app.bundleURL?.path ?? ""
        return id.contains("inputmethod") || path.contains("/Input Methods/")
    }

    private func run() {
        let types: [CGEventType] = [.keyDown, .leftMouseDown, .rightMouseDown, .otherMouseDown]
        let mask = types.reduce(CGEventMask(0)) { $0 | (CGEventMask(1) << $1.rawValue) }
        let callback: CGEventTapCallBack = { _, type, event, info in
            guard let info else { return Unmanaged.passUnretained(event) }
            let monitor = Unmanaged<PersonInput>.fromOpaque(info).takeUnretainedValue()
            monitor.handle(type, event)
            return Unmanaged.passUnretained(event)
        }
        // Prefer a head pass-through tap (.defaultTap) so L5 clears marked text before
        // the focused app sees the first click or key-down. Never alters or swallows events.
        var usedPassThrough = true
        var created = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                                        eventsOfInterest: mask, callback: callback,
                                        userInfo: Unmanaged.passUnretained(self).toOpaque())
        if created == nil {
            usedPassThrough = false
            created = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .tailAppendEventTap, options: .listenOnly,
                                        eventsOfInterest: mask, callback: callback,
                                        userInfo: Unmanaged.passUnretained(self).toOpaque())
        }
        guard let tap = created else {
            ReasonLog.note("key presses and clicks cannot be watched (no event tap)")
            lock.withLock { state = .off }
            return
        }
        let source = CFMachPortCreateRunLoopSource(nil, tap, 0)
        CFRunLoopAddSource(CFRunLoopGetCurrent(), source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        lock.withLock {
            self.tap = tap
            runLoop = CFRunLoopGetCurrent()
            state = .on
        }
        if usedPassThrough { ReasonLog.note("watching key presses and clicks (pass-through tap)") }
        else { ReasonLog.note("watching key presses and clicks (listen-only tap)") }
        CFRunLoopRun()
    }

    private static func typedChar(from event: CGEvent) -> Character? {
        var length = 0
        var buffer = [UniChar](repeating: 0, count: 4)
        event.keyboardGetUnicodeString(maxStringLength: buffer.count, actualStringLength: &length, unicodeString: &buffer)
        guard length == 1 else { return nil }
        let text = String(utf16CodeUnits: buffer, count: length)
        return CaretSpacing.singleTypedChar(count: length, chars: text)
    }

    private func handle(_ type: CGEventType, _ event: CGEvent) {
        switch type {
        case .tapDisabledByTimeout, .tapDisabledByUserInput:
            if let tap = lock.withLock({ self.tap }) { CGEvent.tapEnable(tap: tap, enable: true) }
            record(keyCode: nil)
        case .keyDown, .leftMouseDown, .rightMouseDown, .otherMouseDown:
            guard event.getIntegerValueField(.eventSourceUserData) != SyntheticKeys.marker else { return }
            if type == .keyDown {
                let time = Self.now()
                let keyCode = event.getIntegerValueField(.keyboardEventKeycode)
                let char = Self.typedChar(from: event)
                record(keyCode: keyCode, flags: event.flags, typedChar: char, at: time)
                DispatchQueue.main.async { [weak self] in
                    self?.stampSource(at: time, source: Self.selectedInputMethodID() ?? "")
                }
            } else {
                let point = event.location
                record(keyCode: nil, clickCommits: clickCommits(at: point), clickPoint: point)
            }
        default:
            break
        }
    }

    /// Modifiers that block synthetic ⌘V: Shift, Control, Option, Command (matching Windows).
    /// fn/Globe, Caps Lock, mouse buttons, and non-trigger keys never delay or refuse a paste.
    static let blockingModifiers: CGEventFlags = [.maskShift, .maskControl, .maskAlternate, .maskCommand]

    static func blockingKeysHeld(
        triggerKey: ActivationKey? = nil,
        triggerDown: Bool = false,
        flags: CGEventFlags = CGEventSource.flagsState(.combinedSessionState),
        keyState: (CGKeyCode) -> Bool = { CGEventSource.keyState(.hidSystemState, key: $0) }
    ) -> Bool {
        if !flags.intersection(blockingModifiers).isEmpty { return true }
        if triggerDown { return true }
        if let triggerKey, !triggerKey.isModifier, keyState(CGKeyCode(triggerKey.keyCode)) { return true }
        return false
    }

    static func inputMethodSelected() -> Bool { selectedInputMethodID() != nil }

    static func selectedInputMethodID() -> String? {
        guard let source = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue(),
              let raw = TISGetInputSourceProperty(source, kTISPropertyInputSourceType) else { return nil }
        let type = Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
        guard type == (kTISTypeKeyboardInputMode as String) || type == (kTISTypeKeyboardInputMethodModeEnabled as String) else { return nil }
        var id = ""
        if let idRaw = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) {
            id = Unmanaged<CFString>.fromOpaque(idRaw).takeUnretainedValue() as String
        }
        if InputMethodWire.allOwnSourceIDs.contains(id) { return nil }
        if let modeRaw = TISGetInputSourceProperty(source, kTISPropertyInputModeID) {
            let mode = Unmanaged<CFString>.fromOpaque(modeRaw).takeUnretainedValue() as String
            if mode.hasSuffix(".Roman") || mode.hasSuffix(".ABC") { return nil }
            if id.isEmpty { id = mode }
        }
        if InputMethodWire.allOwnSourceIDs.contains(id) { return nil }
        return id
    }
}

private extension DispatchQueue {
    func syncIfNeeded<T>(_ work: () -> T) -> T {
        if Thread.isMainThread { return work() }
        return sync(execute: work)
    }
}

/// pFlow's synthetic ⌘V paste event, tagged with `marker` so the key watch ignores it.
enum SyntheticKeys {
    static let marker: Int64 = 0x7046_6C6F_77
    private static let deviceLeftCommand: UInt64 = 0x0000_0008

    private static func source() -> CGEventSource? {
        guard let source = CGEventSource(stateID: .privateState) else { return nil }
        source.userData = marker
        return source
    }

    private static func post(_ event: CGEvent) {
        event.setIntegerValueField(.eventSourceUserData, value: marker)
        event.post(tap: .cghidEventTap)
    }

    @discardableResult
    static func paste() -> Bool {
        guard let source = source() else { return false }
        let command = CGEventFlags(rawValue: CGEventFlags.maskCommand.rawValue | deviceLeftCommand)
        let steps: [(CGKeyCode, Bool, CGEventFlags)] = [
            (CGKeyCode(kVK_Command), true, command), (CGKeyCode(kVK_ANSI_V), true, command),
            (CGKeyCode(kVK_ANSI_V), false, command), (CGKeyCode(kVK_Command), false, []),
        ]
        var events: [CGEvent] = []
        for (key, down, flags) in steps {
            guard let event = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: down) else { return false }
            event.flags = flags
            events.append(event)
        }
        events.forEach(post)
        return true
    }
}
