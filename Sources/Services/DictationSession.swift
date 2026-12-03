import AVFoundation

@MainActor
protocol DictationSessioning: AnyObject {
    var finishedEngine: TranscriptionEngine { get }
    var onLevel: ((Float) -> Void)? { get set }
    /// Transcript revisions for the take started with `start(take:)`, on the
    /// main thread. Bursts are coalesced, so not every revision arrives.
    var onTranscript: ((TranscriptUpdate) -> Void)? { get set }
    /// Live words stopped during the current take; the take still finishes.
    var onLiveStopped: (() -> Void)? { get set }
    /// The microphone stopped giving audio during the current take (a device change).
    var onMicrophoneLost: (() -> Void)? { get set }
    /// `live` is the take's Live text choice. Off adds no live recognition work.
    func start(take: String, live: Bool) async throws
    /// Ends the take and returns its final update, numbered after every partial.
    func stop() async throws -> TranscriptUpdate
    func cancel() async
    func setCapturePaused(_ paused: Bool) throws
}

extension DictationSessioning {
    var finishedEngine: TranscriptionEngine { .apple }
    func cancel() async { _ = try? await stop() }
    var onLiveStopped: (() -> Void)? {
        get { nil }
        set {}
    }
    var onMicrophoneLost: (() -> Void)? {
        get { nil }
        set {}
    }
}

/// Where a take's audio comes from: the microphone in the app, a recording
/// played in real time in timing runs.
protocol AudioCapturing: AnyObject {
    /// Called on the audio thread for each captured buffer.
    var onBuffer: ((AVAudioPCMBuffer) -> Void)? { get set }
    /// Called on the audio thread with a normalized 0...1 level.
    var onLevel: ((Float) -> Void)? { get set }
    func start() throws
    func stop()
    func pause()
    func resume() throws
    /// Called on the main queue when a device change left nothing recording.
    var onLost: (() -> Void)? { get set }
}

extension AudioCaptureService: AudioCapturing {}

@MainActor
final class DictationSession: DictationSessioning {
    private(set) var finishedEngine: TranscriptionEngine = .apple
    var onLevel: ((Float) -> Void)?
    var onTranscript: ((TranscriptUpdate) -> Void)?
    var onLiveStopped: (() -> Void)?
    var onMicrophoneLost: (() -> Void)?

    private let capture: AudioCapturing
    private let whisperModel: URL
    private let parakeetEngine: (StreamingTranscriber) -> ParakeetTranscriber
    private let appleEngine: () -> StreamingTranscriber
    /// The fast recognizer for live words only (DualTranscriber); nil keeps one recognizer.
    private let appleLiveEngine: (() -> StreamingTranscriber)?
    private let relay: AudioBufferRelay
    private var transcriber: StreamingTranscriber?
    private var feed: LiveTranscriptFeed?
    private var locale: Locale
    private var capturePaused = false
    /// The microphone stopped giving audio partway through this take (a device change).
    private var microphoneLost = false

    func setCapturePaused(_ paused: Bool) throws {
        capturePaused = paused
        if paused { capture.pause() } else { try capture.resume() }
    }

    /// The user's dictionary, read fresh at the start of each dictation so edits
    /// take effect on the next press with no restart.
    var contextualStrings: () -> [String] = { [] }
    var selectedEngine: () -> TranscriptionEngine = { .apple }

    /// The locale the on-device transcriber will actually run, resolved from the
    /// user's locale. `.unsupported` means no on-device model covers it. We stop
    /// there rather than fall back to anything that would leave the device.
    enum Resolution {
        case supported(Locale)
        case unsupported
    }

    /// Resolved once per language — querying supported locales is slow enough
    /// to be felt on the first keypress. Keyed by the language asked for, so a
    /// resolution is never used for another language, whatever order a
    /// launch prewarm and a language change finish in.
    private static var resolutions: [String: Resolution] = [:]

    init(locale: Locale = .current, capture: AudioCapturing = AudioCaptureService(),
         whisperModel: URL = WhisperModelStore.modelURL,
         appleEngine: @escaping () -> StreamingTranscriber = { TranscriptionService() },
         appleLiveEngine: (() -> StreamingTranscriber)? = { TranscriptionService(fastResults: true) },
         relay: AudioBufferRelay = AudioBufferRelay(),
         parakeetEngine: @escaping (StreamingTranscriber) -> ParakeetTranscriber = { ParakeetTranscriber(fallback: $0) }) {
        self.parakeetEngine = parakeetEngine
        self.relay = relay
        self.locale = locale
        self.capture = capture
        self.whisperModel = whisperModel
        self.appleEngine = appleEngine
        self.appleLiveEngine = appleLiveEngine
    }

    /// Switch dictation language while idle. The next recording uses the new
    /// language's own resolution.
    func setLocale(_ newLocale: Locale) {
        locale = newLocale
    }

    #if DEBUG
    /// The VM harness replays recognizer output recorded on a Mac whose Speech works.
    static func assumeSupported(_ locale: Locale) { resolutions[locale.identifier] = .supported(locale) }
    #endif

    static func resolve(for locale: Locale) async -> Resolution {
        let available = await TranscriptionService.resolvedLocale(for: locale)
        return available.map(Resolution.supported) ?? .unsupported
    }

    static func prewarm(locale: Locale = .current) async {
        let requestedKey = locale.identifier
        let answer = await resolve(for: locale)
        resolutions[requestedKey] = answer
        if case let .supported(modelLocale) = answer { await TranscriptionService.prepareModel(for: modelLocale) }
    }

    private func beginCapture(for channel: LiveTranscriptFeed) throws {
        relay.reset()
        microphoneLost = false
        capture.onLevel = { [weak self] level in
            Task { @MainActor in self?.onLevel?(level) }
        }
        capture.onBuffer = { [weak self] audio in self?.relay.receive(audio) }
        capture.onLost = { [weak self] in
            Task { @MainActor in
                if let owner = self, owner.feed === channel {
                    owner.microphoneLost = true
                    owner.onMicrophoneLost?()
                }
            }
        }
        try capture.start()
        if capturePaused { capture.pause() }
    }

    private func makeEngine(_ choice: TranscriptionEngine, live: Bool) -> StreamingTranscriber {
        if choice == .whisper {
            let model = whisperModel
            return WhisperTranscriber(modelURL: model, liveWorker: live ? { WhisperLiveProcess(model: model) } : nil)
        }
        let apple: StreamingTranscriber
        if live, let fast = appleLiveEngine { apple = DualTranscriber(live: fast(), final: appleEngine()) }
        else { apple = appleEngine() }
        return choice == .parakeet ? parakeetEngine(apple) : apple
    }

    private func engineLocale(for choice: TranscriptionEngine) async -> Resolution {
        if choice == .whisper { return .supported(locale) }
        let requested = locale
        if let known = Self.resolutions[requested.identifier] { return known }
        let answer = await Self.resolve(for: requested)
        Self.resolutions[requested.identifier] = answer
        return answer
    }

    func start(take: String, live: Bool) async throws {
        feed?.close()
        let channel = LiveTranscriptFeed(session: take) { [weak self] update in self?.onTranscript?(update) }
        feed = channel
        let requestedEngine = selectedEngine()
        finishedEngine = requestedEngine
        if requestedEngine == .whisper && !WhisperModelStore.hasModel(at: whisperModel) { throw WhisperError.modelNeeded }
        // Capture precedes model setup, and the relay retains the opening words.
        try beginCapture(for: channel)
        let resolution = await engineLocale(for: requestedEngine)
        guard case .supported(let recognizedLocale) = resolution else {
            capture.stop()
            relay.reset()
            throw TranscriptionError.unsupportedLocale
        }
        let recognizer = makeEngine(requestedEngine, live: live)
        recognizer.onTranscript = channel.post
        recognizer.onLiveStopped = { [weak self] in
            Task { @MainActor in
                if let owner = self, owner.feed === channel { owner.onLiveStopped?() }
            }
        }
        transcriber = recognizer
        do { try await recognizer.begin(locale: recognizedLocale, contextualStrings: contextualStrings()) }
        catch {
            capture.stop()
            relay.reset()
            transcriber = nil
            throw error
        }
        relay.attach(recognizer.feed)
    }

    func stop() async throws -> TranscriptUpdate {
        capture.stop()
        let dropped = relay.dropped
        relay.reset()
        let feed = self.feed ?? LiveTranscriptFeed(session: "", deliver: { _ in })
        defer {
            transcriber = nil
            feed.close()
            self.feed = nil
        }
        let text = try await transcriber?.finish() ?? ""
        if let parakeet = transcriber as? ParakeetTranscriber {
            finishedEngine = parakeet.usedParakeet ? .parakeet : .apple
        }
        if TroubleshootingLog.isOn { TroubleshootingLog.append("take listener: \(finishedEngine.rawValue)", by: .app) }
        // Audio held while recognition got ready ran past what pFlow keeps: the text has a gap, so
        // it is never put in as if whole; the take keeps it in History and says what happened.
        if dropped > 0 {
            NSLog("pFlow: audio dropped while recognition got ready: \(dropped) buffers")
            throw TranscriptionError.audioDropped(kept: text.trimmingCharacters(in: .whitespacesAndNewlines))
        }
        // The microphone stopped partway (a headset went away): the words so far are kept and the
        // take says so, never put in as if it were the whole of what was said.
        if microphoneLost {
            throw TranscriptionError.microphoneLost(kept: text.trimmingCharacters(in: .whitespacesAndNewlines))
        }
        return feed.finish(text)
    }

    func cancel() async {
        capture.stop()
        relay.reset()
        feed?.close()
        feed = nil
        await transcriber?.cancel()
        transcriber = nil
    }
}
