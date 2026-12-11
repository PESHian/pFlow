import AppKit
import Carbon.HIToolbox

/// Watches the activation key: hold it to dictate, double-tap for continuous
/// recording, tap again to finish (`RightCommandActivation`).
/// A modifier is watched through flagsChanged; any other key through a dedicated `KeyTap`.
@MainActor
final class ActivationKeyMonitor {
    var key: ActivationKey = .rightCommand {
        didSet {
            guard key != oldValue else { return }
            stopWaitTask?.cancel()
            releaseTask?.cancel()
            activation.reset()
            keyTap.choose(key)
            syncTap()
        }
    }
    var paused = false {
        didSet { keyTap.pause(paused) }
    }
    var onActivation: ((RightCommandActivation.Effect) -> Void)?
    var recordingIsBusy: () -> Bool = { false }
    private var activation = RightCommandActivation()
    private var stopWaitTask: Task<Void, Never>?
    private var releaseTask: Task<Void, Never>?
    private var retryTask: Task<Void, Never>?
    private var monitors: [Any] = []
    private var started = false
    private lazy var keyTap = KeyTap(key: key) { @Sendable [weak self] effect, time in
        DispatchQueue.main.async { MainActor.assumeIsolated { self?.apply(effect, at: time) } }
    }

    private func emit(_ effects: [RightCommandActivation.Effect]) {
        for effect in effects {
            if effect == .waitToStop {
                stopWaitTask?.cancel()
                let delayMs = Int((RightCommandActivation.stopWait * 1000).rounded())
                stopWaitTask = Task { [weak self] in
                    do { try await Task.sleep(for: .milliseconds(delayMs)) } catch { return }
                    guard let self else { return }
                    self.emit(self.activation.expireStopWait(at: ProcessInfo.processInfo.systemUptime))
                }
            } else {
                stopWaitTask?.cancel()
            }
            onActivation?(effect)
        }
    }

    #if DEBUG
    static var trace: [String] = []
    static func traceNote(_ line: String) {
        trace.append(line)
        if trace.count > 200 { trace.removeFirst(trace.count - 200) }
    }
    #endif

    private func combination(_ event: NSEvent) {
        #if DEBUG
        if activation.isDown { Self.traceNote("other \(event.type == .keyDown ? "key \(event.keyCode)" : "click") state \(activation.state)") }
        #endif
        if let posted = event.cgEvent, Self.isPFlows(posted) { return }
        if activation.isDown {
            NSLog("pFlow: activation key recording cancelled by a shortcut or click")
            emit(activation.interrupt())
        }
    }

    #if DEBUG
    func otherKeyOrClickForTesting(_ event: NSEvent) { combination(event) }
    #endif

    func modifierChanged(_ event: NSEvent) {
        guard let down = key.transition(keyCode: Int64(event.keyCode), flags: UInt64(event.modifierFlags.rawValue)) else { return }
        NSLog("pFlow: activation key \(key.keyCode) \(down ? "down" : "up"), flags=\(event.modifierFlags.rawValue)")
        if down { pressed(at: event.timestamp) } else { released(at: event.timestamp) }
    }

    private func apply(_ effect: ActivationKeyTap.Effect, at time: TimeInterval) {
        switch effect {
        case .press: pressed(at: time)
        case .release: released(at: time)
        case .again: released(at: time); pressed(at: time)
        }
    }

    private func pressed(at now: TimeInterval) {
        #if DEBUG
        Self.traceNote("pressed paused \(paused) state \(activation.state)")
        #endif
        guard !paused else { return }
        activation.reconcileIdle(isBusy: recordingIsBusy())
        // A press while a take is being recognized or delivered is ignored.
        if recordingIsBusy(), [.idle, .processing, .inserting].contains(activation.state) {
            return
        }
        emit(activation.press(at: now))
        if activation.isDown { watchRelease() }
    }

    private func watchRelease() {
        releaseTask?.cancel()
        releaseTask = Task { [weak self] in
            var seenDown = false
            let secureBefore = SecureInput.isEnabled
            while !Task.isCancelled {
                do { try await Task.sleep(for: .milliseconds(80)) } catch { return }
                guard let self, self.activation.isDown else { return }
                let down = self.keyIsDown()
                seenDown = seenDown || down
                let held = self.key.isModifier ? down : (down || !seenDown) && (secureBefore || !SecureInput.isEnabled)
                let effects = self.activation.recoverRelease(keyIsDown: held, at: ProcessInfo.processInfo.systemUptime)
                if !self.activation.isDown {
                    NSLog("pFlow: activation key release recovered from key state")
                    #if DEBUG
                    Self.traceNote("release recovered")
                    #endif
                    self.emit(effects)
                    return
                }
            }
        }
    }

    private func released(at now: TimeInterval) {
        #if DEBUG
        Self.traceNote("released state \(activation.state)")
        #endif
        releaseTask?.cancel()
        emit(activation.release(at: now))
    }

    nonisolated static func isPFlows(_ event: CGEvent) -> Bool {
        event.getIntegerValueField(.eventSourceUserData) == SyntheticKeys.marker
    }

    private func keyIsDown() -> Bool {
        if let flag = key.flag { return CGEventSource.flagsState(.combinedSessionState).contains(flag) }
        return CGEventSource.keyState(.hidSystemState, key: CGKeyCode(key.keyCode))
    }

    func start() {
        stop()
        started = true
        for local in [false, true] {
            observe(.flagsChanged, locally: local) { [weak self] in self?.flagsChanged($0) }
            observe([.keyDown, .leftMouseDown, .rightMouseDown], locally: local) { [weak self] in self?.combination($0) }
        }
        syncTap()
    }

    func stop() {
        for monitor in monitors { NSEvent.removeMonitor(monitor) }
        monitors.removeAll()
        stopWaitTask?.cancel()
        releaseTask?.cancel()
        activation.reset()
        keyTap.choose(key)
        started = false
        syncTap()
    }

    /// Resets the activation key state machine (e.g., when a take is cancelled externally).
    func resetState() {
        stopWaitTask?.cancel()
        releaseTask?.cancel()
        activation.reset()
    }

    private func flagsChanged(_ event: NSEvent) {
        if key.isModifier { modifierChanged(event) }
    }

    private func observe(_ events: NSEvent.EventTypeMask, locally: Bool, action: @escaping (NSEvent) -> Void) {
        let deliver: (NSEvent) -> Void = { event in Task { @MainActor in action(event) } }
        let subscription: Any?
        if locally {
            subscription = NSEvent.addLocalMonitorForEvents(matching: events) { event in
                deliver(event)
                return event
            }
        } else {
            subscription = NSEvent.addGlobalMonitorForEvents(matching: events, handler: deliver)
        }
        if let subscription { monitors.append(subscription) }
    }

    private func syncTap() {
        retryTask?.cancel()
        if started, !key.isModifier {
            _ = keyTap.ensure()
            retryTask = Task { [weak self] in
                while !Task.isCancelled {
                    do { try await Task.sleep(for: .seconds(2)) } catch { return }
                    guard let self, self.started, !self.key.isModifier else { return }
                    let had = self.keyTap.installed
                    if self.keyTap.ensure() != had {
                        PersonInput.setIgnoredHeldKey(self.keyTap.installed ? CGKeyCode(self.key.keyCode) : nil)
                    }
                }
            }
        } else {
            keyTap.remove()
        }
        PersonInput.setIgnoredHeldKey(keyTap.installed ? CGKeyCode(key.keyCode) : nil)
    }

    func keyEvent(_ event: CGEvent, down: Bool) -> Bool {
        keyTap.decide(event, down: down)
    }
}

/// The event tap for a key that is not a modifier, on its own thread.
final class KeyTap: @unchecked Sendable {
    private let lock = NSLock()
    private var rule = ActivationKeyTap()
    private var key: ActivationKey
    private var port: CFMachPort?
    private var runLoop: CFRunLoop?
    private let deliver: @Sendable (ActivationKeyTap.Effect, TimeInterval) -> Void
    private var loggedFailure = false

    init(key: ActivationKey, deliver: @escaping @Sendable (ActivationKeyTap.Effect, TimeInterval) -> Void) {
        self.key = key
        self.deliver = deliver
    }

    var installed: Bool { lock.withLock { port.map(CFMachPortIsValid) ?? false } }

    deinit { remove() }

    @discardableResult
    func ensure() -> Bool {
        if let port = lock.withLock({ self.port }) {
            if CFMachPortIsValid(port) {
                if !CGEvent.tapIsEnabled(tap: port) { CGEvent.tapEnable(tap: port, enable: true) }
                return true
            }
            remove()
        }
        return install()
    }

    func choose(_ key: ActivationKey) {
        lock.withLock {
            self.key = key
            rule.reset()
        }
    }

    func pause(_ paused: Bool) { lock.withLock { rule.paused = paused } }

    private func install() -> Bool {
        if installed { return true }
        let callback: CGEventTapCallBack = { _, type, event, info in
            guard let info else { return Unmanaged.passUnretained(event) }
            return Unmanaged<KeyTap>.fromOpaque(info).takeUnretainedValue().handle(type, event)
        }
        let mask = CGEventMask(1 << CGEventType.keyDown.rawValue) | CGEventMask(1 << CGEventType.keyUp.rawValue)
        guard let port = CGEvent.tapCreate(tap: .cghidEventTap, place: .headInsertEventTap, options: .defaultTap,
                                           eventsOfInterest: mask, callback: callback,
                                           userInfo: Unmanaged.passUnretained(self).toOpaque()) else {
            if !loggedFailure { NSLog("pFlow: key monitoring is unavailable; check Accessibility access") }
            loggedFailure = true
            return false
        }
        loggedFailure = false
        lock.withLock { self.port = port }
        let ready = DispatchSemaphore(value: 0)
        let thread = Thread { [weak self] in
            let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, port, 0)
            CFRunLoopAddSource(CFRunLoopGetCurrent(), source, .commonModes)
            CGEvent.tapEnable(tap: port, enable: true)
            self?.lock.withLock { self?.runLoop = CFRunLoopGetCurrent() }
            ready.signal()
            CFRunLoopRun()
        }
        thread.name = "pFlow activation key"
        thread.qualityOfService = .userInteractive
        thread.start()
        ready.wait()
        return true
    }

    func remove() {
        let (port, loop) = lock.withLock { () -> (CFMachPort?, CFRunLoop?) in
            defer { self.port = nil; self.runLoop = nil; rule.reset() }
            return (self.port, self.runLoop)
        }
        if let port {
            CGEvent.tapEnable(tap: port, enable: false)
            CFMachPortInvalidate(port)
        }
        if let loop { CFRunLoopStop(loop) }
    }

    func handle(_ type: CGEventType, _ event: CGEvent) -> Unmanaged<CGEvent>? {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            let lost = lock.withLock { () -> Bool in
                if let port { CGEvent.tapEnable(tap: port, enable: true) }
                defer { rule.reset() }
                return rule.owned
            }
            if lost { deliver(.release, ProcessInfo.processInfo.systemUptime) }
            return Unmanaged.passUnretained(event)
        }
        guard type == .keyDown || type == .keyUp else { return Unmanaged.passUnretained(event) }
        return decide(event, down: type == .keyDown) ? nil : Unmanaged.passUnretained(event)
    }

    func decide(_ event: CGEvent, down: Bool) -> Bool {
        guard !ActivationKeyMonitor.isPFlows(event) else { return false }
        let (take, effect) = lock.withLock {
            rule.handle(keyCode: event.getIntegerValueField(.keyboardEventKeycode), down: down,
                        isRepeat: event.getIntegerValueField(.keyboardEventAutorepeat) != 0, flags: event.flags, key: key)
        }
        if let effect { deliver(effect, ProcessInfo.processInfo.systemUptime) }
        return take
    }
}
