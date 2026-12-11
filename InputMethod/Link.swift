import Carbon
import Cocoa
import InputMethodKit

/// The input method's side of the private Unix socket channel and its single active take.
final class Link {
    static let shared = Link()

    private var fd: Int32 = -1
    private var current: PFlowInputController?
    private var currentClient: IMKClient?
    private var activatedAt: TimeInterval = 0
    private var takeSource: String?
    private let core = InputMethodHelperCore()

    func start() {
        connectSoon(after: 0)
        Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            self?.checkOrphan()
        }
    }

    // MARK: Channel

    private func connectSoon(after seconds: Double) {
        DispatchQueue.main.asyncAfter(deadline: .now() + seconds) { [self] in
            if fd < 0 { connect() }
        }
    }

    private func connect() {
        let socket = Darwin.socket(AF_UNIX, SOCK_STREAM, 0)
        guard socket >= 0, var addr = InputMethodWire.address(InputMethodWire.socketPath) else {
            connectSoon(after: 0.5)
            return
        }
        let ok = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.connect(socket, $0, socklen_t(MemoryLayout<sockaddr_un>.size))
            }
        } == 0
        guard ok, verifyServer(socket) else {
            close(socket)
            connectSoon(after: 0.5)
            return
        }
        fd = socket
        var on: Int32 = 1
        setsockopt(socket, SOL_SOCKET, SO_NOSIGPIPE, &on, socklen_t(MemoryLayout<Int32>.size))
        let thread = Thread { [self] in readLoop(socket) }
        thread.start()
    }

    /// The server must be pFlow, the app whose embedded copy matches this helper's code signature.
    private func verifyServer(_ socket: Int32) -> Bool {
        guard let peer = InputMethodWire.peerCode(socket),
              InputMethodWire.identifier(peer) == InputMethodWire.appIdentifier,
              SecCodeCheckValidity(peer, [], nil) == errSecSuccess,
              let app = InputMethodWire.path(peer),
              let requirement = InputMethodWire.requirement(ofBundle: InputMethodWire.embedded(in: app)) else { return false }
        var me: SecCode?
        guard SecCodeCopySelf([], &me) == errSecSuccess, let me else { return false }
        return InputMethodWire.satisfies(me, requirement)
    }

    private func readLoop(_ socket: Int32) {
        var chunk = [UInt8](repeating: 0, count: 65536)
        var pending = Data()
        while true {
            let n = recv(socket, &chunk, chunk.count, 0)
            if n <= 0 { break }
            pending.append(chunk, count: n)
            guard let messages = InputMethodWire.unframe(&pending) else { break }
            for message in messages {
                DispatchQueue.main.async { [self] in handle(message) }
            }
        }
        DispatchQueue.main.async { [self] in lost(socket) }
    }

    private func send(_ message: InputMethodWire.Message) {
        guard fd >= 0 else { return }
        _ = InputMethodWire.send(message, on: fd)
    }

    /// pFlow quit or died mid-take: clear marked text and restore the person's keyboard immediately.
    private func lost(_ socket: Int32) {
        if fd == socket {
            close(fd)
            fd = -1
        }
        let hadTake = core.lostServer()
        if hadTake || Self.selectedSourceID() == InputMethodWire.sourceID {
            restoreSource(preferred: takeSource)
            note("server disconnected: keyboard restored")
        }
        takeSource = nil
        connectSoon(after: 0.5)
    }

    // MARK: Messages from pFlow

    private func handle(_ message: InputMethodWire.Message) {
        switch message.kind {
        case .begin:
            guard let id = message.take, let bundle = message.bundle else { return }
            takeSource = message.source
            let event = core.begin(takeID: id, bundle: bundle, after: message.at ?? ProcessInfo.processInfo.systemUptime)
            note("begin received event=\(event == .none ? "pending" : "immediate")")
            apply(event)

        case .mark:
            guard let id = message.take, let text = message.text else { return }
            let result = core.mark(takeID: id, text: text)
            send(.init(.marked, take: id, seq: message.seq, ok: result.ok, markedLength: result.markedLength))

        case .clear:
            guard let id = message.take else { return }
            let result = core.clear(takeID: id)
            send(.init(.cleared, take: id, ok: result.ok, markedLength: result.markedLength))

        case .end:
            core.end(takeID: message.take)
            takeSource = nil

        default:
            break
        }
    }

    // MARK: IMK Controller Events

    func activated(_ controller: PFlowInputController, client: (IMKTextInput & NSObjectProtocol)?) {
        let now = ProcessInfo.processInfo.systemUptime
        let wrapped = client.map(IMKClient.init)
        // Never bind to or be interrupted by pFlow's own non-activating HUD window.
        if wrapped?.bundle == InputMethodWire.appIdentifier { return }
        activatedAt = now
        current = controller
        currentClient = wrapped
        guard let wrapped else { return }
        let ev = core.activated(controller: ObjectIdentifier(controller), client: wrapped, at: now)
        note("activated event=\(ev == .none ? "none" : "fired")")
        apply(ev)
    }

    func deactivated(_ controller: PFlowInputController) {
        let event = core.deactivated(controller: ObjectIdentifier(controller))
        note("deactivated event=\(event == .none ? "none" : "fired")")
        apply(event)
    }

    func personInput(_ kind: String, controller: PFlowInputController) {
        apply(core.personInput(kind: kind, controller: ObjectIdentifier(controller)))
    }

    func appCommit(_ controller: PFlowInputController) {
        apply(core.appCommit(controller: ObjectIdentifier(controller)))
    }

    private func apply(_ event: InputMethodHelperCore.Event) {
        switch event {
        case .none:
            break
        case let .attached(takeID, bundle):
            send(.init(.attached, take: takeID, bundle: bundle))
        case let .interrupted(takeID, reason):
            note("take interrupted: \(reason)")
            send(.init(.interrupted, take: takeID, reason: reason))
        }
    }

    // MARK: Keyboard restore & orphan watchdog

    private func checkOrphan() {
        guard InputMethodHelperCore.orphanRestoreDue(
            hasTake: core.hasActiveTake,
            selectedIsOurs: Self.selectedSourceID() == InputMethodWire.sourceID,
            sinceActivation: ProcessInfo.processInfo.systemUptime - activatedAt
        ) else { return }
        restoreSource(preferred: takeSource)
        note("orphaned selection: keyboard restored")
    }

    private func restoreSource(preferred: String?) {
        if let preferred, preferred != InputMethodWire.sourceID, Self.select(preferred) {
            return
        }
        let app = InputMethodWire.appIdentifier as CFString
        CFPreferencesAppSynchronize(app)
        if let saved = CFPreferencesCopyAppValue(InputMethodWire.restoreKey as CFString, app) as? String,
           saved != InputMethodWire.sourceID,
           Self.select(saved) {
            return
        }
        if let fallback = Self.firstOtherKeyboardSource() {
            _ = Self.select(fallback)
        }
    }

    static func select(_ id: String) -> Bool {
        guard let list = TISCreateInputSourceList([kTISPropertyInputSourceID: id] as CFDictionary, false)?.takeRetainedValue() as? [TISInputSource],
              let source = list.first else { return false }
        return TISSelectInputSource(source) == noErr
    }

    static func firstOtherKeyboardSource() -> String? {
        let list = (TISCreateASCIICapableInputSourceList()?.takeRetainedValue() as? [TISInputSource]) ?? []
        for source in list {
            guard let raw = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) else { continue }
            let id = Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
            if id != InputMethodWire.sourceID { return id }
        }
        return nil
    }

    static func selectedSourceID() -> String? {
        guard let source = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue(),
              let raw = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) else { return nil }
        return Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
    }

    private func note(_ line: String) {
        guard TroubleshootingLog.isOn else { return }
        TroubleshootingLog.append(line, by: .inputMethod)
    }
}

/// Thin IMK text client wrapper: setMarkedText and markedRange length only. Never commits or reads text.
final class IMKClient: LiveMarkedClient {
    let client: IMKTextInput & NSObjectProtocol
    init(_ client: IMKTextInput & NSObjectProtocol) { self.client = client }

    var bundle: String? { client.bundleIdentifier() }

    func setMarked(_ text: String) {
        let length = (text as NSString).length
        client.setMarkedText(
            text,
            selectionRange: NSRange(location: length, length: 0),
            replacementRange: NSRange(location: NSNotFound, length: 0)
        )
    }

    var markedLength: Int {
        let range = client.markedRange()
        return range.location == NSNotFound ? 0 : range.length
    }
}
