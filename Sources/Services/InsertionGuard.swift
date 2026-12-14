import AppKit
import ApplicationServices
import Foundation

/// A place pFlow never pastes into.
enum NoTypePlace: Equatable {
    /// A line break would run a command.
    case terminal
    /// The keys would go to another computer or a virtual machine.
    case remote
}

/// The one list of places pFlow never pastes into, by app and by the
/// focused element's web classes (a terminal inside an editor or a page).
enum NoTypePlaces {
    static let terminals: Set<String> = [
        "com.apple.Terminal", "com.googlecode.iterm2", "dev.warp.Warp-Stable", "dev.warp.Warp",
        "dev.warp.Warp-Preview", "net.kovidgoyal.kitty", "org.alacritty", "io.alacritty",
        "com.github.wez.wezterm", "co.zeit.hyper", "com.mitchellh.ghostty", "org.tabby",
    ]
    static let remotes: Set<String> = [
        "com.microsoft.rdc.macos", "com.microsoft.rdc.mac", "com.microsoft.rdc.osx.beta",
        "com.apple.ScreenSharing", "com.realvnc.vncviewer", "com.teamviewer.TeamViewer",
        "com.anydesk.anydeskmacos", "com.parallels.desktop.console", "com.vmware.fusion",
        "com.utmapp.UTM", "org.virtualbox.app.VirtualBoxVM", "com.github.cirruslabs.tart",
        "com.citrix.receiver.icaviewer.mac", "tv.parsec.www",
    ]
    /// xterm.js's input box: VS Code's terminal panel and web terminals.
    static let terminalElementClasses: Set<String> = ["xterm-helper-textarea"]

    static func place(bundleID: String?, elementClasses: [String]) -> NoTypePlace? {
        if let bundleID, terminals.contains(bundleID) { return .terminal }
        if elementClasses.contains(where: terminalElementClasses.contains) { return .terminal }
        if let bundleID, remotes.contains(bundleID) { return .remote }
        return nil
    }
}

/// Whether an input method is composing text in the field (Japanese, Chinese, Korean):
/// only a real composition counts, never the keyboard language alone.
enum InputComposition {
    /// `markedLength` is the field's marked text length when it reports one, nil when it cannot say.
    static func composing(markedLength: Int?, tracked: Bool) -> Bool {
        if let markedLength { return markedLength > 0 }
        return tracked
    }
}

/// Input method families, by input source ID; each ends a composition with its own keys.
enum InputMethodFamily: Equatable {
    case japanese, chinese, korean, phonetic, other

    static func of(sourceID: String) -> InputMethodFamily {
        let id = sourceID.lowercased()
        if id.contains("kotoeri") || id.contains("japanese") || id.contains("atok") { return .japanese }
        if id.contains("korean") || id.contains("hangul") { return .korean }
        if id.contains("rime") || id.contains("squirrel") || id.contains("cantonese") || id.contains("jyutping") { return .chinese }
        if id.contains("vietnamese") || id.contains("telex") || id.contains("vni") || id.contains("viqr")
            || id.contains("transliteration") || id.contains("hindi") { return .phonetic }
        if id.contains(".scim") || id.contains(".tcim") || id.contains("pinyin") || id.contains("zhuyin")
            || id.contains("chinese") || id.contains("wubi") || id.contains("cangjie") || id.contains("sogou")
            || id.contains("stroke") { return .chinese }
        return .other
    }
}

enum CompositionKeys {
    static let `return`: Int64 = 36, enter: Int64 = 76, escape: Int64 = 53, space: Int64 = 49
    static let digits: Set<Int64> = [18, 19, 20, 21, 23, 22, 26, 28, 25]
    static let punctuation: Set<Int64> = [43, 47, 44, 41, 39, 33, 30, 27, 24, 50, 42]
    static let arrows: Set<Int64> = [123, 124, 125, 126]
    static let navigation: Set<Int64> = Set<Int64>([51, 117, 115, 119, 116, 121]).union(arrows)

    static func commits(_ key: Int64, in family: InputMethodFamily) -> Bool {
        if key == `return` || key == enter || key == escape { return true }
        switch family {
        case .japanese, .other: return false
        case .chinese: return key == space || digits.contains(key)
        case .korean: return key == space || punctuation.contains(key) || arrows.contains(key)
        case .phonetic: return key == space
        }
    }
}

struct CompositionTracker: Equatable {
    static let preTakeExpiry: UInt64 = 60_000_000_000
    static let keptKeys = 200

    struct Key: Equatable {
        let code: Int64
        let at: UInt64
        var source: String?
    }

    private(set) var keys: [Key] = []
    private(set) var lastEnd: UInt64 = 0

    mutating func key(_ code: Int64, shortcut: Bool, at time: UInt64, source: String? = nil) {
        if shortcut { return }
        if code == CompositionKeys.return || code == CompositionKeys.enter || code == CompositionKeys.escape {
            end(at: time)
            return
        }
        keys.append(Key(code: code, at: time, source: source))
        if keys.count > Self.keptKeys { keys.removeFirst(keys.count - Self.keptKeys) }
    }

    mutating func stamp(at time: UInt64, source: String) {
        guard let index = keys.lastIndex(where: { $0.at == time && $0.source == nil }) else { return }
        if source.isEmpty { keys.remove(at: index) } else { keys[index].source = source }
    }

    var mayBeComposing: Bool { keys.contains { $0.source != "" } }

    mutating func click(commits: Bool, at time: UInt64) {
        if commits { end(at: time) }
    }

    mutating func end(at time: UInt64) {
        if !keys.isEmpty { lastEnd = time }
        keys.removeAll()
    }

    func replay(sourceID: String?) -> (since: UInt64?, lastCommit: UInt64) {
        guard let sourceID else { return (nil, lastEnd) }
        let family = InputMethodFamily.of(sourceID: sourceID)
        let start = (keys.lastIndex { $0.source != nil && $0.source != sourceID }).map { $0 + 1 } ?? 0
        var since: UInt64?
        var lastCommit = start > 0 ? max(lastEnd, keys[start - 1].at) : lastEnd
        for key in keys[start...] {
            if CompositionKeys.commits(key.code, in: family) {
                if since != nil { lastCommit = key.at }
                since = nil
            } else if CompositionKeys.navigation.contains(key.code) {
                if since != nil { since = key.at }
            } else {
                since = key.at
            }
        }
        return (since, lastCommit)
    }

    func snapshot(at time: UInt64, sourceID: String?) -> Bool {
        guard let since = replay(sourceID: sourceID).since else { return false }
        return time >= since && time - since < Self.preTakeExpiry
    }

    func composing(snapshot: Bool, takeStart: UInt64, sourceID: String?) -> Bool {
        guard sourceID != nil else { return false }
        let state = replay(sourceID: sourceID)
        if snapshot, state.lastCommit < takeStart { return true }
        if let since = state.since, since >= takeStart { return true }
        return false
    }
}

/// The one way pFlow finds the focused field and top-level window of another app.
@MainActor
enum FocusedElement {
    static let windowTextAreaApps: Set<String> = ["org.libreoffice.script"]

    static func attribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
        var value: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
    }

    static func element(_ element: AXUIElement, _ name: String) -> AXUIElement? {
        guard let value = attribute(element, name), CFGetTypeID(value) == AXUIElementGetTypeID() else { return nil }
        return (value as! AXUIElement)
    }

    static func focusedWindow(of pid: pid_t) -> AXUIElement? {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.3)
        return element(app, kAXFocusedWindowAttribute)
    }

    static func of(pid: pid_t, bundleID: String?) -> AXUIElement? {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.3)
        if let focused = element(app, kAXFocusedUIElementAttribute) { return focused }
        guard let bundleID, windowTextAreaApps.contains(bundleID), let window = element(app, kAXFocusedWindowAttribute) else { return nil }
        return textArea(in: window)
    }

    private static func textArea(in window: AXUIElement) -> AXUIElement? {
        var queue = [window], seen = 0
        while !queue.isEmpty, seen < 300 {
            let next = queue.removeFirst()
            seen += 1
            if attribute(next, kAXRoleAttribute) as? String == kAXTextAreaRole,
               attribute(next, kAXSelectedTextRangeAttribute) != nil { return next }
            queue += (attribute(next, kAXChildrenAttribute) as? [AXUIElement]) ?? []
        }
        return nil
    }

    static func inWebArea(_ start: AXUIElement) -> Bool {
        var current: AXUIElement? = start
        for _ in 0..<40 {
            guard let node = current else { return false }
            if attribute(node, kAXRoleAttribute) as? String == "AXWebArea" { return true }
            current = element(node, kAXParentAttribute)
        }
        return false
    }

    static func markedLength(_ element: AXUIElement) -> Int? {
        guard let raw = attribute(element, "AXTextInputMarkedRange"), CFGetTypeID(raw) == AXValueGetTypeID() else { return nil }
        var range = CFRange()
        return AXValueGetValue(raw as! AXValue, .cfRange, &range) ? range.length : nil
    }
}

/// Reads, from the OS and target app, the paste-time facts `Delivery.decide` evaluates.
/// Moved from `KeyLiveTextField.swift` and stripped of field-identity / person-acted / modifier checks.
/// Every Accessibility read defaults to "fine" when missing or unreadable.
@MainActor
struct TargetCheck {
    let pid: pid_t
    let window: AXUIElement?
    let bundleID: String?
    var composition: (composing: Bool, at: UInt64) = (false, 0)

    static let menuRoles: Set<String> = [
        kAXMenuRole as String,
        kAXMenuItemRole as String,
        kAXMenuBarRole as String,
        kAXMenuBarItemRole as String,
    ]
    static let textRoles: Set<String> = [
        kAXTextFieldRole as String,
        kAXTextAreaRole as String,
        kAXComboBoxRole as String,
        "AXSearchField",
    ]

    func focused() -> AXUIElement? { FocusedElement.of(pid: pid, bundleID: bundleID) }

    func classes(_ element: AXUIElement) -> [String] {
        (FocusedElement.attribute(element, "AXDOMClassList") as? [String]) ?? []
    }

    /// The app that has the keyboard, asked of the system (not a cached notification).
    static func keyboardAppPID() -> pid_t? {
        let system = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(system, 0.3)
        guard let value = FocusedElement.attribute(system, kAXFocusedApplicationAttribute),
              CFGetTypeID(value) == AXUIElementGetTypeID() else { return nil }
        var pid: pid_t = 0
        return AXUIElementGetPid(value as! AXUIElement, &pid) == .success ? pid : nil
    }

    static func isPasswordField(_ element: AXUIElement) -> Bool {
        FocusedElement.attribute(element, kAXSubroleAttribute) as? String == kAXSecureTextFieldSubrole
    }

    /// Positive OS check for read-only or disabled text fields only; unknown or unreadable returns nil.
    static func readFieldEditable(_ element: AXUIElement?) -> Bool? {
        guard let element else { return nil }
        if (FocusedElement.attribute(element, kAXEnabledAttribute) as? Bool) == false {
            return false
        }
        guard let role = FocusedElement.attribute(element, kAXRoleAttribute) as? String,
              textRoles.contains(role) else { return nil }
        if (FocusedElement.attribute(element, "AXEditable") as? Bool) == false {
            return false
        }
        if !FocusedElement.inWebArea(element) {
            var settable: DarwinBoolean = true
            if AXUIElementIsAttributeSettable(element, kAXValueAttribute as CFString, &settable) == .success, !settable.boolValue {
                return false
            }
        }
        return true
    }

    /// Positive OS check for an open menu bar menu or context menu; unknown returns false.
    static func readMenuOpen(frontPID: pid_t, focusedElement: AXUIElement?) -> Bool {
        if let focusedElement,
           let role = FocusedElement.attribute(focusedElement, kAXRoleAttribute) as? String,
           menuRoles.contains(role) {
            return true
        }
        let system = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(system, 0.15)
        if let sysFocused = FocusedElement.element(system, kAXFocusedUIElementAttribute),
           let role = FocusedElement.attribute(sysFocused, kAXRoleAttribute) as? String,
           menuRoles.contains(role) {
            return true
        }
        let app = AXUIElementCreateApplication(frontPID)
        AXUIElementSetMessagingTimeout(app, 0.15)
        if let menuBar = FocusedElement.element(app, kAXMenuBarAttribute),
           let selected = FocusedElement.attribute(menuBar, kAXSelectedChildrenAttribute) as? [AXUIElement],
           !selected.isEmpty {
            return true
        }
        return false
    }

    /// One pass over the paste-time facts for `Delivery.decide`.
    func pasteFacts(keysStillHeld: Bool, clipboardUnavailable: Bool) -> DeliveryFacts {
        let accessibilityOff = !AXIsProcessTrusted()
        let frontApp = NSWorkspace.shared.frontmostApplication
        let frontPID = Self.keyboardAppPID() ?? frontApp?.processIdentifier ?? 0
        let frontBundleID = (frontPID == frontApp?.processIdentifier) ? frontApp?.bundleIdentifier : NSRunningApplication(processIdentifier: frontPID)?.bundleIdentifier
        let frontWindow = frontPID > 0 ? FocusedElement.focusedWindow(of: frontPID) : nil
        let windowChanged: Bool
        if let keyWin = window, let nowWin = frontWindow {
            windowChanged = !CFEqual(keyWin, nowWin)
        } else {
            windowChanged = false
        }
        let nowElement = frontPID > 0 ? FocusedElement.of(pid: frontPID, bundleID: frontBundleID) : nil
        let password = nowElement.map(Self.isPasswordField) ?? false
        let terminalOrRemote = NoTypePlaces.place(bundleID: frontBundleID ?? bundleID,
                                                  elementClasses: nowElement.map(classes) ?? [])
        let composing = InputComposition.composing(
            markedLength: nowElement.flatMap(FocusedElement.markedLength),
            tracked: PersonInput.shared.composing(since: composition, sourceID: PersonInput.selectedInputMethodID())
        )
        let fieldEditable = Self.readFieldEditable(nowElement)
        let menuOpen = frontPID > 0 ? Self.readMenuOpen(frontPID: frontPID, focusedElement: nowElement) : false

        return DeliveryFacts(
            keyDownApp: pid,
            frontApp: frontPID,
            windowChanged: windowChanged,
            password: password,
            secureInput: SecureInput.isEnabled,
            terminalOrRemote: terminalOrRemote,
            accessibilityOff: accessibilityOff,
            keysStillHeld: keysStillHeld,
            clipboardUnavailable: clipboardUnavailable,
            composing: composing,
            fieldEditable: fieldEditable,
            menuOpen: menuOpen
        )
    }
}
