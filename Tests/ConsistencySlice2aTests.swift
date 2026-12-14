import AppKit
import Carbon.HIToolbox
import Foundation
import SwiftUI
import Testing
@testable import PFlow

@MainActor
struct ConsistencySlice2aTests {
    // MARK: - Zero writes while talking & at most one paste per take

    @Test func zeroWritesWhileTalkingAndAtMostOnePastePerTake() async {
        for mode in LiveTextMode.allCases {
            let board = NSPasteboard(name: .init("pflow.2a.onepaste.\(UUID())"))
            defer { board.releaseGlobally() }
            _ = PasteboardSnapshot.writeText("prior clipboard", to: board)

            var pasteCalls = 0
            let hold = ClipboardHold(pasteboard: board, singleLineTimeout: 0.05, multiLineTimeout: 0.08, pollStep: 0.01)
            let injector = TextInjector(pasteboard: board, spacing: CaretSpacing(), clipboardHold: hold)
            injector.copyToClipboard = { false }
            injector.keysHeld = { false }
            injector.sendPaste = { pasteCalls += 1; return true }
            injector.pasteFactsProvider = { keys, clip in
                DeliveryFacts(keyDownApp: 100, frontApp: 100, keysStillHeld: keys, clipboardUnavailable: clip, fieldEditable: nil)
            }
            injector.caretReadProvider = { (nil, nil) }
            injector.currentFieldValueProvider = { nil }

            let session = FakeSession()
            session.textToReturn = "Harbor lights glow softly."
            let hud = FakeHUD()
            let history = FakeHistory()
            let coordinator = makeCoordinator(session: session, injector: injector, history: history, hud: hud, liveTextMode: { mode })

            await coordinator.toggle()
            for partial in ["Harbor", "Harbor lights", "Harbor lights glow"] {
                session.emit(partial)
                #expect(pasteCalls == 0, "zero writes to the app while talking (\(mode))")
            }
            #expect(hud.previews == [mode.showsPreview])
            #expect(hud.partials == (mode.showsPreview ? ["Harbor", "Harbor lights", "Harbor lights glow"] : []))

            await coordinator.finish()
            #expect(pasteCalls == 1, "exactly one paste per take, never retried")
            #expect(coordinator.lastOutcome == .pasted)
            #expect(history.saved == ["Harbor lights glow softly."])
            #expect(hud.offers.isEmpty, "no card after a sent paste")
            #expect(hud.hideDelays.last == 0)
        }
    }

    // MARK: - Paste-time decision table (refusals 1-7; unreadable/unknown = fine)

    @Test func decisionTableAllowsHealthyUnreadableAndSameWindowDifferentField() {
        let ok = DeliveryFacts(keyDownApp: 100, frontApp: 100, fieldEditable: true)
        #expect(Delivery.decide(ok).shouldSend)

        let unreadable = DeliveryFacts(keyDownApp: 100, frontApp: 100, windowChanged: false, fieldEditable: nil)
        #expect(Delivery.decide(unreadable).shouldSend, "unreadable field and missing window identity send")

        let changedFieldSameWindow = DeliveryFacts(keyDownApp: 100, frontApp: 100, windowChanged: false, fieldEditable: nil)
        #expect(Delivery.decide(changedFieldSameWindow).shouldSend, "different field or tab in same window sends")
    }

    @Test func focusRefusalNamesOnlyTheFailedComparisonsAndFrontKind() async {
        let board = NSPasteboard(name: .init("pflow.focus.\(UUID())"))
        defer { board.releaseGlobally() }
        let injector = TextInjector(pasteboard: board)
        injector.keysHeld = { false }
        injector.sendPaste = { Issue.record("must not paste"); return false }
        for (front, window, kind) in [(getpid(), false, "self"), (pid_t(101), true, "saved"), (pid_t(102), true, "other")] {
            injector.pasteFactsProvider = { _, _ in
                DeliveryFacts(keyDownApp: 101, frontApp: front, windowChanged: window)
            }
            let result = await injector.deliver("Harbor.")
            #expect(result.isRefused(.focusChanged))
            #expect(ReasonLog.recent.contains("focus: appChanged=\(front != 101) windowChanged=\(window) front=\(kind)"))
        }
    }

    @Test func decisionTableCoversEveryRefusal1To7() {
        let ok = DeliveryFacts(keyDownApp: 100, frontApp: 100, fieldEditable: true)

        // 1. Password & Secure Input
        var f = ok; f.password = true
        let r1 = Delivery.decide(f)
        #expect(!r1.shouldSend && r1.refusal == .password && r1.card == .copyOnly && !r1.putWordsOnClipboard)
        #expect(Delivery.shouldKeepOnRefusal(r1, keepClipboard: true) && !Delivery.shouldKeepOnRefusal(r1, keepClipboard: false))

        f = ok; f.secureInput = true
        let r1s = Delivery.decide(f)
        #expect(!r1s.shouldSend && r1s.refusal == .password && r1s.card == .copyOnly && !r1s.putWordsOnClipboard)

        // 2. Terminal & Remote
        f = ok; f.terminalOrRemote = .terminal
        let r2t = Delivery.decide(f)
        #expect(!r2t.shouldSend && r2t.refusal == .terminalOrRemote && r2t.card == .copyOnly && !r2t.putWordsOnClipboard)
        #expect(Delivery.shouldKeepOnRefusal(r2t, keepClipboard: true) && !Delivery.shouldKeepOnRefusal(r2t, keepClipboard: false))

        f = ok; f.terminalOrRemote = .remote
        let r2r = Delivery.decide(f)
        #expect(!r2r.shouldSend && r2r.refusal == .terminalOrRemote && r2r.card == .copyOnly && !r2r.putWordsOnClipboard)

        // 3. App or top-level window changed
        f = ok; f.frontApp = 200
        let r3a = Delivery.decide(f)
        #expect(!r3a.shouldSend && r3a.refusal == .focusChanged && r3a.card == .clipboardPaste && r3a.putWordsOnClipboard)

        f = ok; f.windowChanged = true
        let r3w = Delivery.decide(f)
        #expect(!r3w.shouldSend && r3w.refusal == .focusChanged && r3w.card == .clipboardPaste && r3w.putWordsOnClipboard)

        // 4. Keys blocked: Accessibility off, key still held past 2 s, synthetic paste failed
        f = ok; f.accessibilityOff = true
        let r4a = Delivery.decide(f)
        #expect(!r4a.shouldSend && r4a.refusal == .keysBlocked && r4a.card == .clipboardPaste && r4a.putWordsOnClipboard)

        f = ok; f.keysStillHeld = true
        let r4h = Delivery.decide(f)
        #expect(!r4h.shouldSend && r4h.refusal == .keysBlocked && r4h.card == .clipboardPaste && r4h.putWordsOnClipboard)

        let r4s = Delivery.sendFailed(clipboardAvailable: true)
        #expect(!r4s.shouldSend && r4s.refusal == .keysBlocked && r4s.card == .clipboardPaste && r4s.putWordsOnClipboard)

        // 5. Clipboard unavailable
        f = ok; f.clipboardUnavailable = true
        let r5 = Delivery.decide(f)
        #expect(!r5.shouldSend && r5.refusal == .clipboardUnavailable && r5.card == .copyOnly && !r5.putWordsOnClipboard)
        #expect(!Delivery.shouldKeepOnRefusal(r5, keepClipboard: true))

        // 6. Input method composing
        f = ok; f.composing = true
        let r6 = Delivery.decide(f)
        #expect(!r6.shouldSend && r6.refusal == .composing && r6.card == .clipboardPaste && r6.putWordsOnClipboard)

        // 7. Read-only/disabled or open menu
        f = ok; f.fieldEditable = false
        let r7ro = Delivery.decide(f)
        #expect(!r7ro.shouldSend && r7ro.refusal == .notEditable && r7ro.card == .clickAndPaste && r7ro.putWordsOnClipboard)

        f = ok; f.menuOpen = true
        let r7m = Delivery.decide(f)
        #expect(!r7m.shouldSend && r7m.refusal == .notEditable && r7m.card == .clickAndPaste && r7m.putWordsOnClipboard)

        // Focus change + unavailable clipboard leaves clipboard untouched.
        f = ok; f.frontApp = 200; f.clipboardUnavailable = true
        let combo = Delivery.decide(f)
        #expect(!combo.shouldSend && combo.card == .copyOnly && !combo.putWordsOnClipboard)
    }

    @Test func heldModifierWaitsThenRefusesAsKeysBlocked() async {
        let board = NSPasteboard(name: .init("pflow.2a.heldmod.\(UUID())"))
        defer { board.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("original", to: board)

        var pasteCalls = 0
        let injector = TextInjector(pasteboard: board, spacing: CaretSpacing())
        injector.keyWaitLimit = 0.06
        injector.keyPollInterval = .milliseconds(10)
        injector.keysHeld = { true }
        injector.sendPaste = { pasteCalls += 1; return true }
        injector.pasteFactsProvider = { keys, clip in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, keysStillHeld: keys, clipboardUnavailable: clip)
        }

        let outcome = await injector.deliver("Held modifier text.")
        #expect(pasteCalls == 0)
        #expect(outcome.isRefused(.keysBlocked))
        #expect(board.string(forType: .string) == "Held modifier text.", "refusal 4 puts unpadded words on clipboard")
    }

    @Test func cardNeverTakesFocusAndNeverRepeatsPasteHint() throws {
        let hud = HUDController(pasteboard: NSPasteboard(name: .init("pflow.2a.card.\(UUID())")))
        hud.show(device: nil, livePreview: true)
        let panel = try #require(hud.panelForTesting)
        #expect(!panel.canBecomeKey && !panel.canBecomeMain)
        #expect(panel.styleMask.contains(.nonactivatingPanel))

        hud.offerCopy("Fictional words")
        hud.model.onCopy?()
        #expect(hud.model.copied)
        #expect(!panel.isVisible, "card closes on Copy")

        for (status, card) in [
            (Delivery.focusChangedStatus, DeliveryCard.clipboardPaste),
            (Delivery.keysHeldStatus, DeliveryCard.clipboardPaste),
            (Delivery.keysBlockedStatus, DeliveryCard.clipboardPaste),
            (Delivery.composingStatus, DeliveryCard.clipboardPaste),
            (Delivery.menuOpenStatus, DeliveryCard.clickAndPaste),
            (Delivery.notEditableStatus, DeliveryCard.clickAndPaste),
        ] {
            let lines = Delivery.cardLines(status: status, card: card)
            #expect(!lines.reason.contains("Press ⌘V"), "reason strips duplicate hint: \(status)")
            #expect(lines.hint?.contains("⌘V") == true, "hint carries ⌘V once: \(status)")
        }
    }

    // MARK: - Put-back Step A (owned only, 2.0 s / 3.0 s unless seen, chained hold)

    @Test func putBackWaitsFullTimeoutUnlessSeenAndRespectsNewerCopy() async {
        #expect(ClipboardHold.waitDuration(for: "One line.") == 2.0)
        #expect(ClipboardHold.waitDuration(for: "Line one.\nLine two.") == 3.0)

        // PasteSeenSinceBefore requires non-nil pre-paste read, change, and strict tail occurrence increase.
        #expect(!ClipboardHold.pasteSeenSinceBefore(before: nil, after: "Thanks.", pasted: "Thanks."))
        #expect(!ClipboardHold.pasteSeenSinceBefore(before: "Thanks.", after: "Thanks.", pasted: "Thanks."))
        #expect(!ClipboardHold.pasteSeenSinceBefore(before: "Thanks.", after: "Thanks. ", pasted: "Thanks."))
        #expect(ClipboardHold.pasteSeenSinceBefore(before: "Thanks.", after: "Thanks. Thanks.", pasted: "Thanks."))
        #expect(ClipboardHold.pasteSeenSinceBefore(before: "", after: "Hello world.", pasted: "Hello world."))

        // 1. Waits full single-line timeout when unreadable, then restores saved clipboard.
        let board1 = NSPasteboard(name: .init("pflow.2a.pb1.\(UUID())"))
        defer { board1.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("user sentence before", to: board1)
        var slept1: TimeInterval = 0
        let hold1 = ClipboardHold(pasteboard: board1, singleLineTimeout: 2.0, multiLineTimeout: 3.0, pollStep: 0.5, sleep: { s in slept1 += s })
        let lease1 = hold1.acquire(keepCopy: false)
        let s1 = UUID().uuidString
        let item1 = TextInjector.pasteItem(text: "Dictated one.", formatted: nil, sessionID: s1, keepCopy: false)!
        let c1 = PasteboardSnapshot.write([item1], to: board1)!
        await withCheckedContinuation { done in
            hold1.schedulePutBack(saved: lease1?.saved, keepCopy: false, unpadded: "Dictated one.", unpaddedFormatted: nil,
                                  padded: "Dictated one.", changeCount: c1, sessionID: s1, beforeRead: nil, readField: { nil }) {
                done.resume()
            }
        }
        #expect(slept1 >= 2.0, "never restores before 2.0 s when not seen")
        #expect(board1.string(forType: .string) == "user sentence before")

        // 2. Restores early when seen in field.
        let board2 = NSPasteboard(name: .init("pflow.2a.pb2.\(UUID())"))
        defer { board2.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("user sentence two", to: board2)
        var slept2: TimeInterval = 0
        let hold2 = ClipboardHold(pasteboard: board2, singleLineTimeout: 2.0, multiLineTimeout: 3.0, pollStep: 0.25, sleep: { s in slept2 += s })
        let lease2 = hold2.acquire(keepCopy: false)
        let s2 = UUID().uuidString
        let item2 = TextInjector.pasteItem(text: "Seen text.", formatted: nil, sessionID: s2, keepCopy: false)!
        let c2 = PasteboardSnapshot.write([item2], to: board2)!
        await withCheckedContinuation { done in
            hold2.schedulePutBack(saved: lease2?.saved, keepCopy: false, unpadded: "Seen text.", unpaddedFormatted: nil,
                                  padded: "Seen text.", changeCount: c2, sessionID: s2, beforeRead: "Prefix",
                                  readField: { "Prefix Seen text." }) {
                done.resume()
            }
        }
        #expect(slept2 == 0, "seen in field allows early put-back")
        #expect(board2.string(forType: .string) == "user sentence two")

        // 3. External newer copy wins and is never overwritten.
        let board3 = NSPasteboard(name: .init("pflow.2a.pb3.\(UUID())"))
        defer { board3.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("old copy", to: board3)
        let hold3 = ClipboardHold(pasteboard: board3, singleLineTimeout: 2.0, multiLineTimeout: 3.0, pollStep: 0.5, sleep: { _ in
            _ = PasteboardSnapshot.writeText("user newer copy", to: board3)
        })
        let lease3 = hold3.acquire(keepCopy: false)
        let s3 = UUID().uuidString
        let item3 = TextInjector.pasteItem(text: "Dictated.", formatted: nil, sessionID: s3, keepCopy: false)!
        let c3 = PasteboardSnapshot.write([item3], to: board3)!
        await withCheckedContinuation { done in
            hold3.schedulePutBack(saved: lease3?.saved, keepCopy: false, unpadded: "Dictated.", unpaddedFormatted: nil,
                                  padded: "Dictated.", changeCount: c3, sessionID: s3, beforeRead: nil, readField: { nil }) {
                done.resume()
            }
        }
        #expect(board3.string(forType: .string) == "user newer copy", "user's newer copy wins")
    }

    #if DEBUG
    @Test func unpaddingKeptCopyReportsOwnershipCorrectly() throws {
        let board = NSPasteboard(name: .init("pflow.2a.kept.\(UUID())"))
        defer { board.releaseGlobally() }
        let hold = ClipboardHold(pasteboard: board)
        let id = UUID().uuidString
        let item = try #require(TextInjector.pasteItem(text: "Bay. ", formatted: nil, sessionID: id, keepCopy: true))
        let count = try #require(PasteboardSnapshot.write([item], to: board))
        hold.schedulePutBack(saved: nil, keepCopy: true, unpadded: "Bay.", unpaddedFormatted: nil,
                             padded: "Bay. ", changeCount: count, sessionID: id, beforeRead: nil, readField: { nil })
        hold.flushNow()
        #expect(hold.putBackReport.hasSuffix(" kept-unpadded"))
    }
    #endif

    @Test func secondTakeAdoptsWaitingTakesSavedCopyAndNeverSnapshotsPFlowPaste() async throws {
        let board = NSPasteboard(name: .init("pflow.2a.chained.\(UUID())"))
        defer { board.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("original user clipboard", to: board)

        let hold = ClipboardHold(pasteboard: board, singleLineTimeout: 0.4, multiLineTimeout: 0.5, pollStep: 0.05)
        // Take 1 puts temporary paste on clipboard and waits.
        let lease1 = try #require(hold.acquire(keepCopy: false))
        let s1 = UUID().uuidString
        let c1 = try #require(PasteboardSnapshot.write([TextInjector.pasteItem(text: "Take one.", formatted: nil, sessionID: s1, keepCopy: false)!], to: board))
        hold.schedulePutBack(saved: lease1.saved, keepCopy: false, unpadded: "Take one.", unpaddedFormatted: nil,
                             padded: "Take one.", changeCount: c1, sessionID: s1, beforeRead: nil, readField: { nil })
        #expect(hold.hasPending)
        #expect(PasteboardSnapshot.isOwned(board, change: c1, session: s1))

        // Take 2 starts while take 1 is still waiting -> adopts original user clipboard instead of "Take one.".
        let adopted = try #require(hold.acquire(keepCopy: false))
        let s2 = UUID().uuidString
        let c2 = try #require(PasteboardSnapshot.write([TextInjector.pasteItem(text: "Take two.", formatted: nil, sessionID: s2, keepCopy: false)!], to: board))
        await withCheckedContinuation { done in
            hold.schedulePutBack(saved: adopted.saved, keepCopy: false, unpadded: "Take two.", unpaddedFormatted: nil,
                                 padded: "Take two.", changeCount: c2, sessionID: s2, beforeRead: "Take one.",
                                 readField: { "Take one. Take two." }) {
                done.resume()
            }
        }
        #expect(board.string(forType: .string) == "original user clipboard", "chained hold restored pre-take-1 clipboard")
    }

    @Test func refusedOrCancelledSecondTakeDuringWaitRestoresCopyAndNextTakePastes() async throws {
        let board = NSPasteboard(name: .init("pflow.2a.refusecancel.\(UUID())"))
        defer { board.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("Meet at noon", to: board)

        let hold = ClipboardHold(pasteboard: board, singleLineTimeout: 0.12, multiLineTimeout: 0.2, pollStep: 0.02)
        let injector = TextInjector(pasteboard: board, spacing: CaretSpacing(), clipboardHold: hold)
        injector.copyToClipboard = { false }
        injector.keysHeld = { false }
        injector.sendPaste = { true }
        injector.caretReadProvider = { (nil, nil) }
        injector.currentFieldValueProvider = { nil }

        // 1. Take 1 pastes; put-back is still waiting.
        var refuseAsTerminal = false
        injector.pasteFactsProvider = { keys, clip in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, terminalOrRemote: refuseAsTerminal ? .terminal : nil,
                          keysStillHeld: keys, clipboardUnavailable: clip)
        }
        #expect(await injector.deliver("First take.") == .pasted)
        #expect(hold.hasPending)

        // 2. Within wait: Take 2 is refused (terminal, keepCopy off) -> waiting take's copy returns.
        refuseAsTerminal = true
        let refusedOutcome = await injector.deliver("Blocked take.")
        #expect(refusedOutcome.isRefused(.terminalOrRemote))
        while hold.hasPending { try await Task.sleep(for: .milliseconds(15)) }
        #expect(board.string(forType: .string) == "Meet at noon", "user copy returns after refused second take")

        // 3. Take 3 pastes normally (never stuck in refusal 5); within wait, Take 4 is cancelled before clipboard write.
        refuseAsTerminal = false
        #expect(await injector.deliver("Third take.") == .pasted)
        #expect(hold.hasPending)

        let cancelTask = Task { @MainActor () -> InjectionOutcome in
            injector.pasteFactsProvider = { keys, clip in
                withUnsafeCurrentTask { $0?.cancel() }
                return DeliveryFacts(keyDownApp: 100, frontApp: 100, keysStillHeld: keys, clipboardUnavailable: clip)
            }
            return await injector.deliver("Cancelled take.")
        }
        #expect(await cancelTask.value == .cancelled)
        while hold.hasPending { try await Task.sleep(for: .milliseconds(15)) }
        #expect(board.string(forType: .string) == "Meet at noon", "user copy returns after cancelled second take")

        // 4. Take 5 pastes normally afterwards and restores "Meet at noon".
        injector.pasteFactsProvider = { keys, clip in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, keysStillHeld: keys, clipboardUnavailable: clip)
        }
        #expect(await injector.deliver("Fifth take.") == .pasted)
        while hold.hasPending { try await Task.sleep(for: .milliseconds(15)) }
        #expect(board.string(forType: .string) == "Meet at noon", "next take pastes normally and restores copy")

        // 5. Stale pFlow temporary paste left behind (e.g. after a crash/force-quit) never blocks
        // later takes and puts the stranded pasteboard contents back, matching Windows.
        let orphan = TextInjector.pasteItem(text: "Stale paste.", formatted: nil, sessionID: UUID().uuidString, keepCopy: false)!
        _ = PasteboardSnapshot.write([orphan], to: board)
        #expect(board.types?.contains(PasteboardSnapshot.transientType) == true)
        #expect(!hold.hasPending)
        #expect(await injector.deliver("After restart.") == .pasted, "stale temporary pasteboard never causes refusal 5")
        while hold.hasPending { try await Task.sleep(for: .milliseconds(15)) }
        #expect(board.string(forType: .string) == "Stale paste.", "post-crash take puts prior clipboard back like Windows")
    }

    @Test func failedClipboardWriteRestoresSavedCopyAndNextTakePastes() async throws {
        let board = NSPasteboard(name: .init("pflow.2a.writefail.\(UUID())"))
        defer { board.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("Meet at noon.", to: board)

        let hold = ClipboardHold(pasteboard: board, singleLineTimeout: 0.08, multiLineTimeout: 0.12, pollStep: 0.02)
        let injector = TextInjector(pasteboard: board, spacing: CaretSpacing(), clipboardHold: hold)
        injector.copyToClipboard = { false }
        injector.keysHeld = { false }
        injector.sendPaste = { true }
        injector.caretReadProvider = { (nil, nil) }
        injector.currentFieldValueProvider = { nil }
        injector.pasteFactsProvider = { keys, clip in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, keysStillHeld: keys, clipboardUnavailable: clip)
        }

        // Simulate macOS write failure: prepareForNewContents empties the board, then writeObjects fails.
        injector.writePasteboard = { _, pb in
            pb.prepareForNewContents(with: .currentHostOnly)
            return nil
        }

        // 1. Paste-time write failure restores "Meet at noon." and returns refusal 5.
        let failed = await injector.deliver("Dictated words.")
        #expect(failed.isRefused(.clipboardUnavailable))
        #expect(board.string(forType: .string) == "Meet at noon.", "saved copy returns after failed paste write")

        // 2. Refusal-path write failure (focusChanged) also restores "Meet at noon." and degrades to copyOnly.
        injector.pasteFactsProvider = { keys, clip in
            DeliveryFacts(keyDownApp: 100, frontApp: 200, keysStillHeld: keys, clipboardUnavailable: clip)
        }
        let refusedWriteFail = await injector.deliver("Refused words.")
        if case .refused(let decision) = refusedWriteFail {
            #expect(decision.refusal == .focusChanged && decision.card == .copyOnly && !decision.putWordsOnClipboard)
        } else {
            Issue.record("expected focusChanged refusal, got \(refusedWriteFail)")
        }
        #expect(board.string(forType: .string) == "Meet at noon.", "saved copy returns after failed refusal write")

        // 3. Failed sendPaste() followed by failed unpadded write also restores "Meet at noon." with copyOnly card.
        var writes = 0
        injector.pasteFactsProvider = { keys, clip in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, keysStillHeld: keys, clipboardUnavailable: clip)
        }
        injector.sendPaste = { false }
        injector.writePasteboard = { items, pb in
            writes += 1
            if writes == 1 { return PasteboardSnapshot.write(items, to: pb) }
            pb.prepareForNewContents(with: .currentHostOnly)
            return nil
        }
        let sendAndWriteFail = await injector.deliver("Blocked send.")
        if case .refused(let decision) = sendAndWriteFail {
            #expect(decision.refusal == .keysBlocked && decision.card == .copyOnly && !decision.putWordsOnClipboard)
        } else {
            Issue.record("expected keysBlocked refusal, got \(sendAndWriteFail)")
        }
        #expect(board.string(forType: .string) == "Meet at noon.", "saved copy returns after failed sendPaste and failed unpadded write")

        // 4. Once writes and paste work again, the next take pastes normally and restores "Meet at noon.".
        injector.sendPaste = { true }
        injector.writePasteboard = { PasteboardSnapshot.write($0, to: $1) }
        #expect(await injector.deliver("Next take works.") == .pasted)
        while hold.hasPending { try await Task.sleep(for: .milliseconds(15)) }
        #expect(board.string(forType: .string) == "Meet at noon.")
    }

    @Test func restartedPutBackWaitKeepsOriginalDeadlineWithoutShortening() async throws {
        // Matches Windows: re-arming keeps take 1's remaining time to its original 2.0 s / 3.0 s deadline
        // (never resetting to +2.0 s / +3.0 s, and a cancelled sleep step never subtracts 50 ms).
        for (label, text, preElapsedSteps, expectedRestoredAfter, expectedTotal) in [
            ("single-line at 1.8 s", "One line.", 36, 0.20, 2.0),
            ("single-line mid first step", "One line.", 0, 2.00, 2.0),
            ("multi-line at 2.5 s", "Line one.\nLine two.", 50, 0.50, 3.0),
        ] {
            let board = NSPasteboard(name: .init("pflow.2a.deadline.\(label).\(UUID())"))
            defer { board.releaseGlobally() }
            _ = PasteboardSnapshot.writeText("Meet at noon.", to: board)

            var stepsCompleted = 0
            var beforeSlept: TimeInterval = 0
            var restartedSlept: TimeInterval = 0
            var readyToInterrupt: CheckedContinuation<Void, Never>?
            var releaseCancelledStep: CheckedContinuation<Void, Never>?
            var inRestartedRun = false

            let hold = ClipboardHold(pasteboard: board, singleLineTimeout: 2.0, multiLineTimeout: 3.0, pollStep: 0.05) { step in
                if !inRestartedRun {
                    if stepsCompleted < preElapsedSteps {
                        stepsCompleted += 1
                        beforeSlept += step
                        return
                    }
                    readyToInterrupt?.resume()
                    readyToInterrupt = nil
                    await withCheckedContinuation { cont in
                        releaseCancelledStep = cont
                    }
                    return
                }
                if let wakeCancelled = releaseCancelledStep {
                    releaseCancelledStep = nil
                    wakeCancelled.resume()
                    await Task.yield()
                }
                restartedSlept += step
            }

            let lease1 = try #require(hold.acquire(keepCopy: false))
            let s1 = UUID().uuidString
            let c1 = try #require(PasteboardSnapshot.write([TextInjector.pasteItem(text: text, formatted: nil, sessionID: s1, keepCopy: false)!], to: board))

            var doneCont: CheckedContinuation<Void, Never>?
            hold.schedulePutBack(saved: lease1.saved, keepCopy: false, unpadded: text, unpaddedFormatted: nil,
                                 padded: text, changeCount: c1, sessionID: s1, beforeRead: nil, readField: { nil }) {
                doneCont?.resume()
                doneCont = nil
            }

            await withCheckedContinuation { cont in readyToInterrupt = cont }
            let lease2 = try #require(hold.acquire(keepCopy: false))
            inRestartedRun = true

            await withCheckedContinuation { cont in
                doneCont = cont
                hold.releaseWithoutPaste(lease2)
            }

            let total = beforeSlept + restartedSlept
            #expect(abs(restartedSlept - expectedRestoredAfter) < 0.001,
                    "\(label): expected remaining \(expectedRestoredAfter)s, got \(restartedSlept)s")
            #expect(abs(total - expectedTotal) < 0.001,
                    "\(label): expected original deadline \(expectedTotal)s, got \(total)s")
            #expect(board.string(forType: .string) == "Meet at noon.")
        }
    }

    @Test func escAndMouseClicksWhileHeldDoNotCancelTakeButShortcutsStillDo() throws {
        let monitor = ActivationKeyMonitor()
        defer { monitor.stop() }
        var effects: [RightCommandActivation.Effect] = []
        monitor.onActivation = { effects.append($0) }
        let start = ProcessInfo.processInfo.systemUptime

        let down = try #require(NSEvent.keyEvent(with: .flagsChanged, location: .zero,
            modifierFlags: NSEvent.ModifierFlags(rawValue: 0x100010), timestamp: start, windowNumber: 0,
            context: nil, characters: "", charactersIgnoringModifiers: "", isARepeat: false, keyCode: UInt16(kVK_RightCommand)))
        monitor.modifierChanged(down)
        #expect(effects == [.start])

        let esc = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [],
            timestamp: start + 0.1, windowNumber: 0, context: nil, characters: "\u{1B}",
            charactersIgnoringModifiers: "\u{1B}", isARepeat: false, keyCode: UInt16(kVK_Escape)))
        monitor.otherKeyOrClickForTesting(esc)

        let leftClick = try #require(NSEvent.mouseEvent(with: .leftMouseDown, location: .zero, modifierFlags: [],
            timestamp: start + 0.2, windowNumber: 0, context: nil, eventNumber: 1, clickCount: 1, pressure: 1))
        monitor.otherKeyOrClickForTesting(leftClick)

        let rightClick = try #require(NSEvent.mouseEvent(with: .rightMouseDown, location: .zero, modifierFlags: [],
            timestamp: start + 0.25, windowNumber: 0, context: nil, eventNumber: 2, clickCount: 1, pressure: 1))
        monitor.otherKeyOrClickForTesting(rightClick)

        #expect(effects == [.start], "Esc and mouse clicks while activation key is held must not cancel dictation")

        let up = try #require(NSEvent.keyEvent(with: .flagsChanged, location: .zero, modifierFlags: [],
            timestamp: start + 0.5, windowNumber: 0, context: nil, characters: "",
            charactersIgnoringModifiers: "", isARepeat: false, keyCode: UInt16(kVK_RightCommand)))
        monitor.modifierChanged(up)
        #expect(effects == [.start, .waitToStop])

        // A real shortcut key (Right Command + C) still cancels.
        monitor.resetState()
        effects.removeAll()
        monitor.modifierChanged(down)
        let cKey = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command,
            timestamp: start + 1.0, windowNumber: 0, context: nil, characters: "c",
            charactersIgnoringModifiers: "c", isARepeat: false, keyCode: UInt16(kVK_ANSI_C)))
        monitor.otherKeyOrClickForTesting(cKey)
        #expect(effects == [.start, .cancel])
    }

    @Test func keyWaitCountsOnlyTriggerKeyAndFourModifiersAndAppStateWiresTrigger() throws {
        let f8 = ActivationKey(keyCode: UInt16(kVK_F8))
        let f8Code = CGKeyCode(kVK_F8)

        // Positive: Shift, Control, Option, Command, and the trigger key block.
        for mod: CGEventFlags in [.maskShift, .maskControl, .maskAlternate, .maskCommand] {
            #expect(PersonInput.blockingKeysHeld(triggerKey: .rightCommand, triggerDown: false, flags: mod, keyState: { _ in false }))
        }
        #expect(PersonInput.blockingKeysHeld(triggerKey: f8, triggerDown: true, flags: [], keyState: { _ in false }))
        #expect(PersonInput.blockingKeysHeld(triggerKey: f8, triggerDown: false, flags: [], keyState: { $0 == f8Code }))

        // Negative: fn/Globe, Caps Lock, other keys (A, arrows, Backspace, Space), and mouse buttons never delay or refuse.
        #expect(!PersonInput.blockingKeysHeld(triggerKey: .rightCommand, triggerDown: false, flags: .maskSecondaryFn, keyState: { _ in false }))
        #expect(!PersonInput.blockingKeysHeld(triggerKey: .rightCommand, triggerDown: false, flags: .maskAlphaShift, keyState: { _ in false }))
        for other: CGKeyCode in [CGKeyCode(kVK_ANSI_A), CGKeyCode(kVK_LeftArrow), CGKeyCode(kVK_Delete), CGKeyCode(kVK_Space)] {
            #expect(!PersonInput.blockingKeysHeld(triggerKey: .rightCommand, triggerDown: false, flags: [], keyState: { $0 == other }))
        }

        // AppState wiring: textDelivery.keysHeld reads holdKeyEvents.isTriggerKeyHeld.
        // Passing triggerDown: false in AppState.connectRecording() fails this assertion because F8 is not physically held.
        let app = AppState.shared
        let priorKey = app.activationKey
        defer {
            app.activationMonitorForTesting.resetState()
            app.activationKey = priorKey
        }
        app.activationKey = f8
        app.activationMonitorForTesting.resetState()
        #expect(!app.deliveryKeysHeldForTesting, "idle F8 does not block")

        let f8Down = try #require(CGEvent(keyboardEventSource: nil, virtualKey: f8Code, keyDown: true))
        let f8Up = try #require(CGEvent(keyboardEventSource: nil, virtualKey: f8Code, keyDown: false))
        #expect(app.activationMonitorForTesting.keyEvent(f8Down, down: true))
        #expect(app.deliveryKeysHeldForTesting, "AppState key wait must see held non-modifier trigger key")
        #expect(app.activationMonitorForTesting.keyEvent(f8Up, down: false))
        #expect(!app.deliveryKeysHeldForTesting, "releasing F8 clears AppState key wait")
    }

    @Test func copyDictationOnReplacesPaddedPasteWithUnpaddedCopy() async throws {
        let board = NSPasteboard(name: .init("pflow.2a.keepunpadded.\(UUID())"))
        defer { board.releaseGlobally() }
        let hold = ClipboardHold(pasteboard: board, singleLineTimeout: 0.04, multiLineTimeout: 0.05, pollStep: 0.01)
        let injector = TextInjector(pasteboard: board, spacing: CaretSpacing(), clipboardHold: hold)
        injector.copyToClipboard = { true }
        injector.keysHeld = { false }
        injector.sendPaste = { true }
        injector.pasteFactsProvider = { _, _ in DeliveryFacts(keyDownApp: 1, frontApp: 1) }
        injector.caretReadProvider = { (nil, nil) }
        injector.currentFieldValueProvider = { nil }

        #expect(await injector.deliver("Hello.") == .pasted)
        while hold.hasPending { try await Task.sleep(for: .milliseconds(10)) }
        #expect(board.string(forType: .string) == "Hello.", "kept clipboard copy is unpadded")
    }

    // MARK: - Ported Windows spacing table (DeliverySpacingChecks.cs)

    @Test func portedWindowsSpacingTable() {
        let tracker = CaretSpacing()
        #expect(tracker.state == .unknown)

        // Take 1 in empty unreadable doc: no leading space, trailing space on sentence end.
        let p1 = InsertionSpacing.prepareForDelivery("Hello.", readable: nil, emptyEditor: nil, before: tracker.state)
        #expect(p1.text == "Hello. " && p1.readKind == .none)
        tracker.onPasted(p1.text, window: 500)
        #expect(tracker.state == .space)

        // Take 2 immediately after: no double space.
        let p2 = InsertionSpacing.prepareForDelivery("How are you?", readable: nil, emptyEditor: nil, before: tracker.state)
        #expect(p2.text == "How are you? ")
        tracker.onPasted(p2.text, window: 500)

        // Word end sets Gap -> next take gets leading space.
        let p3 = InsertionSpacing.prepareForDelivery("hello", readable: nil, emptyEditor: nil, before: .unknown)
        #expect(p3.text == "hello")
        tracker.onPasted(p3.text, window: 500)
        #expect(tracker.state == .gap)
        let p4 = InsertionSpacing.prepareForDelivery("world", readable: nil, emptyEditor: nil, before: tracker.state)
        #expect(p4.text == " world")

        // Pasted open paren sets NoGapAfter.
        tracker.onPasted("Call Sam (", window: 500)
        #expect(tracker.state == .noGapAfter)
        #expect(InsertionSpacing.prepareForDelivery("after lunch)", readable: nil, emptyEditor: nil, before: tracker.state).text == "after lunch)")

        // All NoGapAfter characters classify as NoGapAfter and never add a leading space.
        for noGap in "([{\u{2018}\u{201C}_-/'\\@#" {
            let nt = CaretSpacing()
            nt.onKeyDown(keyCode: 29, command: false, control: false, typedChar: noGap)
            #expect(nt.state == .noGapAfter, "'\(noGap)' classifies as NoGapAfter")
            #expect(InsertionSpacing.prepareForDelivery("Sam", readable: nil, emptyEditor: nil, before: nt.state).text == "Sam")
        }

        // Truthful editor: type "Call Sam (" then take -> no space after '(', then click between words -> read spaces it.
        do {
            let editor = CaretSpacing()
            editor.onWindowChanged(900)
            editor.onKeyDown(keyCode: 56, command: false, control: false, typedChar: nil) // Shift alone does not clear
            editor.onKeyDown(keyCode: 25, command: false, control: false, typedChar: "(")
            #expect(editor.state == .noGapAfter)
            let callRead = CaretFieldState(text: "Call Sam (", selection: NSRange(location: 10, length: 0))
            let afterParen = InsertionSpacing.prepareForDelivery("after lunch).", readable: callRead, emptyEditor: nil, before: editor.state)
            #expect("Call Sam (" + afterParen.text == "Call Sam (after lunch).")
            editor.onPasted(afterParen.text, window: 900)

            editor.onClick()
            #expect(editor.state == .unknown)
            let clickRead = CaretFieldState(text: "Hello world", selection: NSRange(location: 5, length: 0))
            let afterClick = InsertionSpacing.prepareForDelivery("there", readable: clickRead, emptyEditor: nil, before: editor.state)
            #expect(afterClick.text == " there")
        }

        // "@" then a take -> no space across truthful, empty, residue-only, and 16-char boxes.
        let boxes: [CaretFieldState?] = [
            CaretFieldState(text: "Hi @", selection: NSRange(location: 4, length: 0)),
            CaretFieldState(text: "", selection: NSRange(location: 0, length: 0)),
            CaretFieldState(text: String(repeating: "\u{200B}", count: 16), selection: NSRange(location: 16, length: 0)),
            CaretFieldState(text: "unrelated text  ", selection: NSRange(location: 16, length: 0)),
        ]
        for box in boxes {
            let t = CaretSpacing()
            t.onWindowChanged(901)
            t.onKeyDown(keyCode: 19, command: false, control: false, typedChar: "@")
            #expect(t.state == .noGapAfter)
            let res = InsertionSpacing.prepareForDelivery("Sam", readable: box, emptyEditor: nil, before: t.state)
            #expect("Hi @" + res.text == "Hi @Sam")
        }

        // Type "Hi Sam," then take across empty, residue-only, and 16-char lying boxes -> one space each time.
        let emptyBox = CaretFieldState(text: "", selection: NSRange(location: 0, length: 0))
        let residueBox = CaretFieldState(text: String(repeating: "\u{200B}", count: 16), selection: NSRange(location: 16, length: 0))
        let lyingSpace = CaretFieldState(text: "unrelated text  ", selection: NSRange(location: 16, length: 0))
        let lyingZero = CaretFieldState(text: "0123456789abcdef", selection: NSRange(location: 0, length: 0))
        let lyingMidWord = CaretFieldState(text: "unrelated buffer", selection: NSRange(location: 3, length: 0))
        for (box, expectKind) in [
            (emptyBox, SpacingReadKind.empty),
            (residueBox, SpacingReadKind.residueOnly),
            (lyingSpace, SpacingReadKind.usable),
            (lyingZero, SpacingReadKind.usable),
            (lyingMidWord, SpacingReadKind.usable),
        ] {
            let t = CaretSpacing()
            t.onWindowChanged(700)
            t.onKeyDown(keyCode: 4, command: false, control: false, typedChar: "H")
            t.onKeyDown(keyCode: 49, command: false, control: false, typedChar: " ")
            #expect(t.state == .space)
            t.onKeyDown(keyCode: 43, command: false, control: false, typedChar: ",")
            #expect(t.state == .gap)
            let res = InsertionSpacing.prepareForDelivery("please check.", readable: box, emptyEditor: nil, before: t.state)
            #expect(res.readKind == expectKind)
            #expect(("Hi Sam," + res.text).hasPrefix("Hi Sam, please check.") && !res.text.hasPrefix("  "))
        }

        // Two takes in a row across all box kinds -> single space between.
        for box in [emptyBox, residueBox, lyingSpace, lyingZero, lyingMidWord, nil] as [CaretFieldState?] {
            let st = CaretSpacing()
            let s1 = InsertionSpacing.prepareForDelivery("Harbor lights.", readable: box, emptyEditor: nil, before: st.state)
            st.onPasted(s1.text, window: 700)
            let s2 = InsertionSpacing.prepareForDelivery("Boats are in.", readable: box, emptyEditor: nil, before: st.state)
            let combined = s1.text + s2.text
            #expect(combined.hasPrefix("Harbor lights. Boats are in.") && !combined.contains("  "))

            let wt = CaretSpacing()
            let w1 = InsertionSpacing.prepareForDelivery("Harbor lights", readable: box, emptyEditor: nil, before: wt.state)
            wt.onPasted(w1.text, window: 700)
            let w2 = InsertionSpacing.prepareForDelivery("near the pier", readable: box, emptyEditor: nil, before: wt.state)
            let wordCombined = w1.text + w2.text
            #expect(wordCombined.hasPrefix("Harbor lights near the pier") && !wordCombined.contains("  "))
        }

        // Ten takes in truthful box -> no double spaces, exact match.
        do {
            let editor = CaretSpacing()
            var doc = ""
            let takes = [
                "First sentence.", "Second sentence.", "Third phrase", "fourth phrase.",
                "Fifth sentence!", "Sixth?", "Seventh line.\n", "Eighth sentence.",
                "Ninth phrase", "Tenth sentence."
            ]
            for take in takes {
                let state = CaretFieldState(text: doc, selection: NSRange(location: (doc as NSString).length, length: 0))
                let padded = InsertionSpacing.prepareForDelivery(take, readable: state, emptyEditor: nil, before: editor.state)
                doc += padded.text
                editor.onPasted(padded.text, window: 900)
            }
            #expect(!doc.contains("  "))
            #expect(doc == "First sentence. Second sentence. Third phrase fourth phrase. Fifth sentence! Sixth? Seventh line.\nEighth sentence. Ninth phrase Tenth sentence.")
        }

        // Click back to end of sentence in empty-reading box -> spaced by sentence-end space.
        do {
            let t = CaretSpacing()
            let e1 = InsertionSpacing.prepareForDelivery("Harbor lights.", readable: emptyBox, emptyEditor: nil, before: t.state)
            t.onPasted(e1.text, window: 700)
            let e2 = InsertionSpacing.prepareForDelivery("Boats are in.", readable: emptyBox, emptyEditor: nil, before: t.state)
            t.onPasted(e2.text, window: 700)
            t.onClick()
            #expect(t.state == .unknown)
            let e3 = InsertionSpacing.prepareForDelivery("Rain is coming.", readable: emptyBox, emptyEditor: nil, before: t.state)
            #expect(e1.text + e2.text + e3.text == "Harbor lights. Boats are in. Rain is coming. ")
        }

        // Dead key, 0 chars, >1 chars, control chars, macOS PUA arrow/F-keys -> nil (Unknown).
        for (count, chars) in [(0, ""), (2, "ae"), (1, "\u{0008}"), (1, "\u{001B}"), (1, "\u{F700}"), (1, "\u{F704}")] {
            #expect(CaretSpacing.singleTypedChar(count: count, chars: chars) == nil)
        }
        #expect(CaretSpacing.singleTypedChar(count: 1, chars: "(") == "(")
        #expect(CaretSpacing.singleTypedChar(count: 1, chars: "@") == "@")

        // Arrow, Backspace, Delete, Cmd+C, Ctrl+Tab, window switch all reset to Unknown.
        let resets: [() -> Void] = [
            { tracker.onKeyDown(keyCode: 123, command: false, control: false, typedChar: nil) },
            { tracker.onKeyDown(keyCode: 51, command: false, control: false, typedChar: nil) },
            { tracker.onKeyDown(keyCode: 117, command: false, control: false, typedChar: nil) },
            { tracker.onKeyDown(keyCode: 8, command: true, control: false, typedChar: "c") },
            { tracker.onKeyDown(keyCode: 48, command: false, control: true, typedChar: nil) },
            { tracker.onWindowChanged(999); tracker.onWindowChanged(500) },
        ]
        for reset in resets {
            tracker.onPasted("word", window: 500)
            reset()
            #expect(tracker.state == .unknown)
        }

        // Enter sets LineBreak; closing quotes end sentence; own-window clicks detected.
        tracker.onKeyDown(keyCode: 36, command: false, control: false, typedChar: "\r")
        #expect(tracker.state == .lineBreak)
        #expect(InsertionSpacing.prepareForDelivery("Next line.", readable: nil, emptyEditor: nil, before: .lineBreak).text == "Next line. ")
        #expect(!InsertionSpacing.endsSentence("Done.\n"))
        #expect(InsertionSpacing.endsSentence("He said \"hi.\""))
        #expect(InsertionSpacing.endsSentence("Done!\u{201D}"))

        // Placeholder empty box and word-free spacing log summary.
        let emptyWeb = CaretFieldState(text: "Write a message", selection: NSRange(location: 15, length: 0))
        let pEmpty = InsertionSpacing.prepareForDelivery("Hello", readable: emptyWeb, emptyEditor: .init(text: "Write a message"), before: .unknown)
        #expect(pEmpty.text == "Hello" && pEmpty.readKind == .empty)
        let pEmptySentence = InsertionSpacing.prepareForDelivery("See you at noon.", readable: emptyWeb, emptyEditor: .init(text: "Write a message"), before: .unknown)
        #expect(pEmptySentence.text == "See you at noon. ")

        let pResidue = InsertionSpacing.prepareForDelivery("Secret words.", readable: residueBox, emptyEditor: .init(text: nil), before: .gap)
        #expect(pResidue.logSummary() == "spacing: read=residue-only len=16 fact=Gap decided=fact:Gap")
        #expect(!pResidue.logSummary().contains("Secret"))
        let pTruthful = InsertionSpacing.prepareForDelivery("Secret words.", readable: CaretFieldState(text: "Private text", selection: NSRange(location: 12, length: 0)), emptyEditor: nil, before: .unknown)
        #expect(pTruthful.logSummary() == "spacing: read=usable len=12 fact=Unknown decided=read")
        #expect(!pTruthful.logSummary().contains("Private"))
    }

    // MARK: - Settings 1, 2, 3, 5, 7, 8

    @Test func setting1SoundsToggleDrivesSoundPlayer() throws {
        let app = AppState.shared
        let priorSounds = app.recordingCuesOn
        let priorDock = app.dockIconOn
        let priorMenu = app.menuIconOn
        let priorCopy = app.clipboardSettings.copyDictation
        let priorCleanup = app.transcriptCleanupOn
        defer {
            app.recordingCuesOn = priorSounds
            app.dockIconOn = priorDock
            app.menuIconOn = priorMenu
            app.clipboardSettings.copyDictation = priorCopy
            app.transcriptCleanupOn = priorCleanup
        }
        // Turn other General toggles off so only "Play a sound when recording starts and ends" contributes green switch pixels.
        app.dockIconOn = false
        app.menuIconOn = false
        app.clipboardSettings.copyDictation = false
        app.transcriptCleanupOn = false

        func generalGreenPixels() throws -> Int {
            let model = SettingsView.makeModel(app: app)
            let general = try #require(SettingsContent(model: model).sections.first(where: { $0.name == "General" }))
            let host = NSHostingView(rootView: general.view.frame(width: 460))
            host.appearance = NSAppearance(named: .aqua)
            host.frame = NSRect(origin: .zero, size: host.fittingSize)
            let window = NSWindow(contentRect: host.frame, styleMask: [.titled], backing: .buffered, defer: false)
            window.appearance = NSAppearance(named: .aqua)
            window.contentView = host
            defer { window.contentView = nil }
            host.layoutSubtreeIfNeeded()
            let rep = try #require(host.bitmapImageRepForCachingDisplay(in: host.bounds))
            host.cacheDisplay(in: host.bounds, to: rep)
            var count = 0
            for y in 0..<rep.pixelsHigh {
                for x in 0..<rep.pixelsWide {
                    guard let c = rep.colorAt(x: x, y: y)?.usingColorSpace(.sRGB) else { continue }
                    if c.greenComponent - c.redComponent > 0.25 && c.greenComponent - c.blueComponent > 0.1 { count += 1 }
                }
            }
            return count
        }

        let model = SettingsView.makeModel(app: app)
        var played: [SystemSoundPlayer.Cue] = []
        let spyPlayer = SystemSoundPlayer { _, cue in played.append(cue) }
        spyPlayer.enabled = { app.recordingSoundsEnabled }

        // Unticking the Settings "Play a sound when recording starts and ends" toggle silences the sound player.
        model.sounds.wrappedValue = false
        #expect(!app.recordingCuesOn)
        #expect(!UserDefaults.standard.bool(forKey: "soundsEnabled"))
        #expect(!app.recordingSoundsEnabled)
        spyPlayer.playStart(); spyPlayer.playStop()
        #expect(played.isEmpty, "unticked Settings toggle silences sound player")
        let offGreen = try generalGreenPixels()

        // Ticking the Settings "Play a sound when recording starts and ends" toggle lights the switch and enables cues.
        model.sounds.wrappedValue = true
        #expect(app.recordingCuesOn)
        #expect(UserDefaults.standard.bool(forKey: "soundsEnabled"))
        #expect(app.recordingSoundsEnabled)
        spyPlayer.playStart(); spyPlayer.playStop()
        #expect(played == [.start, .stop], "ticked Settings toggle plays start and stop cues")
        let onGreen = try generalGreenPixels()
        #expect(onGreen > offGreen + 200, "Settings General 'Play a sound when recording starts and ends' switch visually reflects ticked state (\(onGreen) vs \(offGreen))")
    }

    @Test func setting2LiveTextLabelsMigrationAndNote() {
        #expect(LiveTextMode.allCases.map(\.title) == ["Off", "On"])
        let scratch = ScratchDefaults("pflow.2a.livetext")
        defer { withExtendedLifetime(scratch) {} }
        scratch.defaults.set("type", forKey: LiveTextMode.defaultsKey)
        #expect(LiveTextMode.saved(in: scratch.defaults) == .showWords)
        scratch.defaults.set("preview", forKey: LiveTextMode.defaultsKey)
        #expect(LiveTextMode.saved(in: scratch.defaults) == .showWords)
        let note = SwitchText.live.line
        #expect(note.contains("preview") && !note.contains("Types your words into the app") && !note.contains("pFlow Dictation"))
    }

    @Test func setting7TemplatesAvailabilityClearAndNoticeGate() async {
        let scratch = ScratchDefaults("pflow.2a.templates")
        defer { withExtendedLifetime(scratch) {} }
        let store = TemplateStore(defaults: scratch.defaults)
        let aiTemplate = DictationTemplate.general
        let plainSections = DictationTemplate(name: "Date Log", sections: [
            ReportSection(title: "Date", fill: SectionFill.today.rawValue),
            ReportSection(title: "Notes", includeFullDictation: true),
        ])
        store.save(plainSections)
        #expect(aiTemplate.needsAI)
        #expect(!plainSections.needsAI)

        let ready = TextModelAvailability(supported: true, filesPresent: true, enabled: true)
        let unsupported = TextModelAvailability(supported: false, filesPresent: false, enabled: false)
        let downloading = TextModelAvailability(supported: true, filesPresent: false, enabled: true)
        let disabled = TextModelAvailability(supported: true, filesPresent: true, enabled: false)

        // 7a: CanChoose + one-line UnavailableReason
        #expect(TemplateAvailability.canChoose(nil, model: unsupported))
        #expect(TemplateAvailability.canChoose(plainSections, model: unsupported))
        #expect(!TemplateAvailability.canChoose(aiTemplate, model: unsupported))
        #expect(!TemplateAvailability.canChoose(aiTemplate, model: downloading))
        #expect(!TemplateAvailability.canChoose(aiTemplate, model: disabled))
        #expect(TemplateAvailability.canChoose(aiTemplate, model: ready))
        for m in [unsupported, downloading, disabled] {
            let reason = TemplateAvailability.unavailableReason(aiTemplate, model: m)
            #expect(reason != nil && !reason!.isEmpty && !reason!.contains("\n"))
        }
        #expect(TemplateAvailability.unavailableReason(aiTemplate, model: ready) == nil)

        // 7b: ClearUnavailableSaved clears AI template but keeps non-AI template.
        store.activeID = store.templates.first(where: { $0.needsAI })?.id
        #expect(store.active != nil)
        #expect(TemplateAvailability.clearUnavailableSaved(store: store, model: disabled))
        #expect(store.activeID == nil && store.active == nil)
        store.activeID = plainSections.id
        #expect(!TemplateAvailability.clearUnavailableSaved(store: store, model: disabled))
        #expect(store.activeID == plainSections.id)

        // 7c: Outcome + TemplateNoticeGate
        #expect(TemplateAvailability.outcome(template: aiTemplate, model: disabled, spoken: true, modelSucceeded: false) == .spokenDidNotRun)
        #expect(TemplateAvailability.outcome(template: aiTemplate, model: disabled, spoken: false, modelSucceeded: false) == .savedUnavailable)
        #expect(TemplateAvailability.outcome(template: aiTemplate, model: ready, spoken: false, modelSucceeded: false) == .savedReadyFailed)
        #expect(TemplateAvailability.outcome(template: aiTemplate, model: ready, spoken: true, modelSucceeded: true) == .succeeded)

        let gate = TemplateNoticeGate()
        #expect(gate.takeNotice(outcome: .savedUnavailable, delivered: true) == nil)
        #expect(gate.takeNotice(outcome: .spokenDidNotRun, delivered: false) == nil, "never on refused take")
        #expect(gate.takeNotice(outcome: .spokenDidNotRun, delivered: true) == TemplateAvailability.didNotRunNotice)
        #expect(gate.takeNotice(outcome: .savedReadyFailed, delivered: true) == TemplateAvailability.didNotRunNotice)
        #expect(gate.takeNotice(outcome: .savedReadyFailed, delivered: true) == nil, "saved failure shows once")
        #expect(gate.takeNotice(outcome: .succeeded, delivered: true) == nil, "success resets gate")
        #expect(gate.takeNotice(outcome: .savedReadyFailed, delivered: true) == TemplateAvailability.didNotRunNotice)

        // Coordinator end-to-end: spoken AI template when model is unavailable -> plain dictation pastes + notice shown; refused -> no notice.
        let session = FakeSession()
        session.textToReturn = "Template notes Check the valve at noon."
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = RecordingCoordinator(
            session: session, injector: injector, history: FakeHistory(), hud: hud, sounds: FakeSounds(),
            cleaner: FakeCleaner(), cleanupEnabled: { false },
            formatter: StubFormatter(result: nil),
            availableTemplates: { [aiTemplate] },
            textModelAvailability: { disabled }
        )
        await coordinator.toggle()
        await coordinator.finish()
        #expect(injector.delivered == ["Check the valve at noon."])
        #expect(hud.phases.last == .templateNotice)
        #expect(hud.reasons.last == TemplateAvailability.didNotRunNotice)
    }

    @Test func setting8ShortTapDoesNothingAndCancelWhileRecognizingOrDeliveringMatchesWindows() async {
        // 1. Short tap < 300 ms -> discardTooShort -> 0 History, 0 paste, 0 card.
        let session1 = FakeSession()
        let injector1 = FakeInjector()
        let history1 = FakeHistory()
        let hud1 = FakeHUD()
        let c1 = makeCoordinator(session: session1, injector: injector1, history: history1, hud: hud1)
        c1.handle(.start)
        while session1.startCalled == 0 { await Task.yield() }
        c1.handle(.waitToStop)
        await c1.discardTooShort()
        #expect(c1.state == .idle)
        #expect(history1.saved.isEmpty && injector1.delivered.isEmpty && hud1.offers.isEmpty)

        // 2. Cancel while recognizing -> 0 History, 0 paste, 0 card.
        let session2 = FakeSession()
        session2.suspendStop = true
        let injector2 = FakeInjector()
        let history2 = FakeHistory()
        let hud2 = FakeHUD()
        let c2 = makeCoordinator(session: session2, injector: injector2, history: history2, hud: hud2)
        await c2.toggle()
        c2.handle(.finish)
        while session2.stopGate == nil { await Task.yield() }
        let cancel2 = Task { await c2.cancel() }
        await Task.yield()
        session2.stopGate?.resume()
        await cancel2.value
        #expect(c2.state == .idle)
        #expect(history2.saved.isEmpty && injector2.delivered.isEmpty && hud2.offers.isEmpty)

        // 3. Cancel while delivering (after History saved, before clipboard touch) -> History has row, 0 paste, 0 card.
        let session3 = FakeSession()
        session3.textToReturn = "Delivered then stopped before paste."
        let history3 = FakeHistory()
        let hud3 = FakeHUD()
        let board3 = NSPasteboard(name: .init("pflow.2a.canceldeliver.\(UUID())"))
        defer { board3.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("untouched clipboard", to: board3)
        var pasteCalls = 0
        let injector3 = TextInjector(pasteboard: board3, spacing: CaretSpacing())
        injector3.keyWaitLimit = 1.0
        injector3.keyPollInterval = .milliseconds(10)
        injector3.keysHeld = { true }
        injector3.sendPaste = { pasteCalls += 1; return true }
        injector3.pasteFactsProvider = { keys, clip in DeliveryFacts(keyDownApp: 1, frontApp: 1, keysStillHeld: keys, clipboardUnavailable: clip) }
        let c3 = makeCoordinator(session: session3, injector: injector3, history: history3, hud: hud3)
        await c3.toggle()
        c3.handle(.finish)
        while c3.state != .inserting { await Task.yield() }
        await c3.cancel()
        #expect(c3.state == .idle)
        #expect(history3.saved == ["Delivered then stopped before paste."], "History saved before delivery")
        #expect(pasteCalls == 0, "cancel during delivery pastes nothing")
        #expect(hud3.offers.isEmpty, "no card on cancel")
        #expect(board3.string(forType: .string) == "untouched clipboard")
    }

    // MARK: - Input-method 5-step clean-up with fakes of every step & failure

    @Test func inputMethodCleanupStepsAndEveryFailureMode() async {
        final class FakeIMEnv {
            let scratch = ScratchDefaults("pflow.2a.imcleanup")
            var current: String? = InputMethodCleanup.sourceID
            var enabledSources: Set<String> = [InputMethodCleanup.sourceID, "com.apple.keylayout.US"]
            var underlying: String? = "com.apple.keylayout.US"
            var running = 1
            var bundleExists = true
            var failSelect = false
            var failDisable = false
            var failStop = false
            var failDelete = false
            var calls: [String] = []

            func env() -> InputMethodCleanup.Environment {
                InputMethodCleanup.Environment(
                    currentSourceID: { self.current },
                    isEnabled: { self.enabledSources.contains($0) },
                    underlyingLayoutID: { self.underlying },
                    enableSource: { id in
                        self.calls.append("enable:\(id)")
                        self.enabledSources.insert(id)
                        return true
                    },
                    selectSource: { id in
                        self.calls.append("select:\(id)")
                        guard !self.failSelect, self.enabledSources.contains(id) else { return false }
                        self.current = id
                        return true
                    },
                    disableSource: { id in
                        self.calls.append("disable:\(id)")
                        guard !self.failDisable else { return false }
                        self.enabledSources.remove(id)
                        return true
                    },
                    runningProcessCount: { self.running },
                    terminateProcesses: { force in
                        self.calls.append(force ? "forceStop" : "stop")
                        if !self.failStop { self.running = 0 }
                    },
                    bundleExists: { self.bundleExists },
                    deleteBundle: {
                        self.calls.append("delete")
                        if self.failDelete { throw NSError(domain: "test", code: 1) }
                        self.bundleExists = false
                    },
                    sleep: { _ in },
                    defaults: scratch.defaults
                )
            }
        }

        // 1. Deferred during a take: touches nothing.
        do {
            let fake = FakeIMEnv()
            let res = await InputMethodCleanup.run(duringTake: { true }, environment: fake.env())
            #expect(res == .deferred && fake.calls.isEmpty && fake.bundleExists)
        }

        // 2. Happy path with saved restore source.
        do {
            let fake = FakeIMEnv()
            fake.enabledSources.insert("com.apple.keylayout.British")
            fake.scratch.defaults.set("com.apple.keylayout.British", forKey: InputMethodCleanup.restoreKey)
            let res = await InputMethodCleanup.run(duringTake: { false }, environment: fake.env())
            #expect(res == .cleaned)
            #expect(fake.current == "com.apple.keylayout.British")
            #expect(!fake.enabledSources.contains(InputMethodCleanup.sourceID))
            #expect(fake.running == 0 && !fake.bundleExists)
            #expect(fake.scratch.defaults.string(forKey: InputMethodCleanup.restoreKey) == nil)
            // Retrying after clean reports alreadyClean.
            #expect(await InputMethodCleanup.run(duringTake: { false }, environment: fake.env()) == .alreadyClean)
        }

        // 3. No saved restore source and no underlying layout -> enables & selects ABC.
        do {
            let fake = FakeIMEnv()
            fake.underlying = nil
            fake.enabledSources = [InputMethodCleanup.sourceID]
            let res = await InputMethodCleanup.run(duringTake: { false }, environment: fake.env())
            #expect(res == .cleaned && fake.current == InputMethodCleanup.abcSourceID)
            #expect(fake.calls.contains("enable:\(InputMethodCleanup.abcSourceID)"))
            #expect(!fake.bundleExists)
        }

        // 4. Step 2 failure (select fallback fails) -> keeps bundle, never disables.
        do {
            let fake = FakeIMEnv()
            fake.failSelect = true
            let res = await InputMethodCleanup.run(duringTake: { false }, environment: fake.env())
            #expect(res == .needsManualRemoval(.selectFallback))
            #expect(fake.bundleExists && !fake.calls.contains(where: { $0.hasPrefix("disable:") }))
        }

        // 5. Step 3 failure (TISDisableInputSource fails) -> keeps bundle & requests Keyboard settings link.
        do {
            let fake = FakeIMEnv()
            fake.failDisable = true
            let res = await InputMethodCleanup.run(duringTake: { false }, environment: fake.env())
            #expect(res == .needsManualRemoval(.disableSource))
            #expect(fake.current == "com.apple.keylayout.US")
            #expect(fake.bundleExists, "bundle MUST be kept when disabling fails")
            #expect(!fake.calls.contains("delete"))
        }

        // 6. Step 4 failure (process refuses to exit) -> keeps bundle & retries next launch.
        do {
            let fake = FakeIMEnv()
            fake.failStop = true
            let res = await InputMethodCleanup.run(duringTake: { false }, environment: fake.env())
            #expect(res == .retryNextLaunch(.stopProcess))
            #expect(fake.bundleExists && !fake.calls.contains("delete"))
        }

        // 7. Step 5 failure (delete throws) -> retries next launch.
        do {
            let fake = FakeIMEnv()
            fake.failDelete = true
            let res = await InputMethodCleanup.run(duringTake: { false }, environment: fake.env())
            #expect(res == .retryNextLaunch(.deleteBundle))
            #expect(fake.bundleExists)
        }
    }
}

@MainActor
private final class StubFormatter: TemplateFormatting {
    let result: NSAttributedString?
    init(result: NSAttributedString?) { self.result = result }
    func format(_ text: String, using template: DictationTemplate, vocabulary: [String]) async -> String? { result?.string }
    func formatStyled(_ text: String, using template: DictationTemplate, vocabulary: [String]) async -> NSAttributedString? { result }
}
