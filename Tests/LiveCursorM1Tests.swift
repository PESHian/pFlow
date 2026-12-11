import AppKit
import Foundation
import Testing
@testable import PFlow

private final class LiveCursorM1BundleToken {}

private final class FakeMarkedClient: LiveMarkedClient {
    var bundle: String?
    var currentMarked: String = ""
    var markedHistory: [String] = []
    var stickMarkedOnClear = false

    init(bundle: String? = "com.apple.TextEdit") { self.bundle = bundle }

    func setMarked(_ text: String) {
        markedHistory.append(text)
        if text.isEmpty && stickMarkedOnClear { return }
        currentMarked = text
    }

    var markedLength: Int { (currentMarked as NSString).length }
}

private final class DummyController {}

private struct StateTableFile: Decodable {
    struct Constants: Decodable {
        let attachTimeoutMs: Int
        let ackTimeoutMs: Int
        let clearTimeoutMs: Int
        let maxBytes: Int
    }
    struct Step: Decodable {
        let event: String
        let liveEnabled: Bool?
        let allowed: Bool?
        let bytes: Int?
        let seq: Int?
        let expectState: String
        let expectActions: [String]
    }
    struct CaseRow: Decodable {
        let name: String
        let steps: [Step]
    }
    let schema: Int
    let constants: Constants
    let cases: [CaseRow]
}

@MainActor
struct LiveCursorM1Tests {

    // MARK: 1. Portable L3-L6 state machine table (shared/live-cursor/state-table.json)

    @Test func sharedStateTablePassesEveryRow() throws {
        let bundle = Bundle(for: LiveCursorM1BundleToken.self)
        let url = try #require(bundle.url(forResource: "state-table", withExtension: "json"),
                               "shared/live-cursor/state-table.json must be in PFlowTests resources")
        let table = try JSONDecoder().decode(StateTableFile.self, from: Data(contentsOf: url))
        #expect(table.schema == 1)
        #expect(table.constants.attachTimeoutMs == LiveCursorState.attachTimeoutMs)
        #expect(table.constants.ackTimeoutMs == LiveCursorState.ackTimeoutMs)
        #expect(table.constants.clearTimeoutMs == LiveCursorState.clearTimeoutMs)
        #expect(table.constants.maxBytes == LiveCursorState.maxBytes)
        #expect(table.cases.count >= 20)

        for row in table.cases {
            var sm = LiveCursorState()
            for (idx, step) in row.steps.enumerated() {
                let event: LiveCursorState.Event
                switch step.event {
                case "keyDown":
                    event = .keyDown(liveEnabled: step.liveEnabled ?? false, allowed: step.allowed ?? false)
                case "attached": event = .attached
                case "attachTimeout": event = .attachTimeout
                case "update": event = .update(bytes: step.bytes ?? 0, seq: step.seq ?? 1)
                case "ack": event = .ack(seq: step.seq ?? 1)
                case "ackTimeout": event = .ackTimeout
                case "appEndedComposition": event = .appEndedComposition
                case "focusChanged": event = .focusChanged
                case "userKeyOrClick": event = .userKeyOrClick
                case "helperDied": event = .helperDied
                case "releaseReady": event = .releaseReady
                case "clearConfirmed": event = .clearConfirmed
                case "clearTimeout": event = .clearTimeout
                case "cancel": event = .cancel
                default:
                    Issue.record("Unknown event \(step.event) in case \(row.name)")
                    return
                }
                let actions = sm.handle(event).map(\.rawValue)
                #expect(sm.phase.rawValue == step.expectState, "\(row.name) step \(idx) (\(step.event)) state")
                #expect(actions == step.expectActions, "\(row.name) step \(idx) (\(step.event)) actions")
            }
        }
    }

    // MARK: 2. Clear-on-key, clear-on-click, clear-on-commitComposition (L1, L5)

    @Test func helperClearsMarkedWordsOnKeyClickAndAppCommitNeverCommits() {
        // Clear on key (L5)
        do {
            let core = InputMethodHelperCore()
            let controller = DummyController()
            let cid = ObjectIdentifier(controller)
            let client = FakeMarkedClient(bundle: "com.apple.TextEdit")
            #expect(core.begin(takeID: "t1", bundle: "com.apple.TextEdit", after: 10) == .none)
            #expect(core.activated(controller: cid, client: client, at: 10.02) == .attached(takeID: "t1", bundle: "com.apple.TextEdit", at: 10.02))
            let m = core.mark(takeID: "t1", text: "Harbor lights")
            #expect(m.ok && m.markedLength == 13 && core.hasMarked)

            let ev = core.personInput(kind: "key", controller: cid)
            #expect(ev == .interrupted(takeID: "t1", reason: "key"))
            #expect(client.currentMarked.isEmpty && client.markedLength == 0 && !core.hasMarked)
            #expect(client.markedHistory == ["Harbor lights", ""])
            // Further marks after interrupt are rejected.
            #expect(!core.mark(takeID: "t1", text: "More words").ok)
        }

        // Clear on click (L5)
        do {
            let core = InputMethodHelperCore()
            let controller = DummyController()
            let cid = ObjectIdentifier(controller)
            let client = FakeMarkedClient(bundle: "com.apple.Safari")
            _ = core.begin(takeID: "t2", bundle: "com.apple.Safari", after: 20)
            _ = core.activated(controller: cid, client: client, at: 20.01)
            _ = core.mark(takeID: "t2", text: "Lantern glow")
            #expect(client.markedLength == 12)

            let ev = core.personInput(kind: "click", controller: cid)
            #expect(ev == .interrupted(takeID: "t2", reason: "click"))
            #expect(client.currentMarked.isEmpty && client.markedLength == 0 && !core.hasMarked)
            #expect(client.markedHistory == ["Lantern glow", ""])
        }

        // Clear on app commitComposition (L1: NEVER commit live words)
        do {
            let core = InputMethodHelperCore()
            let controller = DummyController()
            let cid = ObjectIdentifier(controller)
            let client = FakeMarkedClient(bundle: "com.google.Chrome")
            _ = core.begin(takeID: "t3", bundle: "com.google.Chrome", after: 30)
            _ = core.activated(controller: cid, client: client, at: 30.01)
            _ = core.mark(takeID: "t3", text: "Cloud deck")
            #expect(client.markedLength == 10)

            let ev = core.appCommit(controller: cid)
            #expect(ev == .interrupted(takeID: "t3", reason: "appCommit"))
            #expect(client.currentMarked.isEmpty && client.markedLength == 0 && !core.hasMarked)
            #expect(client.markedHistory == ["Cloud deck", ""])
        }

        // Old activation before key-down never binds; fresh activation in target app binds once.
        do {
            let core = InputMethodHelperCore()
            let stale = DummyController()
            let fresh = DummyController()
            let client = FakeMarkedClient(bundle: "com.apple.Notes")
            _ = core.activated(controller: ObjectIdentifier(stale), client: client, at: 5.0)
            #expect(core.begin(takeID: "t4", bundle: "com.apple.Notes", after: 10.0) == .none)
            #expect(core.activated(controller: ObjectIdentifier(fresh), client: client, at: 10.05) == .attached(takeID: "t4", bundle: "com.apple.Notes", at: 10.05))
        }

        // Rebind pause during bounce deselect gap ignores flushed stale activation, then binds fresh activation.
        do {
            let core = InputMethodHelperCore()
            let controller = DummyController()
            let cid = ObjectIdentifier(controller)
            let client = FakeMarkedClient(bundle: "com.apple.Safari")
            #expect(core.begin(takeID: "t5", bundle: "com.apple.Safari", after: 40.0) == .none)
            // Pause during deselect gap: flushed activation at 40.35 is ignored.
            #expect(core.rebind(takeID: "t5", after: 1e15) == .none)
            #expect(core.activated(controller: cid, client: client, at: 40.35) == .none)
            // Re-select at 40.40: fresh activation at 40.41 binds.
            #expect(core.rebind(takeID: "t5", after: 40.40) == .none)
            #expect(core.activated(controller: cid, client: client, at: 40.41) == .attached(takeID: "t5", bundle: "com.apple.Safari", at: 40.41))
        }

        // Clear with nil client after mark never falsely reports ok (Notes/orphan safety).
        do {
            let core = InputMethodHelperCore()
            _ = core.begin(takeID: "t6", bundle: "com.apple.Notes", after: 60.0)
            // Never attached (no boundClient), never marked -> clear ok.
            #expect(core.clear(takeID: "t6").ok)
            // Unknown take -> clear not ok.
            #expect(!core.clear(takeID: "wrong-take").ok)
            // Marked on sticky client -> clear reports ok=false with remaining markedLength.
            let sticky = FakeMarkedClient(bundle: "com.apple.Notes")
            sticky.stickMarkedOnClear = true
            let cid = ObjectIdentifier(DummyController())
            _ = core.activated(controller: cid, client: sticky, at: 60.02)
            _ = core.mark(takeID: "t6", text: "Sticky words")
            let res = core.clear(takeID: "t6")
            #expect(!res.ok && res.markedLength == 12)
        }
    }

    // MARK: 3. Helper restore on killed pFlow and orphan watchdog (Layer 3)

    @Test func helperClearsAndTriggersRestoreWhenPFlowDiesOrIsOrphaned() {
        let core = InputMethodHelperCore()
        let controller = DummyController()
        let cid = ObjectIdentifier(controller)
        let client = FakeMarkedClient(bundle: "com.apple.TextEdit")
        _ = core.begin(takeID: "t-kill", bundle: "com.apple.TextEdit", after: 50)
        _ = core.activated(controller: cid, client: client, at: 50.02)
        _ = core.mark(takeID: "t-kill", text: "Mid sentence")
        #expect(client.markedLength == 12)

        let hadActiveTake = core.lostServer()
        #expect(hadActiveTake)
        #expect(client.currentMarked.isEmpty && !core.hasActiveTake && !core.hasMarked)

        // Orphan timer rule: 3 s with no take while our source is selected.
        #expect(!InputMethodHelperCore.orphanRestoreDue(hasTake: true, selectedIsOurs: true, sinceActivation: 10.0))
        #expect(!InputMethodHelperCore.orphanRestoreDue(hasTake: false, selectedIsOurs: false, sinceActivation: 10.0))
        #expect(!InputMethodHelperCore.orphanRestoreDue(hasTake: false, selectedIsOurs: true, sinceActivation: 2.9))
        #expect(InputMethodHelperCore.orphanRestoreDue(hasTake: false, selectedIsOurs: true, sinceActivation: 3.0))
    }

    // MARK: 4. Debug vs Release ID isolation (fails if non-Release carries release ID)

    @Test func nonReleaseBuildNeverCarriesReleaseInputMethodIdentity() throws {
        #if DEBUG
        #expect(!InputMethodWire.isReleaseBuild)
        #expect(InputMethodWire.sourceID != InputMethodWire.releaseSourceID,
                "Non-Release build must NEVER carry the Release input-source ID")
        #expect(InputMethodWire.bundleName != InputMethodWire.releaseBundleName)
        #expect(InputMethodWire.appIdentifier != InputMethodWire.releaseAppIdentifier)
        #expect(InputMethodWire.socketFolderName != InputMethodWire.releaseSocketFolderName)

        let embedded = InputMethodInstall.embedded
        #expect(FileManager.default.fileExists(atPath: embedded.path), "Debug helper must be embedded in Debug pFlow.app")
        let plistURL = embedded.appendingPathComponent("Contents/Info.plist")
        let plist = try #require(NSDictionary(contentsOf: plistURL) as? [String: Any])
        #expect(plist["CFBundleIdentifier"] as? String == InputMethodWire.debugSourceID)
        #expect(plist["TISInputSourceID"] as? String == InputMethodWire.debugSourceID)
        #expect(plist["InputMethodConnectionName"] as? String == "\(InputMethodWire.debugSourceID)_Connection")
        #expect(plist["CFBundleDisplayName"] as? String == "pFlow Dictation (Debug)")
        #expect(plist["CFBundleIdentifier"] as? String != InputMethodWire.releaseSourceID)
        #expect(plist["TISInputSourceID"] as? String != InputMethodWire.releaseSourceID)
        #endif
    }

    // MARK: 5. 1.8 s attach loop with up to 3 re-select bounces and fallback to backup preview

    @Test func attachBouncesRescueHeldBackActivationAndFallBackAtTimeout() async throws {
        // Case A: bounce rescues a held-back activation (preview stays hidden).
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var fallbackTexts: [String] = []
            var sent: [InputMethodWire.Message] = []
            var selectOurCount = 0

            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectSource = { id in currentSource = id; return true }
            link.hooks.selectOurSource = {
                selectOurCount += 1
                currentSource = InputMethodWire.sourceID
                if selectOurCount == 3 {
                    let now = link.hooks.uptime()
                    DispatchQueue.main.async {
                        link.receive(.init(.attached, take: "t-bounce", bundle: "com.apple.Safari", at: now))
                    }
                }
                return true
            }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.attachTimeout = .milliseconds(500)
            link.hooks.maxAttachBounces = 3
            link.hooks.firstBounceDelay = .milliseconds(40)
            link.hooks.bounceInterval = .milliseconds(40)
            link.hooks.bounceGap = .milliseconds(15)
            link.hooks.watchdogDelay = .seconds(60)
            link.sendOverride = { msg in sent.append(msg); return true }
            link.onFallbackToPreview = { fallbackTexts.append($0) }

            #expect(LiveCursorState.attachTimeoutMs == 1800)
            let showNow = link.beginTake(takeID: "t-bounce", liveEnabled: true, allowed: true, targetBundleID: "com.apple.Safari")
            #expect(!showNow)
            link.updateText("Rescued phrase")

            try await Task.sleep(for: .milliseconds(250))
            #expect(link.currentPhaseForTesting == .showing)
            #expect(link.metrics.attached)
            #expect(link.metrics.attachBounces == 2)
            #expect(fallbackTexts.isEmpty, "preview must stay hidden when bounce rescues attach")
            #expect(sent.contains { $0.kind == .rebind && ($0.at ?? 0) >= 1e14 })
            #expect(sent.contains { $0.kind == .mark && $0.text == "Rescued phrase" })
            link.endTake(clearMarked: false)
        }

        // Case B: all 3 bounces fail -> timeout restores keyboard and opens backup preview.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var restoredTo: [String?] = []
            var fallbackTexts: [String] = []
            var sent: [InputMethodWire.Message] = []

            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectSource = { id in currentSource = id; return true }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in
                restoredTo.append(pref)
                currentSource = pref ?? "com.apple.keylayout.ABC"
                return true
            }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.attachTimeout = .milliseconds(220)
            link.hooks.maxAttachBounces = 3
            link.hooks.firstBounceDelay = .milliseconds(30)
            link.hooks.bounceInterval = .milliseconds(35)
            link.hooks.bounceGap = .milliseconds(10)
            link.hooks.watchdogDelay = .seconds(60)
            link.sendOverride = { msg in sent.append(msg); return true }
            link.onFallbackToPreview = { fallbackTexts.append($0) }

            let showNow = link.beginTake(takeID: "t-timeout", liveEnabled: true, allowed: true, targetBundleID: "com.apple.TextEdit")
            #expect(!showNow, "preview stays hidden during attach window")
            #expect(currentSource == InputMethodWire.sourceID)
            link.updateText("Early phrase")
            #expect(fallbackTexts.isEmpty)

            try await Task.sleep(for: .milliseconds(320))
            #expect(link.currentPhaseForTesting == .stopped)
            #expect(link.metrics.attachBounces == 3)
            #expect(currentSource == "com.apple.keylayout.US", "keyboard restored on attach timeout")
            #expect(restoredTo == ["com.apple.keylayout.US"])
            #expect(fallbackTexts == ["Early phrase"])

            // Late attach is ignored (forward-only).
            link.receive(.init(.attached, take: "t-timeout", bundle: "com.apple.TextEdit"))
            #expect(link.currentPhaseForTesting == .stopped)
            link.endTake(clearMarked: false)
        }
    }

    // MARK: 6. Release clear confirmation -> paste vs missing confirmation -> Refusal 6

    @Test func releaseClearConfirmedPastesAndMissingClearRefusesWithComposing() async throws {
        // Case A: clear confirmed -> keyboard restored before paste, preview never shown, 1 paste.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var sourceAtPaste: String?
            var pasteCount = 0

            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.clearTimeout = .milliseconds(150)
            link.hooks.watchdogDelay = .seconds(60)
            link.sendOverride = { [weak link] msg in
                if msg.kind == .mark {
                    DispatchQueue.main.async {
                        link?.receive(.init(.marked, take: msg.take, seq: msg.seq, ok: true, markedLength: msg.text?.count ?? 0))
                    }
                } else if msg.kind == .clear {
                    DispatchQueue.main.async {
                        link?.receive(.init(.cleared, take: msg.take, ok: true, markedLength: 0))
                    }
                }
                return true
            }

            let board = NSPasteboard(name: .init("pflow.m1.ok.\(UUID())"))
            defer { board.releaseGlobally() }
            _ = PasteboardSnapshot.writeText("prior copy", to: board)
            let injector = TextInjector(pasteboard: board, spacing: CaretSpacing())
            injector.keysHeld = { false }
            injector.sendPaste = {
                sourceAtPaste = currentSource
                pasteCount += 1
                return true
            }
            injector.pasteFactsProvider = { keys, clip in
                DeliveryFacts(keyDownApp: 1, frontApp: 1, keysStillHeld: keys, clipboardUnavailable: clip)
            }

            let showNow = link.beginTake(takeID: "t-ok", liveEnabled: true, allowed: true, targetBundleID: "com.apple.TextEdit")
            #expect(!showNow)
            link.receive(.init(.attached, take: "t-ok", bundle: "com.apple.TextEdit"))
            link.updateText("Lanterns along the pier")
            try await Task.sleep(for: .milliseconds(30))

            let outcome = await injector.deliver("Lanterns along the pier.", formatted: nil) {
                await link.prepareForDelivery()
            }
            #expect(outcome == .pasted)
            #expect(pasteCount == 1)
            #expect(sourceAtPaste == "com.apple.keylayout.US", "keyboard restored BEFORE paste")
            #expect(link.metrics.maxMarkedLength == 23)
            #expect(link.metrics.clearConfirmed == true)
        }

        // Case B: missing clear confirmation while composition open -> Refusal 6 (.composing), 0 pastes, keyboard restored.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var pasteCount = 0

            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.clearTimeout = .milliseconds(80)
            link.hooks.watchdogDelay = .seconds(60)
            link.sendOverride = { [weak link] msg in
                if msg.kind == .mark {
                    DispatchQueue.main.async {
                        link?.receive(.init(.marked, take: msg.take, seq: msg.seq, ok: true, markedLength: msg.text?.count ?? 0))
                    }
                }
                // Intentionally drop `.clear` (no `.cleared` reply arrives!).
                return true
            }

            let board = NSPasteboard(name: .init("pflow.m1.ref6.\(UUID())"))
            defer { board.releaseGlobally() }
            _ = PasteboardSnapshot.writeText("prior copy", to: board)
            let injector = TextInjector(pasteboard: board, spacing: CaretSpacing())
            injector.keysHeld = { false }
            injector.sendPaste = { pasteCount += 1; return true }
            injector.pasteFactsProvider = { keys, clip in
                DeliveryFacts(keyDownApp: 1, frontApp: 1, keysStillHeld: keys, clipboardUnavailable: clip)
            }

            _ = link.beginTake(takeID: "t-ref6", liveEnabled: true, allowed: true, targetBundleID: "com.apple.TextEdit")
            link.receive(.init(.attached, take: "t-ref6", bundle: "com.apple.TextEdit"))
            link.updateText("Unconfirmed mark")
            try await Task.sleep(for: .milliseconds(30))

            let outcome = await injector.deliver("Unconfirmed mark.", formatted: nil) {
                await link.prepareForDelivery()
            }
            guard case .refused(let decision) = outcome else {
                Issue.record("Expected Refusal 6 (.composing), got \(outcome)")
                return
            }
            #expect(decision.refusal == .composing)
            #expect(pasteCount == 0)
            #expect(currentSource == "com.apple.keylayout.US", "keyboard still restored on Refusal 6")
            #expect(link.metrics.clearConfirmed == false)
        }
    }

    // MARK: 7. Keyboard restored on every exit path & post-take watchdog

    @Test func keyboardRestoredOnEveryTakeExitPathAndWatchdog() async throws {
        // Exit paths: cancel while showing, cancel while waiting attach, short tap, helper dies, post-take watchdog.
        let link = InputMethodLink()
        var currentSource = "com.apple.keylayout.British"
        var restoreCalls = 0

        link.hooks.isEnabled = { true }
        link.hooks.currentSourceID = { currentSource }
        link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
        link.hooks.restoreKeyboard = { pref in
            restoreCalls += 1
            currentSource = pref ?? "com.apple.keylayout.ABC"
            return true
        }
        link.hooks.saveRestoreSource = { _ in }
        link.hooks.clearRestoreSource = {}
        link.hooks.launchHelper = {}
        link.hooks.watchdogDelay = .milliseconds(60)
        link.sendOverride = { _ in true }

        // 1. Cancel while waiting attach
        _ = link.beginTake(takeID: "e1", liveEnabled: true, allowed: true, targetBundleID: "com.apple.TextEdit")
        #expect(currentSource == InputMethodWire.sourceID)
        link.endTake(clearMarked: true)
        #expect(currentSource == "com.apple.keylayout.British")

        // 2. Cancel while showing marked text
        _ = link.beginTake(takeID: "e2", liveEnabled: true, allowed: true, targetBundleID: "com.apple.TextEdit")
        link.receive(.init(.attached, take: "e2", bundle: "com.apple.TextEdit"))
        link.updateText("Draft")
        link.endTake(clearMarked: true)
        #expect(currentSource == "com.apple.keylayout.British")

        // 3. Helper dies mid-take
        _ = link.beginTake(takeID: "e3", liveEnabled: true, allowed: true, targetBundleID: "com.apple.TextEdit")
        link.receive(.init(.attached, take: "e3", bundle: "com.apple.TextEdit"))
        link.updateText("Draft")
        link.helperDisconnected()
        #expect(currentSource == "com.apple.keylayout.British")
        link.endTake(clearMarked: false)

        // 4. Post-take watchdog catches a stuck source after take ends.
        let beforeWatchdog = restoreCalls
        currentSource = InputMethodWire.sourceID
        try await Task.sleep(for: .milliseconds(120))
        #expect(restoreCalls > beforeWatchdog && currentSource == "com.apple.keylayout.British")
    }

    // MARK: 8. L2 key-down rules, Release cleanup protection, and L9 copy

    @Test func l2BackupRulesCleanupProtectionAndL9Copy() async {
        // L2 rules
        #expect(TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: nil, menuOpen: false, fieldEditable: true, foreignComposing: false, hasSelection: false))
        #expect(TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: nil, menuOpen: false, fieldEditable: nil, foreignComposing: false, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: true, password: false, secureInput: false, terminalOrRemote: nil, menuOpen: false, fieldEditable: true, foreignComposing: false, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: true, secureInput: false, terminalOrRemote: nil, menuOpen: false, fieldEditable: true, foreignComposing: false, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: true, terminalOrRemote: nil, menuOpen: false, fieldEditable: true, foreignComposing: false, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: .terminal, menuOpen: false, fieldEditable: true, foreignComposing: false, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: .remote, menuOpen: false, fieldEditable: true, foreignComposing: false, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: nil, menuOpen: true, fieldEditable: true, foreignComposing: false, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: nil, menuOpen: false, fieldEditable: false, foreignComposing: false, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: nil, menuOpen: false, fieldEditable: true, foreignComposing: true, hasSelection: false))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: nil, menuOpen: false, fieldEditable: true, foreignComposing: false, hasSelection: true))
        #expect(!TextInjector.allowsLiveAtCursor(ownWindow: false, password: false, secureInput: false, terminalOrRemote: nil, menuOpen: false, fieldEditable: true, foreignComposing: false, hasSelection: false, electronAXJustWoke: true))

        // Cleanup NEVER disables, stops, or deletes the Release helper, but DOES restore keyboard if left selected at launch.
        let scratch = ScratchDefaults("pflow.m1.cleanup")
        defer { withExtendedLifetime(scratch) {} }
        var current: String? = InputMethodWire.releaseSourceID
        var disabled = false
        var stopped = false
        var deleted = false
        let releaseEnv = InputMethodCleanup.Environment(
            sourceID: InputMethodWire.releaseSourceID,
            restoreKey: InputMethodCleanup.restoreKey,
            abcSourceID: InputMethodCleanup.abcSourceID,
            currentSourceID: { current },
            isEnabled: { $0 == InputMethodWire.releaseSourceID || $0 == "com.apple.keylayout.US" },
            underlyingLayoutID: { "com.apple.keylayout.US" },
            enableSource: { _ in true },
            selectSource: { id in current = id; return true },
            disableSource: { _ in disabled = true; return true },
            runningProcessCount: { 1 },
            terminateProcesses: { _ in stopped = true },
            bundleExists: { true },
            deleteBundle: { deleted = true },
            sleep: { _ in },
            defaults: scratch.defaults
        )
        let outcome = await InputMethodCleanup.run(duringTake: { false }, environment: releaseEnv)
        #expect(outcome == .alreadyClean)
        #expect(current == "com.apple.keylayout.US", "launch restores keyboard if Release helper was left selected")
        #expect(!disabled && !stopped && !deleted, "Release helper is NEVER disabled, terminated, or deleted")

        // L9 copy: no longer says words show only in pFlow's preview.
        let note = LiveTextMode.note(for: .showWords)
        #expect(note.contains("at the cursor"))
        #expect(note.contains("backup"))
    }

    // MARK: 9. Dead or stalled helper after mark refuses with Refusal 6 (.composing)

    @Test func deadOrStalledHelperAfterMarkRefusesWithComposing() async throws {
        // Helper dies mid-take after showing marked text -> Refusal 6, 0 pastes.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var pasteCount = 0
            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.watchdogDelay = .seconds(60)
            link.sendOverride = { _ in true }

            let board = NSPasteboard(name: .init("pflow.m1.dead.\(UUID())"))
            defer { board.releaseGlobally() }
            _ = PasteboardSnapshot.writeText("prior copy", to: board)
            let injector = TextInjector(pasteboard: board, spacing: CaretSpacing())
            injector.keysHeld = { false }
            injector.sendPaste = { pasteCount += 1; return true }
            injector.pasteFactsProvider = { keys, clip in
                DeliveryFacts(keyDownApp: 1, frontApp: 1, keysStillHeld: keys, clipboardUnavailable: clip)
            }

            _ = link.beginTake(takeID: "t-dead", liveEnabled: true, allowed: true, targetBundleID: "com.apple.Notes")
            link.receive(.init(.attached, take: "t-dead", bundle: "com.apple.Notes"))
            link.updateText("Orphaned draft")
            link.helperDisconnected()
            #expect(currentSource == "com.apple.keylayout.US")

            let outcome = await injector.deliver("Orphaned draft.", formatted: nil) {
                await link.prepareForDelivery()
            }
            guard case .refused(let decision) = outcome else {
                Issue.record("Expected Refusal 6 when helper died after mark, got \(outcome)")
                return
            }
            #expect(decision.refusal == .composing)
            #expect(pasteCount == 0)
        }

        // Ack timeout (stalled helper) without clearConfirmed -> release waits for clear -> timeout -> Refusal 6.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var pasteCount = 0
            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.ackTimeout = .milliseconds(50)
            link.hooks.clearTimeout = .milliseconds(60)
            link.hooks.watchdogDelay = .seconds(60)
            link.sendOverride = { _ in true }

            let board = NSPasteboard(name: .init("pflow.m1.stall.\(UUID())"))
            defer { board.releaseGlobally() }
            _ = PasteboardSnapshot.writeText("prior copy", to: board)
            let injector = TextInjector(pasteboard: board, spacing: CaretSpacing())
            injector.keysHeld = { false }
            injector.sendPaste = { pasteCount += 1; return true }
            injector.pasteFactsProvider = { keys, clip in
                DeliveryFacts(keyDownApp: 1, frontApp: 1, keysStillHeld: keys, clipboardUnavailable: clip)
            }

            _ = link.beginTake(takeID: "t-stall", liveEnabled: true, allowed: true, targetBundleID: "com.apple.Notes")
            link.receive(.init(.attached, take: "t-stall", bundle: "com.apple.Notes"))
            link.updateText("Stalled draft")
            try await Task.sleep(for: .milliseconds(90))
            #expect(link.currentPhaseForTesting == .stopped)

            let outcome = await injector.deliver("Stalled draft.", formatted: nil) {
                await link.prepareForDelivery()
            }
            guard case .refused(let decision) = outcome else {
                Issue.record("Expected Refusal 6 when stalled helper never confirmed clear, got \(outcome)")
                return
            }
            #expect(decision.refusal == .composing)
            #expect(pasteCount == 0)
        }
    }

    // MARK: 10. L5 synchronous pre-event tap clear (confirmed vs leftover)

    @Test func tapPreEventClearConfirmsSynchronouslyAndLogsLeftoverOnFailure() async throws {
        // Case A: helper confirms clear within 150 ms -> returns true, 0 leftovers, stops live cursor.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var fallbackTexts: [String] = []
            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.tapClearTimeoutMs = 150
            link.hooks.watchdogDelay = .seconds(60)
            link.onFallbackToPreview = { fallbackTexts.append($0) }
            link.sendOverride = { [weak link] msg in
                if msg.kind == .clear {
                    DispatchQueue.global().asyncAfter(deadline: .now() + .milliseconds(10)) {
                        link?.signalTapClearIfWaiting(takeID: msg.take, ok: true, markedLength: 0)
                    }
                }
                return true
            }

            _ = link.beginTake(takeID: "t-tap-ok", liveEnabled: true, allowed: true, targetBundleID: "com.google.Chrome")
            link.receive(.init(.attached, take: "t-tap-ok", bundle: "com.google.Chrome"))
            link.updateText("Click draft")

            let confirmed = await withCheckedContinuation { cont in
                DispatchQueue.global().async {
                    cont.resume(returning: link.clearBeforeUserInputSync(kind: "click", keyCode: nil))
                }
            }
            try await Task.sleep(for: .milliseconds(40))
            #expect(confirmed)
            #expect(link.metrics.leftoverCount == 0)
            #expect(link.currentPhaseForTesting == .stopped)
            #expect(currentSource == "com.apple.keylayout.US")
            #expect(fallbackTexts == ["Click draft"])
            link.endTake(clearMarked: false)
        }

        // Case B: app keeps marked text (ok=false) -> returns false, leftoverCount=1, logs leftover=1.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.tapClearTimeoutMs = 80
            link.hooks.watchdogDelay = .seconds(60)
            link.sendOverride = { [weak link] msg in
                if msg.kind == .clear {
                    DispatchQueue.global().asyncAfter(deadline: .now() + .milliseconds(10)) {
                        link?.signalTapClearIfWaiting(takeID: msg.take, ok: false, markedLength: 5)
                    }
                }
                return true
            }

            _ = link.beginTake(takeID: "t-tap-left", liveEnabled: true, allowed: true, targetBundleID: "com.google.Chrome")
            link.receive(.init(.attached, take: "t-tap-left", bundle: "com.google.Chrome"))
            link.updateText("Sticky draft")

            let confirmed = await withCheckedContinuation { cont in
                DispatchQueue.global().async {
                    cont.resume(returning: link.clearBeforeUserInputSync(kind: "click", keyCode: nil))
                }
            }
            try await Task.sleep(for: .milliseconds(40))
            #expect(!confirmed)
            #expect(link.metrics.leftoverCount == 1)
            #expect(ReasonLog.recent.contains { $0.contains("leftover=1") })
            #expect(link.currentPhaseForTesting == .stopped)
            link.endTake(clearMarked: false)
        }
    }

    // MARK: 11. Pinned helper peer requirement refuses unsigned and differently signed callers

    @Test func pinnedServerRequirementRefusesUnsignedAndDifferentlySignedCallers() throws {
        // Requirement string rules
        let relTeamStr = InputMethodWire.serverRequirementString(
            isRelease: true, appIdentifier: "com.pesh.pflow", developerTeam: "6RUPRL4PGP", selfLeafCertSHA1: nil
        )
        #expect(relTeamStr?.contains("identifier \"com.pesh.pflow\"") == true)
        #expect(relTeamStr?.contains("subject.OU] = \"6RUPRL4PGP\"") == true)

        let relLeafStr = InputMethodWire.serverRequirementString(
            isRelease: true, appIdentifier: "com.pesh.pflow", developerTeam: "", selfLeafCertSHA1: String(repeating: "a", count: 40)
        )
        #expect(relLeafStr == "identifier \"com.pesh.pflow\" and certificate leaf = H\"\(String(repeating: "a", count: 40))\"")

        // Release with no team and no leaf cert MUST fail closed (nil).
        #expect(InputMethodWire.serverRequirementString(
            isRelease: true, appIdentifier: "com.pesh.pflow", developerTeam: "", selfLeafCertSHA1: nil
        ) == nil)

        let debugReq = try #require(InputMethodWire.pinnedServerRequirement(
            isRelease: false, appIdentifier: InputMethodWire.debugAppIdentifier, developerTeam: "", selfLeafCertSHA1: nil
        ))
        let releaseReq = try #require(InputMethodWire.pinnedServerRequirement(
            isRelease: true, appIdentifier: InputMethodWire.releaseAppIdentifier, developerTeam: "6RUPRL4PGP", selfLeafCertSHA1: nil
        ))

        // Running Debug test host passes Debug requirement and FAILS Release requirement.
        var me: SecCode?
        #expect(SecCodeCopySelf([], &me) == errSecSuccess)
        let selfCode = try #require(me)
        #expect(InputMethodWire.satisfies(selfCode, debugReq))
        #expect(!InputMethodWire.satisfies(selfCode, releaseReq))

        // Real temporary binaries: unsigned, wrong identifier, and ad-hoc claiming Release ID.
        let fm = FileManager.default
        let dir = fm.temporaryDirectory.appendingPathComponent("pflow-peer-check-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: dir) }

        func makeBinary(name: String, codesignArgs: [String]) throws -> SecStaticCode {
            let dst = dir.appendingPathComponent(name)
            try fm.copyItem(at: URL(fileURLWithPath: "/usr/bin/true"), to: dst)
            let p = Process()
            p.executableURL = URL(fileURLWithPath: "/usr/bin/codesign")
            p.arguments = codesignArgs + [dst.path]
            try p.run()
            p.waitUntilExit()
            #expect(p.terminationStatus == 0)
            var sc: SecStaticCode?
            #expect(SecStaticCodeCreateWithPath(dst as CFURL, [], &sc) == errSecSuccess)
            return try #require(sc)
        }

        let unsignedBin = try makeBinary(name: "unsigned", codesignArgs: ["--remove-signature"])
        let wrongIDBin = try makeBinary(name: "wrong-id", codesignArgs: ["--force", "-s", "-", "-i", "com.example.spoof"])
        let spoofReleaseBin = try makeBinary(name: "spoof-rel", codesignArgs: ["--force", "-s", "-", "-i", InputMethodWire.releaseAppIdentifier])

        #expect(SecStaticCodeCheckValidity(unsignedBin, [], debugReq) != errSecSuccess)
        #expect(SecStaticCodeCheckValidity(unsignedBin, [], releaseReq) != errSecSuccess)
        #expect(SecStaticCodeCheckValidity(wrongIDBin, [], debugReq) != errSecSuccess)
        #expect(SecStaticCodeCheckValidity(wrongIDBin, [], releaseReq) != errSecSuccess)
        #expect(SecStaticCodeCheckValidity(spoofReleaseBin, [], debugReq) != errSecSuccess)
        #expect(SecStaticCodeCheckValidity(spoofReleaseBin, [], releaseReq) != errSecSuccess)
    }

    // MARK: 12. Single keyboard restore rule across all layers (never picks own IDs)

    @Test func singleKeyboardRestoreRuleConsistentAcrossAllLayers() async {
        // Excludes BOTH Release and Debug own source IDs regardless of which build runs.
        let order = KeyboardRestore.candidates(
            preferred: InputMethodWire.releaseSourceID,
            saved: InputMethodWire.debugSourceID,
            underlying: "com.apple.keylayout.British",
            asciiSources: [InputMethodWire.releaseSourceID, InputMethodWire.debugSourceID, "com.apple.keylayout.US", "com.apple.keylayout.British"]
        )
        #expect(order == ["com.apple.keylayout.British", "com.apple.keylayout.US"])

        // When saved is missing, helper layer (KeyboardRestore.restore) and launch-cleanup layer
        // must land on the exact same keyboard (underlying layout before ASCII fallback).
        var helperSelected: String?
        let helperEnv = KeyboardRestore.Environment(
            currentSourceID: { InputMethodWire.sourceID },
            readSaved: { nil },
            clearSaved: {},
            underlyingLayoutID: { "com.apple.keylayout.British" },
            enabledASCIISourceIDs: { ["com.apple.keylayout.US", "com.apple.keylayout.British"] },
            isEnabled: { $0 != InputMethodWire.sourceID },
            enableSource: { _ in true },
            selectSource: { id in helperSelected = id; return true }
        )
        let helperResult = KeyboardRestore.restore(preferred: nil, environment: helperEnv)
        #expect(helperResult == "com.apple.keylayout.British")
        #expect(helperSelected == "com.apple.keylayout.British")

        let scratch = ScratchDefaults("pflow.m1.restore.agree")
        defer { withExtendedLifetime(scratch) {} }
        var cleanupSelected: String? = InputMethodWire.sourceID
        let cleanupEnv = InputMethodCleanup.Environment(
            sourceID: InputMethodWire.sourceID,
            restoreKey: InputMethodCleanup.restoreKey,
            abcSourceID: KeyboardRestore.abcSourceID,
            currentSourceID: { cleanupSelected },
            isEnabled: { _ in true },
            underlyingLayoutID: { "com.apple.keylayout.British" },
            enabledASCIISourceIDs: { ["com.apple.keylayout.US", "com.apple.keylayout.British"] },
            enableSource: { _ in true },
            selectSource: { id in cleanupSelected = id; return true },
            disableSource: { _ in true },
            runningProcessCount: { 0 },
            terminateProcesses: { _ in },
            bundleExists: { false },
            deleteBundle: {},
            sleep: { _ in },
            defaults: scratch.defaults
        )
        let launchRestored = await InputMethodCleanup.restoreIfSelectedAtLaunch(duringTake: { false }, environment: cleanupEnv)
        #expect(launchRestored)
        #expect(cleanupSelected == helperSelected, "helper and launch-cleanup layers must agree on the restored keyboard")

        // Fallback to enabling + selecting ABC when all other candidates fail.
        var enabledABC = false
        var abcPicked: String?
        let abcEnv = KeyboardRestore.Environment(
            currentSourceID: { InputMethodWire.sourceID },
            readSaved: { nil },
            clearSaved: {},
            underlyingLayoutID: { nil },
            enabledASCIISourceIDs: { [] },
            isEnabled: { _ in false },
            enableSource: { id in enabledABC = (id == KeyboardRestore.abcSourceID); return true },
            selectSource: { id in abcPicked = id; return id == KeyboardRestore.abcSourceID }
        )
        #expect(KeyboardRestore.restore(preferred: nil, environment: abcEnv) == KeyboardRestore.abcSourceID)
        #expect(enabledABC && abcPicked == KeyboardRestore.abcSourceID)
    }
}
