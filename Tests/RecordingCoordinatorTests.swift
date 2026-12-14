import Testing
import IOKit.pwr_mgt
import Foundation
@testable import PFlow

// The capture script has separate gates for opening and draining audio. Tests
// can interrupt either point and inspect the take attached to each revision.
@MainActor
final class FakeSession: DictationSessioning {
    enum Failure: Error { case start, stop }
    private struct Capture {
        let token: String
        let streams: Bool
        var revision = 0
    }
    private var capture: Capture?
    private var calls: [Bool] = []
    var take: String? { capture?.token }
    var live: Bool? { capture?.streams }
    var startCalled: Int { calls.filter { $0 }.count }
    var stopCalled: Int { calls.filter { !$0 }.count }
    var paused = false
    var textToReturn = "hello world"
    var finishedEngine = TranscriptionEngine.apple
    var startError: Error?, stopError: Error?
    var suspendStart = false, suspendStop = false
    var startGate: CheckedContinuation<Void, Never>?, stopGate: CheckedContinuation<Void, Never>?
    var onStop: (() -> Void)?
    var onLevel: ((Float) -> Void)?, onTranscript: ((TranscriptUpdate) -> Void)?
    var onLiveStopped: (() -> Void)?, onMicrophoneLost: (() -> Void)?

    func update(_ text: String, isFinal: Bool) -> TranscriptUpdate {
        let frame = TranscriptUpdate(session: capture?.token ?? "", sequence: capture?.revision ?? 0,
                                     text: text, isFinal: isFinal)
        capture?.revision += 1
        return frame
    }
    func emit(_ text: String) {
        let frame = update(text, isFinal: false)
        onTranscript?(frame)
    }
    func start(take: String, live: Bool) async throws {
        capture = Capture(token: take, streams: live)
        calls.append(true)
        if suspendStart {
            await withCheckedContinuation { continuation in startGate = continuation }
        }
        if let failure = startError { throw failure }
    }
    func stop() async throws -> TranscriptUpdate {
        calls.append(false)
        if suspendStop {
            await withCheckedContinuation { continuation in stopGate = continuation }
        }
        onStop?()
        if let failure = stopError { throw failure }
        return update(textToReturn, isFinal: true)
    }
    func setCapturePaused(_ paused: Bool) throws {
        self.paused = paused
    }
}

// Each delivery records its rich text alongside its plain text so the tests
// cannot accidentally pair formatting from a different insertion.
@MainActor
final class FakeInjector: TextInjecting {
    private var attempts: [(String, NSAttributedString?)] = []
    var delivered: [String] { attempts.map { $0.0 } }
    var receivedFormatting: [NSAttributedString?] { attempts.map { $0.1 } }
    var onDeliver: (() -> Void)?
    var outcome = InjectionOutcome.pasted
    var targetApplicationName: String? = "TextEdit", targetApplicationBundleID: String? = "com.apple.TextEdit"
    private(set) var targetCaptures: Int = 0

    func captureTarget() {
        targetCaptures += 1
    }
    func deliver(_ text: String, formatted: NSAttributedString?) async -> InjectionOutcome {
        onDeliver?()
        attempts.append((text, formatted))
        return outcome
    }
    func deliver(_ text: String) async -> InjectionOutcome {
        onDeliver?()
        attempts.append((text, nil))
        return outcome
    }
}

@MainActor
final class FakeHistory: HistoryStoring {
    private struct SavedTake {
        var words: String
        var seconds: Double?
        var source: String?
        var spoken: Int?
        var application: String?
        var bundleID: String?
    }
    private var takes: [SavedTake] = []
    var applications: [String?] { takes.map { $0.bundleID } }
    var spokenCounts: [Int?] { takes.map { $0.spoken } }
    var durations: [Double?] { takes.map { $0.seconds } }
    var saved: [String] { takes.map { $0.words } }

    func save(text: String, duration: Double?, device: String?, spokenWordCount: Int?, applicationName: String?, applicationBundleID: String?) {
        let entry = SavedTake(words: text, seconds: duration, source: device,
                              spoken: spokenWordCount, application: applicationName, bundleID: applicationBundleID)
        takes.append(entry)
    }
}

// Keep one ordered display trace. Each assertion projects the events it needs;
// adding a HUD operation does not require another independent recording array.
@MainActor
final class FakeHUD: HUDControlling {
    private enum DisplayEvent {
        case opened(Bool), phase(HUDPhase), words(String), note(String?), preview(Bool)
        case hidden(Double), copy(String), reason(String?), accessibility(Bool), template(String?)
    }
    private var trace: [DisplayEvent] = []
    private func values<T>(_ project: (DisplayEvent) -> T?) -> [T] { trace.compactMap(project) }
    var shown: Int { previews.count }
    var hidden: Int { hideDelays.count }
    var previews: [Bool] { values { if case .opened(let x) = $0 { return x }; return nil } }
    var phases: [HUDPhase] { values { if case .phase(let x) = $0 { return x }; return nil } }
    var partials: [String] { values { if case .words(let x) = $0 { return x }; return nil } }
    var notes: [String?] { values { if case .note(let x) = $0 { return .some(x) }; return nil } }
    var cards: [Bool] { values { if case .preview(let x) = $0 { return x }; return nil } }
    var hideDelays: [Double] { values { if case .hidden(let x) = $0 { return x }; return nil } }
    var offers: [String] { values { if case .copy(let x) = $0 { return x }; return nil } }
    var reasons: [String?] { values { if case .reason(let x) = $0 { return .some(x) }; return nil } }
    var accessibilityOffers: [Bool] { values { if case .accessibility(let x) = $0 { return x }; return nil } }
    var templateNames: [String?] { values { if case .template(let x) = $0 { return .some(x) }; return nil } }
    var livePreview: Bool {
        values { event in
            switch event {
            case .opened(let visible), .preview(let visible): return visible
            default: return nil
            }
        }.last ?? false
    }
    var onConfirm: (() -> Void)?, onCancel: (() -> Void)?
    func show(device: String?, livePreview: Bool) { trace.append(.opened(livePreview)) }
    func setPhase(_ phase: HUDPhase) { trace.append(.phase(phase)) }
    func setPartial(_ text: String) { trace.append(.words(text)) }
    func setLiveNote(_ note: String?) { trace.append(.note(note)) }
    func setLivePreview(_ on: Bool) { trace.append(.preview(on)) }
    func hide(after seconds: Double) { trace.append(.hidden(seconds)) }
    func offerCopy(_ text: String) { trace.append(.copy(text)) }
    func setReason(_ reason: String?) { trace.append(.reason(reason)) }
    func setNeedsAccessibility(_ on: Bool) { trace.append(.accessibility(on)) }
    func setTemplateName(_ name: String?) { trace.append(.template(name)) }
    func setActions(onConfirm: @escaping () -> Void, onCancel: @escaping () -> Void) {
        (self.onConfirm, self.onCancel) = (onConfirm, onCancel)
    }
    func setLevel(_ level: Float) { }
}

final class FakeSounds: SoundPlaying {
    private(set) var cues: [Bool] = []
    func playStart() { cues.append(true) }
    func playStop() { cues.append(false) }
}

@MainActor
final class FakeCleaner: TranscriptCleaning {
    private struct Request { let text: String; let cleanup: Bool; let vocabulary: [String] }
    private var requests: [Request] = []
    var cleaned: [String] { requests.map { $0.text } }
    var isAvailable: Bool = true
    var transform: (String) -> String = { input in input }
    var choices: [Int: String] = [:]
    var keeps: Set<Int> = []
    private var dictionaryRequests: [String] = []
    var dictionaryCalls: Int { dictionaryRequests.count }

    func process(_ text: String, cleanup: Bool, vocabulary: [String]) async -> String {
        requests.append(Request(text: text, cleanup: cleanup, vocabulary: vocabulary))
        return transform(text)
    }
    func dictionaryChoices(_ text: String, candidates: [DictionaryCorrection.Candidate]) async -> [Int: String] {
        dictionaryRequests.append(text)
        var answer = choices
        for candidate in candidates where keeps.contains(candidate.id) && answer[candidate.id] == nil {
            answer[candidate.id] = candidate.forms.first
        }
        return answer
    }
}

@MainActor
func makeCoordinator(
    session: FakeSession? = nil, injector: (any TextInjecting)? = nil,
    history: FakeHistory? = nil, hud: FakeHUD? = nil, cleaner: FakeCleaner? = nil,
    cleanupEnabled: Bool = false, vocabulary: [String] = [],
    replacements: [DictionaryReplacement] = [], formatter: TemplateFormatting? = nil,
    activeTemplate: @escaping () -> DictationTemplate? = { nil },
    availableTemplates: @escaping () -> [DictationTemplate] = { [] },
    selectTemplate: @escaping (DictationTemplate) -> Void = { _ in },
    liveTextMode: @escaping () -> LiveTextMode = { .off },
    textModelAvailability: @escaping () -> TextModelAvailability = { TextModelAvailability(supported: true, filesPresent: true, enabled: true) },
    clock: @escaping () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }
) -> RecordingCoordinator {
    // Resolve optional spies once, so all closures use the same test services.
    let capture = session ?? FakeSession()
    let insertion: any TextInjecting = injector ?? FakeInjector()
    let archive = history ?? FakeHistory()
    let display = hud ?? FakeHUD()
    let editing = cleaner ?? FakeCleaner()
    return RecordingCoordinator(session: capture, injector: insertion, history: archive,
        hud: display, sounds: FakeSounds(), cleaner: editing,
        cleanupEnabled: { cleanupEnabled }, vocabulary: { vocabulary }, deviceName: { "Test Mic" },
        replacements: { replacements }, formatter: formatter, activeTemplate: activeTemplate,
        availableTemplates: availableTemplates, selectTemplate: selectTemplate,
        liveTextMode: liveTextMode, textModelAvailability: textModelAvailability, clock: clock)
}

@MainActor
struct RecordingCoordinatorTests {
    enum End: CaseIterable { case paste, card, cancel, short, startFailure, engineFailure, empty, quit }

    @Test(arguments: End.allCases)
    func displayAwakeOnlyDuringTake(_ end: End) async throws {
        let session = FakeSession(), injector = FakeInjector()
        let coordinator = makeCoordinator(session: session, injector: injector)
        #expect(coordinator.displayAssertion == nil)
        if end == .startFailure { session.startError = FakeSession.Failure.start }
        if end == .engineFailure { session.stopError = FakeSession.Failure.stop }
        if end == .empty { session.textToReturn = "" }
        if end == .card {
            injector.outcome = .refused(Delivery.decide(DeliveryFacts(keyDownApp: 1, frontApp: 2)))
        }
        coordinator.begin()
        let id = try #require(coordinator.displayAssertion?.id)
        #expect(IOPMAssertionCopyProperties(id) != nil)
        coordinator.begin()
        #expect(coordinator.displayAssertion?.id == id)
        session.onStop = { #expect(IOPMAssertionCopyProperties(id) != nil) }
        injector.onDeliver = { #expect(IOPMAssertionCopyProperties(id) != nil) }
        switch end {
        case .cancel: await coordinator.cancel()
        case .short: await coordinator.discardTooShort()
        case .quit: coordinator.prepareForTermination()
        case .startFailure:
            for _ in 0..<100 where coordinator.state != .idle { await Task.yield() }
        default: await coordinator.finish()
        }
        #expect(coordinator.displayAssertion == nil)
        #expect(IOPMAssertionCopyProperties(id) == nil)
        if end == .paste {
            await coordinator.toggle()
            let next = try #require(coordinator.displayAssertion?.id)
            session.onStop = { #expect(IOPMAssertionCopyProperties(next) != nil) }
            #expect(IOPMAssertionCopyProperties(next) != nil)
            await coordinator.cancel()
            #expect(IOPMAssertionCopyProperties(next) == nil)
        }
    }

    @Test func finishedParakeetTakePreservesOrdinaryWordsAndSkipsMeaningModel() async {
        for engine in [TranscriptionEngine.parakeet, .apple] {
            let session = FakeSession()
            session.finishedEngine = engine
            session.textToReturn = "Candle wicks. WIX login. Senten."
            let cleaner = FakeCleaner(), injector = FakeInjector()
            let coordinator = makeCoordinator(session: session, injector: injector, cleaner: cleaner,
                replacements: [.init(heard: "wicks", replacement: "Wix"), .init(heard: "Senten", replacement: "Sinton")])
            await coordinator.toggle()
            await coordinator.finish()
            #expect(cleaner.dictionaryCalls == (engine == .parakeet ? 0 : 1))
            #expect(injector.delivered == [engine == .parakeet
                ? "Candle wicks. Wix login. Sinton." : "Candle Wix. Wix login. Sinton."])
        }
    }

    @Test func dictionaryMeaningAndCaseWithCleanupOnAndOff() async {
        for cleanup in [false, true] {
            for available in [false, true] {
                let session = FakeSession()
                session.textToReturn = "Set up WIX authentication. I lit several Wix on a candle."
                let cleaner = FakeCleaner()
                cleaner.isAvailable = available
                cleaner.choices = [1: "wicks"]
                let injector = FakeInjector()
                let coordinator = makeCoordinator(session: session, injector: injector, cleaner: cleaner,
                    cleanupEnabled: cleanup, replacements: [.init(heard: "wicks", replacement: "Wix")])
                await coordinator.toggle()
                await coordinator.finish()
                #expect(injector.delivered == [available
                    ? "Set up Wix authentication. I lit several wicks on a candle."
                    : "Set up Wix authentication. I lit several Wix on a candle."])
                #expect(cleaner.dictionaryCalls == (available ? 1 : 0))
            }
        }
    }

    @Test func explicitReplacementsWinAfterCleanupAndWorkWithoutTheModel() async {
        let rules = [DictionaryReplacement(heard: "Senten", replacement: "Sinton"),
                     DictionaryReplacement(heard: "sent in", replacement: "Sinton")]
        for available in [false, true] {
            let session = FakeSession()
            session.textToReturn = "Senten said sent in"
            let injector = FakeInjector()
            let history = FakeHistory()
            let cleaner = FakeCleaner()
            cleaner.isAvailable = available
            cleaner.transform = { _ in "SENTEN said sent in." }
            let coordinator = makeCoordinator(session: session, injector: injector, history: history,
                cleaner: cleaner, cleanupEnabled: true, replacements: rules)
            await coordinator.toggle()
            await coordinator.finish()
            #expect(injector.delivered == [available ? "Sinton said Sinton." : "Sinton said Sinton"])
            #expect(history.saved == injector.delivered)
        }
    }

    @Test func usageKeepsSpokenWordsOriginalAppAndRecordingOnlyTime() async {
        var now: TimeInterval = 100
        let session = FakeSession()
        session.textToReturn = "um one two three"
        let injector = FakeInjector()
        let history = FakeHistory()
        let cleaner = FakeCleaner()
        cleaner.transform = { _ in now = 700; return "One two three." }
        let coordinator = makeCoordinator(session: session, injector: injector, history: history,
                                          cleaner: cleaner, cleanupEnabled: true, clock: { now })
        await coordinator.toggle()
        injector.targetApplicationBundleID = "com.apple.Safari"
        now = 160
        await coordinator.finish()
        #expect(history.durations == [60])
        #expect(history.spokenCounts == [4])
        #expect(history.applications == ["com.apple.TextEdit"])
        #expect(history.saved == ["One two three."])
    }
    @Test func failedStartShowsErrorAndAllowsRetry() async {
        let session = FakeSession()
        session.startError = FakeSession.Failure.start
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = makeCoordinator(session: session, injector: injector, hud: hud)
        await coordinator.toggle()
        #expect(coordinator.state == .idle)
        #expect(hud.phases.last == .failed)
        #expect(hud.reasons.last == RecordingCoordinator.startFailedNote)
        #expect(hud.livePreview)
        #expect(hud.hideDelays == [RecordingCoordinator.noteSeconds], "the card with the reason goes after a few seconds")
        #expect(session.stopCalled == 1)
        #expect(injector.delivered.isEmpty)
        session.startError = nil
        await coordinator.toggle()
        #expect(coordinator.state == .recording)
        await coordinator.finish()
        #expect(injector.delivered == ["hello world"])
    }
    /// The start fails after the key is already up (a short tap, a damaged Whisper model): the card
    /// says why and stays its few seconds, and a press while that stop runs starts no take that the
    /// key could no longer stop (hunt H2).
    @Test func aStartThatFailsAfterTheKeyIsUpKeepsItsCardAndStartsNothing() async {
        let session = FakeSession()
        session.suspendStart = true
        session.startError = FakeSession.Failure.start
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = makeCoordinator(session: session, injector: injector, hud: hud)
        coordinator.begin()
        while session.startGate == nil { await Task.yield() }
        let finish = Task { await coordinator.finish() }
        while coordinator.state == .recording { await Task.yield() }
        // A press queued while the failed start winds down runs before the stop resumes.
        session.onStop = { session.suspendStart = false; Task { @MainActor in coordinator.begin() } }
        session.startGate?.resume()
        await finish.value
        for _ in 0..<10 { await Task.yield() }
        #expect(hud.phases.last == .failed)
        #expect(hud.reasons.last == RecordingCoordinator.startFailedNote)
        #expect(hud.hideDelays == [RecordingCoordinator.noteSeconds], "not hidden at once: \(hud.hideDelays)")
        #expect(session.startCalled == 1, "no second take")
        #expect(coordinator.state == .idle)
        #expect(injector.delivered.isEmpty)
        session.onStop = nil
        session.startError = nil
        session.suspendStart = false
        await coordinator.toggle()
        #expect(coordinator.state == .recording, "the next press works")
        await coordinator.finish()
        #expect(injector.delivered == ["hello world"])
    }

    /// Audio missed while recognition got ready, a microphone that stopped partway, a speech model
    /// not on this Mac: each says so in plain words, and what was heard is kept in History with
    /// Copy, never put in as if whole (hunt H5, H6).
    @Test func missedAudioAndAMissingModelAreSaidPlainly() async {
        for (error, note, saved) in [(TranscriptionError.audioDropped(kept: "harbor lights glow"), RecordingCoordinator.droppedNote, true),
                                     (.microphoneLost(kept: "harbor lights"), RecordingCoordinator.microphoneLostNote, true),
                                     (.microphoneLost(kept: ""), RecordingCoordinator.microphoneLostNote, false),
                                     (.audioDropped(kept: ""), RecordingCoordinator.droppedNote, false)] {
            let session = FakeSession()
            session.stopError = error
            let injector = FakeInjector(), hud = FakeHUD(), history = FakeHistory()
            let coordinator = makeCoordinator(session: session, injector: injector, history: history, hud: hud)
            await coordinator.toggle()
            await coordinator.finish()
            #expect(hud.reasons.last == note, "\(error)")
            #expect(injector.delivered.isEmpty)
            #expect(history.saved.count == (saved ? 1 : 0))
            #expect(hud.livePreview, "the card says it")
        }
        let session = FakeSession()
        session.startError = TranscriptionError.modelNotReady
        let hud = FakeHUD()
        let coordinator = makeCoordinator(session: session, injector: FakeInjector(), hud: hud)
        await coordinator.toggle()
        #expect(hud.reasons.last == RecordingCoordinator.modelNotReadyNote)
        #expect(hud.phases.last == .failed)
    }

    /// The key comes up while the failed start is still stopping its session: the card still stays
    /// its few seconds, and the stop starts nothing (review M1).
    @Test func aStopLandingWhileTheFailedStartWindsDownKeepsTheCard() async {
        let session = FakeSession()
        session.startError = FakeSession.Failure.start
        session.suspendStop = true
        let hud = FakeHUD()
        let coordinator = makeCoordinator(session: session, injector: FakeInjector(), hud: hud)
        coordinator.begin()
        while session.stopGate == nil { await Task.yield() }
        #expect(coordinator.state == .recording)
        let finish = Task { await coordinator.finish() }
        while coordinator.state == .recording { await Task.yield() }
        session.suspendStop = false
        session.stopGate?.resume()
        await finish.value
        #expect(hud.reasons.last == RecordingCoordinator.startFailedNote)
        #expect(hud.hideDelays == [RecordingCoordinator.noteSeconds], "not hidden at once: \(hud.hideDelays)")
        #expect(coordinator.state == .idle)
        #expect(session.stopCalled == 1)
    }

    /// The microphone stops mid-take: the card says so at once, whatever the Live text choice.
    @Test func aMicrophoneThatStopsMidTakeIsShownAtOnce() async {
        for mode in [LiveTextMode.off, .showWords] {
            let session = FakeSession()
            let hud = FakeHUD()
            let coordinator = makeCoordinator(session: session, injector: FakeInjector(), hud: hud, liveTextMode: { mode })
            await coordinator.toggle()
            session.emit("the harbor")
            #expect(!hud.livePreview || mode == .showWords)
            session.onMicrophoneLost?()
            #expect(hud.livePreview, "\(mode): the card")
            #expect(hud.notes.last == RecordingCoordinator.microphoneStoppedNote)
            await coordinator.finish()
        }
    }

    @Test func releaseWaitsForStartupAndStopsOnlyOnce() async {
        let session = FakeSession()
        session.suspendStart = true
        let injector = FakeInjector()
        let coordinator = makeCoordinator(session: session, injector: injector)
        coordinator.begin()
        while session.startGate == nil { await Task.yield() }
        let finish = Task { await coordinator.finish() }
        while coordinator.state == .recording { await Task.yield() }
        #expect(session.stopCalled == 0)
        session.startGate?.resume()
        await finish.value
        #expect(session.stopCalled == 1)
        #expect(injector.delivered == ["hello world"])
    }

    @Test func stopWaitContinuationKeepsSameSessionWithoutPausing() async {
        let session = FakeSession()
        let coordinator = makeCoordinator(session: session)
        await coordinator.toggle()
        coordinator.handle(.waitToStop)
        #expect(!session.paused, "mic stays open during stop-wait")
        coordinator.handle(.continueTake)
        #expect(!session.paused)
        #expect(session.startCalled == 1)
        await coordinator.finish()
        await coordinator.finish()
        #expect(session.stopCalled == 1)
    }

    @Test func healthyPasteHidesImmediatelyWithNoCardAndSavesHistory() async {
        let injector = FakeInjector()
        injector.outcome = .pasted
        let hud = FakeHUD()
        let history = FakeHistory()
        let coordinator = makeCoordinator(injector: injector, history: history, hud: hud)
        await coordinator.toggle()
        await coordinator.finish()
        #expect(coordinator.lastOutcome == .pasted)
        #expect(coordinator.state == .idle)
        #expect(history.saved == ["hello world"])
        #expect(hud.offers.isEmpty)
        #expect(hud.hideDelays.last == 0)
        #expect(!hud.phases.contains(.failed))
    }

    @Test func clipboardUnavailableRefusalSavesHistoryAndShowsCopyOnlyCard() async {
        let injector = FakeInjector()
        let decision = Delivery.decide(DeliveryFacts(keyDownApp: 1, frontApp: 1, clipboardUnavailable: true))
        injector.outcome = .refused(decision)
        let history = FakeHistory()
        let hud = FakeHUD()
        let coordinator = makeCoordinator(injector: injector, history: history, hud: hud)
        await coordinator.toggle()
        await coordinator.finish()
        #expect(history.saved == ["hello world"])
        #expect(coordinator.lastOutcome == .refused(decision))
        #expect(hud.phases.last == .savedToHistory)
        #expect(hud.reasons.last == Delivery.clipboardStatus)
        #expect(hud.accessibilityOffers.isEmpty)
        #expect(hud.offers == ["hello world"] && hud.livePreview)
        #expect(!hud.phases.contains(.copied))
        #expect(coordinator.state == .idle)
    }
}

extension RecordingCoordinatorTests {
    @Test func focusChangedRefusalShowsClipboardPasteCardWithoutDuplicatePrompt() async {
        let display = FakeHUD(), insertion = FakeInjector()
        let decision = Delivery.decide(DeliveryFacts(keyDownApp: 1, frontApp: 2))
        insertion.outcome = .refused(decision)
        let recording = makeCoordinator(injector: insertion, hud: display)
        await recording.toggle()
        await recording.finish()
        #expect(recording.lastOutcome == .refused(decision))
        #expect(display.livePreview)
        #expect(display.partials.last == "hello world")
        #expect(display.phases.last == .copied)
        #expect(display.reasons.last??.contains("Press ⌘V") == true)
        #expect(display.offers == ["hello world"])
    }
}

extension RecordingCoordinatorTests {
    @Test(arguments: ["finished", "empty", "cancelled", "refused"])
    func takeLifecycleMatrix(_ ending: String) async {
        let mic = FakeSession(), paste = FakeInjector(), archive = FakeHistory(), card = FakeHUD()
        mic.textToReturn = ending == "empty" ? " \n " : "  A new take  "
        if ending == "refused" {
            paste.outcome = .refused(Delivery.decide(DeliveryFacts(keyDownApp: 1, frontApp: 2)))
        }
        let take = makeCoordinator(session: mic, injector: paste, history: archive, hud: card)
        #expect(take.state == .idle)
        await take.toggle()
        #expect(mic.startCalled == 1 && take.state == .recording)
        #expect(paste.targetCaptures == 1 && card.shown == 1)
        if ending == "cancelled" { await take.cancel() } else { await take.finish() }
        #expect(mic.stopCalled == 1 && take.state == .idle)
        let discarded = ["empty", "cancelled"].contains(ending)
        #expect(archive.saved == (discarded ? [] : ["A new take"]))
        #expect(paste.delivered == (discarded ? [] : ["A new take"]))
    }

    @Test(arguments: [0, 1, 2])
    func cleanupAvailabilityMatrix(_ policy: Int) async {
        let mic = FakeSession(), paste = FakeInjector(), archive = FakeHistory(), cleaner = FakeCleaner()
        mic.textToReturn = "uh open the gate"
        cleaner.isAvailable = policy != 2
        cleaner.transform = { _ in "Open the gate." }
        let take = makeCoordinator(session: mic, injector: paste, history: archive,
                                   cleaner: cleaner, cleanupEnabled: policy != 0)
        await take.toggle()
        await take.finish()
        let usesModel = policy == 1
        #expect(cleaner.cleaned.count == (usesModel ? 1 : 0))
        #expect(paste.delivered == [usesModel ? "Open the gate." : "Open the gate"])
        #expect(archive.saved == paste.delivered)
    }
}
