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
    var reportsEmpty = false

    init(bundle: String? = "com.apple.TextEdit") { self.bundle = bundle }

    func setMarked(_ text: String) {
        markedHistory.append(text)
        if text.isEmpty && stickMarkedOnClear { return }
        currentMarked = text
    }

    var markedLength: Int { reportsEmpty ? 0 : (currentMarked as NSString).length }
}

private final class DummyController {}

private struct StateTableFile: Decodable {
    struct SharedConstants: Decodable {
        let ackTimeoutMs: Int
        let clearTimeoutMs: Int
        let l5ClearHoldMs: Int
        let maxBytes: Int
    }
    struct MacConstants: Decodable {
        let attachTimeoutMs: Int
        let maxAttachBounces: Int
    }
    struct Constants: Decodable {
        let all: SharedConstants
        let mac: MacConstants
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
    struct Tail: Decodable {
        let name, middle: String
        let fullBytes, prefixBytes, suffixBytes, prevCut, expectedCut, shownBytes: Int
    }
    let tailVectors: [Tail]
    let cases: [CaseRow]
}

@MainActor
struct LiveCursorM1Tests {

    @Test func earlyDeactivationFollowedByPositiveMarkStaysLive() async {
        let core = InputMethodHelperCore()
        let controller = DummyController()
        let id = ObjectIdentifier(controller)
        let client = FakeMarkedClient(bundle: "test")
        _ = core.begin(takeID: "t", bundle: "test", after: 10)
        _ = core.activated(controller: id, client: client, at: 11)
        #expect(core.deactivated(controller: id) == .none)
        let link = waitingForProof()
        link.updateText("draft")
        let reply = core.mark(takeID: "t", text: "draft")
        #expect(reply.markedLength == 5)
        link.receive(.init(.marked, take: "t", seq: 1, ok: reply.ok, markedLength: reply.markedLength))
        try? await Task.sleep(for: .milliseconds(155))
        #expect(link.metrics.phase == .showing && link.metrics.ackCount == 1)
        #expect(core.deactivated(controller: id) == .interrupted(takeID: "t", reason: "deactivated"))
        #expect(client.currentMarked.isEmpty)
        link.endTake(clearMarked: true)
    }

    @Test func unconfirmedClientIsClearedAndDroppedOnlyOnRetry() {
        let core = InputMethodHelperCore()
        let controller = DummyController()
        let client = FakeMarkedClient(bundle: "test")
        client.reportsEmpty = true
        _ = core.begin(takeID: "t", bundle: "test", after: 10)
        _ = core.activated(controller: ObjectIdentifier(controller), client: client, at: 11)
        #expect(core.mark(takeID: "t", text: "draft").markedLength == 0)
        #expect(core.deactivated(controller: ObjectIdentifier(controller)) == .none)
        #expect(core.mark(takeID: "t", text: "later").ok)
        #expect(core.rebind(takeID: "t", after: 12) == .none)
        #expect(client.currentMarked.isEmpty)
        #expect(!core.mark(takeID: "t", text: "later").ok)
    }

    private func waitingForProof() -> InputMethodLink {
        let link = InputMethodLink()
        link.hooks.guardActive = { true }
        link.hooks.isEnabled = { true }
        link.hooks.currentSourceID = { "com.apple.keylayout.ABC" }
        link.hooks.selectOurSource = { true }
        link.hooks.restoreKeyboard = { _ in true }
        link.hooks.saveRestoreSource = { _ in }
        link.hooks.clearRestoreSource = {}
        link.hooks.launchHelper = {}
        link.hooks.attachTimeout = .milliseconds(90)
        link.sendOverride = { _ in true }
        _ = link.beginTake(takeID: "t", liveEnabled: true, allowed: true, targetBundleID: "test")
        link.receive(.init(.attached, take: "t", bundle: "test"))
        return link
    }

    @Test(arguments: [false, true]) func twoZeroRepliesOrSilenceRetryThenFallBackAtOriginalDeadline(silent: Bool) async {
        let link = waitingForProof()
        var marks = 0
        var bounces = 0
        link.hooks.firstBounceDelay = .milliseconds(5)
        link.hooks.bounceGap = .milliseconds(5)
        link.hooks.currentSourceID = { InputMethodWire.sourceID }
        link.hooks.selectSource = { _ in true }
        link.hooks.selectOurSource = { bounces += 1; return true }
        link.sendOverride = { msg in
            if msg.kind == .mark { marks += 1 }
            return true
        }
        link.hooks.ackTimeout = .milliseconds(12)
        for i in 1...2 {
            link.updateText("harbor")
            if !silent { link.receive(.init(.marked, take: "t", seq: i, ok: true, markedLength: 0)) }
        }
        try? await Task.sleep(for: .milliseconds(45))
        #expect(bounces == 1)
        link.updateText("later")
        #expect(marks == 2)
        try? await Task.sleep(for: .milliseconds(65))
        #expect(link.metrics.phase == .stopped)
        #expect(link.metrics.interruptedReason == "unconfirmedMark")
        link.endTake(clearMarked: true)
    }

    @Test func replacementBindingCanProveThePendingDraftBeforeTheDeadline() async {
        let link = waitingForProof()
        var sent = [Int]()
        link.sendOverride = { msg in
            if msg.kind == .mark, let seq = msg.seq { sent.append(seq) }
            return true
        }
        link.updateText("harbor")
        link.receive(.init(.marked, take: "t", seq: 1, ok: true, markedLength: 0))
        link.updateText("harbor")
        link.receive(.init(.marked, take: "t", seq: 2, ok: true, markedLength: 0))
        link.receive(.init(.attached, take: "t", bundle: "test"))
        #expect(sent == [1, 2, 3])
        link.receive(.init(.marked, take: "t", seq: 3, ok: true, markedLength: 6))
        try? await Task.sleep(for: .milliseconds(155))
        #expect(link.metrics.phase == .showing && link.metrics.ackCount == 1)
        link.endTake(clearMarked: true)
    }

    @Test func aDuplicateOrAnEmptyDraftCannotTripTwoMisses() {
        let link = waitingForProof()
        link.updateText("harbor")
        for _ in 0..<2 { link.receive(.init(.marked, take: "t", seq: 1, ok: true, markedLength: 0)) }
        link.updateText("")
        link.receive(.init(.marked, take: "t", seq: 2, ok: true, markedLength: 0))
        #expect(link.metrics.phase == .showing && link.metrics.ackCount == 0)
        link.endTake(clearMarked: true)
    }

    @Test func onlyFixedReasonsAndTheFirstConfirmedLengthReachTheLog() {
        let link = waitingForProof()
        ReasonLog.note("live cursor diagnostic test")
        for i in 1...2 {
            link.updateText("fictional draft")
            link.receive(.init(.marked, take: "t", seq: i, ok: true, markedLength: 15))
        }
        link.receive(.init(.interrupted, take: "t", reason: "fictional helper data"))
        let lines = ReasonLog.recent.suffix(3)
        #expect(Array(lines) == ["live cursor diagnostic test", "live-cursor: seen in target length=15",
                                 "live-cursor: preview reason=other"])
        link.endTake(clearMarked: true)
    }

    @Test(arguments: [false, true]) func firstWordsCanArriveAfterTheAttachDeadline(empty: Bool) async {
        let link = waitingForProof()
        var backups = [String]()
        link.onFallbackToPreview = { backups.append($0) }
        try? await Task.sleep(for: .milliseconds(155))
        #expect(backups.isEmpty && link.metrics.attached)
        link.updateText("harbor")
        link.receive(.init(.marked, take: "t", seq: 1, ok: true, markedLength: empty ? 0 : 6))
        #expect(backups.isEmpty)
        if empty {
            link.updateText("harbor lights")
            link.receive(.init(.marked, take: "t", seq: 2, ok: true, markedLength: 0))
            #expect(backups == ["harbor lights"] && link.metrics.phase == .stopped)
        } else {
            #expect(link.metrics.ackCount == 1 && link.metrics.phase == .showing)
        }
        link.endTake(clearMarked: true)
    }

    @Test func loneWordWithZeroLengthGetsASecondCheck() async {
        let link = waitingForProof()
        link.hooks.ackTimeout = .milliseconds(30)
        try? await Task.sleep(for: .milliseconds(155))
        var marks = 0
        link.sendOverride = { message in
            if message.kind == .mark {
                marks += 1
                link.receive(.init(.marked, take: "t", seq: message.seq, ok: true, markedLength: 0))
            }
            return true
        }
        link.updateText("harbor")
        try? await Task.sleep(for: .milliseconds(75))
        #expect(marks == 2 && link.metrics.interruptedReason == "emptyMark")
        link.sendOverride = nil
        link.endTake(clearMarked: true)
    }

    @Test func positiveReplyCanCrossTheAttachDeadline() async {
        let link = waitingForProof()
        link.updateText("harbor")
        try? await Task.sleep(for: .milliseconds(155))
        link.receive(.init(.marked, take: "t", seq: 1, ok: true, markedLength: 6))
        #expect(link.metrics.ackCount == 1 && link.metrics.phase == .showing)
        link.receive(.init(.interrupted, take: "t", reason: "bindingLost"))
        #expect(ReasonLog.recent.last == "live-cursor: preview reason=bindingLost")
        link.endTake(clearMarked: true)
    }

    @Test func lateUnansweredMarkFallsBackOnItsOwnTimer() async {
        let link = waitingForProof()
        link.hooks.ackTimeout = .milliseconds(30)
        try? await Task.sleep(for: .milliseconds(155))
        link.updateText("harbor")
        #expect(link.metrics.phase == .showing)
        try? await Task.sleep(for: .milliseconds(75))
        #expect(link.metrics.phase == .stopped && link.metrics.interruptedReason == "ackTimeout")
        link.endTake(clearMarked: true)
    }

    @Test func twoEmptyMarksFallBackStraightAwayButAPositiveMarkResetsTheCount() {
        let link = waitingForProof()
        var backups = [String]()
        link.onFallbackToPreview = { backups.append($0) }
        for (i, length) in [0, 5, 0, 0].enumerated() {
            link.updateText("draft")
            link.receive(.init(.marked, take: "t", seq: i+1, ok: true, markedLength: length))
            #expect(backups.count == (i == 3 ? 1 : 0))
        }
        #expect(link.metrics.ackCount == 1)
        #expect(backups == ["draft"])
        link.endTake(clearMarked: true)
    }

    @Test func capsuleCornersHaveBackingAndRoutedPressWinsOverOldBounds() throws {
        let panel = HUDPanel(model: HUDModel())
        panel.setFrame(NSRect(x: 280, y: 250, width: 70, height: 22), display: true)
        panel.orderFrontRegardless()
        defer { panel.orderOut(nil) }
        #expect(!panel.ignoresMouseEvents && panel.backgroundColor.alphaComponent > 0)
        let input = PersonInput(isTrusted: { true })
        input.refreshOwnWindowRectsOnMain()
        input.isLiveWordsShowing = { true }
        var clears = 0
        input.beforeUserInput = { _, _ in clears += 1 }
        // A mouse-down routed to the resized panel before its resize notification.
        let point = CGPoint(x: panel.frame.maxX + 1, y: try #require(NSScreen.screens.first).frame.height - panel.frame.midY)
        let click = try #require(CGEvent(mouseEventSource: nil, mouseType: .leftMouseDown,
                                        mouseCursorPosition: point, mouseButton: .left))
        click.setIntegerValueField(.mouseEventWindowUnderMousePointerThatCanHandleThisEvent, value: Int64(panel.windowNumber))
        input.handleTapEvent(.leftMouseDown, click)
        #expect(clears == 0)
    }

    @Test func longDraftKeepsMarkingAndFallsBackWithTheWholeTake() {
        let link = InputMethodLink()
        link.hooks.guardActive = { true }
        link.hooks.isEnabled = { true }
        link.hooks.currentSourceID = { "com.apple.keylayout.ABC" }
        link.hooks.selectOurSource = { true }
        link.hooks.restoreKeyboard = { _ in true }
        link.hooks.saveRestoreSource = { _ in }
        link.hooks.clearRestoreSource = {}
        link.hooks.launchHelper = {}
        var marks = [String]()
        link.sendOverride = { message in
            if message.kind == .mark { marks.append(message.text ?? "") }
            return true
        }
        var preview = ""
        link.onFallbackToPreview = { preview = $0 }
        _ = link.beginTake(takeID: "long", liveEnabled: true, allowed: true, targetBundleID: "test")
        let full = String(repeating: "x", count: 20_000)
        link.updateText(full)
        link.receive(.init(.attached, take: "long", bundle: "test"))
        link.updateText(full + " end")
        #expect(marks.count == 2)
        #expect(marks.allSatisfy { $0.utf8.count <= 3500 && $0.hasPrefix("… ") })
        #expect(marks.last?.hasSuffix(" end") == true)
        #expect(preview.isEmpty)
        link.userInputObserved(kind: "click", keyCode: nil, activationKey: .rightCommand)
        #expect(preview == full + " end")
        link.endTake(clearMarked: true)
    }

    @Test func passiveGuardUsesPreviewAndLossClears() async {
        let watch = PersonInput(isTrusted: { true })
        var launches = 0
        watch.healthForTesting = { true }
        watch.launcherForTesting = { launches += 1; $0.markRunningForTesting(active: launches > 1) }
        let link = InputMethodLink()
        link.hooks.guardActive = { watch.guardsLiveWords }
        link.hooks.isEnabled = { true }
        link.hooks.currentSourceID = { "com.apple.keylayout.ABC" }
        link.hooks.selectOurSource = { true }
        link.hooks.restoreKeyboard = { _ in true }
        link.hooks.saveRestoreSource = { _ in }
        link.hooks.clearRestoreSource = {}
        link.hooks.launchHelper = {}
        var marks = 0, clears = 0
        link.sendOverride = { message in
            if message.kind == .mark { marks += 1 }
            if message.kind == .clear { clears += 1 }
            return true
        }
        watch.start()
        #expect(watch.watching && !watch.guardsLiveWords)
        #expect(link.beginTake(takeID: "1", liveEnabled: true, allowed: true, targetBundleID: "test"))
        link.updateText("draft")
        #expect(marks == 0)
        link.endTake(clearMarked: true)
        watch.start()
        #expect(!link.beginTake(takeID: "2", liveEnabled: true, allowed: true, targetBundleID: "test"))
        link.receive(.init(.attached, take: "2", bundle: "test"))
        link.updateText("draft")
        #expect(marks == 1)
        watch.stop()
        try? await Task.sleep(for: .milliseconds(120))
        #expect(clears == 1)
        link.updateText("later")
        #expect(marks == 1)
        link.endTake(clearMarked: true)
    }

    // MARK: 1. Portable L3-L6 state machine table (shared/live-cursor/state-table.json)

    @Test func sharedStateTablePassesEveryRow() throws {
        let bundle = Bundle(for: LiveCursorM1BundleToken.self)
        let url = try #require(bundle.url(forResource: "state-table", withExtension: "json"),
                               "shared/live-cursor/state-table.json must be in PFlowTests resources")
        let table = try JSONDecoder().decode(StateTableFile.self, from: Data(contentsOf: url))
        #expect(table.schema == 1)
        #expect(table.constants.all.ackTimeoutMs == LiveCursorState.ackTimeoutMs)
        #expect(table.constants.all.clearTimeoutMs == LiveCursorState.clearTimeoutMs)
        #expect(table.constants.all.l5ClearHoldMs == LiveCursorState.l5ClearHoldMs)
        #expect(table.constants.all.maxBytes == LiveCursorState.maxBytes)
        #expect(table.constants.mac.attachTimeoutMs == LiveCursorState.attachTimeoutMs)
        #expect(table.constants.mac.maxAttachBounces == LiveCursorState.maxAttachBounces)
        let required = Set([
            "live_off_ignores_updates_and_delivers",
            "l2_disallowed_starts_in_backup_preview",
            "happy_path_attach_mark_ack_clear_deliver",
            "early_update_before_attach_marks_upon_attach",
            "attach_timeout_1800ms_restores_and_falls_back_to_preview",
            "release_before_any_mark_restores_without_clear_wait",
            "release_while_waiting_attach_restores_and_delivers",
            "clear_timeout_500ms_with_open_composition_refuses_composing",
            "helper_dies_during_release_clear_wait_refuses_composing",
            "ack_timeout_unconfirmed_waits_for_clear_and_refuses_if_clear_times_out",
            "ack_timeout_confirmed_clear_before_release_delivers",
            "ack_timeout_confirmed_during_release_clear_wait_delivers",
            "ack_timeout_after_ack_is_ignored",
            "user_key_or_click_mid_take_clears_stops_and_switches_to_preview",
            "app_ended_composition_mid_take_clears_stops_and_switches_to_preview",
            "focus_changed_mid_take_clears_stops_and_switches_to_preview",
            "helper_died_after_mark_switches_to_preview_and_refuses_composing_on_release",
            "helper_died_while_armed_before_mark_delivers_on_release",
            "helper_died_attached_before_any_mark_delivers_on_release",
            "long_updates_keep_marking_then_clear_and_deliver",
            "cancel_while_showing_marked_clears_restores_cancels",
            "cancel_while_waiting_attach_restores_and_cancels",
            "cancel_after_stopped_only_cancels_take",
            "stopped_is_sticky_against_late_attach_and_ack",
            "events_during_release_clear_wait_are_ignored_until_clear_confirmed",
            "cancel_during_release_clear_wait_clears_restores_cancels",
            "long_update_before_attach_marks_then_cancels",
            "second_key_down_resets_previous_take_state",
            "l5_tap_clear_leftover_reports_leftover_and_delivers",
            "l5_tap_clear_unconfirmed_rechecks_at_release_and_delivers_when_cleared",
            "l5_tap_clear_unconfirmed_rechecks_at_release_and_delivers_with_leftover_when_app_kept",
            "l5_tap_clear_unconfirmed_rechecks_at_release_and_refuses_6_on_timeout",
            "l5_tap_clear_unconfirmed_helper_dies_before_release_refuses_6",
            "ordinary_release_app_kept_words_delivers_with_leftover",
            "late_clear_leftover_before_release_records_leftover_and_delivers",
        ])
        #expect(required.isSubset(of: Set(table.cases.map(\.name))))

        #expect(table.tailVectors.count >= 12)
        for v in table.tailVectors {
            let full = String(repeating: "x", count: v.prefixBytes) + v.middle + String(repeating: "y", count: v.suffixBytes)
            let draft = LiveCursorState.shown(full, prevCut: v.prevCut)
            #expect(full.utf8.count == v.fullBytes)
            #expect(draft.cut == v.expectedCut, "\(v.name)")
            #expect(draft.text.utf8.count == v.shownBytes && v.shownBytes <= LiveCursorState.maxBytes)
            let suffix = String(decoding: full.utf8.dropFirst(v.expectedCut), as: UTF8.self)
            #expect(draft.text == (v.expectedCut == 0 ? "" : "… ") + suffix)
        }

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
                case "userKeyOrClickLeftover": event = .userKeyOrClickLeftover
                case "userKeyOrClickUnconfirmed": event = .userKeyOrClickUnconfirmed
                case "helperDied": event = .helperDied
                case "releaseReady": event = .releaseReady
                case "clearConfirmed": event = .clearConfirmed
                case "clearLeftover": event = .clearLeftover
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
            let stickyCore = InputMethodHelperCore()
            _ = stickyCore.begin(takeID: "t6-sticky", bundle: "com.apple.Notes", after: 61.0)
            let sticky = FakeMarkedClient(bundle: "com.apple.Notes")
            sticky.stickMarkedOnClear = true
            let cid = ObjectIdentifier(DummyController())
            _ = stickyCore.activated(controller: cid, client: sticky, at: 61.02)
            _ = stickyCore.mark(takeID: "t6-sticky", text: "Sticky words")
            let res = stickyCore.clear(takeID: "t6-sticky")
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

            link.hooks.guardActive = { true }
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

            link.hooks.guardActive = { true }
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

            link.hooks.guardActive = { true }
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

            link.hooks.guardActive = { true }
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

        link.hooks.guardActive = { true }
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
        let note = SwitchText.live.line
        #expect(note.contains("at the cursor"))
        #expect(note.contains("a small preview"))
    }

    // MARK: 9. Dead or stalled helper after mark refuses with Refusal 6 (.composing)

    @Test func deadOrStalledHelperAfterMarkRefusesWithComposing() async throws {
        // Helper dies mid-take after showing marked text -> Refusal 6, 0 pastes.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var pasteCount = 0
            link.hooks.guardActive = { true }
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
            link.hooks.guardActive = { true }
            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.ackTimeout = .milliseconds(50)
            link.hooks.attachTimeout = .milliseconds(70)
            link.hooks.maxAttachBounces = 0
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
            link.hooks.guardActive = { true }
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
                        link?.signalTapClearIfWaiting(takeID: msg.take, outcome: .cleared)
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
            link.hooks.guardActive = { true }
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
                        link?.signalTapClearIfWaiting(takeID: msg.take, outcome: .appKept(markedLength: 5))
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
        // Requirement string rules (fictional team ID only; never embed a real team ID in tests).
        let fakeTeam = "TESTTEAM01"
        let relTeamStr = InputMethodWire.serverRequirementString(
            isRelease: true, appIdentifier: "com.pesh.pflow", developerTeam: fakeTeam, selfLeafCertSHA1: nil
        )
        #expect(relTeamStr?.contains("identifier \"com.pesh.pflow\"") == true)
        #expect(relTeamStr?.contains("subject.OU] = \"\(fakeTeam)\"") == true)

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
            isRelease: true, appIdentifier: InputMethodWire.releaseAppIdentifier, developerTeam: fakeTeam, selfLeafCertSHA1: nil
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

    // MARK: 13. No mark after clear on either client or helper (Finding 1)

    @Test func markAfterClearIsBlockedOnBothClientAndHelper() async throws {
        // Helper side: once clear(takeID:) runs, any subsequent mark for that take is ignored
        // (and stale/duplicate seq is ignored too), while clear(takeID:) stays re-callable.
        do {
            let core = InputMethodHelperCore()
            let controller = DummyController()
            let cid = ObjectIdentifier(controller)
            let client = FakeMarkedClient(bundle: "com.google.Chrome")
            _ = core.begin(takeID: "t-race", bundle: "com.google.Chrome", after: 100)
            _ = core.activated(controller: cid, client: client, at: 100.01)
            #expect(core.mark(takeID: "t-race", text: "First words", seq: 1).ok)
            // Stale seq is rejected.
            #expect(!core.mark(takeID: "t-race", text: "Stale words", seq: 1).ok)
            #expect(core.mark(takeID: "t-race", text: "Second words", seq: 2).ok)
            #expect(core.clear(takeID: "t-race").ok)
            #expect(client.currentMarked.isEmpty)
            // Mark arriving after clear MUST be ignored and never touch client.setMarked.
            let late = core.mark(takeID: "t-race", text: "Late in-flight words", seq: 3)
            #expect(!late.ok && late.markedLength == 0)
            #expect(client.currentMarked.isEmpty)
            #expect(client.markedHistory == ["First words", "Second words", ""])
            // Release re-check clear remains callable and confirms cleared.
            #expect(core.clear(takeID: "t-race").ok)
        }

        // Client side: while clearBeforeUserInputSync is waiting on the tap thread (before
        // finishTapUserInput runs on MainActor), updateText() MUST NOT emit another `.mark`.
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var fallbackTexts: [String] = []
            let sentLock = NSLock()
            var sentKinds: [InputMethodWire.Message.Kind] = []
            let clearSent = DispatchSemaphore(value: 0)

            link.hooks.guardActive = { true }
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
                sentLock.withLock { sentKinds.append(msg.kind) }
                if msg.kind == .clear {
                    clearSent.signal()
                    DispatchQueue.global().asyncAfter(deadline: .now() + .milliseconds(40)) {
                        link?.signalTapClearIfWaiting(takeID: msg.take, outcome: .cleared)
                    }
                }
                return true
            }

            _ = link.beginTake(takeID: "t-inflight", liveEnabled: true, allowed: true, targetBundleID: "com.google.Chrome")
            link.receive(.init(.attached, take: "t-inflight", bundle: "com.google.Chrome"))
            link.updateText("First phrase")
            #expect(link.isShowingMarkedForTap)

            // Start tap clear on background thread; wait until `.clear` has been claimed & sent.
            let tapFinished: Task<Void, Never> = Task.detached {
                _ = link.clearBeforeUserInputSync(kind: "click", keyCode: nil)
            }
            let sentOK = await Task.detached { clearSent.wait(timeout: .now() + .seconds(1)) == .success }.value
            #expect(sentOK)

            // MainActor update arrives WHILE `.clear` is in flight!
            link.updateText("In-flight update that must not re-mark")
            await tapFinished.value
            try await Task.sleep(for: .milliseconds(30))

            let kinds = sentLock.withLock { sentKinds }
            let clearIndex = try #require(kinds.firstIndex(of: .clear))
            let marksAfterClear = kinds[(clearIndex + 1)...].filter { $0 == .mark }
            #expect(marksAfterClear.isEmpty, "no .mark may ever be sent after .clear is requested")
            #expect(fallbackTexts.contains("In-flight update that must not re-mark"))
            #expect(!link.isShowingMarkedForTap)
            link.endTake(clearMarked: false)
        }
    }

    // MARK: 14. Unconfirmed tap clear re-checks at release (Finding 3)

    @Test func unconfirmedTapClearRechecksAtReleaseWithUnifiedRule() async throws {
        enum ReleaseReply { case cleared, appKept, noAnswer }

        func runCase(_ reply: ReleaseReply) async throws -> (InjectionOutcome, Int, Int) {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var pasteCount = 0
            let clearCalls = NSLock()
            var clearCount = 0

            link.hooks.guardActive = { true }
            link.hooks.isEnabled = { true }
            link.hooks.currentSourceID = { currentSource }
            link.hooks.selectOurSource = { currentSource = InputMethodWire.sourceID; return true }
            link.hooks.restoreKeyboard = { pref in currentSource = pref ?? "com.apple.keylayout.ABC"; return true }
            link.hooks.saveRestoreSource = { _ in }
            link.hooks.clearRestoreSource = {}
            link.hooks.launchHelper = {}
            link.hooks.tapClearTimeoutMs = 30
            link.hooks.clearTimeout = .milliseconds(80)
            link.hooks.watchdogDelay = .seconds(60)
            link.sendOverride = { [weak link] msg in
                if msg.kind == .mark {
                    DispatchQueue.main.async {
                        link?.receive(.init(.marked, take: msg.take, seq: msg.seq, ok: true, markedLength: msg.text?.count ?? 0))
                    }
                } else if msg.kind == .clear {
                    let n = clearCalls.withLock { clearCount += 1; return clearCount }
                    if n == 1 {
                        // First clear (from L5 tap) gets NO answer within 30 ms.
                        return true
                    }
                    // Second clear (re-check at release) answers per test case.
                    switch reply {
                    case .cleared:
                        DispatchQueue.main.async {
                            link?.receive(.init(.cleared, take: msg.take, ok: true, markedLength: 0))
                        }
                    case .appKept:
                        DispatchQueue.main.async {
                            link?.receive(.init(.cleared, take: msg.take, ok: false, markedLength: 6))
                        }
                    case .noAnswer:
                        break
                    }
                }
                return true
            }

            let board = NSPasteboard(name: .init("pflow.m1.unconf.\(UUID())"))
            defer { board.releaseGlobally() }
            _ = PasteboardSnapshot.writeText("prior copy", to: board)
            let injector = TextInjector(pasteboard: board, spacing: CaretSpacing())
            injector.keysHeld = { false }
            injector.sendPaste = { pasteCount += 1; return true }
            injector.pasteFactsProvider = { keys, clip in
                DeliveryFacts(keyDownApp: 1, frontApp: 1, keysStillHeld: keys, clipboardUnavailable: clip)
            }

            _ = link.beginTake(takeID: "t-unconf", liveEnabled: true, allowed: true, targetBundleID: "com.google.Chrome")
            link.receive(.init(.attached, take: "t-unconf", bundle: "com.google.Chrome"))
            link.updateText("Unconfirmed tap")
            try await Task.sleep(for: .milliseconds(20))

            let confirmed = await withCheckedContinuation { cont in
                DispatchQueue.global().async {
                    cont.resume(returning: link.clearBeforeUserInputSync(kind: "click", keyCode: nil))
                }
            }
            #expect(!confirmed)
            try await Task.sleep(for: .milliseconds(25))
            #expect(link.metrics.leftoverCount == 0, "no answer at tap must NOT log leftover before release re-check")

            let outcome = await injector.deliver("Unconfirmed tap.", formatted: nil) {
                await link.prepareForDelivery()
            }
            #expect(clearCalls.withLock { clearCount } == 2, "release must ask helper again after unconfirmed tap clear")
            return (outcome, pasteCount, link.metrics.leftoverCount)
        }

        // A: release re-check answers cleared -> 1 paste, 0 leftovers.
        let (outA, pastesA, leftA) = try await runCase(.cleared)
        #expect(outA == .pasted && pastesA == 1 && leftA == 0)

        // B: release re-check answers app kept words -> 1 paste, leftover=1.
        let (outB, pastesB, leftB) = try await runCase(.appKept)
        #expect(outB == .pasted && pastesB == 1 && leftB == 1)

        // C: release re-check gets no answer -> Refusal 6 (.composing), 0 pastes.
        let (outC, pastesC, leftC) = try await runCase(.noAnswer)
        guard case .refused(let decC) = outC else {
            Issue.record("Expected Refusal 6 (.composing), got \(outC)")
            return
        }
        #expect(decC.refusal == .composing && pastesC == 0 && leftC == 0)

        // D: ordinary release (no prior click/key) where the helper reports the app kept the words ->
        // one paste + leftover=1, matching Windows (no Refusal 6 card).
        do {
            let link = InputMethodLink()
            var currentSource = "com.apple.keylayout.US"
            var pasteCount = 0
            link.hooks.guardActive = { true }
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
                        link?.receive(.init(.cleared, take: msg.take, ok: false, markedLength: 8))
                    }
                }
                return true
            }
            let board = NSPasteboard(name: .init("pflow.m1.ordleft.\(UUID())"))
            defer { board.releaseGlobally() }
            _ = PasteboardSnapshot.writeText("prior copy", to: board)
            let injector = TextInjector(pasteboard: board, spacing: CaretSpacing())
            injector.keysHeld = { false }
            injector.sendPaste = { pasteCount += 1; return true }
            injector.pasteFactsProvider = { keys, clip in
                DeliveryFacts(keyDownApp: 1, frontApp: 1, keysStillHeld: keys, clipboardUnavailable: clip)
            }
            _ = link.beginTake(takeID: "t-ordleft", liveEnabled: true, allowed: true, targetBundleID: "com.google.Chrome")
            link.receive(.init(.attached, take: "t-ordleft", bundle: "com.google.Chrome"))
            link.updateText("Sticky ordinary release")
            try await Task.sleep(for: .milliseconds(25))
            let outcome = await injector.deliver("Sticky ordinary release.", formatted: nil) {
                await link.prepareForDelivery()
            }
            #expect(outcome == .pasted)
            #expect(pasteCount == 1)
            #expect(link.metrics.leftoverCount == 1)
            #expect(currentSource == "com.apple.keylayout.US")
        }
    }

    // MARK: 15. PersonInput real handleTapEvent holds ONLY when live words are showing (Finding 2 / R2 Finding 3)

    @Test func personInputDoesNotHoldOrBlockOnMainWhenNotShowingLiveWords() async throws {
        let input = PersonInput(isTrusted: { true })
        let preClearCount = NSLock()
        var preClears = 0
        input.isLiveWordsShowing = { false }
        input.beforeUserInput = { _, _ in
            preClearCount.withLock { preClears += 1 }
        }
        let clickOutside = try #require(CGEvent(
            mouseEventSource: nil, mouseType: .leftMouseDown,
            mouseCursorPosition: CGPoint(x: 200, y: 200), mouseButton: .left
        ))
        let keyEvent = try #require(CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: true))

        // While live words are NOT showing, handleTapEvent on a background thread must never invoke
        // beforeUserInput and must complete even while the main thread is blocked (no DispatchQueue.main.sync).
        let tapDone = DispatchSemaphore(value: 0)
        DispatchQueue.global(qos: .userInteractive).async {
            input.handleTapEvent(.leftMouseDown, clickOutside)
            input.handleTapEvent(.keyDown, keyEvent)
            tapDone.signal()
        }
        // Block the main thread (we are @MainActor) waiting for the background handleTapEvent to finish.
        #expect(tapDone.wait(timeout: .now() + .seconds(2)) == .success, "idle handleTapEvent blocked on main thread")
        #expect(preClearCount.withLock { preClears } == 0, "idle handleTapEvent must not invoke beforeUserInput")

        input.isLiveWordsShowing = { true }
        input.handleTapEvent(.leftMouseDown, clickOutside)
        input.handleTapEvent(.keyDown, keyEvent)
        #expect(preClearCount.withLock { preClears } == 2)
    }

    // MARK: 16. Question A: HUD card hide must not leave a stale own-window rect in PersonInput cache

    @Test func settingsBehindEditorDoesNotSwallowTheEditorsClick() throws {
        let input = PersonInput(isTrusted: { true })
        let settings = NSWindow(contentRect: NSRect(x: 100, y: 160, width: 300, height: 240),
                                styleMask: [.titled], backing: .buffered, defer: false)
        let editor = NSWindow(contentRect: settings.frame, styleMask: [.titled], backing: .buffered, defer: false)
        settings.orderFrontRegardless()
        editor.orderFrontRegardless()
        defer { editor.orderOut(nil); settings.orderOut(nil) }
        input.refreshOwnWindowRectsOnMain()
        var clears = 0
        input.isLiveWordsShowing = { true }
        input.beforeUserInput = { _, _ in clears += 1 }
        let height = try #require(NSScreen.screens.first).frame.height
        let point = CGPoint(x: settings.frame.midX, y: height - settings.frame.midY)
        let click = try #require(CGEvent(mouseEventSource: nil, mouseType: .leftMouseDown,
                                        mouseCursorPosition: point, mouseButton: .left))
        click.setIntegerValueField(.mouseEventWindowUnderMousePointerThatCanHandleThisEvent, value: Int64(editor.windowNumber))
        input.handleTapEvent(.leftMouseDown, click)
        #expect(clears == 1)
    }

    @Test func capsuleClickIsClassifiedAtMouseDownEvenIfPanelMoves() async throws {
        let input = PersonInput(isTrusted: { true })
        input.isLiveWordsShowing = { true }
        let panel = HUDPanel(model: HUDModel())
        panel.setFrame(NSRect(x: 280, y: 250, width: 70, height: 22), display: true)
        panel.orderFrontRegardless()
        defer { panel.orderOut(nil) }
        try await Task.sleep(for: .milliseconds(80))
        input.refreshOwnWindowRectsOnMain()
        let center = CGPoint(x: panel.frame.midX, y: try #require(NSScreen.screens.first).frame.height - panel.frame.midY)
        var interruptions = 0
        input.beforeUserInput = { _, _ in interruptions += 1 }
        input.onUserInput = { _, _ in interruptions += 1 }
        for button: CGMouseButton in [.left, .right] {
            let kind: CGEventType = button == .left ? .leftMouseDown : .rightMouseDown
            let event = try #require(CGEvent(mouseEventSource: nil, mouseType: kind,
                                             mouseCursorPosition: center, mouseButton: button))
            event.setIntegerValueField(.mouseEventWindowUnderMousePointerThatCanHandleThisEvent, value: Int64(panel.windowNumber))
            input.handleTapEvent(kind, event)
        }
        panel.orderOut(nil)
        try await Task.sleep(for: .milliseconds(150))
        #expect(interruptions == 0)
    }

    @Test func hiddenHudCardSpotDoesNotStayStaleInOwnWindowCache() async throws {
        guard let primaryHeight = (NSScreen.screens.first(where: { $0.frame.origin == .zero }) ?? NSScreen.main)?.frame.height else {
            return
        }
        let defaultsName = "pflow.test.hudcache.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: defaultsName)!
        defer { defaults.removePersistentDomain(forName: defaultsName) }

        let input = PersonInput(isTrusted: { true })
        let preClearCount = NSLock()
        var preClears = 0
        input.isLiveWordsShowing = { true }
        input.beforeUserInput = { _, _ in
            preClearCount.withLock { preClears += 1 }
        }

        let panel = HUDPanel(model: HUDModel(), defaults: defaults)
        panel.setFrame(NSRect(x: 180, y: 220, width: 220, height: 64), display: true)
        panel.orderFrontRegardless()
        try await Task.sleep(for: .milliseconds(80))

        // Screen point at the center of the shown HUD card (top-left CGEvent coordinates).
        let cardCenter = CGPoint(x: panel.frame.midX, y: primaryHeight - panel.frame.midY)
        let clickOnCard = try #require(CGEvent(
            mouseEventSource: nil, mouseType: .leftMouseDown,
            mouseCursorPosition: cardCenter, mouseButton: .left
        ))

        // Synthetic events bypass WindowServer annotation. Supply the routed ID explicitly.
        clickOnCard.setIntegerValueField(.mouseEventWindowUnderMousePointerThatCanHandleThisEvent, value: Int64(panel.windowNumber))
        input.handleTapEvent(.leftMouseDown, clickOnCard)
        #expect(preClearCount.withLock { preClears } == 0, "visible HUD card should be in own-window cache")

        let cover = NSWindow(contentRect: panel.frame, styleMask: [.borderless], backing: .buffered, defer: false)
        cover.level = .modalPanel
        // The cover was in front at mouse-down and is gone when the tap handles the event.
        clickOnCard.setIntegerValueField(.mouseEventWindowUnderMousePointerThatCanHandleThisEvent, value: Int64(cover.windowNumber))
        input.handleTapEvent(.leftMouseDown, clickOnCard)
        #expect(preClears == 1, "a covered card must not swallow an editor click")
        clickOnCard.setIntegerValueField(.mouseEventWindowUnderMousePointerThatCanHandleThisEvent, value: Int64(panel.windowNumber))

        // Hide the card (orderOut), then click the exact spot where the card used to be while live words show.
        panel.orderOut(nil)
        try await Task.sleep(for: .milliseconds(80))
        input.handleTapEvent(.leftMouseDown, clickOnCard)
        #expect(preClearCount.withLock { preClears } == 2, "hidden HUD card rect must not stay stale in cache")
    }
}
