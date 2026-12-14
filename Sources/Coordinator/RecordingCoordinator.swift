import Foundation
import Observation
import IOKit.pwr_mgt

final class TakeDisplayAssertion {
    let id: IOPMAssertionID

    init?() {
        var id: IOPMAssertionID = 0
        guard IOPMAssertionCreateWithDescription(
            kIOPMAssertPreventUserIdleDisplaySleep as CFString, "pFlow dictation" as CFString,
            nil, nil, nil, 2 * 60 * 60, kIOPMAssertionTimeoutActionRelease as CFString, &id
        ) == kIOReturnSuccess else { return nil }
        self.id = id
    }

    deinit { IOPMAssertionRelease(id) }
}

@MainActor
@Observable
final class RecordingCoordinator {
    enum State: Equatable {
        case idle, recording, transcribing, inserting
    }

    @ObservationIgnored private(set) var displayAssertion: TakeDisplayAssertion?
    private(set) var state: State = .idle {
        didSet {
            if state == .recording { displayAssertion = TakeDisplayAssertion() }
            if state == .idle { displayAssertion = nil }
        }
    }

    func prepareForTermination() {
        displayAssertion = nil
        liveCursor.endTake(clearMarked: true)
    }

    var updateInProgress = false
    /// When this take began, for a report section filled with today's date.
    private(set) var takeStartedAt: Date?
    static let cleanupLimit: Duration = .seconds(60)
    private(set) var lastOutcome: InjectionOutcome?

    private struct Services {
        let session: DictationSessioning
        let injector: TextInjecting
        let history: HistoryStoring
        let hud: HUDControlling
        let sounds: SoundPlaying
        let cleaner: TranscriptCleaning
        let liveCursor: LiveCursorProviding
    }
    private let services: Services
    private var session: DictationSessioning { services.session }
    private var injector: TextInjecting { services.injector }
    private var history: HistoryStoring { services.history }
    private var hud: HUDControlling { services.hud }
    private var sounds: SoundPlaying { services.sounds }
    private var cleaner: TranscriptCleaning { services.cleaner }
    private var liveCursor: LiveCursorProviding { services.liveCursor }
    private let cleanupEnabled: () -> Bool
    private let vocabulary: () -> [String]
    private let spellingLanguage: () -> String
    private let spellingProtected: () -> [String]
    private let replacements: () -> [DictionaryReplacement]
    private let formatter: TemplateFormatting?
    private let activeTemplate: () -> DictationTemplate?
    private let availableTemplates: () -> [DictationTemplate]
    private let selectTemplate: (DictationTemplate) -> Void
    private let textModelAvailability: () -> TextModelAvailability
    private let templateNoticeGate: TemplateNoticeGate
    private var recordingTemplate: DictationTemplate?
    private var recordingTemplates: [DictationTemplate] = []
    private let deviceName: () -> String?
    private let clock: () -> TimeInterval
    private let liveTextMode: () -> LiveTextMode
    private(set) var takeLiveTextMode: LiveTextMode = .off
    private var transcript = LiveTranscriptReconciler()
    private var take: String?
    private var takeAccessibilityOff = false
    var accessibilityMissing: (() -> Void)?

    private var startedAt: TimeInterval?
    private var recordingDevice: String?
    private var applicationName: String?
    private var applicationBundleID: String?
    private var startTask: Task<Void, Never>?
    private var finishTask: Task<Void, Never>?
    private var startFailed: String?
    private var cancelRequested = false

    #if DEBUG
    var lastStartError: String?
    #endif

    static let needsAccessibilityNote = "pFlow needs Accessibility to paste"
    static let passwordNote = "Dictation is off in password fields."
    static let ownWindowNote = "Click in the app where the words should go, then dictate. The cursor was in pFlow's own window."
    static let startFailedNote = "pFlow could not start listening. Check your microphone and try again."
    static let modelNotReadyNote = "Speech recognition is not ready yet. Try again in a moment."
    static let keptNote = "pFlow stopped listening early. The words so far are kept below."
    static let droppedNote = "Audio dropped out while listening. The words so far are in History."
    static let microphoneLostNote = "The microphone disconnected. The words so far are in History."
    static let microphoneStoppedNote = "The microphone stopped listening."
    static let liveStoppedNote = "Live words stopped"
    static let noteSeconds: Double = 4.0
    static let templateOnSeconds: Double = 2.0
    static let cardAutoCloseSeconds: Double = 180.0

    init(session: DictationSessioning, injector: TextInjecting, history: HistoryStoring, hud: HUDControlling,
         sounds: SoundPlaying, cleaner: TranscriptCleaning, cleanupEnabled: @escaping () -> Bool,
         vocabulary: @escaping () -> [String] = { [] }, deviceName: @escaping () -> String? = { nil },
         replacements: @escaping () -> [DictionaryReplacement] = { [] },
         spellingLanguage: @escaping () -> String = { Locale.current.identifier(.bcp47) },
         spellingProtected: @escaping () -> [String] = { [] },
         formatter: TemplateFormatting? = nil, activeTemplate: @escaping () -> DictationTemplate? = { nil },
         availableTemplates: @escaping () -> [DictationTemplate] = { [] },
         selectTemplate: @escaping (DictationTemplate) -> Void = { _ in },
         liveTextMode: @escaping () -> LiveTextMode = { .off },
         liveCursor: LiveCursorProviding? = nil,
         textModelAvailability: (() -> TextModelAvailability)? = nil,
         templateNoticeGate: TemplateNoticeGate = TemplateNoticeGate(),
         clock: @escaping () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }) {
        services = Services(session: session, injector: injector, history: history, hud: hud, sounds: sounds, cleaner: cleaner,
                            liveCursor: liveCursor ?? DisabledLiveCursor())
        self.cleanupEnabled = cleanupEnabled
        self.vocabulary = vocabulary
        self.spellingLanguage = spellingLanguage
        self.spellingProtected = spellingProtected
        self.replacements = replacements
        self.formatter = formatter
        self.activeTemplate = activeTemplate
        self.availableTemplates = availableTemplates
        self.selectTemplate = selectTemplate
        self.deviceName = deviceName
        self.liveTextMode = liveTextMode
        self.textModelAvailability = textModelAvailability ?? { formatter?.modelAvailability ?? TextModelAvailability.current() }
        self.templateNoticeGate = templateNoticeGate
        self.clock = clock
        connectSessionAndCard()
    }

    private func connectSessionAndCard() {
        session.onLevel = { [weak self] level in self?.hud.setLevel(level) }
        session.onTranscript = { [weak self] update in self?.receive(update) }
        session.onMicrophoneLost = { [weak self] in self?.microphoneLost() }
        session.onLiveStopped = { [weak self] in self?.liveStopped() }
        liveCursor.onFallbackToPreview = { [weak self] latestText in
            guard let self, self.state == .recording, self.takeLiveTextMode.showsPreview else { return }
            self.hud.setLivePreview(true)
            if !latestText.isEmpty { self.hud.setPartial(latestText) }
        }
        hud.setActions(
            onConfirm: { [weak self] in Task { await self?.finish() } },
            onCancel: { [weak self] in Task { await self?.cancel() } }
        )
    }

    func begin() {
        guard state == .idle, !updateInProgress else { return }
        cancelRequested = false
        startFailed = nil
        lastOutcome = nil
        takeStartedAt = Date()
        injector.captureTarget()
        if injector.targetIsSecure {
            hud.show(device: nil, livePreview: false)
            explain(.passwordField, Self.passwordNote, text: nil)
            return
        }
        if injector.targetIsOwnWindow {
            hud.show(device: nil, livePreview: false)
            explain(.failed, Self.ownWindowNote, text: nil)
            return
        }
        applicationName = injector.targetApplicationName
        applicationBundleID = injector.targetApplicationBundleID
        recordingTemplate = activeTemplate()
        recordingTemplates = availableTemplates()
        state = .recording
        startedAt = clock()
        recordingDevice = deviceName()
        takeLiveTextMode = liveTextMode()
        let take = UUID().uuidString
        self.take = take
        transcript.begin(session: take)
        takeAccessibilityOff = !injector.accessibilityGranted
        if takeAccessibilityOff {
            ReasonLog.note("take start:", DeliveryRefusal.keysBlocked)
        }
        sounds.playStart()
        // Live text On tries live words at the cursor (L2) and keeps backup preview hidden until
        // attach fails or stops; if L2 disallows or the input method is not enabled, backup preview shows.
        let liveOn = takeLiveTextMode.showsPreview
        let showPreview = liveOn ? liveCursor.beginTake(
            takeID: take,
            liveEnabled: true,
            allowed: injector.targetAllowsLiveAtCursor,
            targetBundleID: applicationBundleID
        ) : false
        hud.show(device: recordingDevice, livePreview: showPreview)
        hud.setPhase(.listening)
        if takeAccessibilityOff {
            hud.setNeedsAccessibility(true)
            if showPreview { hud.setLiveNote(Self.needsAccessibilityNote) }
        }
        startTask = Task { [weak self] in
            guard let self else { return }
            do {
                try await self.session.start(take: take, live: liveOn)
            } catch {
                NSLog("pFlow: recording could not begin (error type: %@)", String(reflecting: type(of: error)))
                ReasonLog.note("take ended: recording could not start")
                #if DEBUG
                self.lastStartError = "\(error)"
                #endif
                self.liveCursor.endTake(clearMarked: true)
                self.transcript.cancel()
                _ = try? await self.session.stop()
                let modelMissing: Bool
                if case TranscriptionError.modelNotReady = error { modelMissing = true } else { modelMissing = false }
                self.explain(.failed, modelMissing ? Self.modelNotReadyNote : Self.startFailedNote, text: nil)
                if self.state == .recording { self.state = .idle } else { self.startFailed = take }
            }
        }
    }

    func handle(_ effect: RightCommandActivation.Effect) {
        switch effect {
        case .start:
            begin()
        case .waitToStop, .continueTake:
            // Mic stays open throughout the short stop-wait; a press inside it continues the same take.
            break
        case .finish:
            finishTask = Task { await finish() }
        case .discardTooShort:
            Task { await discardTooShort() }
        case .cancel:
            Task { await cancel() }
        }
    }

    private func receive(_ update: TranscriptUpdate) {
        let accepted = transcript.lastSequence
        let changed = transcript.apply(update)
        guard takeLiveTextMode.showsPreview, transcript.lastSequence != accepted, changed else { return }
        liveCursor.updateText(transcript.text)
    }

    private func microphoneLost() {
        guard state == .recording else { return }
        hud.setLivePreview(true)
        ReasonLog.note("live-cursor: preview reason=microphoneLost")
        hud.setLiveNote(Self.microphoneStoppedNote)
    }

    private func liveStopped() {
        guard state == .recording, takeLiveTextMode.showsPreview else { return }
        ReasonLog.note("live-cursor: stop reason=listenerStopped")
        hud.setLiveNote(Self.liveStoppedNote)
    }

    /// A solo tap shorter than the minimum duration (300 ms) that no press followed:
    /// stop the mic quietly, hide HUD, write no History and paste nothing.
    func discardTooShort() async {
        guard state == .recording else { return }
        liveCursor.endTake(clearMarked: true)
        transcript.cancel()
        hud.hide(after: 0)
        await startTask?.value
        startTask = nil
        startFailed = nil
        await session.cancel()
        state = .idle
    }

    /// Cancel while recording, recognizing, or delivering:
    /// - Recording: stops mic, discards audio, 0 History, 0 paste, 0 card.
    /// - Recognizing (before History save): cancels task, 0 History, 0 paste, 0 card.
    /// - Delivering (after History save, before clipboard write): cancels before paste,
    ///   History keeps the saved row (matching Windows), 0 paste, 0 card.
    func cancel() async {
        switch state {
        case .idle:
            return
        case .recording:
            cancelRequested = true
            liveCursor.endTake(clearMarked: true)
            transcript.cancel()
            sounds.playStop()
            hud.hide(after: 0)
            await startTask?.value
            startTask = nil
            startFailed = nil
            await session.cancel()
            state = .idle
        case .transcribing, .inserting:
            cancelRequested = true
            liveCursor.endTake(clearMarked: true)
            finishTask?.cancel()
            formatter?.stopWaiting()
            hud.hide(after: 0)
            await finishTask?.value
            finishTask = nil
            state = .idle
        }
    }

    func toggle() async {
        if state == .idle {
            begin()
            await startTask?.value
            return
        }
        if state == .recording {
            await finish()
        }
        // Presses while recognizing or delivering are ignored.
    }

    func finish() async {
        guard state == .recording else { return }
        defer { liveCursor.endTake(clearMarked: true) }
        let duration = startedAt.map { max(0, clock() - $0) }
        state = .transcribing
        hud.setPhase(.transcribing)
        sounds.playStop()
        await startTask?.value
        startTask = nil
        if let failed = startFailed, failed == take {
            startFailed = nil
            state = .idle
            return
        }
        guard !cancelRequested, !Task.isCancelled else {
            await session.cancel()
            hud.hide(after: 0)
            state = .idle
            return
        }

        do {
            transcript.apply(try await session.stop())
            guard !cancelRequested, !Task.isCancelled else {
                hud.hide(after: 0)
                state = .idle
                return
            }

            let raw = transcript.text
            let spokenWordCount = raw.split(whereSeparator: \.isWhitespace).count
            var text = raw.trimmingCharacters(in: .whitespacesAndNewlines)

            let spoken = SpokenTemplateCommand.lookup(text, templates: recordingTemplates)
            ReasonLog.note(spoken.finding.logLine)
            var chosenByVoice = false
            if let command = spoken.command {
                recordingTemplate = command.template
                chosenByVoice = true
                text = command.text
                if text.isEmpty {
                    let model = textModelAvailability()
                    if TemplateAvailability.canChoose(command.template, model: model) {
                        selectTemplate(command.template)
                        hud.setLivePreview(false)
                        hud.setTemplateName(command.template.name)
                        hud.setPhase(.templateOn)
                        hud.hide(after: Self.templateOnSeconds)
                    } else {
                        explain(.failed, TemplateAvailability.didNotRunNotice, text: nil)
                    }
                    state = .idle
                    return
                }
            }

            guard !text.isEmpty else {
                hud.hide(after: 0)
                state = .idle
                return
            }

            text = FillerRemoval.strip(text)
            let terms = vocabulary()
            let rules = replacements()
            text = USSpelling.finish(
                text,
                language: spellingLanguage(),
                protected: terms + spellingProtected() + rules.flatMap { [$0.heard, $0.replacement] }
            )
            if !terms.isEmpty {
                let exactTargets = Set(rules.map { $0.replacement.lowercased() })
                let learned = terms.filter { !exactTargets.contains($0.lowercased()) }
                text = DictionaryCorrection.correctFirstLetterMisses(in: text, terms: learned, excluding: rules.map(\.heard))
            }

            guard !text.isEmpty else {
                hud.hide(after: 0)
                state = .idle
                return
            }

            let model = textModelAvailability()
            var formattedText: NSAttributedString?
            var templateModelSucceeded = false
            if let template = recordingTemplate, let formatter {
                if TemplateAvailability.canChoose(template, model: model) {
                    ReasonLog.note(chosenByVoice ? "template take: chosen by voice" : "template take: the selected template")
                    hud.setTemplateName(template.name)
                    hud.setPhase(.cleaning)
                    if let report = await formatter.formatStyled(text, using: template, vocabulary: terms) {
                        formattedText = report
                        text = report.string
                        templateModelSucceeded = true
                        ReasonLog.note("template formatting done")
                    } else {
                        ReasonLog.note("template formatting failed: the plain text goes in")
                    }
                } else {
                    ReasonLog.note("template skipped: text model unavailable")
                }
            } else if cleanupEnabled(), cleaner.isAvailable {
                hud.setPhase(.cleaning)
                let rawText = text, cleaner = self.cleaner
                text = (try? await untilDeadline(ContinuousClock.now + Self.cleanupLimit, stop: { [weak self] in self?.cancelRequested ?? true }) {
                    await cleaner.process(rawText, cleanup: true, vocabulary: terms)
                }) ?? rawText
            }

            guard !cancelRequested, !Task.isCancelled else {
                hud.hide(after: 0)
                state = .idle
                return
            }

            var dictionaryChoices: [Int: String] = [:]
            if session.finishedEngine == .parakeet {
                dictionaryChoices = DictionaryCorrection.parakeetChoices(in: text, rules: rules)
                if TroubleshootingLog.isOn { TroubleshootingLog.append("dictionary meaning skipped for Parakeet: \(dictionaryChoices.count)", by: .app) }
            } else if cleaner.isAvailable {
                let cleaner = self.cleaner
                dictionaryChoices = await DictionaryCorrection.choices(
                    in: text,
                    rules: rules,
                    stop: { [weak self] in self?.cancelRequested ?? true }
                ) { source, candidates in
                    await cleaner.dictionaryChoices(source, candidates: candidates)
                }
            } else if TroubleshootingLog.isOn {
                TroubleshootingLog.append("dictionary meaning not asked: unavailable", by: .app)
            }

            guard !cancelRequested, !Task.isCancelled else {
                hud.hide(after: 0)
                state = .idle
                return
            }

            DictionaryCorrection.logCounts(in: text, rules: rules, choices: dictionaryChoices)
            if let styled = formattedText {
                let corrected = DictionaryCorrection.applyReplacements(in: styled, rules: rules, choices: dictionaryChoices)
                formattedText = corrected
                text = corrected.string
            } else {
                text = DictionaryCorrection.applyReplacements(in: text, rules: rules, choices: dictionaryChoices)
            }

            // Contract order: recognize -> clean up / template -> SAVE TO HISTORY -> wait key up -> paste-time check -> ONE paste.
            history.save(
                text: text,
                duration: duration,
                device: recordingDevice,
                spokenWordCount: spokenWordCount,
                applicationName: applicationName,
                applicationBundleID: applicationBundleID
            )

            guard !cancelRequested, !Task.isCancelled else {
                hud.hide(after: 0)
                state = .idle
                return
            }

            state = .inserting
            let outcome = await injector.deliver(text, formatted: formattedText) { [weak self] in
                await self?.liveCursor.prepareForDelivery() ?? true
            }
            lastOutcome = outcome
            ReasonLog.note("insertion result:", outcome)

            let templateOutcome = TemplateAvailability.outcome(
                template: recordingTemplate,
                model: model,
                spoken: chosenByVoice,
                modelSucceeded: templateModelSucceeded
            )

            switch outcome {
            case .pasted:
                if let notice = templateNoticeGate.takeNotice(outcome: templateOutcome, delivered: true) {
                    explain(.templateNotice, notice, text: nil)
                } else {
                    hud.hide(after: 0)
                }
            case .cancelled:
                hud.hide(after: 0)
            case .refused(let decision):
                _ = templateNoticeGate.takeNotice(outcome: templateOutcome, delivered: false)
                showRefusalCard(decision, text: text)
            }
            noteAccessibilityIfMissing()
        } catch {
            if cancelRequested || Task.isCancelled {
                hud.hide(after: 0)
            } else {
                NSLog("pFlow: recording did not complete (error type: %@)", String(reflecting: type(of: error)))
                keepRecoverableText(after: error, duration: duration)
            }
        }
        state = .idle
    }

    private func showRefusalCard(_ decision: DeliveryDecision, text: String) {
        let card = decision.card ?? .copyOnly
        let status = decision.status ?? Delivery.keysBlockedStatus
        let lines = Delivery.cardLines(status: status, card: card)
        let combinedReason = lines.hint.map { "\(lines.reason) \($0)" } ?? lines.reason
        let phase: HUDPhase = card == .copyOnly ? .savedToHistory : .copied
        hud.setLivePreview(true)
        hud.setPartial(text)
        hud.setPhase(phase)
        hud.setReason(combinedReason)
        if decision.refusal == .keysBlocked && !injector.accessibilityGranted {
            hud.setNeedsAccessibility(true)
        }
        hud.offerCopy(text)
        // Auto-close after 3 minutes (plan: closes on Copy, next take, or 3 minutes).
        hud.hide(after: Self.cardAutoCloseSeconds)
    }

    private func noteAccessibilityIfMissing() {
        guard takeAccessibilityOff else { return }
        takeAccessibilityOff = false
        guard !injector.accessibilityGranted else { return }
        accessibilityMissing?()
    }

    private func keepRecoverableText(after error: Error, duration: Double?) {
        var kept = transcript.text
        var note = Self.keptNote
        var dropped = false
        if case TranscriptionError.interrupted(let recovered) = error, !recovered.isEmpty { kept = recovered }
        if case TranscriptionError.audioDropped(let recovered) = error {
            if !recovered.isEmpty { kept = recovered }
            note = Self.droppedNote
            dropped = true
        }
        if case TranscriptionError.microphoneLost(let recovered) = error {
            if !recovered.isEmpty { kept = recovered }
            note = Self.microphoneLostNote
            dropped = true
        }
        transcript.cancel()
        kept = kept.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !kept.isEmpty else {
            if dropped { explain(.failed, note, text: nil) } else { hud.hide(after: 0) }
            return
        }
        history.save(
            text: kept,
            duration: duration,
            device: recordingDevice,
            spokenWordCount: kept.split(whereSeparator: \.isWhitespace).count,
            applicationName: applicationName,
            applicationBundleID: applicationBundleID
        )
        explain(.liveTextKept, note, text: kept)
    }

    private func explain(_ phase: HUDPhase, _ reason: String, text: String?) {
        hud.setLivePreview(true)
        hud.setPhase(phase)
        hud.setReason(reason)
        if let text, !text.isEmpty {
            hud.setPartial(text)
            hud.offerCopy(text)
            hud.hide(after: Self.cardAutoCloseSeconds)
        } else {
            hud.hide(after: Self.noteSeconds)
        }
    }
}
