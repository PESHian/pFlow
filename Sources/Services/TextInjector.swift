import AppKit
import Carbon.HIToolbox
import CoreGraphics
import ApplicationServices

/// Why the finished text was not put in. Named on the Copy card, in plain
/// words, so the person never sees a generic "saved in History" for a cause
/// they could fix (Accessibility off, another window in front).
enum InsertionBlock: Equatable {
    /// This build is not trusted for Accessibility: no typing, no paste.
    case accessibilityOff
    case secureInput
    case appChanged
    case fieldChanged
    case textChanged
    case caretMoved
    /// A key was still held when the paste was due.
    case interrupted
    /// The take was cancelled while the paste was waiting.
    case cancelled
    case clipboard
    /// The clipboard holds something pFlow cannot save whole and put back (a promise its app no
    /// longer keeps): it is left alone, so the text cannot be pasted this time.
    case clipboardUnsaved
    case nothingToInsert
    case terminal
    case remoteViewer
    case passwordField
    /// The person pressed a key or clicked right when the text was due.
    case personActed
    case inputMethod
    /// The paste went out and the field still reads exactly as before.
    case notTaken
    /// The end replace: pFlow's selected words were no longer exactly its own.
    case selectionChanged
    /// The person's key presses and clicks could not be watched.
    case notWatching
    /// Live typing wrote into the field and then stopped for this reason.
    case typingStopped(LiveInlineOwnership.Stop)

    var reason: String {
        switch self {
        case .accessibilityOff: return "Accessibility is off, so pFlow could not put the text in."
        case .secureInput: return "Another app is blocking keystrokes, so the text was not put in."
        case .appChanged: return "You switched windows, so the text was not put in."
        case .fieldChanged: return "Can't reach this field, so the text was not put in."
        case .textChanged: return "The text in the field changed, so the words were not put in."
        case .caretMoved: return "The cursor moved, so the text was not put in."
        case .interrupted: return "A key was still held down, so the text was not put in."
        case .cancelled: return "The take was cancelled before the text could go in."
        case .clipboard: return "The clipboard could not be used, so the text was not put in."
        case .clipboardUnsaved: return "Your clipboard holds something pFlow can't put back whole, so pFlow left it alone. Copy the text here."
        case .nothingToInsert: return "There was no text to put in."
        case .terminal: return "pFlow does not type into terminals, where a line break would run a command."
        case .remoteViewer: return "pFlow does not type into remote desktop or virtual machine windows."
        case .passwordField: return "That is a password field, so the text was not put in."
        case .personActed: return "You were typing or clicking, so the text was not put in."
        case .inputMethod: return "Your input method was still composing, so the text was not put in."
        case .notTaken: return "The app did not take the text."
        case .selectionChanged: return "The words in the app changed, so the finished text was not put in."
        case .notWatching: return "pFlow could not watch the keyboard, so the finished text was not put in."
        case .typingStopped(let stop): return stop.cardReason
        }
    }
}

enum InjectionOutcome: Equatable {
    case pasted
    case unconfirmed
    case leftOnClipboard
    case savedToHistory(InsertionBlock)
    /// Another app holds Secure Event Input, which blocks synthetic keystrokes.
    case blockedBySecureInput(String?)
}

@MainActor
protocol TextInjecting {
    var targetApplicationName: String? { get }
    var targetApplicationBundleID: String? { get }
    /// Records which app to paste into. Called the moment recording starts,
    /// before any PFlow UI appears, so the target can't be mistaken for our own HUD.
    func captureTarget()
    func deliver(_ text: String) async -> InjectionOutcome
    func deliver(_ text: String, formatted: NSAttributedString?) async -> InjectionOutcome
    /// The captured field is a password field. Dictation does not start there.
    var targetIsSecure: Bool { get }
    /// This build is trusted for Accessibility right now (never cached: a
    /// grant made between two takes counts for the next one).
    var accessibilityGranted: Bool { get }

    // Live typing ("Type in the current app") for one take. `beginLive` uses
    // the field captured by `captureTarget`, so it runs right after it,
    // before any pFlow UI. The final-only `deliver` above is unchanged and is
    // what Off and Preview use.
    func beginLive(session: String) -> LiveInlineStart
    /// After `beginLive` returned `.waiting`: the same check over the field
    /// the app reports now. `.waiting` again while there is still nothing.
    func retryLive(session: String) -> LiveInlineStart
    /// Returns the reason when live typing stops with this update.
    func reconcileLive(session: String, transcript: String) -> LiveInlineOwnership.Stop?
    /// pFlow's words may be in the destination for this take.
    func typedLive(session: String) -> Bool
    func finalizeLive(session: String, text: String) -> LiveInlineFinal
    func cancelLive(session: String) -> LiveInlineCancel
    /// Waits (bounded) for held keys to be released, before the end of a take.
    func waitForKeysToClear() async
    /// After `finalizeLive` returned `.replace`: the finished text over pFlow's
    /// own selected words, through the checked paste.
    func insertOverSelection(_ text: String, own: OwnedWords, formatted: NSAttributedString?) async -> InjectionOutcome
    /// Live words through pFlow Dictation (the input method): the finished
    /// text committed once over the marked words and read back. Nil when the
    /// take did not use the input method.
    func finishInputMethod(session: String, text: String) async -> LiveInlineFinal?
    /// A held key kept this update's typed words out; the words belong in pFlow's own preview.
    func liveHeldBack(session: String) -> Bool
    /// The take ends before live words started (still waiting): anything begun is undone.
    func abandonLive(session: String)
    /// The take ended without a finished text (recognition failed): the live words shown stay as they
    /// are, and pFlow Dictation lets go, so the person's input source comes back now, not at the next take.
    func endLive(session: String)
    /// The finished text was seen to land: a next take in the same field may go right after it.
    func noteLanded(_ text: String)
    /// The take did not land: nothing for a next take to go right after.
    func forgetLanded()
}

extension TextInjecting {
    func noteLanded(_ text: String) {}
    func forgetLanded() {}
    func finishInputMethod(session: String, text: String) async -> LiveInlineFinal? { nil }
    func liveHeldBack(session: String) -> Bool { false }
    func abandonLive(session: String) {}
    func endLive(session: String) {}
    func deliver(_ text: String, formatted: NSAttributedString?) async -> InjectionOutcome { await deliver(text) }
    var targetIsSecure: Bool { false }
    var accessibilityGranted: Bool { true }
    func beginLive(session: String) -> LiveInlineStart { .preview(.unsupported) }
    func retryLive(session: String) -> LiveInlineStart { .preview(.unsupported) }
    func reconcileLive(session: String, transcript: String) -> LiveInlineOwnership.Stop? { nil }
    func typedLive(session: String) -> Bool { false }
    func finalizeLive(session: String, text: String) -> LiveInlineFinal { .notTyped }
    func cancelLive(session: String) -> LiveInlineCancel { .nothingTyped }
    func waitForKeysToClear() async {}
    func insertOverSelection(_ text: String, own: OwnedWords, formatted: NSAttributedString?) async -> InjectionOutcome {
        own.collapse()
        return .savedToHistory(.selectionChanged)
    }
}

@MainActor
final class TextInjector: TextInjecting {
    var copyToClipboard: () -> Bool = { false }
    private let pasteboard: NSPasteboard

    init(pasteboard: NSPasteboard = .general) {
        self.pasteboard = pasteboard
    }

    var targetApplicationName: String? { targetApp?.localizedName }
    var targetApplicationBundleID: String? { targetApp?.bundleIdentifier }
    var accessibilityGranted: Bool { AXIsProcessTrusted() }
    private static let sessionType = PasteboardSnapshot.sessionType
    /// nspasteboard.org markers: clipboard managers and history tools skip
    /// pFlow's own writes (transient: about to be replaced; concealed: private).
    static let transientType = NSPasteboard.PasteboardType("org.nspasteboard.TransientType")
    static let concealedType = NSPasteboard.PasteboardType("org.nspasteboard.ConcealedType")

    private var targetApp: NSRunningApplication?
    private var targetField: AXUIElement?
    private var originalValue: String?
    /// The field held only an empty editor's placeholder when the take began (EditorPlaceholder).
    private var placeholder: EditorPlaceholder.Start?
    private var placeholderStart: Bool { placeholder != nil }
    private var fieldUnreadable = false
    /// The focused field is a hidden box the app types through, not the page the person sees (Google Docs).
    private var fieldIsStandIn = false
    private var composition: (composing: Bool, at: UInt64) = (false, 0)
    private var originalSelection: CFRange?
    private(set) var targetIsSecure = false
    private var delivering = false
    private var live = LiveInlineSlot()
    /// The take using pFlow Dictation, while it does.
    private var inputMethodTake: String?
    private var inputMethodStarted: UInt64 = 0
    private var inputMethodStopped: LiveInlineOwnership.Stop?
    /// The take's input method never marked anything, so nothing of pFlow's is in the field.
    private var inputMethodNothingShown = false
    /// Cleared for the take once the input method could not be used.
    private var inputMethodAllowed = true
    /// When the take's target was captured: a person's key or click after it means the focused
    /// field may be one they chose, not the target, so it is never taken as the target later.
    private var capturedAt: UInt64 = 0
    /// Looking for the first marks in the target field, or taking marks back out: finishing waits for it.
    private var inputMethodCheck: Task<Void, Never>?
    /// For a moment after a take: keeps the caret after the finished text (keepCaretAfterFinished).
    private var caretKeeper: Task<Void, Never>?
    /// pFlow's last finished text that was seen to land, the field it went in, the character it ends
    /// with and the one after it there. The next take in that field, with no key or click of the
    /// person's since, goes right after it: its spacing comes from these, not from the caret the app
    /// reports. T3 Code reports its caret early once its box holds paragraphs, so the next take came
    /// with no space before it (owner 2026-11-11).
    private struct Landed { let field: AXUIElement; let text: String; let last: Character; let next: Character?; let at: UInt64 }
    private var landed: Landed?
    /// Where this take's words go, when the app's caret cannot say: right after pFlow's last text, or
    /// where its first live words showed. The characters on either side of that place, and its field.
    private var continuing: (last: Character, next: Character?)?
    private var continuingField: AXUIElement?
    /// The words of the newest live mark, before spacing, to mark them again when the spacing changes.
    private var lastMarkedWords: String?
    /// Whether the person pressed a key or clicked since a time; nil when nothing is watching.
    var personActed: (UInt64) -> Bool? = { PersonInput.shared.actedButEscape(since: $0) }
    /// Whether the person clicked since a time; nil when nothing is watching.
    var personClicked: (UInt64) -> Bool? = { PersonInput.shared.clicked(since: $0) }
    /// The first marks were taken back out and the client could not be read to prove them gone.
    private var inputMethodTakeBackUnread = false
    /// The target app's focused field is such a hidden box now (replaceable in tests). Chrome just opened
    /// has no field for Accessibility when the take begins; by its end, asked, it can say what its field is.
    lazy var fieldIsStandInNow: () -> Bool = { [unowned self] in self.focusedFieldNow().map(FocusedElement.isStandIn) ?? false }
    /// The target app's focused field now (replaceable in tests).
    lazy var focusedFieldNow: () -> AXUIElement? = { [unowned self] in self.targetApp.flatMap(self.focusedField) }
    /// Whether the person pressed a key or clicked since the take's target was captured; nil when
    /// nothing watches, so nobody can say (replaceable in tests).
    lazy var personActedSinceCapture: () -> Bool? = { [unowned self] in PersonInput.shared.acted(since: self.capturedAt) }
    /// Whether another app came forward or the desktop (Space) changed since the take's target was
    /// captured: a blur can make the app commit marked words with no key or click (replaceable in tests).
    lazy var focusMovedSinceCapture: () -> Bool = { [unowned self] in FocusMoves.shared.moved(since: self.capturedAt) }
    /// Words heard while the first marks are being looked for; marked once they are seen.
    private var inputMethodPending: String?
    /// How long the first marks have to show in the target field before they are taken back out.
    static let confirmWithin: TimeInterval = 0.7
    /// The same in web content (Chromium, Electron): its text reaches Accessibility later, more so
    /// right after a click from one web view into another in the same window (owner 2026-11-01, T3 Code).
    static let confirmWithinWeb: TimeInterval = 1.6
    /// Extra reads, 50 ms apart, of a field that still reads as before a paste (a slow app).
    static let lateReads = 30
    var inputMethod = InputMethodLink.shared
    /// The target field's text as Accessibility reads it (replaceable in tests).
    var readTarget: (AXUIElement) -> String? = { field in
        var value: CFTypeRef?
        return AXUIElementCopyAttributeValue(field, kAXValueAttribute as CFString, &value) == .success ? value as? String : nil
    }
    /// The guard for marked text over the captured target: nil while it holds (replaceable in tests).
    lazy var markedTextCheck: () -> LiveInlineOwnership.Stop? = { [unowned self] in
        guard let check = self.targetCheck() else { return .app }
        return InsertionGuard.markedTextBlock(check.facts(since: self.inputMethodStarted)).map(LiveInlineOwnership.Stop.init)
    }
    /// A stop decided away from an update (the first marks never showed): shown with the next one.
    private var inputMethodStopNotice: LiveInlineOwnership.Stop?
    /// The take left pFlow Dictation for pFlow's card: said with the next update, once.
    private var previewNotice: (session: String, stop: LiveInlineOwnership.Stop)?
    /// pFlow's words the app committed itself that could not come back out: at the end, the finished
    /// text goes over them where they are, if the target field shows them at the caret.
    private var inputMethodLeftWords: [String] = []

    private func attribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
        var value: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
    }

    private func focusedField(_ app: NSRunningApplication) -> AXUIElement? {
        FocusedElement.of(pid: app.processIdentifier, bundleID: app.bundleIdentifier)
    }

    private func selection(_ field: AXUIElement) -> CFRange? {
        guard let raw = attribute(field, kAXSelectedTextRangeAttribute), CFGetTypeID(raw) == AXValueGetTypeID() else { return nil }
        let value = raw as! AXValue
        guard AXValueGetType(value) == .cfRange else { return nil }
        var range = CFRange()
        return AXValueGetValue(value, .cfRange, &range) ? range : nil
    }

    /// The first reason the captured target is no longer where the text can
    /// go, or nil while it is.
    private func targetBlock() -> InsertionBlock? {
        guard let targetApp, targetApp.isActive else { return .appChanged }
        guard let targetField else { return nil }
        guard let focused = focusedField(targetApp), CFEqual(focused, targetField),
              attribute(focused, kAXSubroleAttribute) as? String != kAXSecureTextFieldSubrole else { return .fieldChanged }
        if let originalValue, attribute(focused, kAXValueAttribute) as? String != originalValue { return .textChanged }
        if let originalSelection {
            guard let current = selection(focused), current.location == originalSelection.location,
                  current.length == originalSelection.length else { return .caretMoved }
        }
        return nil
    }

    private func targetUnchanged() -> Bool { targetBlock() == nil }

    func captureTarget() {
        guard !delivering else { return }
        inputMethod.end()
        inputMethodTake = nil
        inputMethodStopped = nil
        inputMethodTakeBackUnread = false
        inputMethodNothingShown = false
        inputMethodAllowed = true
        inputMethodCheck?.cancel()
        inputMethodCheck = nil
        inputMethodPending = nil
        inputMethodStopNotice = nil
        previewNotice = nil
        inputMethodLeftWords = []
        fieldIsStandIn = false
        continuing = nil
        continuingField = nil
        lastMarkedWords = nil
        targetApp = NSWorkspace.shared.frontmostApplication
        PersonInput.shared.start()
        capturedAt = PersonInput.now()
        // Whether the person was composing when the take started: the end of
        // the take refuses until a real commit is seen, whatever the time.
        composition = PersonInput.shared.compositionSnapshot(sourceID: PersonInput.selectedInputMethodID())
        captureField()
    }

    #if DEBUG
    /// Tests: a second look at the field within the same take, as `retryLive` makes.
    func recaptureForTesting() { continueAfterLanded() }

    /// Tests: a take on pFlow Dictation over a given field, its text and caret (no real app).
    func adoptInputMethodTakeForTesting(session: String, field: AXUIElement, value: String, caret: Int, standIn: Bool = false, noField: Bool = false) {
        continuing = nil
        continuingField = nil
        lastMarkedWords = nil
        targetField = noField ? nil : field
        fieldUnreadable = standIn
        fieldIsStandIn = standIn
        originalValue = standIn || noField ? nil : value
        originalSelection = standIn || noField ? nil : CFRange(location: caret, length: 0)
        placeholder = nil
        inputMethodTake = session
        inputMethodStopped = nil
        inputMethodTakeBackUnread = false
        inputMethodNothingShown = false
        inputMethodAllowed = true
        inputMethodStarted = PersonInput.now()
        continueAfterLanded()
    }
    #endif

    /// The focused field of the captured app and what it holds, so a paste
    /// later can tell whether anything changed.
    private func captureField() {
        FocusMoves.shared.start()
        // A new take: the last take's caret keeper must not move the caret this take starts from.
        caretKeeper?.cancel()
        caretKeeper = nil
        targetField = targetApp.flatMap(focusedField)
        // A hidden box the app types through (Google Docs) says nothing about the page the person sees:
        // not its text, and not its caret. pFlow's words and the paste cannot be looked for there.
        let standIn = targetField.map(FocusedElement.isStandIn) ?? false
        if standIn, !fieldIsStandIn { ReasonLog.note("the focused field is a hidden box for a page the app draws: words in it cannot be checked") }
        fieldIsStandIn = standIn
        // A field whose text Accessibility does not show is treated as unreadable.
        let view = Self.fieldView(standIn: standIn, unreadable: targetField.map(FocusedElement.unreadable) ?? false,
                                  value: targetField.flatMap { attribute($0, kAXValueAttribute) as? String }, selection: targetField.flatMap(selection))
        fieldUnreadable = view.unreadable
        originalValue = view.value
        originalSelection = view.selection
        placeholder = targetField.flatMap { field in
            EditorPlaceholder.start(value: originalValue, placeholderText: attribute(field, "AXPlaceholderValue") as? String,
                                    markedEmpty: markedEmpty(field), webContent: isWebContent(field))
        }
        targetIsSecure = targetField.map { attribute($0, kAXSubroleAttribute) as? String == kAXSecureTextFieldSubrole } ?? false
        continueAfterLanded()
    }

    /// At the start of a take: whether it goes right after pFlow's last text. Only in the same field, read
    /// as text, with no selection, and nothing pressed or clicked since (unknown counts as pressed).
    private func continueAfterLanded() {
        guard let last = landed else {
            // A second look at the field in the same take (retryLive): what the take follows stays, in that field only.
            if let field = targetField, let earlier = continuingField, !CFEqual(field, earlier) { continuing = nil; continuingField = nil }
            return
        }
        landed = nil
        continuing = nil
        continuingField = nil
        guard let field = targetField, CFEqual(field, last.field), let value = originalValue, !placeholderStart,
              (originalSelection?.length ?? 0) == 0, personActed(last.at) == false else { return }
        // The field still holds pFlow's words there: an app, Voice Control or another tool can change it unseen.
        let tail = Self.withoutSpacing(String(last.text.suffix(80))), now = Self.withoutSpacing(value)
        guard !tail.isEmpty, last.next == nil ? now.hasSuffix(tail) : now.contains(tail) else { return }
        continuing = (last.last, last.next)
        continuingField = field
        ReasonLog.note("this take goes right after pFlow's last text: its spacing from that, not the reported caret")
    }

    /// The finished text was seen to land: a next take in this field may go right after it. Any key or
    /// click of the person's since this take began rules that out.
    func noteLanded(_ text: String) {
        guard let field = targetField, originalValue != nil, !fieldIsStandIn else { landed = nil; return }
        let put = prepared(text).text
        guard let last = put.last else { landed = nil; return }
        var next: Character? = continuing.map { $0.next } ?? caretContext?.after.first
        // The field ends with the words: nothing follows them there, whatever caret the app reported.
        let words = Self.withoutSpacing(put)
        if !words.isEmpty, let read = readTarget(field), Self.withoutSpacing(read).hasSuffix(words) { next = nil }
        landed = Landed(field: field, text: put, last: last, next: next, at: capturedAt)
    }

    /// Where the first live words really showed, when that is not where the app reported its caret (T3
    /// Code once its box holds paragraphs, after a click): the spacing for the rest of the take comes from
    /// the field's text around them. True when that changed the spacing to use.
    private func anchorSpacingAtMarks() -> Bool {
        guard continuing == nil, let field = targetField, let original = originalValue, let caret = originalSelection, caret.length == 0,
              let marked = inputMethod.newestMarked, !marked.isEmpty, let read = readTarget(field) else { return false }
        // As the marks check reads a field: no invisible characters, a no-break space as a space.
        func plain(_ text: String) -> String { InputMethodFinish.clean(text).replacingOccurrences(of: "\u{00A0}", with: " ") }
        let shown = plain(read), words = plain(marked), before = plain(original)
        guard let at = Self.marksPlace(value: shown, caret: nil, words: words),
              at != (plain((original as NSString).substring(to: min(caret.location, (original as NSString).length))) as NSString).length else { return false }
        let all = shown as NSString, length = (words as NSString).length
        guard all.replacingCharacters(in: NSRange(location: at, length: length), with: "") == before,
              let last = all.substring(to: at).last else { return false }
        continuing = (last, all.substring(from: at + length).first)
        continuingField = field
        ReasonLog.note("the first live words showed away from the reported caret: spacing from where they are")
        return true
    }

    /// The take did not land, or another app or field is next: nothing to go right after.
    func forgetLanded() { landed = nil }

    /// What a take may rely on from what Accessibility reports about its field: an unreadable field's
    /// text is not its text; a hidden box's text and caret are not the page's.
    nonisolated static func fieldView(standIn: Bool, unreadable: Bool, value: String?, selection: CFRange?)
        -> (unreadable: Bool, value: String?, selection: CFRange?) {
        let noText = standIn || unreadable
        return (noText, noText ? nil : value, standIn ? nil : selection)
    }

    /// The field is web content: a Chromium or Electron app, or a page's web area (Safari).
    private func isWebContent(_ field: AXUIElement) -> Bool {
        targetApp.map { WebAppAccessibility.kind(of: $0) != nil } == true || FocusedElement.inWebArea(field)
    }

    /// The editor marks itself empty (EditorPlaceholder.emptyEditorClasses), on
    /// the field or one of its first few descendants (a web page's own classes).
    private func markedEmpty(_ field: AXUIElement) -> Bool {
        var queue = [(field, 0)], seen = 0
        while !queue.isEmpty, seen < 12 {
            let (element, depth) = queue.removeFirst()
            seen += 1
            if let classes = attribute(element, "AXDOMClassList") as? [String],
               classes.contains(where: EditorPlaceholder.emptyEditorClasses.contains) { return true }
            if depth < 3, let children = attribute(element, kAXChildrenAttribute) as? [AXUIElement] {
                queue += children.prefix(4).map { ($0, depth + 1) }
            }
        }
        return false
    }

    /// Live words by Accessibility range writes in native text views, by typed
    /// keys where those writes do not show (LiveFieldMethod), or by keys in a
    /// native field that takes no range writes but can be read. Never in a
    /// terminal or a remote viewer.
    /// pFlow Dictation, when the person has added it: marked text through the
    /// text input client, no keys, so a held Command key changes nothing.
    /// Never for a password field or Secure Input, a terminal or remote
    /// viewer, or while another input method is composing.
    private func beginInputMethod(session: String) -> LiveInlineStart? {
        guard !delivering, inputMethodAllowed, let targetApp, let bundle = targetApp.bundleIdentifier else { return nil }
        guard inputMethod.usable else {
            ReasonLog.note(inputMethod.connected ? "input method not added in Keyboard settings" : "input method not connected")
            return nil
        }
        // An app that types marked words in would get every mark typed again beside the last one.
        if appMarks[bundle] == .types {
            ReasonLog.note("input method not used: this app types marked words in")
            inputMethodAllowed = false
            return .preview(.uncertain)
        }
        let classes = targetField.map { TargetCheck(pid: targetApp.processIdentifier, element: $0, bundleID: bundle).classes($0) } ?? []
        let composing = InputComposition.composing(markedLength: targetField.flatMap(FocusedElement.markedLength),
                                                   tracked: composition.composing)
        guard InputMethodRoute.allowed(secure: targetIsSecure || SecureInput.isEnabled,
                                       place: NoTypePlaces.place(bundleID: bundle, elementClasses: classes), composing: composing) else {
            ReasonLog.note("input method not used: secure field, terminal, remote viewer or open composition")
            inputMethodAllowed = false
            return nil
        }
        guard inputMethod.begin(id: session, bundle: bundle, readable: targetReadable, window: targetWindowFrame()) else {
            ReasonLog.note("input method could not be selected")
            inputMethodAllowed = false
            return nil
        }
        inputMethodTake = session
        inputMethodStarted = PersonInput.now()
        ReasonLog.note("live words by the input method")
        // An Electron or Chromium app has no field for Accessibility until asked. Asked now (only once this
        // route is chosen: a refused route keeps the ask for the other paths), it can say by the end of the take what its field is.
        if targetField == nil, WebAppAccessibility.enable(targetApp) { ReasonLog.note("asked the app to turn on Accessibility: it had no field") }
        return .waiting
    }

    private func beginLiveOverCapturedField(session: String) -> LiveInlineStart {
        if let started = beginInputMethod(session: session) { return started }
        guard !delivering, let targetApp, let targetField else {
            ReasonLog.note("live typing not started: no field found")
            return live.begin(id: session, field: nil)
        }
        let pid = targetApp.processIdentifier, bundleID = targetApp.bundleIdentifier
        let check = TargetCheck(pid: pid, element: targetField, bundleID: bundleID)
        // Never in a terminal or a remote viewer, nor while an input method may be composing.
        let composing = InputComposition.composing(markedLength: FocusedElement.markedLength(targetField),
                                                   tracked: composition.composing)
        guard !composing else {
            ReasonLog.note("live typing not started:", InsertionBlock.inputMethod)
            return live.begin(id: session, field: nil)
        }
        if let place = NoTypePlaces.place(bundleID: bundleID, elementClasses: check.classes(targetField)) {
            ReasonLog.note("live typing not started:", place)
            return live.begin(id: session, field: nil)
        }
        guard !fieldUnreadable else {
            ReasonLog.note("live typing not started: the field's text cannot be read")
            return live.begin(id: session, field: nil)
        }
        if placeholderStart { ReasonLog.note("the field holds only an empty editor's placeholder") }
        let composition = self.composition, placeholder = self.placeholder
        let keys = { KeyLiveTextField(pid: pid, element: targetField, bundleID: bundleID, composition: composition,
                                      placeholder: placeholder) }
        let web = isWebContent(targetField)
        switch LiveFieldMethod.method(webApp: web, bundleID: bundleID) {
        case .keys:
            ReasonLog.note("live words by typed keys")
            return beginLive(session: session, field: keys())
        case .ranges:
            ReasonLog.note("live words by Accessibility range writes")
            // Direct writes go to the captured caret and never through a placeholder view.
            let start = beginLive(session: session, field: AXLiveTextField(pid: pid, element: targetField, bundleID: bundleID))
            return start == .preview(.unsupported) ? beginLive(session: session, field: keys()) : start
        }
    }

    func beginLive(session: String) -> LiveInlineStart {
        let start = beginLiveOverCapturedField(session: session)
        if start == .waiting { return .waiting }
        // An Electron or Chromium app has no text field for Accessibility
        // until asked. Once asked, the coordinator looks again shortly.
        guard start == .preview(.unsupported), !delivering, let targetApp, WebAppAccessibility.enable(targetApp) else { return start }
        return .waiting
    }

    func retryLive(session: String) -> LiveInlineStart {
        if inputMethodTake == session {
            switch inputMethod.attachState() {
            case .attached:
                ReasonLog.note("input method active in the app")
                if inputMethod.provisional { ReasonLog.note("input method on probation: no activation came for this take") }
                return .typing
            case .pending:
                return .waiting
            case .failed(let why):
                ReasonLog.note("input method did not become active in the app; other live paths")
                ReasonLog.note("input method attach:", AttachReason(why))
                inputMethod.end()
                inputMethodTake = nil
                inputMethodAllowed = false
            }
        }
        guard let targetApp, targetApp.isActive else { return .preview(.app) }
        // The person clicked or typed since the take began: the focused field may be one they
        // moved to. It never becomes the target; the words show in the preview.
        if PersonInput.shared.acted(since: capturedAt) == true {
            ReasonLog.note("live typing not started: the person clicked or typed while it waited")
            return .preview(.caret)
        }
        // The field the app reports now replaces the one captured before it
        // built its tree, for live typing and for the normal paste alike.
        captureField()
        let start = beginLiveOverCapturedField(session: session)
        return start == .preview(.unsupported) ? .waiting : start
    }

    /// The same live typing over a given field; tests pass one they own.
    func beginLive(session: String, field: LiveTextField) -> LiveInlineStart {
        live.begin(id: session, field: field)
    }

    func reconcileLive(session: String, transcript: String) -> LiveInlineOwnership.Stop? {
        if inputMethodTake == session { return reconcileInputMethod(transcript) }
        if let notice = previewNotice, notice.session == session {
            previewNotice = nil
            return notice.stop
        }
        return live.reconcile(session: session, transcript: transcript)
    }

    func typedLive(session: String) -> Bool {
        if inputMethodTake == session { return !inputMethodNothingShown && (inputMethod.take?.marked == true || inputMethodStopped != nil) }
        return live.typed(session: session)
    }

    func liveHeldBack(session: String) -> Bool { live.heldBack(session: session) }

    func abandonLive(session: String) {
        guard inputMethodTake == session else { return }
        inputMethod.cancel()
        inputMethod.end()
        inputMethodTake = nil
    }

    func endLive(session: String) {
        guard inputMethodTake == session else { return }
        if inputMethodStopped == nil { _ = stopInputMethod(.uncertain) }
        inputMethod.end()
        inputMethodTake = nil
    }

    /// Spacing against the text around the caret, as the paste would put it.
    private func prepared(_ text: String, formatted: NSAttributedString? = nil) -> (text: String, formatted: NSAttributedString?) {
        if let continuing {
            // Right after pFlow's last text: what touches it there, whatever caret the app reports.
            let last = String(continuing.last)
            return InsertionSpacing.prepare(text, formatted: formatted, value: last + (continuing.next.map(String.init) ?? ""),
                                            selection: NSRange(location: (last as NSString).length, length: 0))
        }
        return placeholderStart
            ? InsertionSpacing.prepare(text, formatted: formatted, value: "", selection: NSRange(location: 0, length: 0))
            : InsertionSpacing.prepare(text, formatted: formatted, value: originalValue,
                                       selection: originalSelection.map { NSRange(location: $0.location, length: $0.length) })
    }

    /// The whole current transcript as marked text, only while every check passes.
    private func reconcileInputMethod(_ transcript: String) -> LiveInlineOwnership.Stop? {
        guard inputMethodStopped == nil else {
            defer { inputMethodStopNotice = nil }
            return inputMethodStopNotice
        }
        if let reason = inputMethod.interrupted { return stopInputMethod(InputMethodLink.stop(for: reason)) }
        if let stop = markedTextCheck() { return stopInputMethod(stop) }
        let words = transcript.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !words.isEmpty else { return nil }
        if targetReadable {
            guard inputMethod.confirmed else {
                // The first words go out once; nothing more is written through the client until
                // they show in the target field at the caret (a client of another window would take them too).
                if inputMethod.take?.seq == 0 {
                    lastMarkedWords = words
                    guard inputMethod.mark(prepared(words).text) else { return stopInputMethod(.uncertain) }
                    lookForFirstMarks()
                } else {
                    inputMethodPending = words
                }
                return nil
            }
            // Before every further mark: the earlier ones show at the caret in the target field.
            if inputMethod.showingCandidates() != nil, marksAtCaret() == nil { return notInTarget() }
        }
        lastMarkedWords = words
        guard inputMethod.mark(prepared(words).text) else { return stopInputMethod(.uncertain) }
        return nil
    }

    /// The field's text before the captured caret and after the selection (both empty over a placeholder).
    private var caretContext: (before: String, after: String)? {
        if placeholderStart { return ("", "") }
        guard let value = originalValue, let range = originalSelection, range.location >= 0, range.length >= 0 else { return nil }
        let text = value as NSString
        guard range.location + range.length <= text.length else { return nil }
        return (text.substring(to: range.location), text.substring(from: range.location + range.length))
    }

    /// The mark the target field shows at the captured caret: the newest acknowledged one or a newer
    /// one before the take is confirmed, any from the confirmed one on after. Nil when none shows.
    private func marksAtCaret(settled: TimeInterval = 0.15) -> Int? {
        guard let targetField, let context = caretContext, let candidates = inputMethod.showingCandidates(settled: settled) else { return nil }
        let read = readTarget(targetField)
        return candidates.reversed().first { InputMethodFinish.showsAtCaret(read: read, texts: [$0.text], before: context.before, after: context.after) }?.seq
    }

    /// The first marks are looked for in the target field. Seen: the client is the take's (it may now
    /// commit) and the words heard meanwhile go in. Not seen in time: they are taken back out of that
    /// client and the take goes on by pFlow's other live paths, once the input method reports them gone.
    private func lookForFirstMarks() {
        guard let session = inputMethodTake else { return }
        let started = Date()
        let within = targetField.map(isWebContent) == true ? Self.confirmWithinWeb : Self.confirmWithin
        inputMethodCheck = Task { [weak self] in
            var looks = 0
            while let self, self.inputMethodTake == session, self.inputMethodStopped == nil, !Task.isCancelled {
                looks += 1
                if looks % 5 == 0, self.marksAtCaret(settled: 0.05) == nil, self.adoptFocusedFieldShowingMarks() { continue }
                if let seq = self.marksAtCaret(settled: 0.05) {
                    // Looked at while the words still show: the first take in an app takes them back out to check it.
                    let anchored = self.anchorSpacingAtMarks()
                    let probation = self.inputMethod.provisional
                    var again: String?
                    if let bundle = self.inputMethod.take?.bundle, self.appMarks[bundle] == nil {
                        guard let words = await self.checkAppKeepsMarks(bundle: bundle, session: session) else { return }
                        again = words
                    }
                    self.inputMethod.confirm(seq: seq)
                    ReasonLog.note(probation ? "input method words seen in the target: the client on probation is the take's"
                                             : "input method words seen in the target")
                    if let words = self.inputMethodPending {
                        self.inputMethodPending = nil
                        self.lastMarkedWords = words
                        if !self.inputMethod.mark(self.prepared(words).text) { _ = self.stopInputMethod(.uncertain) }
                    } else if anchored, let words = self.lastMarkedWords {
                        if !self.inputMethod.mark(self.prepared(words).text) { _ = self.stopInputMethod(.uncertain) }
                    } else if let again, !self.inputMethod.mark(again) {
                        _ = self.stopInputMethod(.uncertain)
                    }
                    return
                }
                if Date().timeIntervalSince(started) > within {
                    self.noteFocusAtWithdraw()
                    await self.withdrawToOtherPaths(session: session)
                    return
                }
                try? await Task.sleep(for: .milliseconds(40))
            }
        }
    }

    /// What an app does with marked words, learned on its first take with pFlow Dictation this launch.
    enum AppMarks { case keeps, types }
    /// By bundle ID, for as long as pFlow runs.
    private(set) var appMarks: [String: AppMarks] = [:]
    #if DEBUG
    func rememberMarksForTesting(_ kind: AppMarks, for bundle: String) { appMarks[bundle] = kind }
    #endif

    /// The first take in an app this launch: its first words, just seen at the caret, are taken back
    /// out once. An app with marked text shows them gone, and they come straight back (the words to
    /// mark again are returned). An app that put them in as typed text still has them where the target
    /// field shows them, and every later mark would type the words again beside them: pFlow Dictation
    /// stops for this take (those words stay; the finished text goes over them at the end) and is not
    /// used in that app again this launch. Anything unclear stops it for this take only. pFlow Dictation
    /// deletes nothing either way.
    private func checkAppKeepsMarks(bundle: String, session: String) async -> String? {
        let words = inputMethod.newestMarked
        ReasonLog.note("input method: first take in this app, checking it keeps marked words")
        let cleared = await inputMethod.clear()
        guard inputMethodTake == session, inputMethodStopped == nil else { return nil }
        // pFlow Dictation's reads can come from a late cache: the target field itself decides.
        let stillThere = words.map { shownAtCaret($0) } ?? false
        if cleared || (!stillThere && fieldShowsCaretContext()) {
            appMarks[bundle] = .keeps
            ReasonLog.note("input method: this app keeps marked words")
            return words
        }
        if stillThere {
            appMarks[bundle] = .types
            ReasonLog.note("input method: this app types marked words in; pFlow's card for it from now on")
        } else {
            ReasonLog.note("input method: this app's marked words could not be checked")
        }
        inputMethodLeftWords = words.map { [$0] } ?? []
        inputMethodStopped = .unsupported
        inputMethodStopNotice = .unsupported
        inputMethod.end()
        return nil
    }

    /// The target field shows `words` at the captured caret (as the first marks are looked for).
    private func shownAtCaret(_ words: String) -> Bool {
        guard let targetField, let context = caretContext else { return false }
        return InputMethodFinish.showsAtCaret(read: readTarget(targetField), texts: [words], before: context.before, after: context.after)
    }

    /// At the end of a take whose first marks were taken back without proof (owner 2026-11-01, T3 Code):
    /// the person has not pressed a key or clicked since the take began (a click can make the app commit
    /// the marked words where Accessibility does not show them: review 2026-11-01), and the target field
    /// is still the app's focused one and reads exactly as when the take began, twice, a quarter second
    /// apart. Then nothing of pFlow's is in it, and the finished text can go in once by the usual checked
    /// paste instead of only on the card. Anything else, or nobody watching for keys and clicks: the card.
    private func takeBackProvenByTheField() async -> Bool {
        guard personActedSinceCapture() == false, !focusMovedSinceCapture(), targetReadable, let field = targetField,
              let now = focusedFieldNow(), CFEqual(now, field), fieldShowsCaretContext() else { return false }
        try? await Task.sleep(for: .milliseconds(250))
        guard personActedSinceCapture() == false, !focusMovedSinceCapture(),
              let again = focusedFieldNow(), CFEqual(again, field) else { return false }
        return fieldShowsCaretContext()
    }

    /// The target field shows what it held around the caret when the take began, nothing of pFlow's.
    private func fieldShowsCaretContext() -> Bool {
        guard let targetField, let context = caretContext, let read = readTarget(targetField) else { return false }
        return InputMethodFinish.clean(read).trimmingCharacters(in: .newlines)
            == InputMethodFinish.clean(context.before + context.after).trimmingCharacters(in: .newlines)
    }

    /// The app's focused field now, when it is not the one captured at the start and it shows pFlow's
    /// newest marked words right before its caret: that field becomes the take's target, its text without
    /// the words as the text before the take. Chromium can report the old element as focused for a while
    /// after a click from one web view into another. Never after a key or click of the person's.
    private func adoptFocusedFieldShowingMarks() -> Bool {
        guard let app = targetApp, let now = focusedField(app), targetField.map({ !CFEqual(now, $0) }) ?? true,
              PersonInput.shared.acted(since: capturedAt) != true,
              let words = inputMethod.newestMarked, !words.isEmpty,
              let value = attribute(now, kAXValueAttribute) as? String,
              attribute(now, kAXSubroleAttribute) as? String != kAXSecureTextFieldSubrole,
              let at = Self.marksPlace(value: value, caret: selection(now), words: words) else { return false }
        targetField = now
        fieldUnreadable = false
        originalValue = (value as NSString).replacingCharacters(in: NSRange(location: at, length: (words as NSString).length), with: "")
        originalSelection = CFRange(location: at, length: 0)
        placeholder = EditorPlaceholder.start(value: originalValue, placeholderText: attribute(now, "AXPlaceholderValue") as? String,
                                              markedEmpty: false, webContent: isWebContent(now))
        targetIsSecure = false
        ReasonLog.note("input method words seen in the field focused now: it is the take's target")
        return true
    }

    /// Where `words` sit in a field's `value`: right before its caret, else their only place in it.
    /// Nil when they are not there, or twice with neither before the caret.
    nonisolated static func marksPlace(value: String, caret: CFRange?, words: String) -> Int? {
        let text = value as NSString, length = (words as NSString).length
        guard length > 0 else { return nil }
        if let caret, caret.length == 0, caret.location >= length, caret.location <= text.length,
           text.substring(with: NSRange(location: caret.location - length, length: length)) == words {
            return caret.location - length
        }
        let first = text.range(of: words), last = text.range(of: words, options: .backwards)
        guard first.location != NSNotFound, first.location == last.location else { return nil }
        // Whole words only: " So" is not in "Sorry".
        func letter(_ at: Int) -> Bool {
            guard at >= 0, at < text.length, let scalar = Unicode.Scalar(text.character(at: at)) else { return false }
            return CharacterSet.alphanumerics.contains(scalar)
        }
        let wordsText = words as NSString
        if letter(first.location - 1), CharacterSet.alphanumerics.contains(Unicode.Scalar(wordsText.character(at: 0)) ?? " ") { return nil }
        if letter(NSMaxRange(first)), CharacterSet.alphanumerics.contains(Unicode.Scalar(wordsText.character(at: wordsText.length - 1)) ?? " ") { return nil }
        return first.location
    }

    /// Steps only, for the troubleshooting log: whether the app's focus moved since the take began.
    private func noteFocusAtWithdraw() {
        guard let app = targetApp else { return }
        guard let now = focusedField(app) else { ReasonLog.note("first marks not seen: the app reports no focused field"); return }
        let readable = attribute(now, kAXValueAttribute) is String
        switch (targetField.map({ CFEqual(now, $0) }) == true, readable) {
        case (true, true): ReasonLog.note("first marks not seen: same focused field, readable")
        case (true, false): ReasonLog.note("first marks not seen: same focused field, unreadable")
        case (false, true): ReasonLog.note("first marks not seen: the app's focus moved to another field, readable")
        case (false, false): ReasonLog.note("first marks not seen: the app's focus moved to another field, unreadable")
        }
    }

    /// The first marks never showed in the target: out of that client they come, and only once the
    /// input method reports them gone does the take go on another way. Not reported gone: nothing
    /// more is written, and the finished text is kept for the Copy card, never pasted beside them.
    private func withdrawToOtherPaths(session: String) async {
        ReasonLog.note("input method words not seen in the target field: taken back out")
        let provisional = inputMethod.provisional, words = inputMethod.newestMarked
        let cleared = await inputMethod.clear()
        let committed = inputMethod.lastClearReason == InputMethodTakeBack.committed.rawValue
        inputMethod.end()
        guard inputMethodTake == session else { return }
        if !cleared, committed { inputMethodLeftWords = words.map { [$0] } ?? [] }
        leaveInputMethod(session: session, proven: cleared, provisional: provisional)
    }

    /// The take's words are out of the input method's client (`proven`), or may still be there.
    /// Proven: a client still active from before (on probation) may simply have been another window's,
    /// so the take goes on by pFlow's other live paths. A client activated for this take in the target
    /// app means the app does not show the words where pFlow can check them (or not in time); keys
    /// would be checked the same way, so the words show on pFlow's card and the finished text goes in
    /// once at the end. Not proven: nothing more is written and the finished text stays on the card.
    private func leaveInputMethod(session: String, proven: Bool, provisional: Bool) {
        guard proven else {
            // No proof either way (the client could not be read), not the app committing them.
            inputMethodTakeBackUnread = inputMethod.lastClearReason == InputMethodTakeBack.unread.rawValue
            ReasonLog.note("input method words not proven gone: the finished text stays on the card")
            inputMethodStopped = .otherWindow
            inputMethodStopNotice = .otherWindow
            return
        }
        inputMethodTake = nil
        inputMethodAllowed = false
        inputMethodPending = nil
        guard provisional else {
            ReasonLog.note("live words on pFlow's card: the app does not show them where pFlow can check")
            _ = live.begin(id: session, field: nil)
            previewNotice = (session, .unsupported)
            return
        }
        let start = beginLiveOverCapturedField(session: session)
        ReasonLog.note("live typing after the input method:", start)
    }

    /// Live words stop for the take: the words shown stay as they are, the person's source comes back.
    private func stopInputMethod(_ stop: LiveInlineOwnership.Stop) -> LiveInlineOwnership.Stop {
        inputMethodStopped = stop
        if inputMethod.interrupted == "notSelected", inputMethod.take?.seq == 0 { inputMethodNothingShown = true }
        inputMethod.freeze()
        inputMethod.end()
        ReasonLog.note("live words through the input method stopped:", stop)
        return stop
    }

    func finishInputMethod(session: String, text: String) async -> LiveInlineFinal? {
        // The first marks may still be looked for, or marks taken back out: that decides first.
        await inputMethodCheck?.value
        guard inputMethodTake == session else { return nil }
        inputMethodTake = nil
        // Nothing was ever marked (pFlow's source was not the selected one): the text goes in the usual way.
        if inputMethodNothingShown || (inputMethod.interrupted == "notSelected" && inputMethod.take?.seq == 0) {
            inputMethod.end()
            return .notTyped
        }
        if let stop = inputMethodStopped {
            if let left = overLeftWords() { return left }
            if stop == .otherWindow, inputMethodTakeBackUnread, await takeBackProvenByTheField() {
                ReasonLog.note("input method words gone from the target field at the end: the finished text goes in once")
                return .notTyped
            }
            return .kept(stop)
        }
        if let reason = inputMethod.interrupted {
            return .kept(stopInputMethod(InputMethodLink.stop(for: reason)))
        }
        guard inputMethod.take?.marked == true else {
            // Nothing shown yet: the person's source comes back and the text goes in the usual way.
            inputMethod.end()
            return .notTyped
        }
        if let stop = markedTextCheck() { return .kept(stopInputMethod(stop)) }
        let final = prepared(text).text
        // Several lines never go in through the input method: a rich web editor takes a commit with line
        // breaks apart and scatters its letters (T3 Code, VM 2026-11-03: a General notes report ended
        // "...NEXT STE ... next week.PS.LS.TS.RY"). The live words come back out and the finished text
        // goes in by the checked paste, as with Live text off (a report keeps its bold headings there).
        let severalLines = InputMethodFinish.pastesInstead(final)
        // The finished text goes through the input method only after its marks were seen at the caret in
        // the target this take, and are still there. Otherwise they come back out, and the usual checked
        // paste follows only once the input method reports them gone; if it does not, the Copy card.
        let atCaret = !severalLines && targetReadable && inputMethod.confirmed ? await targetShowsMarks(waiting: 0.5) : false
        if severalLines || InputMethodFinish.takesBackFirst(targetReadable: targetReadable, confirmed: inputMethod.confirmed, marksAtCaret: atCaret) {
            ReasonLog.note(severalLines ? "finished text has several lines: live words taken back out for the paste"
                           : inputMethod.confirmed ? "input method words no longer at the caret: taken back out"
                                                   : "input method words never seen in the target: taken back out")
            let words = [inputMethod.newestMarked, inputMethod.everyMarkTyped].compactMap { $0 }
            var cleared = await inputMethod.clear()
            // In a hidden box the client's text around the words says nothing about the page, so "could
            // not read it" is all it can ever say (Google Docs). Nothing is marked any more: that is the
            // proof there is, and the words were seen to go. A client still marking them is no proof.
            // A click of the person's during the take can make the app keep the words itself: then "nothing
            // marked" is no proof, and the finished text stays on the card rather than go in twice. (A key,
            // Escape to stop waiting among them, does not.)
            if !cleared, fieldIsStandIn || fieldIsStandInNow(), inputMethod.lastClearReason == InputMethodTakeBack.unread.rawValue,
               personClicked(capturedAt) != true {
                ReasonLog.note("hidden box: nothing is marked any more, so the words are gone")
                cleared = true
            }
            if !cleared { inputMethodLeftWords = words }
            inputMethod.end()
            if !cleared { ReasonLog.note("input method words not proven gone: the finished text stays on the card") }
            if cleared { await waitForFieldAsBefore() }
            return cleared ? InputMethodFinish.afterTakeBack(cleared: true) : overLeftWords() ?? InputMethodFinish.afterTakeBack(cleared: false)
        }
        let result = await inputMethod.commit(final)
        inputMethod.end()
        if !result.ok { ReasonLog.note("input method commit refused") }
        let finished = await InputMethodFinish.conclude(
            committed: result.ok, seenByInputMethod: result.seen, targetReadable: targetReadable, keepCopy: copyToClipboard(),
            landedInTarget: { await self.landedAfterCommit(final) },
            copy: {
                if self.placeOnClipboard(Self.clipboardItem(text: text, formatted: nil, sessionID: UUID().uuidString, private: false)) == nil {
                    ReasonLog.note("the finished text could not be copied to the clipboard")
                }
            })
        ReasonLog.note(finished == .applied ? "finished text committed and seen in the target"
                       : finished == .unconfirmed ? "finished text committed but not seen in the target" : "finished text not committed")
        return finished
    }

    /// pFlow's words that the app committed itself and that could not come back out: when the target
    /// field shows exactly them at the captured caret (its text before the caret, the words, its text
    /// after), they are selected there and the finished text goes over them by the usual checked paste,
    /// the same end as typed keys: the whole text once. Anything else: nil, and the card says why.
    private func overLeftWords() -> LiveInlineFinal? {
        let candidates = inputMethodLeftWords
        inputMethodLeftWords = []
        guard !candidates.isEmpty, targetReadable, !placeholderStart, let context = caretContext, let field = leftWordsField() else { return nil }
        // The newest words, or every mark typed in one after another (an app with no marked text). Read
        // twice, a moment apart, both the same: a field that answers from a late cache is not trusted.
        let value = field.state().value
        leftWordsSettle()
        guard field.state().value == value,
              let words = candidates.first(where: { value == context.before + $0 + context.after }) else {
            ReasonLog.note("input method words the app committed: not found at the caret")
            return nil
        }
        // The spacing pFlow put before the words stays; only the words themselves are replaced.
        let trimmed = words.trimmingCharacters(in: .whitespacesAndNewlines)
        let lead = (words as NSString).range(of: trimmed).location
        guard !trimmed.isEmpty, lead != NSNotFound else { return nil }
        let range = NSRange(location: (context.before as NSString).length + lead, length: (trimmed as NSString).length)
        guard field.select(range) else {
            ReasonLog.note("input method words the app committed: could not be selected")
            return nil
        }
        ReasonLog.note("input method words the app committed are at the caret: the finished text goes over them")
        return .replace(OwnedWords(range: range, text: trimmed, personActed: { field.personActedSinceSelect() },
                                   collapse: { field.collapse() }))
    }

    /// The pause between the two reads of the field before the select-and-paste (a test passes none).
    var leftWordsSettle: () -> Void = { usleep(250_000) }

    /// The target field for the select-and-paste over app-committed words (a test passes its own).
    lazy var leftWordsField: () -> LiveTextField? = { [unowned self] in
        guard let targetApp, let targetField else { return nil }
        return KeyLiveTextField(pid: targetApp.processIdentifier, element: targetField, bundleID: targetApp.bundleIdentifier,
                                composition: composition, placeholder: nil)
    }

    /// The target field can be read, so what it shows decides (never the input method's own client).
    private var targetReadable: Bool { targetField != nil && !fieldUnreadable && originalValue != nil }

    /// The target field shows this take's marks at the caret (waiting up to `waiting` seconds for it to draw).
    private func targetShowsMarks(waiting: TimeInterval) async -> Bool {
        let deadline = Date().addingTimeInterval(waiting)
        repeat {
            if marksAtCaret(settled: 0) != nil { return true }
            try? await Task.sleep(for: .milliseconds(50))
        } while Date() < deadline
        return false
    }

    /// After the live words came back out at the end of a take, before the checked paste looks at the
    /// field: it reads as it did before the take again. A web editor reports its text a moment after it
    /// changes (T3 Code, VM 2026-11-07: a report after a take-back was refused as "the text changed").
    private func waitForFieldAsBefore() async {
        guard targetReadable, let targetField, let originalValue else { return }
        let deadline = Date().addingTimeInterval(Self.asBeforeWithin)
        var waited = false
        repeat {
            if attribute(targetField, kAXValueAttribute) as? String == originalValue {
                if waited { ReasonLog.note("after the take-back the field read as before once it settled") }
                return
            }
            waited = true
            try? await Task.sleep(for: .milliseconds(40))
        } while Date() < deadline
        let now = attribute(targetField, kAXValueAttribute) as? String
        ReasonLog.note(now == nil ? "after the take-back the field could not be read"
                       : Self.sameButSpacing(now!, originalValue) ? "after the take-back the field differs from before only in spaces or line breaks"
                       : now!.count > originalValue.count ? "after the take-back the field holds more than before"
                       : "after the take-back the field holds less than before")
    }

    /// How long the field may take to read as before after a take-back.
    static let asBeforeWithin: TimeInterval = 1.2

    /// The take's marks are not at the caret in the target field (another window or field of the app
    /// has them): they are taken back out of that client. The finished text goes in the usual way at
    /// the end only once the input method reports them gone; otherwise it stays on the Copy card.
    private func notInTarget() -> LiveInlineOwnership.Stop {
        ReasonLog.note("input method words not in the target field: taken back out")
        inputMethodStopped = .uncertain
        let previous = inputMethodCheck
        inputMethodCheck = Task { [weak self] in
            await previous?.value
            guard let self else { return }
            let words = [self.inputMethod.newestMarked, self.inputMethod.everyMarkTyped].compactMap { $0 }
            let cleared = await self.inputMethod.clear()
            self.inputMethod.end()
            if cleared { self.inputMethodNothingShown = true }
            else {
                ReasonLog.note("input method words not proven gone: the finished text stays on the card")
                self.inputMethodStopped = .otherWindow
                self.inputMethodLeftWords = words
            }
        }
        return .uncertain
    }

    /// The target window's frame in Cocoa screen coordinates, for the input method's check that a
    /// client on probation has its caret in that window.
    private func targetWindowFrame() -> CGRect? {
        guard let targetField, let window = attribute(targetField, kAXWindowAttribute), CFGetTypeID(window) == AXUIElementGetTypeID(),
              let position = attribute(window as! AXUIElement, kAXPositionAttribute), let size = attribute(window as! AXUIElement, kAXSizeAttribute),
              CFGetTypeID(position) == AXValueGetTypeID(), CFGetTypeID(size) == AXValueGetTypeID() else { return nil }
        var point = CGPoint.zero, extent = CGSize.zero
        guard AXValueGetValue(position as! AXValue, .cgPoint, &point), AXValueGetValue(size as! AXValue, .cgSize, &extent),
              let height = NSScreen.screens.first?.frame.height else { return nil }
        return CGRect(x: point.x, y: height - point.y - extent.height, width: extent.width, height: extent.height)
    }

    /// The field now reads as it did with the finished text at the captured caret.
    private func landedAfterCommit(_ final: String) async -> Bool {
        guard let targetField, originalValue != nil else { return false }
        let expected = placeholderStart ? final : expectedValue(inserting: final)
        let committedAt = PersonInput.now()
        // (Several lines never get here: they are pasted, see `pastesInstead`.)
        var read: String?
        for _ in 0..<10 {
            read = readTarget(targetField)
            if EditorPlaceholder.landed(read, expected: expected, start: originalValue, startedAsPlaceholder: placeholderStart) { return true }
            // An app that keeps one line break where the text has a blank line between paragraphs
            // (T3 Code): the same text, but its caret ends that many characters early, inside the
            // last word (owner 2026-11-01). The caret goes after the finished text.
            if let read, let expected, Self.sameButParagraphBreaks(read, expected) {
                ReasonLog.note("finished text seen with single line breaks between paragraphs")
                keepCaretAfterFinished(committedAt: committedAt)
                return true
            }
            // An app that lays out lines its own way (its own paragraph marks, no blank lines,
            // spaces trimmed at line ends): every other character the same, in the same order.
            if let read, let expected, Self.sameButSpacing(read, expected) {
                ReasonLog.note("finished text seen with other spaces or line breaks")
                keepCaretAfterFinished(committedAt: committedAt)
                return true
            }
            // Its caret does not count the text the way its value does (T3 Code with paragraphs in the
            // box): the finished text is in the field once, the rest as before. The caret is the app's.
            if let read, let original = originalValue, !placeholderStart,
               InputMethodFinish.insertedOnce(final, read: read, original: original, ignoringSpacing: true) {
                ReasonLog.note("finished text seen once in the field, the rest as before")
                return true
            }
            try? await Task.sleep(for: .milliseconds(100))
        }
        switch Self.readBack(read, final: final, expected: expected, before: originalValue) {
        case .unreadable: ReasonLog.note("read back: the field could not be read")
        case .asBefore: ReasonLog.note("read back: the field as it was before the take")
        case .twice: ReasonLog.note("read back: the finished text more than once")
        case .shorter: ReasonLog.note("read back: other text, shorter than expected")
        case .longer: ReasonLog.note("read back: other text, longer than expected")
        }
        return false
    }

    /// What the field showed when the finished text was not seen, for the log. Never the words.
    enum ReadBack: Equatable { case unreadable, asBefore, twice, shorter, longer }

    nonisolated static func readBack(_ read: String?, final: String, expected: String?, before: String?) -> ReadBack {
        guard let read else { return .unreadable }
        let field = withoutSpacing(read), words = withoutSpacing(final)
        if let before, field == withoutSpacing(before) { return .asBefore }
        if !words.isEmpty, field.components(separatedBy: words).count > 2 { return .twice }
        return field.count < withoutSpacing(expected ?? final).count ? .shorter : .longer
    }

    /// The text without spaces, line breaks, paragraph marks or invisible placeholders.
    nonisolated static func withoutSpacing(_ text: String) -> String {
        let invisible: Set<Unicode.Scalar> = ["\u{FFFC}", "\u{200B}", "\u{FEFF}"]
        var scalars = String.UnicodeScalarView()
        scalars.append(contentsOf: text.unicodeScalars.filter { !CharacterSet.whitespacesAndNewlines.contains($0) && !invisible.contains($0) })
        return String(scalars)
    }

    /// The same characters in the same order once spaces and line breaks are set aside.
    nonisolated static func sameButSpacing(_ read: String, _ expected: String) -> Bool {
        let field = withoutSpacing(read)
        return read != expected && !field.isEmpty && field == withoutSpacing(expected)
    }


    /// The same text, except that blank lines between paragraphs read as single line breaks.
    nonisolated static func sameButParagraphBreaks(_ read: String, _ expected: String) -> Bool {
        func single(_ text: String) -> String { text.replacingOccurrences(of: "\n{2,}", with: "\n", options: .regularExpression) }
        return read != expected && expected.contains("\n\n") && single(read) == single(expected)
    }

    /// A caret or selection the app left inside the finished text (`start..<end`), not already a caret at its end.
    nonisolated static func caretNeedsMoving(_ now: CFRange, start: Int, end: Int) -> Bool {
        guard now.location >= start, now.length >= 0, now.location + now.length <= end else { return false }
        return !(now.location == end && now.length == 0)
    }

    /// Where the caret belongs once the finished text is in: before the text that followed the
    /// caret when the take began. Nil when the field no longer ends with that text.
    nonisolated static func caretAfterFinished(read: String, after: String) -> Int? {
        guard read.hasSuffix(after) else { return nil }
        return (read as NSString).length - (after as NSString).length
    }

    /// The app can move its caret into the finished text, or select it, after it re-draws the field
    /// (T3 Code, VM 2026-11-01: the whole finished text selected, so the next key replaced it): for a
    /// moment after the commit, a caret or selection inside the finished text becomes a caret at its
    /// end. Never when the person has pressed a key or clicked since the commit.
    private func keepCaretAfterFinished(committedAt: UInt64) {
        // Only for a take at the end of the field. A caret reported inside the text is the app's word
        // against pFlow's (T3 Code counts it its own way once the box holds paragraphs): never moved there.
        let start: Int
        if let continuing {
            // Right after pFlow's last text at the end: wherever the app says the caret is, it belongs at the end.
            guard continuing.next == nil else { return }
            start = 0
        } else {
            guard let context = caretContext, context.after.isEmpty else { return }
            start = (context.before as NSString).length
        }
        let after = ""
        guard let field = targetField else { return }
        caretKeeper?.cancel()
        caretKeeper = Task { @MainActor [weak self] in
            var moved = false
            for wait in [0, 150, 300, 500, 700] {
                if wait > 0 { try? await Task.sleep(for: .milliseconds(wait)) }
                guard !Task.isCancelled, let self, PersonInput.shared.acted(since: committedAt) != true,
                      let read = self.readTarget(field),
                      let end = Self.caretAfterFinished(read: read, after: after),
                      let now = self.selection(field) else { return }
                guard Self.caretNeedsMoving(now, start: start, end: end) else { continue }
                var range = CFRange(location: end, length: 0)
                if let value = AXValueCreate(.cfRange, &range),
                   AXUIElementSetAttributeValue(field, kAXSelectedTextRangeAttribute as CFString, value) == .success {
                    moved = true
                } else {
                    ReasonLog.note("the caret could not be put after the finished text")
                    return
                }
            }
            if moved { ReasonLog.note("the caret put after the finished text") }
        }
    }

    func finalizeLive(session: String, text: String) -> LiveInlineFinal {
        let result = live.finalize(session: session, text: text)
        // "Copy dictation to clipboard": the finished words, once, after they
        // went in. Live words never touch the clipboard.
        if result == .applied, copyToClipboard(),
           placeOnClipboard(Self.clipboardItem(text: text, formatted: nil, sessionID: UUID().uuidString, private: false)) == nil {
            ReasonLog.note("the finished text could not be copied to the clipboard")
        }
        return result
    }

    func cancelLive(session: String) -> LiveInlineCancel {
        if inputMethodTake == session {
            inputMethodTake = nil
            if let stop = inputMethodStopped { return .left(stop) }
            let shown = inputMethod.take?.marked == true
            inputMethod.cancel()
            inputMethod.end()
            return shown ? .removed : .nothingTyped
        }
        return live.cancel(session: session)
    }

    func deliver(_ text: String) async -> InjectionOutcome {
        await deliver(text, formatted: nil)
    }

    /// The paste's clipboard write. Kept ("Copy dictation to clipboard"):
    /// unmarked, it is the person's copy. Otherwise temporary: marked, and
    /// the person's clipboard is put back after.
    static func pasteItem(text: String, formatted: NSAttributedString?, sessionID: String, keepCopy: Bool) -> NSPasteboardItem? {
        clipboardItem(text: text, formatted: formatted, sessionID: sessionID, private: !keepCopy)
    }

    /// pFlow's temporary paste write is marked so clipboard managers skip it
    /// (`private`); the copy the person asked to keep ("Copy dictation to
    /// clipboard") goes on unmarked, like any copy of theirs.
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

    func deliver(_ text: String, formatted: NSAttributedString?) async -> InjectionOutcome {
        guard !text.isEmpty else { return .savedToHistory(.nothingToInsert) }
        guard !delivering else { return .unconfirmed }
        // The person's own input source is back before anything is pasted.
        inputMethod.end()
        delivering = true
        defer { delivering = false }
        let keepCopy = copyToClipboard()
        let sessionID = UUID().uuidString

        func unavailable(_ block: InsertionBlock, _ outcome: InjectionOutcome = .leftOnClipboard) -> InjectionOutcome {
            guard keepCopy,
                  placeOnClipboard(Self.clipboardItem(text: text, formatted: formatted, sessionID: sessionID, private: false)) != nil else { return .savedToHistory(block) }
            return outcome
        }

        guard AXIsProcessTrusted() else {
            ReasonLog.note("not put in:", InsertionBlock.accessibilityOff)
            return unavailable(.accessibilityOff)
        }
        PersonInput.shared.start()
        guard let check = targetCheck() else { return unavailable(.appChanged) }
        // A terminal, a remote viewer or a password field never gets the text, whatever else holds.
        if let block = InsertionGuard.block(check.facts(since: PersonInput.now())),
           [.terminal, .remoteViewer, .passwordField].contains(block) { return unavailable(block) }
        if let block = targetBlock() { return unavailable(block) }
        await waitForKeysToClear()
        guard !Task.isCancelled else { return unavailable(.cancelled) }

        let insertion = prepared(text, formatted: formatted)
        // A field that held only a placeholder holds only pFlow's words afterwards.
        let expected = placeholderStart ? insertion.text : expectedValue(inserting: insertion.text)

        // Native text views: a verified Accessibility write, no clipboard.
        if insertion.formatted == nil, let expected, accessibilityWriteFits() {
            switch writeThroughAccessibility(insertion.text, expected: expected, check: check) {
            case .landed:
                if keepCopy, placeOnClipboard(Self.clipboardItem(text: text, formatted: nil, sessionID: sessionID, private: false)) == nil {
                    ReasonLog.note("the finished text could not be copied to the clipboard")
                }
                return .pasted
            case .blocked(let block): return unavailable(block)
            case .notShown: return unavailable(.notTaken)
            case .changedOtherwise: return .unconfirmed
            case .refused: break
            }
        }
        return await checkedPaste(insertion.text, formatted: insertion.formatted, keepCopy: keepCopy, sessionID: sessionID,
                                  expected: expected, before: originalValue, check: check,
                                  extraBlock: { self.targetBlock() }, read: { self.targetField.flatMap { self.attribute($0, kAXValueAttribute) as? String } })
    }

    /// What the field holds once `inserted` replaces the captured selection; nil when it cannot be told.
    private func expectedValue(inserting inserted: String) -> String? {
        guard let value = originalValue, let range = originalSelection, range.location >= 0,
              range.length >= 0, range.location <= (value as NSString).length,
              range.length <= (value as NSString).length - range.location else { return nil }
        return (value as NSString).replacingCharacters(in: NSRange(location: range.location, length: range.length), with: inserted)
    }

    /// The captured app and field as the guard reads them.
    private func targetCheck() -> TargetCheck? {
        guard let targetApp else { return nil }
        var check = TargetCheck(pid: targetApp.processIdentifier, element: targetField, bundleID: targetApp.bundleIdentifier)
        check.composition = composition
        return check
    }

    /// A native text field that takes Accessibility writes and shows them at
    /// once. Chromium and Electron apply them later or not at all, and Word
    /// and LibreOffice do not apply them to the document: those are pasted.
    private func accessibilityWriteFits() -> Bool {
        guard let targetApp, let targetField, originalSelection != nil, originalValue != nil,
              WebAppAccessibility.kind(of: targetApp) == nil, !FocusedElement.inWebArea(targetField),
              LiveFieldMethod.method(webApp: false, bundleID: targetApp.bundleIdentifier) == .ranges else { return false }
        return AXLiveTextField(pid: targetApp.processIdentifier, element: targetField, bundleID: targetApp.bundleIdentifier).canWriteRanges()
    }

    private enum AccessibilityWrite { case landed, refused, blocked(InsertionBlock), notShown, changedOtherwise }

    /// Selects the captured range and sets the text there through
    /// Accessibility, right after the guard passes; success only once the
    /// field reads back exactly the expected text.
    private func writeThroughAccessibility(_ text: String, expected: String, check: TargetCheck) -> AccessibilityWrite {
        guard let targetField, let range = originalSelection, let before = originalValue else { return .refused }
        let started = PersonInput.now()
        if let block = targetBlock() ?? InsertionGuard.block(check.facts(since: started)) { return .blocked(block) }
        var cf = range
        guard let rangeValue = AXValueCreate(.cfRange, &cf),
              AXUIElementSetAttributeValue(targetField, kAXSelectedTextRangeAttribute as CFString, rangeValue) == .success else { return .refused }
        let result = AXUIElementSetAttributeValue(targetField, kAXSelectedTextAttribute as CFString, text as CFString)
        var read = attribute(targetField, kAXValueAttribute) as? String
        for _ in 0..<20 where !EditorPlaceholder.landed(read, expected: expected, start: before, startedAsPlaceholder: placeholderStart) {
            usleep(50_000)
            read = attribute(targetField, kAXValueAttribute) as? String
        }
        if EditorPlaceholder.landed(read, expected: expected, start: before, startedAsPlaceholder: placeholderStart) { return .landed }
        if read == before { return result == .success ? .notShown : .refused }
        return .changedOtherwise
    }

    /// The one paste: the clipboard is set first, then every check, then ⌘V
    /// with nothing in between; then the result's own check, and the person's
    /// clipboard back unless they asked to keep the words or copied something
    /// newer meanwhile.
    private func checkedPaste(_ text: String, formatted: NSAttributedString?, keepCopy: Bool, sessionID: String,
                              expected: String?, before: String?, check: TargetCheck,
                              extraBlock: () -> InsertionBlock?, read: () -> String?) async -> InjectionOutcome {
        // Prepare rich formats before the snapshot so generation cannot widen
        // the interval that could overwrite a newer clipboard change.
        let prepared = Self.pasteItem(text: text, formatted: formatted, sessionID: sessionID, keepCopy: keepCopy)
        var saved: [[NSPasteboard.PasteboardType: Data]]?
        if !keepCopy {
            // The person's clipboard comes back whole or is not touched: a type that cannot be saved
            // (Excel's lazy formats, a promised attachment) leaves it alone, and the card has the text.
            let count = pasteboard.changeCount
            guard let snapshot = PasteboardSnapshot.capture(pasteboard), pasteboard.changeCount == count else {
                ReasonLog.note("the clipboard holds something that cannot be saved whole: not used")
                return .savedToHistory(pasteboard.changeCount == count ? .clipboardUnsaved : .clipboard)
            }
            saved = snapshot
        }
        guard let change = placeOnClipboard(prepared, restoring: saved) else { return .savedToHistory(.clipboard) }
        defer {
            if let saved {
                _ = PasteboardSnapshot.restoreIfOwned(saved, to: pasteboard, change: change, session: sessionID)
            }
        }
        let started = PersonInput.now()
        let owned = PasteboardSnapshot.isOwned(pasteboard, change: change, session: sessionID)
        let block: InsertionBlock? = Task.isCancelled ? .cancelled
            : extraBlock() ?? InsertionGuard.block(check.facts(since: started)) ?? (owned ? nil : .clipboard)
        if let block {
            ReasonLog.note("paste refused:", block)
            return keepCopy && owned ? .leftOnClipboard : .savedToHistory(block)
        }
        SyntheticKeys.paste()
        // Unreadable fields (some Electron views) have no paste-completion
        // acknowledgment: they get a bounded grace period before the clipboard
        // goes back. Once a paste is queued, cancellation must not shorten it.
        let placeholderStart = self.placeholderStart
        let pastedAt = PersonInput.now()
        // Single line breaks where the text has blank lines between paragraphs (T3 Code): the same text.
        var breaksOnly = false, spacingOnly = false, elsewhere = false
        // Several lines take some apps longer to show (T3 Code: over a second for a report).
        let severalLines = InputMethodFinish.pastesInstead(text)
        let seen = await Self.pasteSeen(reads: severalLines ? 40 : keepCopy ? 30 : 20, late: Self.lateReads, read: read,
                                         landed: { now in
                                             if EditorPlaceholder.landed(now, expected: expected, start: before, startedAsPlaceholder: placeholderStart) { return true }
                                             guard let now, let expected else { return false }
                                             if Self.sameButParagraphBreaks(now, expected) { breaksOnly = true; return true }
                                             // Lines laid out the app's own way: every other character the same, in order.
                                             if Self.sameButSpacing(now, expected) { spacingOnly = true; return true }
                                             // The app's caret does not count its text as its value does
                                             // (T3 Code with paragraphs in the box): in once, the rest as before.
                                             if let before, !placeholderStart,
                                                InputMethodFinish.insertedOnce(text, read: now, original: before, ignoringSpacing: true) {
                                                 elsewhere = true; return true
                                             }
                                             return false
                                         },
                                         asBefore: { now in before.map { Self.readsAsBeforeWithText(now, before: $0) } ?? false },
                                         owned: { PasteboardSnapshot.isOwned(self.pasteboard, change: change, session: sessionID) },
                                         wait: { await withCheckedContinuation { continuation in
                                             DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) { continuation.resume() } } })
        if elsewhere, seen == .landed || seen == .landedLate {
            ReasonLog.note("pasted text seen once in the field, the rest as before")
        } else if breaksOnly || spacingOnly, seen == .landed || seen == .landedLate {
            ReasonLog.note(breaksOnly ? "pasted text seen with single line breaks between paragraphs"
                                      : "pasted text seen with other spaces or line breaks")
            keepCaretAfterFinished(committedAt: pastedAt)
        }
        switch seen {
        case .landed: return .pasted
        case .landedLate:
            ReasonLog.note("the paste showed late in the field")
            return .pasted
        case .notTaken:
            ReasonLog.note("the paste went out and the field still reads as before")
            return .savedToHistory(.notTaken)
        case .unconfirmed: return .unconfirmed
        }
    }

    /// The field still reads as before, and what it held before is something a person can see. A field
    /// that held nothing, or only invisible characters (a hidden typing box), proves nothing either way.
    nonisolated static func readsAsBeforeWithText(_ now: String?, before: String) -> Bool {
        !InputMethodFinish.clean(before).isEmpty && EditorPlaceholder.same(now, before, startedAsPlaceholder: false)
    }

    enum PasteSeen: Equatable { case landed, landedLate, notTaken, unconfirmed }

    /// What a paste did, read back every `wait` (50 ms): landed; the clipboard changed meanwhile
    /// (unconfirmed); or, after `reads`, a field that still reads exactly as before is read `late`
    /// more times (a slow app shows a paste late: a long document on an older Mac) before it counts
    /// as not taken, so a paste that did land never gets a card saying it did not.
    static func pasteSeen(reads: Int, late: Int, read: () -> String?, landed: (String?) -> Bool, asBefore: (String?) -> Bool,
                          owned: () -> Bool, wait: () async -> Void) async -> PasteSeen {
        for _ in 0..<reads {
            if landed(read()) { return .landed }
            if !owned() { return .unconfirmed }
            await wait()
        }
        var now = read()
        if landed(now) { return .landed }
        var extra = 0
        while extra < late, asBefore(now), owned() {
            extra += 1
            await wait()
            now = read()
            if landed(now) { return .landedLate }
        }
        // A field that held text (or a placeholder) and still reads exactly as before took nothing.
        return asBefore(now) ? .notTaken : .unconfirmed
    }

    /// The end of a take with typed live words: pFlow's own words are selected
    /// (no keys). The finished text is pasted over them, the checked way, only
    /// while the selection is still exactly pFlow's words and the person has
    /// not pressed a key or clicked since the select; then read back. Any
    /// doubt ends the selection without a key and the card offers the text.
    #if DEBUG
    /// Self-test hook: runs right after pFlow selected its own words, before the replace checks.
    static var afterOwnSelect: (() -> Void)?
    #endif

    func insertOverSelection(_ text: String, own: OwnedWords, formatted: NSAttributedString?) async -> InjectionOutcome {
        #if DEBUG
        Self.afterOwnSelect?()
        #endif
        guard !delivering else { own.collapse(); return .savedToHistory(.selectionChanged) }
        delivering = true
        defer { delivering = false }
        func refuse(_ block: InsertionBlock) -> InjectionOutcome {
            ReasonLog.note("the finished text did not go over own words:", block)
            own.collapse()
            return .savedToHistory(block)
        }
        guard AXIsProcessTrusted() else { return refuse(.accessibilityOff) }
        guard let targetApp, let targetField, let check = targetCheck() else { return refuse(.appChanged) }
        let reader = AXLiveTextField(pid: targetApp.processIdentifier, element: targetField, plainSpaces: true,
                                     bundleID: targetApp.bundleIdentifier, placeholder: placeholder)
        let now = reader.state()
        if let why = own.mismatch(value: now.value, selection: now.selection) {
            _ = why
            ReasonLog.note("replace refused: own words no longer selected as left")
            return refuse(.selectionChanged)
        }
        guard let value = now.value else { return refuse(.selectionChanged) }
        let styled = formatted.flatMap { $0.string == text ? $0 : nil }
        let replacement = styled == nil ? text.trimmingCharacters(in: .whitespacesAndNewlines) : text
        let expected = (value as NSString).replacingCharacters(in: own.range, with: replacement)
        let keepCopy = copyToClipboard()
        let outcome = await checkedPaste(replacement, formatted: styled, keepCopy: keepCopy, sessionID: UUID().uuidString,
                                         expected: expected, before: value, check: check, extraBlock: {
            let state = reader.state()
            if own.mismatch(value: state.value, selection: state.selection) != nil { return .selectionChanged }
            return own.personActed() ? .personActed : nil
        }, read: { reader.state().value })
        switch outcome {
        case .savedToHistory, .leftOnClipboard, .blockedBySecureInput:
            own.collapse()
            if case .savedToHistory(let block) = outcome { return .savedToHistory(block) }
            return .savedToHistory(.selectionChanged)
        default:
            return outcome
        }
    }

    /// Replaces the clipboard with `prepared`. Returns the new change count, or
    /// nil when it could not be written; then `saved`, if given, is put back
    /// unless something else changed the clipboard meanwhile.
    private func placeOnClipboard(_ prepared: NSPasteboardItem?,
                                  restoring saved: [[NSPasteboard.PasteboardType: Data]]? = nil) -> Int? {
        guard let item = prepared else { return nil }
        let cleared = pasteboard.clearContents()
        guard pasteboard.writeObjects([item]) else {
            if let saved, pasteboard.changeCount == cleared { PasteboardSnapshot.restore(saved, to: pasteboard) }
            return nil
        }
        return pasteboard.changeCount
    }

    /// The person's stop key (Right Command, a ⌘⇧ shortcut) may still be held
    /// when the text is due: up to `keyWait` for every modifier, key and
    /// button to be released, before the final paste and before the end
    /// replace selects pFlow's words. The checks after it still refuse a key
    /// held longer.
    static let keyWait: TimeInterval = 0.6

    func waitForKeysToClear() async {
        let clock = ContinuousClock()
        let expiry = clock.now.advanced(by: .seconds(Self.keyWait))
        while clock.now < expiry {
            if PersonInput.modifiersHeld() || PersonInput.somethingHeld() {
                try? await clock.sleep(for: .milliseconds(15))
            } else { return }
        }
    }

}

enum PasteboardSnapshot {
    static let sessionType = NSPasteboard.PasteboardType("com.pesh.pflow.session")

    /// Every item of the clipboard with every type's data, so it can come back whole. Nil when any
    /// type gives no data (a promise its app no longer keeps, an Excel range's lazy formats): a
    /// partial copy would come back without them, so the clipboard is not used at all then. Nil too
    /// when it changed while being read.
    private enum SnapshotError: Error { case missingRepresentation }
    private static func contents(_ item: NSPasteboardItem) throws -> [NSPasteboard.PasteboardType: Data] {
        try Dictionary(uniqueKeysWithValues: item.types.map { type in
            guard let bytes = item.data(forType: type) else { throw SnapshotError.missingRepresentation }
            return (type, bytes)
        })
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

    @discardableResult
    static func restoreIfOwned(_ saved: [[NSPasteboard.PasteboardType: Data]], to pasteboard: NSPasteboard,
                               change: Int, session: String) -> Bool {
        guard isOwned(pasteboard, change: change, session: session) else { return false }
        restore(saved, to: pasteboard)
        return true
    }

    static func restore(_ saved: [[NSPasteboard.PasteboardType: Data]], to pasteboard: NSPasteboard = .general) {
        var rebuilt: [NSPasteboardItem] = []
        for formats in saved {
            let restored = NSPasteboardItem()
            formats.forEach { restored.setData($0.value, forType: $0.key) }
            rebuilt.append(restored)
        }
        pasteboard.clearContents()
        if rebuilt.count > 0 { pasteboard.writeObjects(rebuilt) }
    }

}

/// When another app last came forward or the desktop (Space) last changed, on the clock PersonInput
/// uses. Watched from the first take on, for as long as pFlow runs.
@MainActor
final class FocusMoves {
    static let shared = FocusMoves()
    private var last: UInt64 = 0
    private var started = false

    func start() {
        guard !started else { return }
        started = true
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didActivateApplicationNotification, NSWorkspace.activeSpaceDidChangeNotification] {
            center.addObserver(forName: name, object: nil, queue: .main) { _ in
                MainActor.assumeIsolated { FocusMoves.shared.last = PersonInput.now() }
            }
        }
    }

    func moved(since time: UInt64) -> Bool { last >= time && last != 0 }

    #if DEBUG
    func noteMoveForTesting(at time: UInt64 = PersonInput.now()) { last = time }
    #endif
}
