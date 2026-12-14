import AppKit
import ApplicationServices
import Carbon.HIToolbox
import CoreGraphics

enum InjectionOutcome: Equatable {
    case pasted
    case cancelled
    case refused(DeliveryDecision)
}

@MainActor
protocol TextInjecting: AnyObject {
    var targetApplicationName: String? { get }
    var targetApplicationBundleID: String? { get }
    /// Remember the destination app and top-level window before showing pFlow controls.
    func captureTarget()
    func deliver(_ text: String) async -> InjectionOutcome
    func deliver(_ text: String, formatted: NSAttributedString?) async -> InjectionOutcome
    func deliver(_ text: String, formatted: NSAttributedString?, beforePasteCheck: (@MainActor () async -> Bool)?) async -> InjectionOutcome
    /// The captured field is a password field. Dictation does not start there.
    var targetIsSecure: Bool { get }
    /// The frontmost window at key-down is pFlow's own window. Dictation does not start there.
    var targetIsOwnWindow: Bool { get }
    /// L2: Whether the key-down target allows live words at the cursor (false uses backup preview).
    var targetAllowsLiveAtCursor: Bool { get }
    /// This build is trusted for Accessibility right now (never cached).
    var accessibilityGranted: Bool { get }
    /// Flushes any pending Step A clipboard restore on app quit.
    func flushPendingClipboardRestore()
}

extension TextInjecting {
    func deliver(_ text: String, formatted: NSAttributedString?) async -> InjectionOutcome { await deliver(text) }
    func deliver(_ text: String, formatted: NSAttributedString?, beforePasteCheck: (@MainActor () async -> Bool)?) async -> InjectionOutcome {
        _ = await beforePasteCheck?()
        return await deliver(text, formatted: formatted)
    }
    var targetIsSecure: Bool { false }
    var targetIsOwnWindow: Bool { false }
    var targetAllowsLiveAtCursor: Bool { true }
    var accessibilityGranted: Bool { true }
    func flushPendingClipboardRestore() {}
}

@MainActor
final class TextInjector: TextInjecting {
    private let pasteboard: NSPasteboard
    let clipboardHold: ClipboardHold
    let spacing: CaretSpacing

    /// Overridable hooks for unit tests without live apps or HID events.
    var copyToClipboard: () -> Bool = { false }
    var keysHeld: () -> Bool = { PersonInput.blockingKeysHeld() }
    var sendPaste: () -> Bool = { SyntheticKeys.paste() }
    var writePasteboard: ([NSPasteboardItem], NSPasteboard) -> Int? = { PasteboardSnapshot.write($0, to: $1) }
    var pasteFactsProvider: ((Bool, Bool) -> DeliveryFacts)?
    var caretReadProvider: (() -> (CaretFieldState?, EditorPlaceholder.Start?))?
    var currentFieldValueProvider: (() -> String?)?
    var keyWaitLimit: TimeInterval = Delivery.keyWaitLimitSeconds
    var keyPollInterval: Duration = .milliseconds(15)

    private var targetApp: NSRunningApplication?
    private var targetWindow: AXUIElement?
    private var composition: (composing: Bool, at: UInt64) = (false, 0)
    private(set) var targetIsSecure = false
    private(set) var targetIsOwnWindow = false
    private(set) var targetAllowsLiveAtCursor = false

    static let sessionType = PasteboardSnapshot.sessionType
    static let transientType = PasteboardSnapshot.transientType
    static let concealedType = PasteboardSnapshot.concealedType

    init(pasteboard: NSPasteboard = .general,
         spacing: CaretSpacing = PersonInput.shared.spacing,
         clipboardHold: ClipboardHold? = nil) {
        self.pasteboard = pasteboard
        self.spacing = spacing
        self.clipboardHold = clipboardHold ?? ClipboardHold(pasteboard: pasteboard)
    }

    var targetApplicationName: String? { targetApp?.localizedName }
    var targetApplicationBundleID: String? { targetApp?.bundleIdentifier }
    var accessibilityGranted: Bool { AXIsProcessTrusted() }

    func flushPendingClipboardRestore() {
        clipboardHold.flushNow()
    }

    /// Key-down capture: records only the frontmost app, its top-level AXFocusedWindow,
    /// wakes cold web accessibility, and checks password / pFlow own-window start guards.
    func captureTarget() {
        FocusMoves.shared.start()
        PersonInput.shared.start()
        targetApp = NSWorkspace.shared.frontmostApplication
        let ownPID = ProcessInfo.processInfo.processIdentifier
        let foreignSourceID = PersonInput.selectedInputMethodID()
        composition = PersonInput.shared.compositionSnapshot(sourceID: foreignSourceID)
        if let app = targetApp {
            targetIsOwnWindow = app.processIdentifier == ownPID
            var focused = FocusedElement.of(pid: app.processIdentifier, bundleID: app.bundleIdentifier)
            var electronAXJustWoke = false
            // Only poke WebAppAccessibility at key-down when no focused element is readable yet.
            // Re-enabling AXManualAccessibility on Electron (VS Code / Monaco) mid-session can cause
            // Monaco to rebuild its hidden textarea during an open IME composition.
            if focused == nil {
                let isElectron = WebAppAccessibility.kind(of: app) == .electron
                if WebAppAccessibility.enable(app) {
                    electronAXJustWoke = isElectron
                    focused = FocusedElement.of(pid: app.processIdentifier, bundleID: app.bundleIdentifier)
                }
            }
            targetWindow = FocusedElement.focusedWindow(of: app.processIdentifier)
            spacing.onWindowChanged(.ax(pid: app.processIdentifier, window: targetWindow))
            targetIsSecure = focused.map(TargetCheck.isPasswordField) ?? false
            let classes = (focused.flatMap { FocusedElement.attribute($0, "AXDOMClassList") as? [String] }) ?? []
            let noTypePlace = NoTypePlaces.place(bundleID: app.bundleIdentifier, elementClasses: classes)
            let menuOpen = TargetCheck.readMenuOpen(frontPID: app.processIdentifier, focusedElement: focused)
            let fieldEditable = TargetCheck.readFieldEditable(focused)
            let foreignComposing = InputComposition.composing(
                markedLength: focused.flatMap(FocusedElement.markedLength),
                tracked: composition.composing
            )
            let hasSelection = (focused.flatMap(selectionRange)?.length ?? 0) > 0
            targetAllowsLiveAtCursor = Self.allowsLiveAtCursor(
                ownWindow: targetIsOwnWindow,
                password: targetIsSecure,
                secureInput: SecureInput.isEnabled,
                terminalOrRemote: noTypePlace,
                menuOpen: menuOpen,
                fieldEditable: fieldEditable,
                foreignComposing: foreignComposing,
                hasSelection: hasSelection,
                electronAXJustWoke: electronAXJustWoke
            )
        } else {
            targetIsOwnWindow = false
            targetWindow = nil
            targetIsSecure = false
            targetAllowsLiveAtCursor = false
        }
    }

    /// Pure L2 check for key-down live-at-cursor eligibility.
    static func allowsLiveAtCursor(
        ownWindow: Bool,
        password: Bool,
        secureInput: Bool,
        terminalOrRemote: NoTypePlace?,
        menuOpen: Bool,
        fieldEditable: Bool?,
        foreignComposing: Bool,
        hasSelection: Bool,
        electronAXJustWoke: Bool = false
    ) -> Bool {
        if ownWindow || password || secureInput || electronAXJustWoke { return false }
        if terminalOrRemote != nil || menuOpen || fieldEditable == false { return false }
        if foreignComposing || hasSelection { return false }
        return true
    }

    func deliver(_ text: String) async -> InjectionOutcome {
        await deliver(text, formatted: nil, beforePasteCheck: nil)
    }

    func deliver(_ text: String, formatted: NSAttributedString?) async -> InjectionOutcome {
        await deliver(text, formatted: formatted, beforePasteCheck: nil)
    }

    func deliver(_ text: String, formatted: NSAttributedString?, beforePasteCheck: (@MainActor () async -> Bool)?) async -> InjectionOutcome {
        guard !text.isEmpty else {
            _ = await beforePasteCheck?()
            return .pasted
        }
        guard !Task.isCancelled else { return .cancelled }

        let keepCopy = copyToClipboard()
        let keysStillHeld = await waitForKeysToClear()
        guard !Task.isCancelled else { return .cancelled }

        // L6: finished text is ready and keys are up; clear marked text and restore keyboard before Delivery.decide.
        let liveClearConfirmed = await beforePasteCheck?() ?? true
        guard !Task.isCancelled else { return .cancelled }

        let lease = clipboardHold.acquire(keepCopy: keepCopy)
        var committed = false
        defer {
            if !committed, let lease {
                clipboardHold.releaseWithoutPaste(lease)
            }
        }
        let clipboardUnavailable = !keepCopy && lease == nil

        var facts = readPasteFacts(keysStillHeld: keysStillHeld, clipboardUnavailable: clipboardUnavailable)
        if !liveClearConfirmed { facts.composing = true }
        let decision = Delivery.decide(facts)

        if !decision.shouldSend {
            if decision.refusal == .focusChanged {
                let same = facts.frontApp == facts.keyDownApp
                let front = facts.frontApp == getpid() ? "self" : same ? "saved" : "other"
                ReasonLog.noteLine("focus: appChanged=\(!same) windowChanged=\(facts.windowChanged) front=\(front)")
            }
            ReasonLog.note("refused:", decision.refusal ?? .keysBlocked)
            var finalDecision = decision
            if Delivery.shouldKeepOnRefusal(decision, keepClipboard: keepCopy) {
                let item = Self.clipboardItem(text: text, formatted: formatted, sessionID: UUID().uuidString, private: false)
                if item == nil || writePasteboard([item!], pasteboard) == nil {
                    if let lease {
                        committed = true
                        clipboardHold.restoreSavedAfterFailedWrite(lease, keepCopy: keepCopy)
                    }
                    finalDecision = DeliveryDecision(
                        shouldSend: false,
                        refusal: decision.refusal,
                        card: .copyOnly,
                        status: decision.status,
                        putWordsOnClipboard: false
                    )
                }
            }
            return .refused(finalDecision)
        }

        // Last cancel gate before touching the clipboard: once words go on the clipboard,
        // let the single paste and put-back finish cleanly so the user's clipboard is never stranded.
        guard !Task.isCancelled else { return .cancelled }

        let frontWindowToken = currentWindowToken(for: facts.frontApp)
        spacing.onWindowChanged(frontWindowToken)
        let (readable, emptyEditor) = readCaretForSpacing(frontPID: facts.frontApp)
        let spaced = InsertionSpacing.prepareForDelivery(
            text,
            formatted: formatted,
            readable: readable,
            emptyEditor: emptyEditor,
            before: spacing.state,
            factMode: .watched
        )
        ReasonLog.noteLine(spaced.logSummary())

        let sessionID = UUID().uuidString
        let item = Self.pasteItem(text: spaced.text, formatted: spaced.formatted, sessionID: sessionID, keepCopy: keepCopy)
        let beforeRead = readCurrentFieldValue(frontPID: facts.frontApp)

        guard let item, let change = writePasteboard([item], pasteboard) else {
            if let lease {
                committed = true
                clipboardHold.restoreSavedAfterFailedWrite(lease, keepCopy: keepCopy)
            }
            ReasonLog.note("refused:", DeliveryRefusal.clipboardUnavailable)
            return .refused(DeliveryDecision(
                shouldSend: false,
                refusal: .clipboardUnavailable,
                card: .copyOnly,
                status: Delivery.clipboardStatus,
                putWordsOnClipboard: false
            ))
        }

        guard sendPaste() else {
            ReasonLog.note("refused:", DeliveryRefusal.keysBlocked)
            let unpadded = Self.clipboardItem(text: text, formatted: formatted, sessionID: UUID().uuidString, private: false)
            let wroteUnpadded = unpadded.flatMap { writePasteboard([$0], pasteboard) } != nil
            if !wroteUnpadded, let lease {
                committed = true
                clipboardHold.restoreSavedAfterFailedWrite(lease, keepCopy: keepCopy)
            }
            return .refused(Delivery.sendFailed(clipboardAvailable: wroteUnpadded))
        }

        spacing.onPasted(spaced.text, window: frontWindowToken)
        let frontPID = facts.frontApp
        committed = true
        clipboardHold.schedulePutBack(
            saved: lease?.saved,
            keepCopy: keepCopy,
            unpadded: text,
            unpaddedFormatted: formatted,
            padded: spaced.text,
            changeCount: change,
            sessionID: sessionID,
            beforeRead: beforeRead,
            readField: { [weak self] in self?.readCurrentFieldValue(frontPID: frontPID) }
        )
        return .pasted
    }

    // MARK: Pasteboard items

    static func pasteItem(text: String, formatted: NSAttributedString?, sessionID: String, keepCopy: Bool) -> NSPasteboardItem? {
        clipboardItem(text: text, formatted: formatted, sessionID: sessionID, private: !keepCopy)
    }

    static func clipboardItem(text: String, formatted: NSAttributedString?, sessionID: String, private: Bool) -> NSPasteboardItem? {
        let item = NSPasteboardItem()
        guard item.setString(text, forType: .string),
              item.setString(sessionID, forType: sessionType) else { return nil }
        if `private` {
            guard item.setString("", forType: transientType),
                  item.setString("", forType: concealedType) else { return nil }
        }
        if let formatted, formatted.string == text {
            for (type, data) in TemplateTextStyle.representations(for: formatted) {
                item.setData(data, forType: type)
            }
        }
        return item
    }

    // MARK: Paste-time probes & spacing reads

    private func readPasteFacts(keysStillHeld: Bool, clipboardUnavailable: Bool) -> DeliveryFacts {
        if let pasteFactsProvider {
            return pasteFactsProvider(keysStillHeld, clipboardUnavailable)
        }
        guard let targetApp else {
            let frontPID = TargetCheck.keyboardAppPID() ?? NSWorkspace.shared.frontmostApplication?.processIdentifier ?? 0
            return DeliveryFacts(
                keyDownApp: -1,
                frontApp: frontPID,
                accessibilityOff: !AXIsProcessTrusted(),
                keysStillHeld: keysStillHeld,
                clipboardUnavailable: clipboardUnavailable
            )
        }
        var check = TargetCheck(
            pid: targetApp.processIdentifier,
            window: targetWindow,
            bundleID: targetApp.bundleIdentifier
        )
        check.composition = composition
        return check.pasteFacts(keysStillHeld: keysStillHeld, clipboardUnavailable: clipboardUnavailable)
    }

    private func currentWindowToken(for pid: pid_t) -> SpacingWindowToken {
        guard pid > 0 else { return .none }
        return .ax(pid: pid, window: FocusedElement.focusedWindow(of: pid))
    }

    private func readCaretForSpacing(frontPID: pid_t) -> (CaretFieldState?, EditorPlaceholder.Start?) {
        if let caretReadProvider { return caretReadProvider() }
        guard frontPID > 0 else { return (nil, nil) }
        let bundleID = NSRunningApplication(processIdentifier: frontPID)?.bundleIdentifier ?? targetApp?.bundleIdentifier
        guard let field = FocusedElement.of(pid: frontPID, bundleID: bundleID) else { return (nil, nil) }
        guard let value = FocusedElement.attribute(field, kAXValueAttribute) as? String,
              let range = selectionRange(of: field) else { return (nil, nil) }
        let web = isWebContent(field, bundleID: bundleID)
        let placeholder = EditorPlaceholder.start(
            value: value,
            placeholderText: FocusedElement.attribute(field, "AXPlaceholderValue") as? String,
            markedEmpty: markedEmpty(field),
            webContent: web
        )
        return (CaretFieldState(text: value, selection: range), placeholder)
    }

    private func readCurrentFieldValue(frontPID: pid_t) -> String? {
        if let currentFieldValueProvider { return currentFieldValueProvider() }
        guard frontPID > 0 else { return nil }
        let bundleID = NSRunningApplication(processIdentifier: frontPID)?.bundleIdentifier ?? targetApp?.bundleIdentifier
        guard let field = FocusedElement.of(pid: frontPID, bundleID: bundleID) else { return nil }
        return FocusedElement.attribute(field, kAXValueAttribute) as? String
    }

    private func selectionRange(of field: AXUIElement) -> NSRange? {
        guard let raw = FocusedElement.attribute(field, kAXSelectedTextRangeAttribute),
              CFGetTypeID(raw) == AXValueGetTypeID() else { return nil }
        var range = CFRange()
        guard AXValueGetValue(raw as! AXValue, .cfRange, &range), range.location >= 0, range.length >= 0 else { return nil }
        return NSRange(location: range.location, length: range.length)
    }

    private func isWebContent(_ field: AXUIElement, bundleID: String?) -> Bool {
        if let app = targetApp, app.bundleIdentifier == bundleID, WebAppAccessibility.kind(of: app) != nil { return true }
        return FocusedElement.inWebArea(field)
    }

    private func markedEmpty(_ field: AXUIElement) -> Bool {
        var queue = [field], seen = 0
        while !queue.isEmpty, seen < 40 {
            let next = queue.removeFirst()
            seen += 1
            if let classes = FocusedElement.attribute(next, "AXDOMClassList") as? [String],
               classes.contains(where: EditorPlaceholder.emptyEditorClasses.contains) { return true }
            queue += (FocusedElement.attribute(next, kAXChildrenAttribute) as? [AXUIElement]) ?? []
        }
        return false
    }

    /// Waits up to `keyWaitLimit` (2.0 s) for the trigger key and Shift, Control, Option, Command to come up.
    /// Returns true if a blocking key is still held when the wait ends.
    private func waitForKeysToClear() async -> Bool {
        if !keysHeld() { return false }
        let clock = ContinuousClock()
        let expiry = clock.now.advanced(by: .milliseconds(Int((keyWaitLimit * 1000).rounded())))
        while clock.now < expiry {
            if Task.isCancelled { return keysHeld() }
            if !keysHeld() { return false }
            try? await clock.sleep(for: keyPollInterval)
        }
        return keysHeld()
    }
}

enum PasteboardSnapshot {
    static let sessionType = NSPasteboard.PasteboardType("com.pesh.pflow.session")
    static let transientType = NSPasteboard.PasteboardType("org.nspasteboard.TransientType")
    static let concealedType = NSPasteboard.PasteboardType("org.nspasteboard.ConcealedType")

    private enum SnapshotError: Error { case missingRepresentation }

    static func contents(_ item: NSPasteboardItem) throws -> [NSPasteboard.PasteboardType: Data] {
        try Dictionary(item.types.map { type in
            guard let bytes = item.data(forType: type) else { throw SnapshotError.missingRepresentation }
            return (type, bytes)
        }, uniquingKeysWith: { _, latest in latest })
    }

    static func capture(_ pasteboard: NSPasteboard = .general) -> [[NSPasteboard.PasteboardType: Data]]? {
        let revision = pasteboard.changeCount
        do {
            let items = try (pasteboard.pasteboardItems ?? []).map(contents)
            return revision == pasteboard.changeCount ? items : nil
        } catch { return nil }
    }

    static func isOwned(_ pasteboard: NSPasteboard, change: Int, session: String) -> Bool {
        pasteboard.changeCount == change && (pasteboard.string(forType: sessionType) == session
            || pasteboard.string(forType: NSPasteboard.PasteboardType(LegacyIdentity.clipboardType)) == session)
    }

    /// Every pFlow write to the pasteboard uses `prepareForNewContents(with: .currentHostOnly)`
    /// so Universal Clipboard never leaves the Mac.
    @discardableResult
    static func write(_ items: [NSPasteboardItem], to pasteboard: NSPasteboard = .general) -> Int? {
        pasteboard.prepareForNewContents(with: .currentHostOnly)
        guard items.isEmpty || pasteboard.writeObjects(items) else { return nil }
        return pasteboard.changeCount
    }

    @discardableResult
    static func writeText(_ text: String, to pasteboard: NSPasteboard = .general) -> Bool {
        let item = NSPasteboardItem()
        guard item.setString(text, forType: .string) else { return false }
        return write([item], to: pasteboard) != nil
    }

    @discardableResult
    static func restoreIfOwned(_ saved: [[NSPasteboard.PasteboardType: Data]], to pasteboard: NSPasteboard,
                               change: Int, session: String) -> Bool {
        guard isOwned(pasteboard, change: change, session: session) else { return false }
        return restore(saved, to: pasteboard)
    }

    @discardableResult
    static func restore(_ saved: [[NSPasteboard.PasteboardType: Data]], to pasteboard: NSPasteboard = .general) -> Bool {
        var rebuilt: [NSPasteboardItem] = []
        for formats in saved {
            let restored = NSPasteboardItem()
            formats.forEach { restored.setData($0.value, forType: $0.key) }
            rebuilt.append(restored)
        }
        return write(rebuilt, to: pasteboard) != nil
    }
}

/// Resets the spacing fact whenever another app activates or the active Space changes.
@MainActor
final class FocusMoves {
    static let shared = FocusMoves()
    private var started = false

    func start() {
        guard !started else { return }
        started = true
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didActivateApplicationNotification, NSWorkspace.activeSpaceDidChangeNotification] {
            center.addObserver(forName: name, object: nil, queue: .main) { _ in
                MainActor.assumeIsolated {
                    PersonInput.shared.spacing.onWindowChanged(.none)
                }
            }
        }
    }
}
