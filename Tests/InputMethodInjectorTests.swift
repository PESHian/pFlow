import AppKit
import Testing
@testable import PFlow

/// pFlow Dictation through TextInjector, the way a take runs it: the first
/// marks looked for at the caret in the target (the 0.7 s check), and the end
/// of a take that commits through the input method only when that holds.
@MainActor
@Suite(.timeLimit(.minutes(1)))
struct InputMethodInjectorTests {
    private final class World {
        var current = "com.apple.keylayout.ABC"
        var sent: [InputMethodWire.Message] = []
        var read = "Dear Sam,"
        let scratch = ScratchDefaults("pflow.im.injector")
    }

    private func setUp(_ world: World) -> (TextInjector, InputMethodLink) {
        let link = InputMethodLink()
        link.enabled = { true }
        link.currentSource = { world.current }
        link.selectSource = { world.current = $0; return true }
        link.transmit = { world.sent.append($0); return true }
        link.defaults = world.scratch.defaults
        link.connectedForTesting = true
        let injector = TextInjector()
        injector.inputMethod = link
        injector.readTarget = { _ in world.read }
        injector.markedTextCheck = { nil }
        return (injector, link)
    }

    /// A take whose client is on probation (no activation came), its first words marked and acknowledged.
    private func probationTake(_ world: World) -> (TextInjector, InputMethodLink) {
        let (injector, link) = setUp(world)
        // Chrome keeps marked words (learned on its first take this launch).
        injector.rememberMarksForTesting(.keeps, for: "com.google.Chrome")
        #expect(link.begin(id: "t", bundle: "com.google.Chrome", readable: true))
        link.receive(.init(.client, take: "t", bundle: "com.google.Chrome", provisional: true))
        injector.adoptInputMethodTakeForTesting(session: "t", field: AXUIElementCreateApplication(getpid()), value: "Dear Sam,", caret: 9)
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor") == nil)
        #expect(world.sent.filter { $0.kind == .mark }.map(\.text) == [" the harbor"])
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        return (injector, link)
    }

    private func waitFor(_ seconds: Double, _ condition: () -> Bool) async -> Bool {
        let deadline = Date().addingTimeInterval(seconds)
        while Date() < deadline {
            if condition() { return true }
            try? await Task.sleep(for: .milliseconds(20))
        }
        return condition()
    }

    @Test func firstMarksSeenAtTheCaretConfirmTheTake() async {
        let world = World()
        let (injector, link) = probationTake(world)
        world.read = "Dear Sam, the harbor"
        #expect(await waitFor(0.5) { link.confirmed }, "seen at the caret: confirmed well inside the 0.7 s")
        withExtendedLifetime(injector) {}
        #expect(world.sent.contains(.init(.confirm, take: "t", seq: 1)))
        #expect(!world.sent.contains { $0.kind == .cancel })
    }

    @Test func firstMarksNeverSeenAreTakenBackAfterTheCheck() async {
        let world = World()
        let (injector, link) = probationTake(world)
        try? await Task.sleep(for: .milliseconds(500))
        #expect(!world.sent.contains { $0.kind == .cancel }, "not before the 0.7 s check is over")
        #expect(await waitFor(1) { world.sent.contains { $0.kind == .cancel } }, "then taken back out")
        #expect(!link.confirmed)
        link.receive(.init(.cleared, take: "t", ok: false, reason: "committed"))
        let final = await injector.finishInputMethod(session: "t", text: "The harbor.")
        #expect(final == .kept(.otherWindow), "not proven gone: no paste, the Copy card says why")
        #expect(!world.sent.contains { $0.kind == .commit })
    }

    /// Owner 2026-11-01, T3 Code: the first marks were not seen in time, taken back, and the client could
    /// not be read to prove them gone ("unread"): the whole take ended on the card. At the end, when the
    /// target field is still the app's focused one and reads exactly as at the start (twice), the
    /// finished text goes in once by the usual checked paste. The app committing them, another field
    /// focused, or the field holding anything new: the card, as before.
    @Test func anUnreadTakeBackIsProvenByTheFieldAtTheEnd() async {
        // (take-back reason, focused field the same, field text, the person acted, the field changes after
        // the first look, another app or desktop came forward)
        let cases: [(String, Bool, String, Bool?, Bool, Bool, LiveInlineFinal)] = [
            ("unread", true, "Dear Sam,", false, false, false, .notTyped),
            ("committed", true, "Dear Sam,", false, false, false, .kept(.otherWindow)),
            ("unread", false, "Dear Sam,", false, false, false, .kept(.otherWindow)),
            ("unread", true, "Dear Sam, Bye", false, false, false, .kept(.otherWindow)),
            ("unread", true, "Dear Sam,", true, false, false, .kept(.otherWindow)),
            ("unread", true, "Dear Sam,", nil, false, false, .kept(.otherWindow)),
            ("unread", true, "Dear Sam,", false, true, false, .kept(.otherWindow)),
            ("unread", true, "Dear Sam,", false, false, true, .kept(.otherWindow)),
        ]
        for (reason, focusedSame, read, acted, changes, moved, expected) in cases {
            let world = World()
            let (injector, link) = freshTake(world)
            world.read = read
            var looks = 0
            injector.focusedFieldNow = {
                looks += 1
                // The second look comes after the quarter-second wait: the field changed meanwhile.
                if changes, looks == 2 { world.read = "Dear Sam, Bye" }
                return focusedSame ? AXUIElementCreateApplication(getpid()) : AXUIElementCreateApplication(1)
            }
            injector.personActedSinceCapture = { acted }
            injector.focusMovedSinceCapture = { moved }
            link.receive(.init(.marked, take: "t", seq: 1, ok: true))
            #expect(await waitFor(2.5) { world.sent.contains { $0.kind == .cancel } })
            link.receive(.init(.cleared, take: "t", ok: false, reason: reason))
            let final = await injector.finishInputMethod(session: "t", text: "The harbor lights.")
            #expect(final == expected, "\(reason), focused \(focusedSame), field \(read), acted \(String(describing: acted)), changes \(changes), moved \(moved)")
            #expect(!world.sent.contains { $0.kind == .commit })
        }
    }

    @Test func firstMarksProvenGoneLetTheTakeGoOnAnotherWay() async {
        let world = World()
        let (injector, _) = probationTake(world)
        #expect(await waitFor(1.2) { world.sent.contains { $0.kind == .cancel } })
        let id = world.sent.last { $0.kind == .cancel }?.take
        (injector.inputMethod).receive(.init(.cleared, take: id, ok: true, reason: "gone"))
        let final = await injector.finishInputMethod(session: "t", text: "The harbor.")
        #expect(final == nil, "the take left the input method: the usual paths finish it")
        #expect(!world.sent.contains { $0.kind == .commit })
    }

    // MARK: Apps that hide their text (book writer, 0.3.20)

    /// A client activated for this take in the target app, its first words marked.
    private func freshTake(_ world: World) -> (TextInjector, InputMethodLink) {
        let (injector, link) = setUp(world)
        #expect(link.begin(id: "t", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t", field: AXUIElementCreateApplication(getpid()), value: "Dear Sam,", caret: 9)
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor") == nil)
        #expect(world.sent.filter { $0.kind == .mark }.map(\.text) == [" the harbor"])
        return (injector, link)
    }

    /// The app never shows the marks where pFlow can read them (or not in time). Taken back out and
    /// proven gone, the take goes on in pFlow's card, and the finished text goes in once at the end:
    /// no keys typed into a field whose text pFlow cannot check, so no half-typed words with a card.
    @Test func marksNeverSeenInAFreshClientGoOnInTheCard() async {
        let world = World()
        let (injector, link) = freshTake(world)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        #expect(await waitFor(1.5) { world.sent.contains { $0.kind == .cancel } })
        link.receive(.init(.cleared, take: "t", ok: true, reason: "gone"))
        #expect(await waitFor(1) { world.sent.contains { $0.kind == .end } })
        #expect(world.current == "com.apple.keylayout.ABC", "the person's source is back")
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor lights") == .unsupported, "the card shows the words")
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor lights glow") == nil, "said once")
        #expect(!injector.typedLive(session: "t"), "nothing typed live")
        #expect(await injector.finishInputMethod(session: "t", text: "The harbor lights glow.") == nil)
        #expect(injector.finalizeLive(session: "t", text: "The harbor lights glow.") == .notTyped, "the usual checked paste, once")
        #expect(!world.sent.contains { $0.kind == .commit })
    }

    /// Words the app committed itself and that could not come back out, shown exactly at the caret:
    /// they are selected there and the finished text goes over them (the whole text once). Not
    /// exactly there (the person's text changed): the card.
    @Test func committedWordsLeftAtTheCaretGetTheFinishedTextOverThem() async {
        for (exact, late) in [(true, false), (false, false), (false, true)] {
            let world = World()
            let (injector, link) = freshTake(world)
            let field = SimulatedTextField(exact || late ? "Dear Sam, the harbor" : "Dear Sam, the harbor!")
            // A field that answers from a late cache: the second read shows the words gone.
            if late { field.afterNextRead = { field.current.value = "Dear Sam," } }
            injector.leftWordsField = { field }
            injector.leftWordsSettle = {}
            link.receive(.init(.marked, take: "t", seq: 1, ok: true))
            #expect(await waitFor(1.5) { world.sent.contains { $0.kind == .cancel } })
            link.receive(.init(.cleared, take: "t", ok: false, reason: "committed"))
            #expect(await waitFor(1) { world.sent.contains { $0.kind == .end } })
            let final = await injector.finishInputMethod(session: "t", text: "The harbor lights.")
            if exact {
                guard case .replace(let own)? = final else { Issue.record("expected the finished text over the words: \(String(describing: final))"); continue }
                #expect(own.range == NSRange(location: 10, length: 10) && own.text == "the harbor", "the words, not the space before them")
                #expect(field.current.selection == own.range, "selected for the checked paste")
            } else {
                #expect(final == .kept(.otherWindow))
                #expect(field.current.selection != NSRange(location: 10, length: 10))
            }
        }
    }

    /// An app that types each mark in as typed text (no marked text): its first words, seen at the
    /// caret, are taken back once to check; they are still there, so nothing more is marked (no
    /// doubled words), pFlow Dictation stops, the finished text goes over those words at the end,
    /// and the app gets pFlow's card from then on (review S2).
    @Test func anAppThatTypesMarksInIsNeverMarkedTwice() async {
        let world = World()
        let (injector, link) = freshTake(world)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        world.read = "Dear Sam, the harbor"
        #expect(await waitFor(1) { world.sent.contains { $0.kind == .cancel } }, "the one check")
        link.receive(.init(.cleared, take: "t", ok: false, reason: "committed"))
        #expect(await waitFor(1) { world.sent.contains { $0.kind == .end } })
        #expect(!world.sent.contains { $0.kind == .confirm }, "never confirmed: nothing may commit")
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor lights") == .unsupported, "the card")
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor lights glow") == nil)
        #expect(world.sent.filter { $0.kind == .mark }.count == 1, "never marked again beside them")
        #expect(injector.appMarks["com.example.writer"] == .types)
        let field = SimulatedTextField("Dear Sam, the harbor")
        injector.leftWordsField = { field }
        injector.leftWordsSettle = {}
        guard case .replace(let own)? = await injector.finishInputMethod(session: "t", text: "The harbor lights glow.") else {
            Issue.record("the finished text goes over the typed words"); return
        }
        #expect(own.text == "the harbor")
    }

    /// An app with marked text: the check takes the first words back, they are gone, they come straight
    /// back and the take goes on; the next take in that app is not checked again.
    @Test func anAppThatKeepsMarksIsCheckedOnceAndTheWordsComeBack() async {
        let world = World()
        let (injector, link) = freshTake(world)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        world.read = "Dear Sam, the harbor"
        #expect(await waitFor(1) { world.sent.contains { $0.kind == .cancel } })
        world.read = "Dear Sam,"
        link.receive(.init(.cleared, take: "t", ok: true, reason: "gone"))
        #expect(await waitFor(1) { link.confirmed }, "confirmed after the check")
        #expect(world.sent.filter { $0.kind == .mark }.map(\.text) == [" the harbor", " the harbor"], "the words come straight back")
        #expect(injector.appMarks["com.example.writer"] == .keeps)
        #expect(!world.sent.contains { $0.kind == .end })

        // The next take in the same app: no check.
        world.sent.removeAll()
        world.read = "Dear Sam,"
        #expect(link.begin(id: "t2", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t2", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t2", field: AXUIElementCreateApplication(getpid()), value: "Dear Sam,", caret: 9)
        #expect(injector.reconcileLive(session: "t2", transcript: "the kites") == nil)
        let seq = link.take?.seq ?? 0
        link.receive(.init(.marked, take: "t2", seq: seq, ok: true))
        world.read = "Dear Sam, the kites"
        #expect(await waitFor(1) { link.confirmed })
        #expect(!world.sent.contains { $0.kind == .cancel }, "checked once per app")
    }

    /// Recognition failed mid-take: the words shown stay as they are and the person's source comes
    /// back at once, not at the next take (F5: pFlow's source was seen selected between takes).
    @Test func aTakeWithNoFinishedTextLetsTheInputMethodGo() {
        let world = World()
        let (injector, link) = freshTake(world)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        #expect(world.current == InputMethodWire.sourceID)
        injector.endLive(session: "t")
        #expect(world.sent.contains { $0.kind == .keep }, "the words shown stay as they are")
        #expect(world.sent.contains { $0.kind == .end })
        #expect(world.current == "com.apple.keylayout.ABC", "the person's source is back")
        #expect(link.take == nil)
        #expect(world.scratch.defaults.string(forKey: InputMethodLink.restoreKey) == nil)
    }

    /// A slow app shows the finished text late (its text read back 1.5 s behind, the book writer's
    /// shape): the paste counts as landed, never a card saying the app did not take it.
    @Test func aPasteThatShowsLateCountsAsLanded() async {
        let before = "Dear Sam,", after = "Dear Sam, The harbor."
        var reads = 0
        func run(landsAfter: Int, owned: Bool = true) async -> TextInjector.PasteSeen {
            reads = 0
            return await TextInjector.pasteSeen(reads: 20, late: TextInjector.lateReads,
                                                read: { reads += 1; return reads > landsAfter ? after : before },
                                                landed: { $0 == after }, asBefore: { $0 == before }, owned: { owned }, wait: {})
        }
        #expect(await run(landsAfter: 5) == .landed)
        #expect(await run(landsAfter: 45) == .landedLate, "shown 2.2 s after the paste")
        #expect(await run(landsAfter: 1000) == .notTaken, "never shown: not taken, after 1.5 s more")
        #expect(reads == 20 + 1 + TextInjector.lateReads)
        #expect(await run(landsAfter: 1000, owned: false) == .unconfirmed, "the clipboard changed meanwhile")
    }

    /// Confirmed, but at the end the target no longer shows the words: no commit through the input method.
    @Test func theEndCommitsOnlyWhileTheMarksStillShowAtTheCaret() async {
        let world = World()
        let (injector, link) = probationTake(world)
        world.read = "Dear Sam, the harbor"
        #expect(await waitFor(0.5) { link.confirmed })
        world.read = "Dear Sam,"
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .cancel } }
            link.receive(.init(.cleared, take: "t", ok: true, reason: "gone"))
        }
        let final = await injector.finishInputMethod(session: "t", text: "The harbor.")
        await answer.value
        #expect(!world.sent.contains { $0.kind == .commit }, "never committed over words that are not there")
        #expect(world.sent.contains { $0.kind == .cancel })
        #expect(final == .notTyped, "proven gone: the usual checked paste")
    }

    @Test func theEndCommitsWhenTheMarksShowAtTheCaret() async {
        let world = World()
        let (injector, link) = probationTake(world)
        world.read = "Dear Sam, the harbor"
        #expect(await waitFor(0.5) { link.confirmed })
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .commit } }
            world.read = "Dear Sam, The harbor."
            link.receive(.init(.committed, take: "t", ok: true, seen: true))
        }
        let final = await injector.finishInputMethod(session: "t", text: "The harbor.")
        await answer.value
        #expect(world.sent.filter { $0.kind == .commit }.map(\.text) == [" The harbor."])
        #expect(final == .applied)
    }

    /// T3 Code (VM 2026-11-03) took a commit with line breaks apart and scattered its letters: a finished
    /// text of several lines never goes in through the input method, even with the marks at the caret.
    /// The live words come back out and, proven gone, the checked paste puts it in.
    @Test func severalLinesAreNeverCommittedButPastedAfterTheLiveWordsComeBack() async {
        let world = World()
        let (injector, link) = probationTake(world)
        world.read = "Dear Sam, the harbor"
        #expect(await waitFor(0.5) { link.confirmed })
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .cancel } }
            world.read = "Dear Sam,"
            link.receive(.init(.cleared, take: "t", ok: true, reason: "gone"))
        }
        let final = await injector.finishInputMethod(session: "t", text: "NOTES\n\nSUMMARY\nThe harbor.")
        await answer.value
        #expect(!world.sent.contains { $0.kind == .commit }, "several lines are never committed")
        #expect(world.sent.contains { $0.kind == .cancel })
        #expect(final == .notTyped, "proven gone: the usual checked paste")
        #expect(InputMethodFinish.pastesInstead("One.\nTwo.") && InputMethodFinish.pastesInstead("One.\u{2029}Two."))
        #expect(!InputMethodFinish.pastesInstead("One line, the input method's commit."))
    }

    // MARK: Google Docs: a hidden box stands in for the page

    /// A take over a hidden box (Google Docs): the input method is bound and marks go out.
    private func standInTake(_ world: World) -> (TextInjector, InputMethodLink) {
        let (injector, link) = setUp(world)
        #expect(link.begin(id: "t", bundle: "com.google.Chrome"))
        link.receive(.init(.client, take: "t", bundle: "com.google.Chrome", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t", field: AXUIElementCreateApplication(getpid()), value: "\u{200B}\u{200B}", caret: 1, standIn: true)
        // What the real box reads, whatever the document holds and whatever goes in.
        world.read = "\u{200B}\u{200B}"
        return (injector, link)
    }

    /// The owner's Google Doc (0.3.22 (59), log 2026-11-08): the words never show in the hidden box, so
    /// pFlow took them back after 1.6 s and moved them to its card. They do show on the page.
    @Test func wordsKeepComingInAHiddenBoxThatNeverShowsThem() async {
        let world = World()
        let (injector, link) = standInTake(world)
        for (n, words) in ["the harbor", "the harbor lights", "the harbor lights glow"].enumerated() {
            #expect(injector.reconcileLive(session: "t", transcript: words) == nil, "no stop while the words do not show in the box")
            link.receive(.init(.marked, take: "t", seq: n + 1, ok: true))
        }
        #expect(world.sent.filter { $0.kind == .mark }.count == 3, "every update goes on the page, nothing is held back to be looked for")
        try? await Task.sleep(for: .milliseconds(1900))
        #expect(!world.sent.contains { $0.kind == .cancel }, "past the 1.6 s a web field gets, the words are still not taken back")
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor lights glow softly") == nil)
        #expect(injector.typedLive(session: "t"))
    }

    /// One line goes in through the input method, as anywhere else, without looking for it in the box.
    @Test func oneLineInAHiddenBoxIsCommittedWithoutLookingForIt() async {
        let world = World()
        let (injector, link) = standInTake(world)
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor") == nil)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .commit } }
            link.receive(.init(.committed, take: "t", ok: true, seen: false))
        }
        let final = await injector.finishInputMethod(session: "t", text: "The harbor.")
        await answer.value
        #expect(!world.sent.contains { $0.kind == .cancel }, "the words are not taken back first")
        #expect(world.sent.contains { $0.kind == .commit })
        #expect(final == .unconfirmed, "the box cannot show it: not a success claimed, and not a card either")
    }

    /// A report over a hidden box: the live words come out and the paste follows, when the only doubt
    /// left is that the box could not be read. 2 of the owner's 4 takes ended that way, on the card.
    @Test func aReportInAHiddenBoxIsPastedWhenTheBoxCannotBeRead() async {
        let world = World()
        let (injector, link) = standInTake(world)
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor") == nil)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .cancel } }
            link.receive(.init(.cleared, take: "t", ok: false, reason: "unread"))
        }
        let final = await injector.finishInputMethod(session: "t", text: "NOTES\n\nSUMMARY\nThe harbor.")
        await answer.value
        #expect(final == .notTyped, "the usual paste")
    }

    /// Escape pressed during the take (to stop a wait, say) is a key, not a click: the report still goes in.
    @Test func escapeDuringTheTakeDoesNotKeepTheReportOnTheCard() async {
        let world = World()
        let (injector, link) = standInTake(world)
        injector.personActed = { _ in true }
        injector.personClicked = { _ in false }
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor") == nil)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .cancel } }
            link.receive(.init(.cleared, take: "t", ok: false, reason: "unread"))
        }
        let final = await injector.finishInputMethod(session: "t", text: "NOTES\n\nSUMMARY\nThe harbor.")
        await answer.value
        #expect(final == .notTyped, "the usual paste")
    }

    /// A click in the document during the take can make Google Docs keep the live words itself: then
    /// "nothing marked" is no proof they are gone, and the report stays on the card (review 2026-11-11).
    @Test func aClickInTheHiddenBoxsPageKeepsTheReportOnTheCard() async {
        let world = World()
        let (injector, link) = standInTake(world)
        injector.personClicked = { _ in true }
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor") == nil)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .cancel } }
            link.receive(.init(.cleared, take: "t", ok: false, reason: "unread"))
        }
        let final = await injector.finishInputMethod(session: "t", text: "NOTES\n\nSUMMARY\nThe harbor.")
        await answer.value
        #expect(final != .notTyped, "never pasted beside words the page may have kept")
    }

    /// Chrome just opened: no field when the take began, the box known only by the end of it.
    @Test func aBoxKnownOnlyAtTheEndOfTheTakeStillLetsThePasteGo() async {
        let world = World()
        let (injector, link) = setUp(world)
        #expect(link.begin(id: "t", bundle: "com.google.Chrome"))
        link.receive(.init(.client, take: "t", bundle: "com.google.Chrome", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t", field: AXUIElementCreateApplication(getpid()), value: "", caret: 0, standIn: false, noField: true)
        var boxByNow = false
        injector.fieldIsStandInNow = { boxByNow }
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor") == nil)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .cancel } }
            boxByNow = true
            link.receive(.init(.cleared, take: "t", ok: false, reason: "unread"))
        }
        let final = await injector.finishInputMethod(session: "t", text: "NOTES\n\nThe harbor.")
        await answer.value
        #expect(final == .notTyped, "known by now to be a hidden box: the paste goes")
    }

    /// The same doubt in a field that can be read is still a doubt, and a client that still marks the
    /// words is one even in a hidden box: a paste beside them would put the words in twice.
    @Test func onlyAnUnreadableBoxLetsThePasteGoWithoutProof() async {
        let world = World()
        let (injector, link) = standInTake(world)
        #expect(injector.reconcileLive(session: "t", transcript: "the harbor") == nil)
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        let answer = Task { @MainActor in
            _ = await self.waitFor(2) { world.sent.contains { $0.kind == .cancel } }
            link.receive(.init(.cleared, take: "t", ok: false, reason: "stillMarked"))
        }
        let held = await injector.finishInputMethod(session: "t", text: "NOTES\n\nThe harbor.")
        await answer.value
        #expect(held == .kept(.otherWindow), "still marked: never pasted beside them")

        let readable = World()
        let (other, otherLink) = probationTake(readable)
        readable.read = "Dear Sam, the harbor"
        #expect(await waitFor(0.5) { otherLink.confirmed })
        let otherAnswer = Task { @MainActor in
            _ = await self.waitFor(2) { readable.sent.contains { $0.kind == .cancel } }
            otherLink.receive(.init(.cleared, take: "t", ok: false, reason: "unread"))
        }
        let refused = await other.finishInputMethod(session: "t", text: "NOTES\n\nThe harbor.")
        await otherAnswer.value
        #expect(refused == .kept(.otherWindow), "a field pFlow can read: unread is still no proof")
    }

    /// The real pages around the field in a real Google Doc (Chrome and Safari alike): a blank frame in the document's page.
    @Test func aHiddenBoxIsKnownByItsBlankFrameInsideTheEditor() {
        let blank = URL(string: "about:blank")!, doc = URL(string: "https://docs.google.com/document/d/abc/edit?tab=t.0")!
        #expect(FocusedElement.isStandIn(pagesUpward: [blank, doc]))
        #expect(FocusedElement.isStandIn(pagesUpward: [blank, URL(string: "https://docs.google.com/document/u/0/d/abc/edit")!]))
        #expect(!FocusedElement.isStandIn(pagesUpward: [doc]), "a box in the document's own page (comments, find) is a real box")
        #expect(!FocusedElement.isStandIn(pagesUpward: [doc, blank]))
        #expect(!FocusedElement.isStandIn(pagesUpward: [URL(string: "https://docs.google.com/frame")!, doc]), "a frame with a page of its own is a real box")
        #expect(!FocusedElement.isStandIn(pagesUpward: [blank, URL(string: "https://example.com/document/d/abc")!]), "only that editor")
        #expect(!FocusedElement.isStandIn(pagesUpward: [blank, URL(string: "https://mail.google.com/mail/u/0/")!]), "other sites use blank frames too")
        #expect(!FocusedElement.isStandIn(pagesUpward: [blank, URL(string: "https://docs.google.com/spreadsheets/d/abc/edit")!]), "only what was checked")
        #expect(!FocusedElement.isStandIn(pagesUpward: []))
    }

    /// What a take may rely on: a hidden box says nothing of the page, not even where its caret is.
    @Test func aHiddenBoxGivesNoTextAndNoCaret() {
        let caret = CFRange(location: 1, length: 0)
        let box = TextInjector.fieldView(standIn: true, unreadable: false, value: "\u{200B}\u{200B}", selection: caret)
        #expect(box.unreadable && box.value == nil && box.selection == nil, "or a caret that moves inside the box refuses the paste")
        let field = TextInjector.fieldView(standIn: false, unreadable: false, value: "Dear Sam,", selection: caret)
        #expect(!field.unreadable && field.value == "Dear Sam," && field.selection?.location == 1)
        let vscode = TextInjector.fieldView(standIn: false, unreadable: true, value: "", selection: caret)
        #expect(vscode.unreadable && vscode.value == nil && vscode.selection?.location == 1, "an unreadable field keeps its caret, as before")
    }

    /// The false card: a paste that went in, in a box that only ever holds invisible characters.
    @Test func aBoxOfInvisibleCharactersDoesNotProveAPasteWasRefused() {
        #expect(!TextInjector.readsAsBeforeWithText("\u{200B}\u{200B}", before: "\u{200B}\u{200B}"))
        #expect(!TextInjector.readsAsBeforeWithText("", before: ""))
        #expect(TextInjector.readsAsBeforeWithText("Dear Sam,", before: "Dear Sam,"), "a field a person can read still proves it")
        #expect(!TextInjector.readsAsBeforeWithText("Dear Sam, hello", before: "Dear Sam,"))
    }

    // MARK: No activation: trying harder before the other paths

    /// A take in an app that sends no activation (no probation: the target cannot be read), its
    /// attach state asked through TextInjector every 0.1 s on pFlow's clock, as the coordinator does.
    private final class Bounces {
        let world = World()
        var now: TimeInterval = 50
        var selects: [String] = []
        let injector: TextInjector
        let link: InputMethodLink
        let begun: TimeInterval

        @MainActor init(_ test: InputMethodInjectorTests) {
            (injector, link) = test.setUp(world)
            begun = now
            link.clock = { [unowned self] in now }
            link.selectSource = { [unowned self] in selects.append($0); world.current = $0; return true }
            _ = link.begin(id: "t", bundle: "com.t3tools.t3code")
            injector.adoptInputMethodTakeForTesting(session: "t", field: AXUIElementCreateApplication(getpid()), value: "", caret: 0)
        }

        /// Asks once more, 0.1 s later.
        @MainActor func tick() -> LiveInlineStart {
            now += 0.1
            return injector.retryLive(session: "t")
        }

        var pflowSelects: Int { selects.filter { $0 == InputMethodWire.sourceID }.count }
        var rebinds: [InputMethodWire.Message] { world.sent.filter { $0.kind == .rebind } }
    }

    /// Three bounces (the person's source, then pFlow's again), all inside the same wait as before:
    /// the other paths take over no later than they did with one.
    @Test func noActivationGetsThreeBouncesWithinTheSameWait() {
        let take = Bounces(self)
        var result = LiveInlineStart.waiting
        while result == .waiting, take.now - take.begun < 5 { result = take.tick() }
        let pflow = InputMethodWire.sourceID, person = "com.apple.keylayout.ABC"
        #expect(take.selects == [pflow, person, pflow, person, pflow, person, pflow, person],
                "three bounces, then the person's source back for the other paths")
        #expect(result != .waiting && result != .typing)
        // The wait the person had before this change: 1.8 s, asked every 0.1 s.
        #expect(take.now - take.begun <= 1.9 + 1e-9, "no later than the 1.8 s wait")
        #expect(take.rebinds.count == 3, "each re-selection binds only activations after it")
        let times = take.rebinds.compactMap(\.at)
        #expect(times.count == 3 && times == times.sorted() && Set(times).count == 3)
    }

    /// An activation while the person's source is selected is a late one and never binds; the one
    /// after pFlow's source is selected again (here the second bounce) does, and live words start.
    @Test func anActivationAfterALaterBounceIsUsed() {
        let take = Bounces(self)
        while take.selects.count < 4, take.now - take.begun < 5 { #expect(take.tick() == .waiting) }
        #expect(take.world.current == "com.apple.keylayout.ABC", "second bounce: the person's source is selected")
        take.link.receive(.init(.client, take: "t", bundle: "com.t3tools.t3code", uid: "late"))
        #expect(take.tick() == .waiting, "not bound while the person's source is selected")
        while take.pflowSelects < 3, take.now - take.begun < 5 { #expect(take.tick() == .waiting) }
        take.link.receive(.init(.client, take: "t", bundle: "com.t3tools.t3code", uid: "fresh"))
        #expect(take.tick() == .typing)
        #expect(take.now - take.begun < 1.8, "in the field before the old fallback time")
    }

    /// The person changes the source between two bounces: no more bounces, the other paths.
    @Test func aSourceThePersonChangesBetweenBouncesIsRespected() {
        let take = Bounces(self)
        while take.pflowSelects < 2, take.now - take.begun < 5 { #expect(take.tick() == .waiting) }
        let before = take.selects
        take.world.current = "com.apple.keylayout.Dvorak"
        var result = LiveInlineStart.waiting
        while result == .waiting, take.now - take.begun < 5 { result = take.tick() }
        #expect(take.selects == before, "nothing selected over the person's choice")
        #expect(take.world.current == "com.apple.keylayout.Dvorak")
        #expect(take.now - take.begun < 1.5, "the next bounce sees the change and stops the wait early")
    }
}

