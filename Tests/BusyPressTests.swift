import AppKit
import Foundation
import Testing
@testable import PFlow

/// The key pressed while the last take is still being finished, and Escape while Apple Intelligence
/// works on a take (review 2026-11-11: the press was dropped without a sign; a long wait had no end).
@MainActor
private final class HeldInjector: TextInjecting {
    var targetApplicationName: String? = "TextEdit"
    var targetApplicationBundleID: String? = "com.apple.TextEdit"
    var targetCaptures = 0
    var delivering = false
    var letGo = false
    var outcome: InjectionOutcome = .pasted
    func captureTarget() { targetCaptures += 1 }
    func deliver(_ text: String) async -> InjectionOutcome {
        delivering = true
        while !letGo { try? await Task.sleep(for: .milliseconds(10)) }
        delivering = false
        return outcome
    }
}

/// A cleanup that goes on until it is stopped or `done`, then gives back the words as they were (as the real one does).
@MainActor
private final class EndlessCleaner: TranscriptCleaning {
    var isAvailable = true
    var started = false
    var done = false
    func process(_ text: String, cleanup: Bool, vocabulary: [String]) async -> String {
        started = true
        while !Task.isCancelled, !done { try? await Task.sleep(for: .milliseconds(10)) }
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

    private func key(_ down: Bool, at time: TimeInterval) throws -> NSEvent {
        try #require(NSEvent.keyEvent(with: .flagsChanged, location: .zero, modifierFlags: NSEvent.ModifierFlags(rawValue: down ? 0x100010 : 0),
                                      timestamp: time, windowNumber: 0, context: nil, characters: "", charactersIgnoringModifiers: "",
                                      isARepeat: false, keyCode: 54))
    }

    private func coordinator(_ injector: any TextInjecting, hud: FakeHUD? = nil, cleaner: (any TranscriptCleaning)? = nil,
                             heard: String = "the harbor lights") -> RecordingCoordinator {
        let session = FakeSession()
        session.textToReturn = heard
        return RecordingCoordinator(
            session: session, injector: injector, history: FakeHistory(), hud: hud ?? FakeHUD(), sounds: FakeSounds(), cleaner: cleaner ?? FakeCleaner(),
            cleanupEnabled: { cleaner != nil }, vocabulary: { [] }, deviceName: { "Test Mic" }, replacements: { [] }, formatter: nil,
            activeTemplate: { nil }, availableTemplates: { [] }, selectTemplate: { _ in }, liveTextMode: { .off })
    }

    @Test func aHoldMadeWhileTheLastTakeFinishesStartsWhenItIsDone() throws {
        let monitor = ActivationKeyMonitor()
        defer { monitor.stop() }
        var effects: [RightCommandActivation.Effect] = []
        var busy = false
        monitor.recordingIsBusy = { busy }
        monitor.onActivation = { effects.append($0) }
        let t = ProcessInfo.processInfo.systemUptime
        monitor.modifierChanged(try key(true, at: t))
        busy = true
        monitor.modifierChanged(try key(false, at: t + 1))
        // Pressed again while that take is still being finished: nothing yet, and it is not lost.
        monitor.modifierChanged(try key(true, at: t + 1.2))
        #expect(effects == [.start, .finish])
        #expect(monitor.heldWhileBusy)
        busy = false
        monitor.lastTakeDone(startHeld: true)
        #expect(effects == [.start, .finish, .start], "the take starts the moment the last one is done")
        monitor.modifierChanged(try key(false, at: t + 3))
        #expect(effects == [.start, .finish, .start, .finish], "and its release finishes it")
    }

    @Test func lettingGoFirstOrACardStartsNothing() throws {
        for card in [false, true] {
            let monitor = ActivationKeyMonitor()
            defer { monitor.stop() }
            var effects: [RightCommandActivation.Effect] = []
            var busy = false
            monitor.recordingIsBusy = { busy }
            monitor.onActivation = { effects.append($0) }
            let t = ProcessInfo.processInfo.systemUptime
            monitor.modifierChanged(try key(true, at: t))
            busy = true
            monitor.modifierChanged(try key(false, at: t + 1))
            monitor.modifierChanged(try key(true, at: t + 1.2))
            // Let go before the last take is done, or that take ended on a card the person should read.
            if !card { monitor.modifierChanged(try key(false, at: t + 1.5)) }
            busy = false
            monitor.lastTakeDone(startHeld: !card)
            #expect(effects == [.start, .finish], card ? "a card" : "let go first")
            #expect(!monitor.heldWhileBusy)
        }
    }

    @Test func aShortcutOrClickDuringTheHoldIsNotADictation() throws {
        let monitor = ActivationKeyMonitor()
        defer { monitor.stop() }
        var effects: [RightCommandActivation.Effect] = []
        var busy = false
        monitor.recordingIsBusy = { busy }
        monitor.onActivation = { effects.append($0) }
        let t = ProcessInfo.processInfo.systemUptime
        monitor.modifierChanged(try key(true, at: t))
        busy = true
        monitor.modifierChanged(try key(false, at: t + 1))
        monitor.modifierChanged(try key(true, at: t + 1.2))
        // Command+A while the last take is still being finished, Command still held.
        let shortcut = try #require(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command, timestamp: t + 1.4, windowNumber: 0,
                                                    context: nil, characters: "a", charactersIgnoringModifiers: "a", isARepeat: false, keyCode: 0))
        monitor.otherKeyOrClickForTesting(shortcut)
        busy = false
        monitor.lastTakeDone(startHeld: true)
        #expect(effects.filter { $0 == .start }.count == 1, "no take that nobody asked for: \(effects)")
        #expect(!monitor.heldWhileBusy)
    }

    @Test func theKeyMonitorHearsWhetherTheLastTakeWentInQuietly() async {
        // Nothing heard: no card either, so a press held meanwhile may start.
        let quietEmpty = coordinator(HeldInjector(), heard: "")
        var toldEmpty: [Bool] = []
        quietEmpty.onIdle = { toldEmpty.append($0) }
        await quietEmpty.toggle()
        await quietEmpty.finish()
        #expect(await waitFor(2) { !toldEmpty.isEmpty })
        #expect(toldEmpty == [true])
        for (outcome, quiet) in [(InjectionOutcome.pasted, true), (.savedToHistory(.textChanged), false)] {
            let injector = HeldInjector()
            injector.outcome = outcome
            injector.letGo = true
            let coordinator = coordinator(injector)
            var told: [Bool] = []
            coordinator.onIdle = { told.append($0) }
            await coordinator.toggle()
            await coordinator.finish()
            #expect(await waitFor(2) { !told.isEmpty })
            #expect(told == [quiet], "\(outcome)")
        }
    }

    @Test func aTogglePressedWhileTheLastTakeGoesInStartsOnceItIsDone() async {
        for presses in [1, 2] {
            let injector = HeldInjector()
            let coordinator = coordinator(injector)
            await coordinator.toggle()
            let finishing = Task { await coordinator.finish() }
            #expect(await waitFor(2) { injector.delivering })
            for _ in 0..<presses { await coordinator.toggle() }
            #expect(coordinator.state == .inserting, "nothing starts over a take still going in")
            injector.letGo = true
            await finishing.value
            if presses == 1 {
                #expect(await waitFor(2) { coordinator.state == .recording }, "it starts the moment the last take is done")
                await coordinator.cancel()
            } else {
                try? await Task.sleep(for: .milliseconds(200))
                #expect(coordinator.state == .idle, "pressed again: no take")
            }
        }
    }

    @Test func escapeTwiceWhileACleanupRunsPutsInTheWordsAsTheyWere() async {
        let cleaner = EndlessCleaner()
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = coordinator(injector, hud: hud, cleaner: cleaner)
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

    @Test func oneEscapeAndThenTheCleanupEndsLeavesNoQuestionOnTheCapsule() async {
        let cleaner = EndlessCleaner()
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = coordinator(injector, hud: hud, cleaner: cleaner)
        await coordinator.toggle()
        let finishing = Task { await coordinator.finish() }
        #expect(await waitFor(2) { cleaner.started })
        coordinator.handleEscape()
        #expect(hud.phases.last == .confirmStop)
        cleaner.done = true
        await finishing.value
        let asked = hud.phases.lastIndex(of: .confirmStop) ?? 0
        #expect(hud.phases[(asked + 1)...].contains(.cleaning), "the capsule stops asking once the wait is over: \(hud.phases)")
    }
}
