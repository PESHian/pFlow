import Foundation
import Testing
@testable import Yap

/// The key pressed while the last take is still being finished, and Escape while Apple Intelligence
/// works on a take (review 2026-11-11: the press was dropped without a sign; a long wait had no end).
@MainActor
private final class HeldInjector: TextInjecting {
    var targetApplicationName: String? = "TextEdit"
    var targetApplicationBundleID: String? = "com.apple.TextEdit"
    var targetCaptures = 0
    var delivering = false
    var letGo = false
    var landed: [String] = []
    func captureTarget() { targetCaptures += 1 }
    func deliver(_ text: String) async -> InjectionOutcome {
        delivering = true
        while !letGo { try? await Task.sleep(for: .milliseconds(10)) }
        delivering = false
        return .pasted
    }
    func noteLanded(_ text: String) { landed.append(text) }
}

/// A cleanup that goes on until it is stopped, then gives back the words as they were (as the real one does).
@MainActor
private final class EndlessCleaner: TranscriptCleaning {
    var isAvailable = true
    var started = false
    func process(_ text: String, cleanup: Bool, vocabulary: [String]) async -> String {
        started = true
        while !Task.isCancelled { try? await Task.sleep(for: .milliseconds(10)) }
        return text
    }
}

@MainActor
@Suite(.serialized, .timeLimit(.minutes(1)))
struct BusyPressTests {
    private func waitFor(_ seconds: Double, _ condition: () -> Bool) async -> Bool {
        let deadline = Date().addingTimeInterval(seconds)
        while Date() < deadline {
            if condition() { return true }
            try? await Task.sleep(for: .milliseconds(10))
        }
        return condition()
    }

    @Test func aPressWhileTheLastTakeGoesInStartsOnceItIsDone() async {
        let session = FakeSession()
        session.textToReturn = "the harbor lights"
        let injector = HeldInjector()
        let coordinator = makeCoordinator(session: session, injector: injector)
        await coordinator.toggle()
        let finishing = Task { await coordinator.finish() }
        #expect(await waitFor(2) { injector.delivering })
        coordinator.begin()
        #expect(coordinator.state == .inserting, "nothing starts over a take still going in")
        injector.letGo = true
        await finishing.value
        #expect(await waitFor(2) { coordinator.state == .recording }, "it starts the moment the last take is done")
        #expect(injector.targetCaptures == 2)
        #expect(injector.landed.count == 1, "the last take's words were seen to land")
        await coordinator.cancel()
    }

    @Test func lettingGoBeforeTheLastTakeIsDoneStartsNothing() async {
        let session = FakeSession()
        session.textToReturn = "the harbor lights"
        let injector = HeldInjector()
        let coordinator = makeCoordinator(session: session, injector: injector)
        await coordinator.toggle()
        let finishing = Task { await coordinator.finish() }
        #expect(await waitFor(2) { injector.delivering })
        coordinator.begin()
        await coordinator.finish()
        injector.letGo = true
        await finishing.value
        try? await Task.sleep(for: .milliseconds(200))
        #expect(coordinator.state == .idle)
        #expect(injector.targetCaptures == 1)
    }

    @Test func escapeTwiceWhileACleanupRunsPutsInTheWordsAsTheyWere() async {
        let session = FakeSession()
        session.textToReturn = "the harbor lights"
        let cleaner = EndlessCleaner()
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = RecordingCoordinator(
            session: session, injector: injector, history: FakeHistory(), hud: hud, sounds: FakeSounds(), cleaner: cleaner,
            cleanupEnabled: { true }, vocabulary: { [] }, deviceName: { "Test Mic" }, replacements: { [] }, formatter: nil,
            activeTemplate: { nil }, availableTemplates: { [] }, selectTemplate: { _ in }, liveTextMode: { .off })
        await coordinator.toggle()
        let finishing = Task { await coordinator.finish() }
        #expect(await waitFor(2) { cleaner.started })
        coordinator.handleEscape()
        #expect(hud.phases.last == .confirmStop, "the first press asks")
        coordinator.handleEscape()
        await finishing.value
        #expect(injector.delivered.count == 1)
        #expect(injector.delivered.first?.lowercased().contains("the harbor lights") == true)
    }
}
