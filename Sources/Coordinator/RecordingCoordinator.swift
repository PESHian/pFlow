import Foundation
import Observation

@MainActor
@Observable
final class RecordingCoordinator {
    enum State: Equatable {
        case idle, recording, transcribing, inserting
    }

    private(set) var state: State = .idle {
        didSet {
            guard state == .idle, oldValue != .idle else { return }
            // The take ended with nothing for the person to read, or on a card they should read first.
            let quiet = !endedOnNote
            Task { @MainActor [weak self] in self?.lastTakeDone(quiet: quiet) }
        }
    }
    /// The last take is done (true: it went in with nothing to read). The key monitor starts a take
    /// pressed while it was finishing, if that key is still held (review 2026-11-11).
    var onIdle: ((Bool) -> Void)?
    var updateInProgress = false
    /// Toggle pressed while the last take was still being finished: a take starts once it is done.
    private var pendingStart = false
    /// This take ended on a card or a note for the person to read.
    private var endedOnNote = false
    /// Apple Intelligence is cleaning up or sorting this take: Escape twice stops the wait.
    private var waitingOnModel = false
    /// Escape twice while Apple Intelligence works on this take: what it has done stays, every word is kept.
    private var stopWaitingRequested = false
    /// When this take began, for a report section filled with today's date.
    private(set) var takeStartedAt: Date?
    /// The most a plain take's cleanup may keep the person waiting; past it the words go in as they were.
    static let cleanupLimit: Duration = .seconds(60)
    private(set) var lastOutcome: InjectionOutcome?

    private struct Services {
        let session: DictationSessioning
        let injector: TextInjecting
        let history: HistoryStoring
        let hud: HUDControlling
        let sounds: SoundPlaying
        let cleaner: TranscriptCleaning
    }
    private let services: Services
    private var session: DictationSessioning { services.session }
    private var injector: TextInjecting { services.injector }
    private var history: HistoryStoring { services.history }
    private var hud: HUDControlling { services.hud }
    private var sounds: SoundPlaying { services.sounds }
    private var cleaner: TranscriptCleaning { services.cleaner }
    private let cleanupEnabled: () -> Bool
    private let vocabulary: () -> [String]
    private let spellingLanguage: () -> String
    private let spellingProtected: () -> [String]
    private let replacements: () -> [DictionaryReplacement]
    private let formatter: TemplateFormatting?
    private let activeTemplate: () -> DictationTemplate?
    private let availableTemplates: () -> [DictationTemplate]
    private let selectTemplate: (DictationTemplate) -> Void
    private var recordingTemplate: DictationTemplate?
    private var recordingTemplates: [DictationTemplate] = []
    private let deviceName: () -> String?
    private let clock: () -> TimeInterval
    private let liveTextMode: () -> LiveTextMode
    // Read once per take, so changing the setting mid-take waits for the next one.
    private(set) var takeLiveTextMode: LiveTextMode = .off
    private var transcript = LiveTranscriptReconciler()
    private var take: String?
    // "Type in the current app" is typing into the destination this take.
    private var typingLive = false
    // Type mode asked the app (Electron, Chromium) for its Accessibility tree
    // and looks for the field again until it is there or time runs out.
    private var awaitingTyping = false
    private var typingRetryTask: Task<Void, Never>?
    /// This build was not trusted for Accessibility when the take started:
    /// no live typing and no paste can happen, so the card says so.
    private var takeAccessibilityOff = false
    /// Called once per take that found Accessibility off, after the take, so
    /// the app can open the setup page the first time it happens.
    var accessibilityMissing: (() -> Void)?
    private let typingRetryEvery: Duration
    private let typingRetryDeadline: TimeInterval

    private var startedAt: TimeInterval?
    private var recordingDevice: String?
    private var applicationName: String?
    private var applicationBundleID: String?
    private var startTask: Task<Void, Never>?

    func pauseCapture(_ paused: Bool) {
        do { try session.setCapturePaused(paused) }
        catch { Task { await cancel() } }
    }

    func begin() {
        guard state == .idle, !updateInProgress else { return }
        pendingStart = false
        endedOnNote = false
        stopWaitingRequested = false
        takeStartedAt = Date()
        injector.captureTarget()
        guard !injector.targetIsSecure else {
            hud.show(device: nil, livePreview: false)
            explain(.passwordField, Self.passwordNote, text: nil)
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
        // Checked before pFlow shows anything, against the field just captured.
        // Checked fresh every take, never cached: a grant made since the
        // last take counts now. Off, the Accessibility reason wins over
        // everything else: no live typing is tried, no Electron tree is
        // asked for (that would end in "Can't type in this app" while the
        // Grant row still says Accessibility), and the card shows the
        // words with the note and the Grant button from the first word.
        var liveNote: String?
        // Type mode, but the words cannot go into the field: pFlow's own preview shows them.
        var previewWords = false
        typingLive = false
        takeAccessibilityOff = !injector.accessibilityGranted
        if takeAccessibilityOff {
            ReasonLog.note("take start:", InsertionBlock.accessibilityOff)
        }
        if takeLiveTextMode == .typeInApp, !takeAccessibilityOff {
            let start = injector.beginLive(session: take)
            ReasonLog.note("live typing start:", start)
            switch start {
            case .typing:
                typingLive = true
                liveNote = "Typing in \(applicationName ?? "this app")"
            case .waiting:
                // The capsule shows meanwhile: the words are expected in the app.
                awaitingTyping = true
                liveNote = "Typing in \(applicationName ?? "this app")"
                retryTyping(take: take)
            case .preview(let stop):
                liveNote = stop.previewNote
                previewWords = true
            }
        }
        let accessibilityCard = takeAccessibilityOff && takeLiveTextMode.showsPreview
        if accessibilityCard { liveNote = Self.needsAccessibilityNote }
        pauseCapture(false)
        sounds.playStart()
        hud.show(device: recordingDevice,
                 livePreview: takeLiveTextMode.showsCard(typingLive: typingLive || awaitingTyping) || accessibilityCard || previewWords)
        hud.setPhase(.listening)
        if takeAccessibilityOff { hud.setNeedsAccessibility(true) }
        if let liveNote { hud.setLiveNote(liveNote) }
        startTask = Task { [weak self] in
            guard let self else { return }
            do { try await self.session.start(take: take, live: self.takeLiveTextMode.showsPreview) }
            catch {
                NSLog("pFlow: recording could not begin (error type: %@)", String(reflecting: type(of: error)))
                ReasonLog.note("take ended: recording could not start")
                #if DEBUG
                self.lastStartError = "\(error)"
                #endif
                self.transcript.cancel()
                self.stopAwaitingTyping()
                self.leaveLiveTyping()
                // The key may already be up, or come up while the session stops: the stop (or cancel)
                // that waits for this start owns the end of the take. It sees the failure, leaves this
                // card up and goes idle itself, so a press meanwhile cannot start a take that nothing
                // can stop. Decided after the last wait, so a stop landing during it counts.
                _ = try? await self.session.stop()
                let modelMissing: Bool
                if case TranscriptionError.modelNotReady = error { modelMissing = true } else { modelMissing = false }
                self.explain(.failed, modelMissing ? Self.modelNotReadyNote : Self.startFailedNote, text: nil)
                if self.state == .recording { self.state = .idle } else { self.startFailed = take }
            }
        }
    }

    /// The take whose start failed while its stop was already waiting for it.
    private var startFailed: String?

    static let needsAccessibilityNote = "pFlow needs Accessibility to type"
    static let onClipboardNote = "Your words are on the clipboard. Press ⌘V to paste them."

    #if DEBUG
    /// The Debug harness reads why a take could not start (VM only, no words in it).
    var lastStartError: String?
    #endif

    func finish() async {
        guard state == .recording else { return }
        await stopRecording()
    }

    /// The one place Right Command effects become recording actions.
    func handle(_ effect: RightCommandActivation.Effect) {
        switch effect {
        case .start: begin()
        case .pause: pauseCapture(true)
        case .resume: pauseCapture(false)
        case .finish: Task { await finish() }
        case .cancel: Task { await cancel() }
        }
    }

    private func receive(_ update: TranscriptUpdate) {
        let accepted = transcript.lastSequence
        let changed = transcript.apply(update)
        guard takeLiveTextMode.showsPreview, transcript.lastSequence != accepted else { return }
        if changed { hud.setPartial(transcript.text) }
        // A repeat of the same words still goes to typing: it is how the last words settle.
        guard typingLive, state == .recording, let take else { return }
        if let stop = injector.reconcileLive(session: take, transcript: transcript.text) {
            showCard(note: stop.stoppedNote)
        } else if injector.liveHeldBack(session: take) {
            showCard(note: Self.heldBackNote)
        }
    }

    /// Typing in the app ended for this take. The capsule stays; the finished
    /// words go in at the end, or the Copy card offers them.
    private func showCard(note: String) {
        // The words show in pFlow's own floating preview, since they are not going into the app now.
        if takeLiveTextMode == .typeInApp, state == .recording {
            hud.setLivePreview(true)
            hud.setPartial(transcript.text)
        }
        hud.setLiveNote(note)
    }

    static let heldBackNote = "Words show here while the key is down"

    /// Looks for the field again, every `typingRetryEvery`, until the app has
    /// built its tree, something rules typing out, or `typingRetryDeadline`
    /// passes; then typing starts, or the card shows why not.
    private func retryTyping(take: String) {
        let deadline = clock() + typingRetryDeadline
        typingRetryTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: self?.typingRetryEvery ?? .milliseconds(100))
                guard let self, !Task.isCancelled, self.awaitingTyping, self.state == .recording, self.take == take else { return }
                let retried = self.injector.retryLive(session: take)
                if retried != .waiting { ReasonLog.note("live typing start after waiting:", retried) }
                switch retried {
                case .waiting where self.clock() < deadline:
                    continue
                case .waiting:
                    self.awaitingTyping = false
                    self.showCard(note: LiveInlineOwnership.Stop.unsupported.previewNote)
                case .preview(let stop):
                    self.awaitingTyping = false
                    self.showCard(note: stop.previewNote)
                case .typing:
                    self.awaitingTyping = false
                    self.typingLive = true
                    // Words heard while waiting go in now, not with the next update.
                    if let stop = self.injector.reconcileLive(session: take, transcript: self.transcript.text) {
                        self.showCard(note: stop.stoppedNote)
                    }
                }
                return
            }
        }
    }

    private func stopAwaitingTyping() {
        if awaitingTyping, let take { injector.abandonLive(session: take) }
        typingRetryTask?.cancel()
        typingRetryTask = nil
        awaitingTyping = false
    }

    /// Takes provisional typed words back out when the take ends with no text.
    /// Returns false when they had to be left in place.
    @discardableResult
    private func leaveLiveTyping() -> Bool {
        guard typingLive, let take else { return true }
        typingLive = false
        if case .left = injector.cancelLive(session: take) { return false }
        return true
    }

    private func hideAfterLiveTyping() {
        if leaveLiveTyping() {
            hud.hide(after: 0)
        } else {
            explain(.typedTextLeft, Self.typedLeftNote, text: nil)
        }
    }

    /// Live words stopped mid-take. Say so; the words shown stay, and stopping
    /// still runs the normal final recognition.
    /// The microphone stopped mid-take: the card says so at once (never "Listening" over nothing);
    /// the words so far are kept when the key comes up.
    private func microphoneStopped() {
        guard state == .recording else { return }
        hud.setLivePreview(true)
        hud.setPartial(transcript.text)
        hud.setLiveNote(Self.microphoneStoppedNote)
    }

    /// How long the capsule names a template chosen by a take that was only the command.
    static let templateOnSeconds = 1.6
    static let templateOnTypedLeftNote = "Template on for your next dictations. The words pFlow typed for it are still in the app."

    static let microphoneStoppedNote = "Microphone stopped: let go to keep your words"

    private func liveStopped() {
        guard state == .recording, takeLiveTextMode.showsPreview else { return }
        showCard(note: "Live words stopped")
    }

    private struct EscapeConfirmation {
        var expiry: Task<Void, Never>?
        var awaitingSecondPress = false
        let gracePeriod: Duration = .milliseconds(2500)
    }
    private var escapeConfirmation = EscapeConfirmation()

    init(
        session: DictationSessioning,
        injector: TextInjecting,
        history: HistoryStoring,
        hud: HUDControlling,
        sounds: SoundPlaying,
        cleaner: TranscriptCleaning,
        cleanupEnabled: @escaping () -> Bool,
        vocabulary: @escaping () -> [String],
        deviceName: @escaping () -> String?,
        replacements: @escaping () -> [DictionaryReplacement] = { [] },
        spellingLanguage: @escaping () -> String = { Locale.current.identifier },
        spellingProtected: @escaping () -> [String] = { [] },
        formatter: TemplateFormatting? = nil,
        activeTemplate: @escaping () -> DictationTemplate? = { nil },
        availableTemplates: @escaping () -> [DictationTemplate] = { [] },
        selectTemplate: @escaping (DictationTemplate) -> Void = { _ in },
        liveTextMode: @escaping () -> LiveTextMode = { .off },
        typingRetryEvery: Duration = .milliseconds(100),
        typingRetryDeadline: TimeInterval = 2,
        clock: @escaping () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }
    ) {
        services = Services(session: session, injector: injector, history: history,
                            hud: hud, sounds: sounds, cleaner: cleaner)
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
        self.clock = clock
        self.liveTextMode = liveTextMode
        self.typingRetryEvery = typingRetryEvery
        self.typingRetryDeadline = typingRetryDeadline

        connectSessionAndCard()
    }

    private func connectSessionAndCard() {
        session.onLevel = { [weak self] in self?.hud.setLevel($0) }
        session.onTranscript = { [weak self] in self?.receive($0) }
        session.onLiveStopped = { [weak self] in self?.liveStopped() }
        session.onMicrophoneLost = { [weak self] in self?.microphoneStopped() }
        hud.setActions(onConfirm: { [weak self] in self?.schedule(.confirm) },
                       onCancel: { [weak self] in self?.schedule(.discard) })
    }

    private enum CardAction { case confirm, discard }

    private func schedule(_ action: CardAction) {
        Task { [weak self] in
            switch action {
            case .confirm: await self?.toggle()
            case .discard: await self?.cancel()
            }
        }
    }

    private func finishCapture(discard: Bool) {
        disarmCancel()
        stopAwaitingTyping()
        if discard { transcript.cancel() }
        state = .transcribing
        sounds.playStop()
        if discard { hideAfterLiveTyping() }
        else { hud.setPhase(.transcribing) }
        pauseCapture(true)
    }

    func cancel() async {
        if state != .recording { return }
        finishCapture(discard: true)
        await startTask?.value
        startFailed = nil
        await session.cancel()
        startTask = nil
        state = .idle
    }

    func handleEscape() {
        switch state {
        case .transcribing where waitingOnModel:
            armStopWaiting()
        case .recording where escapeConfirmation.awaitingSecondPress:
            disarmCancel()
            schedule(.discard)
        case .recording:
            askBeforeDiscarding()
        default: break
        }
    }

    private func askBeforeDiscarding() {
        escapeConfirmation.awaitingSecondPress = true
        hud.setPhase(.confirmCancel)
        escapeConfirmation.expiry = Task { [weak self] in
            let window = self?.escapeConfirmation.gracePeriod ?? .milliseconds(2500)
            do { try await Task.sleep(for: window) } catch { return }
            guard !Task.isCancelled else { return }
            self?.cancelConfirmationExpired()
        }
    }

    private func cancelConfirmationExpired() {
        guard escapeConfirmation.awaitingSecondPress else { return }
        escapeConfirmation.awaitingSecondPress = false
        if state == .recording { hud.setPhase(.listening) }
    }

    /// Escape while Apple Intelligence works on a take: the first press asks, a second one stops the
    /// wait. A report keeps what is sorted and every word; a cleanup gives back the words as they were.
    private func armStopWaiting() {
        if escapeConfirmation.awaitingSecondPress {
            disarmCancel()
            stopWaitingRequested = true
            formatter?.stopWaiting()
            hud.setPhase(.cleaning)
            ReasonLog.note("escape twice while Apple Intelligence works: it stops, every word is kept")
            return
        }
        hud.setPhase(.confirmStop)
        escapeConfirmation.awaitingSecondPress = true
        let window = escapeConfirmation.gracePeriod
        escapeConfirmation.expiry = Task { [weak self] in
            do { try await Task.sleep(for: window) } catch { return }
            self?.expireStopConfirmation()
        }
    }

    private func expireStopConfirmation() {
        guard escapeConfirmation.awaitingSecondPress else { return }
        disarmCancel()
        if waitingOnModel && state == .transcribing { hud.setPhase(.cleaning) }
    }

    private func lastTakeDone(quiet: Bool) {
        guard state == .idle else { return }
        onIdle?(quiet)
        guard pendingStart else { return }
        pendingStart = false
        guard quiet else { return }
        ReasonLog.note("the toggle pressed while the last take finished starts a take now")
        begin()
    }

    /// Apple Intelligence is done with this take, or was stopped: the capsule says so again.
    private func endWaitingOnModel() {
        waitingOnModel = false
        if escapeConfirmation.awaitingSecondPress {
            disarmCancel()
            hud.setPhase(.cleaning)
        }
    }

    private func disarmCancel() {
        let timer = escapeConfirmation.expiry
        escapeConfirmation.awaitingSecondPress = false
        escapeConfirmation.expiry = nil
        timer?.cancel()
    }

    func toggle() async {
        if state == .idle {
            begin()
            await startTask?.value
            return
        }
        if state == .recording { await stopRecording(); return }
        if startFailed == nil { pendingStart = !pendingStart }
    }

    private func stopRecording() async {
        let duration = startedAt.map { max(0, clock() - $0) }
        finishCapture(discard: false)
        await startTask?.value
        startTask = nil
        if let failed = startFailed, failed == take {
            // The start failed after the key was up: its card says why and stays up.
            startFailed = nil
            state = .idle
            return
        }

        do {
            // The final update carries the last words. Partials still on their
            // way to the main thread are older, so they are dropped from here on.
            transcript.apply(try await session.stop())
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
                    // Only the command: that template stays on for the takes after this one.
                    // The capsule names it for a moment, so the person knows it worked.
                    selectTemplate(command.template)
                    if leaveLiveTyping() {
                        hud.setLivePreview(false)
                        hud.setTemplateName(command.template.name)
                        hud.setPhase(.templateOn)
                        hud.hide(after: Self.templateOnSeconds)
                    } else {
                        // The template is on; the words pFlow typed for the command could not come out.
                        explain(.templateOn, Self.templateOnTypedLeftNote, text: nil)
                    }
                    state = .idle
                    return
                }
            }

            guard !text.isEmpty else {
                hideAfterLiveTyping()
                state = .idle
                return
            }

            text = FillerRemoval.strip(text)
            let terms = vocabulary()
            let rules = replacements()
            text = USSpelling.finish(text, language: spellingLanguage(),
                protected: terms + spellingProtected() + rules.flatMap { [$0.heard, $0.replacement] })
            if !terms.isEmpty {
                let exactTargets = Set(rules.map { $0.replacement.lowercased() })
                let learned = terms.filter { !exactTargets.contains($0.lowercased()) }
                text = DictionaryCorrection.correctFirstLetterMisses(in: text, terms: learned, excluding: rules.map(\.heard))
            }

            guard !text.isEmpty else {
                hideAfterLiveTyping()
                state = .idle
                return
            }

            // Cleanup preserves known names. Only explicit Heard → Write rules
            // may substitute their exact spellings after model processing.
            var formattedText: NSAttributedString?
            if let template = recordingTemplate, let formatter {
                ReasonLog.note(chosenByVoice ? "template take: chosen by voice" : "template take: the selected template")
                // The capsule names the template while Apple Intelligence formats the take.
                hud.setTemplateName(template.name)
                hud.setPhase(.cleaning)
                waitingOnModel = true
                let report = await formatter.formatStyled(text, using: template, vocabulary: terms)
                endWaitingOnModel()
                if let report {
                    formattedText = report
                    text = report.string
                    ReasonLog.note("template formatting done")
                } else {
                    ReasonLog.note("template formatting failed: the plain text goes in")
                }
            } else if cleanupEnabled(), cleaner.isAvailable {
                hud.setPhase(.cleaning)
                waitingOnModel = true
                let raw = text, cleaner = self.cleaner
                text = (try? await untilDeadline(ContinuousClock.now + Self.cleanupLimit, stop: { [weak self] in self?.stopWaitingRequested ?? true }) {
                    await cleaner.process(raw, cleanup: true, vocabulary: terms)
                }) ?? raw
                endWaitingOnModel()
            }

            var dictionaryChoices: [Int: String] = [:]
            if session.finishedEngine == .parakeet {
                dictionaryChoices = DictionaryCorrection.parakeetChoices(in: text, rules: rules)
                if TroubleshootingLog.isOn { TroubleshootingLog.append("dictionary meaning skipped for Parakeet: \(dictionaryChoices.count)", by: .app) }
            } else if cleaner.isAvailable {
                let cleaner = self.cleaner
                dictionaryChoices = await DictionaryCorrection.choices(in: text, rules: rules,
                    stop: { [weak self] in self?.stopWaitingRequested ?? true }) { source, candidates in
                    await cleaner.dictionaryChoices(source, candidates: candidates)
                }
            } else if TroubleshootingLog.isOn {
                TroubleshootingLog.append("dictionary meaning not asked: unavailable", by: .app)
            }

            DictionaryCorrection.logCounts(in: text, rules: rules, choices: dictionaryChoices)

            // Explicit user spellings win over model cleanup and work offline
            // even when Apple Intelligence is disabled or unavailable.
            if let styled = formattedText {
                let corrected = DictionaryCorrection.applyReplacements(in: styled, rules: rules, choices: dictionaryChoices)
                formattedText = corrected
                text = corrected.string
            } else {
                text = DictionaryCorrection.applyReplacements(in: text, rules: rules, choices: dictionaryChoices)
            }
            state = .inserting
            let outcome: InjectionOutcome
            var typingStopped = false
            if typingLive, let take {
                typingLive = false
                // The stop key may still be held: selecting pFlow's words and the
                // paste over them wait for it, as the plain paste does.
                await injector.waitForKeysToClear()
                // Plain text replaces the provisional words once. Accessibility
                // cannot set styles, so template formatting arrives as plain text.
                let inputMethodFinal = await injector.finishInputMethod(session: take, text: text)
                switch inputMethodFinal ?? injector.finalizeLive(session: take, text: text) {
                case .applied: outcome = .pasted
                case .unconfirmed: outcome = .unconfirmed
                case .notTyped: outcome = await injector.deliver(text, formatted: formattedText)
                case .replace(let own):
                    // pFlow's own typed words are selected: the finished text goes over them, or,
                    // if anything is in doubt, they stay and the card offers the finished text.
                    outcome = await injector.insertOverSelection(text, own: own, formatted: formattedText)
                    if case .savedToHistory = outcome { typingStopped = true }
                case .kept(let stop):
                    outcome = .savedToHistory(.typingStopped(stop))
                    typingStopped = true
                }
            } else {
                outcome = await injector.deliver(text, formatted: formattedText)
            }
            lastOutcome = outcome
            ReasonLog.note("insertion result:", outcome)
            // A next take in this field goes right after these words only when they were seen to land.
            if outcome == .pasted { injector.noteLanded(text) } else { injector.forgetLanded() }

            history.save(text: text, duration: duration, device: recordingDevice,
                         spokenWordCount: spokenWordCount, applicationName: applicationName,
                         applicationBundleID: applicationBundleID)

            if typingStopped, case .savedToHistory(let block) = outcome {
                // Words pFlow typed stay; the finished text could not go in
                // safely. The card keeps it with Copy until closed or the next take.
                // Always the card (the capsule has no words and no Copy), and
                // the card has its own close; the next take replaces it.
                hud.setLivePreview(true)
                hud.setPartial(text)
                hud.setPhase(.typingStopped)
                hud.setReason(block.reason)
                if block == .typingStopped(.permission) { hud.setNeedsAccessibility(true) }
                endedOnNote = true
                hud.offerCopy(text)
                state = .idle
                noteAccessibilityIfMissing()
                return
            }
            switch outcome {
            case .pasted:
                hud.hide(after: 0)
            case .unconfirmed:
                hud.hide(after: 0)
            case .savedToHistory(let block):
                // The words did not go in: the card keeps them with Copy and
                // names the reason, so the person never has to dig them out
                // of History or guess what went wrong.
                hud.setLivePreview(true)
                hud.setPartial(text)
                hud.setPhase(.savedToHistory)
                hud.setReason(block.reason)
                if block == .accessibilityOff { hud.setNeedsAccessibility(true) }
                endedOnNote = true
                hud.offerCopy(text)
            case .leftOnClipboard, .blockedBySecureInput:
                // The words wait on the clipboard: the card says so (the
                // capsule is one size and shows at most an icon).
                hud.setLivePreview(true)
                hud.setPartial(text)
                hud.setPhase(.copied)
                hud.setReason(Self.onClipboardNote)
                endedOnNote = true
                hud.offerCopy(text)
            }
            noteAccessibilityIfMissing()
        } catch {
            NSLog("pFlow: recording did not complete (error type: %@)", String(reflecting: type(of: error)))
            keepRecoverableText(after: error, duration: duration)
        }
        state = .idle
    }

    /// After a take that started without Accessibility: only if it is still
    /// off now. A grant approved during the take needs no setup page, and
    /// pFlow must not come to the front over an app it just pasted into.
    private func noteAccessibilityIfMissing() {
        guard takeAccessibilityOff else { return }
        takeAccessibilityOff = false
        guard !injector.accessibilityGranted else { return }
        accessibilityMissing?()
    }

    /// Recognition failed after words were already recognized. Keep those
    /// words in History instead of dropping them, and say so. Nothing is
    /// typed: the text never finished, so it is not treated as a success.
    private func keepRecoverableText(after error: Error, duration: Double?) {
        // Words already typed stay where they are; nothing more is typed. pFlow Dictation lets go now,
        // so the person's own input source is back between takes.
        let typed = take.map { injector.typedLive(session: $0) } ?? false
        if typingLive, let take { injector.endLive(session: take) }
        typingLive = false
        var kept = transcript.text
        var note = (typed: Self.keptTypedNote, untyped: Self.keptNote)
        var dropped = false
        if case TranscriptionError.interrupted(let recovered) = error, !recovered.isEmpty { kept = recovered }
        if case TranscriptionError.audioDropped(let recovered) = error {
            if !recovered.isEmpty { kept = recovered }
            note = (Self.droppedNote, Self.droppedNote)
            dropped = true
        }
        if case TranscriptionError.microphoneLost(let recovered) = error {
            if !recovered.isEmpty { kept = recovered }
            note = (Self.microphoneLostNote, Self.microphoneLostNote)
            dropped = true
        }
        transcript.cancel()
        kept = kept.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !kept.isEmpty else {
            // Nothing heard: still never silent when audio was lost.
            if dropped { explain(.failed, note.untyped, text: nil) } else { hud.hide(after: 0) }
            return
        }
        history.save(text: kept, duration: duration, device: recordingDevice,
                     spokenWordCount: kept.split(whereSeparator: \.isWhitespace).count,
                     applicationName: applicationName, applicationBundleID: applicationBundleID)
        explain(typed ? .liveTextKeptTyped : .liveTextKept, typed ? note.typed : note.untyped, text: kept)
    }

    /// pFlow did not put the text in: the card says why in one plain sentence
    /// and offers the words when there are any (it stays until closed or the
    /// next take); with nothing to copy it goes after a few seconds. The
    /// capsule itself only ever shows an icon.
    private func explain(_ phase: HUDPhase, _ reason: String, text: String?) {
        endedOnNote = true
        hud.setLivePreview(true)
        hud.setPhase(phase)
        hud.setReason(reason)
        if let text, !text.isEmpty {
            hud.setPartial(text)
            hud.offerCopy(text)
        } else {
            hud.hide(after: Self.noteSeconds)
        }
    }

    static let noteSeconds: Double = 6
    static let passwordNote = "That's a password field, so pFlow didn't type there."
    static let startFailedNote = "pFlow couldn't start recording, so nothing was typed."
    static let typedLeftNote = "Cancelled. The words pFlow already typed are still in the app."
    static let keptNote = "pFlow stopped listening early, so nothing was typed."
    static let keptTypedNote = "pFlow stopped listening early. The words it already typed stay in the app."
    static let microphoneLostNote = "The microphone stopped partway (a headset or input change), so nothing more was typed."
    static let droppedNote = "pFlow missed some of what you said while it got ready, so nothing more was typed."
    static let modelNotReadyNote = "The speech model for your language isn't on this Mac yet. Check your internet, then try again."
}
