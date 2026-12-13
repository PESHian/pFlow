import Carbon
import CryptoKit
import Foundation
import Security

/// Shared wire protocol, Debug/Release isolation constants, peer code-signature checks,
/// and pure helper core for pFlow Dictation. Zero field read-back, zero commit of live words,
/// zero words logged.
enum InputMethodWire {
    static let releaseSourceID = "com.pesh.inputmethod.pFlow"
    static let releaseBundleName = "pFlow Dictation.app"
    static let releaseAppIdentifier = "com.pesh.pflow"
    static let releaseSocketFolderName = "Input"
    static let debugSourceID = "com.pesh.inputmethod.pFlow.debug"
    static let debugBundleName = "pFlow Dictation Debug.app"
    static let debugAppIdentifier = "com.pesh.pflow.debug"
    static let debugSocketFolderName = "Input Debug"
    static let restoreKey = "inputMethodRestoreSource"

    #if DEBUG
    static let isReleaseBuild = false
    static let sourceID = debugSourceID
    static let bundleName = debugBundleName
    static let appIdentifier = debugAppIdentifier
    static let socketFolderName = debugSocketFolderName
    #else
    static let isReleaseBuild = true
    static let sourceID = releaseSourceID
    static let bundleName = releaseBundleName
    static let appIdentifier = releaseAppIdentifier
    static let socketFolderName = releaseSocketFolderName
    #endif

    static let allOwnSourceIDs: Set<String> = [releaseSourceID, debugSourceID]
    static let maxMessage = 1 << 20

    static var folder: URL {
        URL(fileURLWithPath: NSHomeDirectory())
            .appendingPathComponent("Library/Application Support/pFlow", isDirectory: true)
            .appendingPathComponent(socketFolderName, isDirectory: true)
    }

    static var socketPath: String { folder.appendingPathComponent("link.sock").path }

    struct Message: Codable, Equatable {
        enum Kind: String, Codable {
            case begin
            case rebind
            case attached
            case mark
            case marked
            case clear
            case cleared
            case interrupted
            case end
        }
        var kind: Kind
        var take: String?
        var text: String?
        var seq: Int?
        var bundle: String?
        var source: String?
        var reason: String?
        var ok: Bool?
        var markedLength: Int?
        var at: Double?

        init(_ kind: Kind, take: String? = nil, text: String? = nil, seq: Int? = nil,
             bundle: String? = nil, source: String? = nil, reason: String? = nil,
             ok: Bool? = nil, markedLength: Int? = nil, at: Double? = nil) {
            self.kind = kind
            self.take = take
            self.text = text
            self.seq = seq
            self.bundle = bundle
            self.source = source
            self.reason = reason
            self.ok = ok
            self.markedLength = markedLength
            self.at = at
        }
    }

    static func frame(_ message: Message) -> Data? {
        guard let body = try? JSONEncoder().encode(message), body.count <= maxMessage else { return nil }
        var length = UInt32(body.count).bigEndian
        var data = Data(bytes: &length, count: 4)
        data.append(body)
        return data
    }

    static func unframe(_ buffer: inout Data) -> [Message]? {
        var out: [Message] = []
        while buffer.count >= 4 {
            let length = buffer.prefix(4).reduce(0) { $0 << 8 | Int($1) }
            guard length <= maxMessage else { return nil }
            guard buffer.count >= 4 + length else { break }
            let body = buffer.subdata(in: buffer.startIndex + 4 ..< buffer.startIndex + 4 + length)
            buffer.removeSubrange(buffer.startIndex ..< buffer.startIndex + 4 + length)
            guard let message = try? JSONDecoder().decode(Message.self, from: body) else { return nil }
            out.append(message)
        }
        return out
    }

    static func send(_ message: Message, on fd: Int32) -> Bool {
        guard let data = frame(message) else { return false }
        return data.withUnsafeBytes { raw -> Bool in
            var sent = 0
            while sent < data.count {
                let n = Darwin.send(fd, raw.baseAddress!.advanced(by: sent), data.count - sent, 0)
                if n <= 0 { return false }
                sent += n
            }
            return true
        }
    }

    static func address(_ path: String) -> sockaddr_un? {
        var addr = sockaddr_un()
        addr.sun_family = sa_family_t(AF_UNIX)
        let bytes = Array(path.utf8)
        guard bytes.count < MemoryLayout.size(ofValue: addr.sun_path) else { return nil }
        withUnsafeMutableBytes(of: &addr.sun_path) { raw in
            for (i, b) in bytes.enumerated() { raw[i] = b }
            raw[bytes.count] = 0
        }
        return addr
    }

    // MARK: Kernel audit-token peer code-signature checks

    static func peerCode(_ fd: Int32) -> SecCode? {
        var token = audit_token_t()
        var length = socklen_t(MemoryLayout<audit_token_t>.size)
        guard getsockopt(fd, SOL_LOCAL, LOCAL_PEERTOKEN, &token, &length) == 0 else { return nil }
        let data = withUnsafeBytes(of: &token) { Data($0) }
        var code: SecCode?
        guard SecCodeCopyGuestWithAttributes(nil, [kSecGuestAttributeAudit: data] as CFDictionary, [], &code) == errSecSuccess else { return nil }
        return code
    }

    static func requirement(ofBundle url: URL) -> SecRequirement? {
        var staticCode: SecStaticCode?
        guard SecStaticCodeCreateWithPath(url as CFURL, [], &staticCode) == errSecSuccess, let staticCode else { return nil }
        var requirement: SecRequirement?
        guard SecCodeCopyDesignatedRequirement(staticCode, [], &requirement) == errSecSuccess else { return nil }
        return requirement
    }

    static func satisfies(_ code: SecCode, _ requirement: SecRequirement) -> Bool {
        SecCodeCheckValidity(code, [], requirement) == errSecSuccess
    }

    static func identifier(_ code: SecCode) -> String? {
        var staticCode: SecStaticCode?
        guard SecCodeCopyStaticCode(code, [], &staticCode) == errSecSuccess, let staticCode else { return nil }
        var info: CFDictionary?
        guard SecCodeCopySigningInformation(staticCode, [], &info) == errSecSuccess,
              let dict = info as? [String: Any] else { return nil }
        return dict[kSecCodeInfoIdentifier as String] as? String
    }

    static func selfLeafCertificateSHA1() -> String? {
        var me: SecCode?
        guard SecCodeCopySelf([], &me) == errSecSuccess, let me else { return nil }
        var staticCode: SecStaticCode?
        guard SecCodeCopyStaticCode(me, [], &staticCode) == errSecSuccess, let staticCode else { return nil }
        var info: CFDictionary?
        guard SecCodeCopySigningInformation(staticCode, SecCSFlags(rawValue: kSecCSSigningInformation), &info) == errSecSuccess,
              let dict = info as? [String: Any],
              let certs = dict[kSecCodeInfoCertificates as String] as? [SecCertificate],
              let leaf = certs.first else { return nil }
        let der = SecCertificateCopyData(leaf) as Data
        return Insecure.SHA1.hash(data: der).map { String(format: "%02x", $0) }.joined()
    }

    /// Builds the fixed `SecRequirement` string held by the helper to authenticate pFlow.
    /// Never reads anything from the connecting peer's bundle.
    static func serverRequirementString(
        isRelease: Bool = InputMethodWire.isReleaseBuild,
        appIdentifier: String = InputMethodWire.appIdentifier,
        developerTeam: String? = Bundle.main.object(forInfoDictionaryKey: "PFLOWUpdateTeamID") as? String,
        selfLeafCertSHA1: String? = InputMethodWire.selfLeafCertificateSHA1()
    ) -> String? {
        let team = developerTeam?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let validTeam = team.count == 10 && team.allSatisfy { $0.isASCII && ($0.isUppercase || $0.isNumber) }
        let leaf = selfLeafCertSHA1?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
        let validLeaf = leaf.count == 40 && leaf.allSatisfy { ("0"..."9").contains($0) || ("a"..."f").contains($0) }

        if isRelease {
            if validTeam {
                return "identifier \"\(appIdentifier)\" and anchor apple generic and certificate 1[field.1.2.840.113635.100.6.2.6] and certificate leaf[field.1.2.840.113635.100.6.1.13] and certificate leaf[subject.OU] = \"\(team)\""
            }
            if validLeaf {
                return "identifier \"\(appIdentifier)\" and certificate leaf = H\"\(leaf)\""
            }
            // Release builds must never accept an unsigned or ad-hoc peer.
            return nil
        }

        if validLeaf {
            return "identifier \"\(appIdentifier)\" and certificate leaf = H\"\(leaf)\""
        }
        return "identifier \"\(appIdentifier)\""
    }

    static func pinnedServerRequirement(
        isRelease: Bool = InputMethodWire.isReleaseBuild,
        appIdentifier: String = InputMethodWire.appIdentifier,
        developerTeam: String? = Bundle.main.object(forInfoDictionaryKey: "PFLOWUpdateTeamID") as? String,
        selfLeafCertSHA1: String? = InputMethodWire.selfLeafCertificateSHA1()
    ) -> SecRequirement? {
        guard let text = serverRequirementString(
            isRelease: isRelease,
            appIdentifier: appIdentifier,
            developerTeam: developerTeam,
            selfLeafCertSHA1: selfLeafCertSHA1
        ) else { return nil }
        var req: SecRequirement?
        guard SecRequirementCreateWithString(text as CFString, [], &req) == errSecSuccess else { return nil }
        return req
    }

    static func embedded(in app: URL) -> URL {
        app.appendingPathComponent("Contents/Library/Input Methods").appendingPathComponent(bundleName)
    }
}

/// Single keyboard-restore rule shared by every layer (active take exit, post-take watchdog,
/// helper disconnect/orphan watchdog, and launch-time restore/cleanup).
/// Order: preferred -> saved `inputMethodRestoreSource` -> underlying keyboard layout ->
/// enabled ASCII-capable sources -> enable + select ABC. Always excludes `allOwnSourceIDs`.
enum KeyboardRestore {
    static let abcSourceID = "com.apple.keylayout.ABC"

    struct Environment {
        var currentSourceID: () -> String?
        var readSaved: () -> String?
        var clearSaved: () -> Void
        var underlyingLayoutID: () -> String?
        var enabledASCIISourceIDs: () -> [String]
        var isEnabled: (String) -> Bool
        var enableSource: (String) -> Bool
        var selectSource: (String) -> Bool

        static func live(appID: String = InputMethodWire.appIdentifier) -> Environment {
            let cfApp = appID as CFString
            let cfKey = InputMethodWire.restoreKey as CFString
            return Environment(
                currentSourceID: { KeyboardRestore.currentSourceID() },
                readSaved: {
                    CFPreferencesAppSynchronize(cfApp)
                    return CFPreferencesCopyAppValue(cfKey, cfApp) as? String
                },
                clearSaved: {
                    CFPreferencesSetAppValue(cfKey, nil, cfApp)
                    CFPreferencesAppSynchronize(cfApp)
                },
                underlyingLayoutID: { KeyboardRestore.underlyingLayoutID() },
                enabledASCIISourceIDs: { KeyboardRestore.enabledASCIISourceIDs() },
                isEnabled: { KeyboardRestore.source(id: $0, enabledOnly: true) != nil },
                enableSource: { id in
                    guard let src = KeyboardRestore.source(id: id, enabledOnly: false) else { return false }
                    return TISEnableInputSource(src) == noErr
                },
                selectSource: { KeyboardRestore.select($0) }
            )
        }
    }

    static func candidates(
        preferred: String?,
        saved: String?,
        underlying: String?,
        asciiSources: [String]
    ) -> [String] {
        var seen = Set<String>()
        var out: [String] = []
        for id in [preferred, saved, underlying].compactMap({ $0 }) + asciiSources {
            guard !id.isEmpty, !InputMethodWire.allOwnSourceIDs.contains(id), seen.insert(id).inserted else { continue }
            out.append(id)
        }
        return out
    }

    @discardableResult
    static func restore(preferred: String? = nil, environment: Environment = .live()) -> String? {
        let list = candidates(
            preferred: preferred,
            saved: environment.readSaved(),
            underlying: environment.underlyingLayoutID(),
            asciiSources: environment.enabledASCIISourceIDs()
        )
        for id in list {
            if environment.selectSource(id) {
                environment.clearSaved()
                return id
            }
        }
        if !environment.isEnabled(abcSourceID) {
            _ = environment.enableSource(abcSourceID)
        }
        if environment.selectSource(abcSourceID) {
            environment.clearSaved()
            return abcSourceID
        }
        return nil
    }

    static func currentSourceID() -> String? {
        guard let source = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue(),
              let raw = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) else { return nil }
        return Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
    }

    static func sources(id: String, enabledOnly: Bool) -> [TISInputSource] {
        (TISCreateInputSourceList([kTISPropertyInputSourceID: id] as CFDictionary, !enabledOnly)?.takeRetainedValue() as? [TISInputSource]) ?? []
    }

    static func source(id: String, enabledOnly: Bool) -> TISInputSource? {
        sources(id: id, enabledOnly: enabledOnly).first
    }

    @discardableResult
    static func select(_ id: String) -> Bool {
        guard let src = source(id: id, enabledOnly: true) else { return false }
        return TISSelectInputSource(src) == noErr
    }

    static func underlyingLayoutID() -> String? {
        guard let layout = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue(),
              let raw = TISGetInputSourceProperty(layout, kTISPropertyInputSourceID) else { return nil }
        let id = Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
        return InputMethodWire.allOwnSourceIDs.contains(id) ? nil : id
    }

    static func enabledASCIISourceIDs() -> [String] {
        let list = (TISCreateASCIICapableInputSourceList()?.takeRetainedValue() as? [TISInputSource]) ?? []
        var out: [String] = []
        for source in list {
            guard let raw = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) else { continue }
            let id = Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
            if !InputMethodWire.allOwnSourceIDs.contains(id) { out.append(id) }
        }
        return out
    }
}

/// Minimal text client interface for `pFlow Dictation` and its unit tests.
/// Intentionally exposes NO `insertText` and NO field text read-back (L1, L8).
protocol LiveMarkedClient: AnyObject {
    var bundle: String? { get }
    func setMarked(_ text: String)
    var markedLength: Int { get }
}

/// Pure helper-side take logic, shared by `pFlowInput` and `PFlowTests`.
/// Enforces L1 (marked text only, commitComposition clears), L5 (key/click clears first),
/// and single-bind without probation/bounce.
final class InputMethodHelperCore {
    enum Event: Equatable {
        case none
        case attached(takeID: String, bundle: String?, at: TimeInterval)
        case interrupted(takeID: String, reason: String)
    }

    private struct Activation {
        let controller: ObjectIdentifier
        let client: LiveMarkedClient
        let at: TimeInterval
    }

    private var takeID: String?
    private var targetBundle: String?
    private var after: TimeInterval = .infinity
    private var boundController: ObjectIdentifier?
    private var boundClient: LiveMarkedClient?
    private var lastActivation: Activation?
    // A target can report zero even after setMarked. Still clear anything
    // sent to it, but do not treat that as proof of a working binding.
    private(set) var hasMarked = false
    private var confirmed = false
    private var interrupted = false
    private var cleared = false
    private var lastMarkSeq = 0

    var hasActiveTake: Bool { takeID != nil }

    func begin(takeID: String, bundle: String, after: TimeInterval) -> Event {
        clearCurrentIfMarked()
        self.takeID = takeID
        self.targetBundle = bundle
        self.after = after
        boundController = nil
        boundClient = nil
        hasMarked = false
        confirmed = false
        interrupted = false
        cleared = false
        lastMarkSeq = 0
        if let last = lastActivation, last.at >= after, last.client.bundle == bundle {
            boundController = last.controller
            boundClient = last.client
            return .attached(takeID: takeID, bundle: last.client.bundle, at: last.at)
        }
        return .none
    }

    /// Updates the activation freshness threshold when pFlow performs a re-select bounce.
    func rebind(takeID: String, after: TimeInterval) -> Event {
        guard self.takeID == takeID, !interrupted, !cleared, !confirmed, let targetBundle else { return .none }
        if boundController != nil {
            // An attach bounce can race a first activation. Only replace a
            // client we actually tried to mark without confirmation.
            guard hasMarked else { return .none }
            clearCurrentIfMarked()
            boundController = nil
            boundClient = nil
            lastActivation = nil
        }
        self.after = after
        if let last = lastActivation, last.at >= after, last.client.bundle == targetBundle {
            boundController = last.controller
            boundClient = last.client
            return .attached(takeID: takeID, bundle: last.client.bundle, at: last.at)
        }
        return .none
    }

    func activated(controller: ObjectIdentifier, client: LiveMarkedClient, at time: TimeInterval) -> Event {
        if client.bundle == InputMethodWire.appIdentifier { return .none }
        lastActivation = Activation(controller: controller, client: client, at: time)
        guard let takeID, let targetBundle, !interrupted else { return .none }
        let fresh = time >= after && client.bundle == targetBundle
        if boundController == nil {
            guard fresh else { return .none }
            boundController = controller
            boundClient = client
            return .attached(takeID: takeID, bundle: client.bundle, at: time)
        }
        if boundController == controller {
            boundClient = client
            return .none
        }
        if !hasMarked {
            if fresh {
                boundController = controller
                boundClient = client
            }
            return .none
        }
        clearCurrentIfMarked()
        interrupted = true
        return .interrupted(takeID: takeID, reason: "clientChanged")
    }

    func deactivated(controller: ObjectIdentifier) -> Event {
        if lastActivation?.controller == controller { lastActivation = nil }
        guard let takeID, !interrupted, boundController == controller else { return .none }
        // Writer can deactivate immediately and still accept and report
        // marked text. Until the first confirmation, trust the mark replies.
        guard confirmed else { return .none }
        guard hasMarked else {
            clearCurrentIfMarked()
            boundController = nil
            boundClient = nil
            return cleared ? .none : .interrupted(takeID: takeID, reason: "bindingLost")
        }
        clearCurrentIfMarked()
        interrupted = true
        return .interrupted(takeID: takeID, reason: "deactivated")
    }

    func mark(takeID: String, text: String, seq: Int = 0) -> (ok: Bool, markedLength: Int) {
        guard self.takeID == takeID, !interrupted, !cleared, let client = boundClient else {
            return (false, 0)
        }
        if seq > 0 && seq <= lastMarkSeq { return (false, client.markedLength) }
        if seq > 0 { lastMarkSeq = seq }
        client.setMarked(text)
        hasMarked = !text.isEmpty
        let length = client.markedLength
        if hasMarked && length > 0 { confirmed = true }
        return (true, length)
    }

    func clear(takeID: String) -> (ok: Bool, markedLength: Int) {
        guard self.takeID == takeID else { return (false, 0) }
        cleared = true
        guard let client = boundClient else {
            let wasMarked = hasMarked
            hasMarked = false
            return (!wasMarked, 0)
        }
        client.setMarked("")
        hasMarked = false
        let len = client.markedLength
        return (len == 0, len)
    }

    /// L5: User key-down or mouse click clears marked text FIRST, then notifies pFlow.
    func personInput(kind: String, controller: ObjectIdentifier) -> Event {
        guard let takeID, !interrupted, boundController == controller else { return .none }
        clearCurrentIfMarked()
        interrupted = true
        return .interrupted(takeID: takeID, reason: kind)
    }

    /// L1: App requested `commitComposition`: ALWAYS clear, NEVER commit live words.
    /// Ignore no-op `commitComposition` calls when nothing is marked yet.
    func appCommit(controller: ObjectIdentifier) -> Event {
        guard hasMarked else { return .none }
        if let takeID, !interrupted, boundController == controller {
            clearCurrentIfMarked()
            interrupted = true
            return .interrupted(takeID: takeID, reason: "appCommit")
        }
        clearCurrentIfMarked()
        return .none
    }

    func end(takeID: String?) {
        if let takeID, self.takeID != takeID { return }
        clearCurrentIfMarked()
        resetTake()
    }

    @discardableResult
    func lostServer() -> Bool {
        let active = takeID != nil
        clearCurrentIfMarked()
        resetTake()
        return active
    }

    private func clearCurrentIfMarked() {
        if hasMarked {
            boundClient?.setMarked("")
            hasMarked = false
        }
    }

    private func resetTake() {
        takeID = nil
        targetBundle = nil
        after = .infinity
        boundController = nil
        boundClient = nil
        hasMarked = false
        confirmed = false
        interrupted = false
        cleared = false
        lastMarkSeq = 0
    }

    static let orphanDelay: TimeInterval = 3.0

    static func orphanRestoreDue(hasTake: Bool, selectedIsOurs: Bool, sinceActivation: TimeInterval) -> Bool {
        !hasTake && selectedIsOurs && sinceActivation >= orphanDelay
    }
}
