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
            #expect(core.activated(controller: cid, client: client, at: 10.02) == .attached(takeID: "t1", bundle: "com.apple.TextEdit"))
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
            #expect(core.activated(controller: ObjectIdentifier(fresh), client: client, at: 10.05) == .attached(takeID: "t4", bundle: "com.apple.Notes"))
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

    // MARK: 5. 350 ms attach fallback restores keyboard and opens backup preview

    @Test func attachTimeoutFallsBackToPreviewAndRestoresKeyboard() async throws {
        let link = InputMethodLink()
        var currentSource = "com.apple.keylayout.US"
        var restoredTo: [String?] = []
        var fallbackTexts: [String] = []
        var sent: [InputMethodWire.Message] = []

        link.hooks.isEnabled = { true }
        link.hooks.currentSourceID = { currentSource }
        link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
        link.hooks.restoreKeyboard = { pref in
            restoredTo.append(pref)
            currentSource = pref ?? "com.apple.keylayout.ABC"
            return true
        }
        link.hooks.saveRestoreSource = { _ in }
        link.hooks.clearRestoreSource = {}
        link.hooks.launchHelper = {}
        link.hooks.attachTimeout = .milliseconds(80)
        link.hooks.watchdogDelay = .seconds(60)
        link.sendOverride = { msg in sent.append(msg); return true }
        link.onFallbackToPreview = { fallbackTexts.append($0) }

        #expect(LiveCursorState.attachTimeoutMs == 350)
        let showNow = link.beginTake(takeID: "t-timeout", liveEnabled: true, allowed: true, targetBundleID: "com.apple.TextEdit")
        #expect(!showNow, "preview stays hidden during 350 ms attach window")
        #expect(currentSource == InputMethodWire.sourceID)
        link.updateText("Early phrase")
        #expect(fallbackTexts.isEmpty)

        try await Task.sleep(for: .milliseconds(160))
        #expect(link.currentPhaseForTesting == .stopped)
        #expect(currentSource == "com.apple.keylayout.US", "keyboard restored on attach timeout")
        #expect(restoredTo == ["com.apple.keylayout.US"])
        #expect(fallbackTexts == ["Early phrase"])

        // Late attach is ignored (forward-only).
        link.receive(.init(.attached, take: "t-timeout", bundle: "com.apple.TextEdit"))
        #expect(link.currentPhaseForTesting == .stopped)
        link.endTake(clearMarked: false)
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
}
