import AppKit
import Testing
@testable import Yap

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
