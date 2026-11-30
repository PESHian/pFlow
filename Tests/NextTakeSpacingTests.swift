import AppKit
import Testing
@testable import PFlow

/// A take right after the last one, in the same field (owner 2026-11-11, T3 Code): its space comes from
/// pFlow's own last words there, not from a caret the app reports inside them.
@MainActor
@Suite(.timeLimit(.minutes(1)))
struct NextTakeSpacingTests {
    private final class World {
        var current = "com.apple.keylayout.ABC"
        var sent: [InputMethodWire.Message] = []
        var read = ""
        let scratch = ScratchDefaults("pflow.im.next-take")
    }

    private func waitFor(_ seconds: Double, _ condition: () -> Bool) async -> Bool {
        let deadline = Date().addingTimeInterval(seconds)
        while Date() < deadline {
            if condition() { return true }
            try? await Task.sleep(for: .milliseconds(20))
        }
        return condition()
    }

    private func setUp(_ world: World, acted: Bool?) -> (TextInjector, InputMethodLink) {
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
        injector.personActed = { _ in acted }
        return (injector, link)
    }

    /// Fictional words. The box after the first take: paragraphs as single line breaks, as T3 Code shows them.
    private let firstTake = "The harbor lights glow.\n\nSeven kites drift over the dunes."
    private let box = "The harbor lights glow.\nSeven kites drift over the dunes."

    /// The first take into an empty box, landed; then the second take's first words, the app reporting
    /// its caret `early` characters before the end. The marks sent for the second take.
    private func secondTakeMarks(acted: Bool?, early: Int, sameField: Bool = true) -> [String] {
        let world = World()
        let (injector, link) = setUp(world, acted: acted)
        let field = AXUIElementCreateApplication(getpid())
        #expect(link.begin(id: "t1", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t1", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t1", field: field, value: "", caret: 0)
        injector.noteLanded(firstTake)
        world.sent.removeAll()
        world.read = box
        #expect(link.begin(id: "t2", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t2", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t2", field: sameField ? field : AXUIElementCreateApplication(1),
                                                value: box, caret: (box as NSString).length - early)
        #expect(injector.reconcileLive(session: "t2", transcript: "and the boats") == nil)
        return world.sent.filter { $0.kind == .mark }.compactMap(\.text)
    }

    @Test func theNextTakeGetsItsSpaceWhereverTheAppSaysTheCaretIs() {
        // The caret reported inside "dunes" (2 early), right after "the" (7 early), at the real end (0).
        for early in [2, 7, 0] {
            #expect(secondTakeMarks(acted: false, early: early) == [" and the boats"], "\(early) early")
        }
    }

    @Test func aKeyOrClickSinceTheLastTakeMeansTheReportedCaretAgain() {
        // The person may have put the caret anywhere: inside "dunes" is a word being edited, no space.
        #expect(secondTakeMarks(acted: true, early: 2) == ["and the boats"])
        // Nothing watching keys and clicks: nobody can say, so the same.
        #expect(secondTakeMarks(acted: nil, early: 2) == ["and the boats"])
    }

    @Test func anotherFieldMeansTheReportedCaretAgain() {
        #expect(secondTakeMarks(acted: false, early: 2, sameField: false) == ["and the boats"])
    }

    /// The first take after a click: nothing of pFlow's to go after, but the first live words show at
    /// the real end, away from the caret the app reported. The rest of the take is spaced from there.
    @Test func theFirstWordsShowWhereTheCaretReallyIs() async {
        let world = World()
        let (injector, link) = setUp(world, acted: true)
        injector.rememberMarksForTesting(.keeps, for: "com.example.writer")
        #expect(link.begin(id: "t", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t", field: AXUIElementCreateApplication(getpid()), value: box,
                                                caret: (box as NSString).length - 2)
        world.read = box
        #expect(injector.reconcileLive(session: "t", transcript: "and the boats") == nil)
        // The app puts them at its real caret, the end of the box.
        world.read = box + "and the boats"
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        let deadline = Date().addingTimeInterval(1)
        while Date() < deadline, world.sent.filter({ $0.kind == .mark }).count < 2 { try? await Task.sleep(for: .milliseconds(20)) }
        #expect(world.sent.filter { $0.kind == .mark }.compactMap(\.text) == ["and the boats", " and the boats"])
    }

    /// The same on the first take in an app this launch, whose first words pFlow takes back out once to
    /// check the app keeps them: where they showed is looked at before they go.
    @Test func theFirstWordsShowWhereTheCaretReallyIsOnTheFirstTakeInAnApp() async {
        let world = World()
        let (injector, link) = setUp(world, acted: true)
        #expect(link.begin(id: "t", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t", field: AXUIElementCreateApplication(getpid()), value: box,
                                                caret: (box as NSString).length - 2)
        world.read = box
        #expect(injector.reconcileLive(session: "t", transcript: "and the boats") == nil)
        world.read = box + "and the boats"
        link.receive(.init(.marked, take: "t", seq: 1, ok: true))
        #expect(await waitFor(1) { world.sent.contains { $0.kind == .cancel } }, "the first-take check takes them back out")
        world.read = box
        link.receive(.init(.cleared, take: "t", ok: true, reason: "gone"))
        #expect(await waitFor(1) { world.sent.filter { $0.kind == .mark }.count >= 2 })
        #expect(world.sent.filter { $0.kind == .mark }.compactMap(\.text) == ["and the boats", " and the boats"])
        #expect(injector.appMarks["com.example.writer"] == .keeps)
    }

    /// Escape (pressed to stop a wait or close a menu) moves no caret, so the next take still follows the
    /// last one; any other key, or a click, may have moved it.
    @Test func onlyEscapeLeavesTheCaretWhereThePersonLeftIt() {
        let watch = PersonInput(isTrusted: { false })
        watch.overrideWatching(true)
        watch.record(keyCode: 53, at: 10)
        #expect(watch.actedButEscape(since: 5) == false && watch.acted(since: 5) == true)
        watch.record(keyCode: nil, at: 20)
        #expect(watch.actedButEscape(since: 15) == true && watch.clicked(since: 15) == true)
        watch.record(keyCode: 0, at: 30)
        #expect(watch.actedButEscape(since: 25) == true && watch.clicked(since: 25) == false)
        watch.overrideWatching(false)
        #expect(watch.actedButEscape(since: 0) == nil && watch.clicked(since: 0) == nil, "nothing watching: nobody can say")
    }

    /// A take that landed at the end of a box whose app reported its caret inside the last word: what
    /// follows it there is nothing, so the next take gets no stray space after it either.
    @Test func whatFollowsALandedTakeIsReadFromTheField() {
        let world = World()
        let (injector, link) = setUp(world, acted: false)
        let field = AXUIElementCreateApplication(getpid())
        #expect(link.begin(id: "t1", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t1", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t1", field: field, value: box, caret: (box as NSString).length - 2)
        world.read = box + " Then the rain came."
        injector.noteLanded("Then the rain came.")
        world.sent.removeAll()
        let after = world.read
        #expect(link.begin(id: "t2", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t2", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t2", field: field, value: after, caret: (after as NSString).length - 3)
        #expect(injector.reconcileLive(session: "t2", transcript: "and the boats") == nil)
        #expect(world.sent.filter { $0.kind == .mark }.compactMap(\.text) == [" and the boats"])
    }

    @Test func aSecondLookAtTheFieldInTheSameTakeKeepsWhatItFollows() {
        let world = World()
        let (injector, link) = setUp(world, acted: false)
        let field = AXUIElementCreateApplication(getpid())
        #expect(link.begin(id: "t1", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t1", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t1", field: field, value: "", caret: 0)
        injector.noteLanded(firstTake)
        world.sent.removeAll()
        #expect(link.begin(id: "t2", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t2", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t2", field: field, value: box, caret: (box as NSString).length - 2)
        injector.recaptureForTesting()
        #expect(injector.reconcileLive(session: "t2", transcript: "and the boats") == nil)
        #expect(world.sent.filter { $0.kind == .mark }.compactMap(\.text) == [" and the boats"])
    }

    @Test func aFieldNoLongerEndingWithPFlowsWordsMeansTheReportedCaretAgain() {
        let world = World()
        let (injector, link) = setUp(world, acted: false)
        let field = AXUIElementCreateApplication(getpid())
        #expect(link.begin(id: "t1", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t1", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t1", field: field, value: "", caret: 0)
        injector.noteLanded(firstTake)
        world.sent.removeAll()
        // Something other than the person's keys changed the box (an app, Voice Control): its end is not pFlow's.
        let changed = box + " Sent from my phone"
        #expect(link.begin(id: "t2", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t2", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t2", field: field, value: changed, caret: (changed as NSString).length - 2)
        #expect(injector.reconcileLive(session: "t2", transcript: "and the boats") == nil)
        #expect(world.sent.filter { $0.kind == .mark }.compactMap(\.text) == ["and the boats"])
    }

    @Test func aTakeThatDidNotLandLeavesNothingToFollow() {
        let world = World()
        let (injector, link) = setUp(world, acted: false)
        let field = AXUIElementCreateApplication(getpid())
        #expect(link.begin(id: "t1", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t1", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t1", field: field, value: "", caret: 0)
        injector.noteLanded(firstTake)
        injector.forgetLanded()
        world.sent.removeAll()
        #expect(link.begin(id: "t2", bundle: "com.example.writer", readable: true))
        link.receive(.init(.client, take: "t2", bundle: "com.example.writer", provisional: false))
        injector.adoptInputMethodTakeForTesting(session: "t2", field: field, value: box, caret: (box as NSString).length - 2)
        #expect(injector.reconcileLive(session: "t2", transcript: "and the boats") == nil)
        #expect(world.sent.filter { $0.kind == .mark }.map(\.text) == ["and the boats"])
    }
}
