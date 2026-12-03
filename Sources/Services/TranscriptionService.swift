import Speech
import AVFoundation

final class TranscriptionService: StreamingTranscriber {
    var onTranscript: ((String) -> Void)?

    private struct PreparedAudio {
        let module: SpeechTranscriber
        let analyzer: SpeechAnalyzer
        let format: AVAudioFormat
    }
    private var prepared: PreparedAudio?
    private let converter = BufferConverter()
    private var inputBuilder: AsyncStream<AnalyzerInput>.Continuation?
    private var recognizerTask: Task<Void, Never>?
    // Written by the results task, read by finish(); the lock keeps them consistent.
    private let textLock = NSLock()
    private var finalized = ""
    private var volatile = ""
    private var recognitionFailed = false
    private let reportingOptions: Set<SpeechTranscriber.ReportingOption>

    /// `fastResults` asks Apple Speech for quicker, less settled live words.
    /// Timing runs compare it with the default; see the speed table in the ledger.
    init(fastResults: Bool = false) {
        reportingOptions = fastResults ? [.volatileResults, .fastResults] : [.volatileResults]
    }

    /// The supported locale to transcribe `locale` with, or nil if this engine
    /// covers none of it. The returned locale is what must be handed to
    /// `SpeechTranscriber` — `locale` itself may carry extensions it rejects.
    static func resolvedLocale(for locale: Locale) async -> Locale? {
        SpeechLocale.bestMatch(for: locale, in: await SpeechTranscriber.supportedLocales)
    }

    static func isSupported(locale: Locale) async -> Bool {
        await resolvedLocale(for: locale) != nil
    }

    static func availableLocales() async -> [Locale] {
        await SpeechTranscriber.supportedLocales
    }

    private func configuredModule(_ locale: Locale) -> SpeechTranscriber {
        SpeechTranscriber(locale: locale, transcriptionOptions: [], reportingOptions: reportingOptions,
                          attributeOptions: [.audioTimeRange])
    }

    func begin(locale: Locale, contextualStrings: [String]) async throws {
        textLock.withLock {
            (finalized, volatile, recognitionFailed) = ("", "", false)
        }
        let module = configuredModule(locale)
        let pipeline = SpeechAnalyzer(modules: [module])
        if contextualStrings.count > 0 {
            let hints = AnalysisContext()
            hints.contextualStrings[.general] = contextualStrings
            try? await pipeline.setContext(hints)
        }
        do { try await Self.ensureModel(for: module, locale: locale) }
        catch { throw TranscriptionError.modelNotReady }
        let preferred = await SpeechAnalyzer.bestAvailableAudioFormat(compatibleWith: [module])
        guard let preferred else { throw TranscriptionError.invalidFormat }
        prepared = PreparedAudio(module: module, analyzer: pipeline, format: preferred)
        let channel = AsyncStream<AnalyzerInput>.makeStream()
        inputBuilder = channel.continuation
        let results = module.results.map { result in
            (text: String(result.text.characters), isFinal: result.isFinal)
        }
        readResults(results)
        try await pipeline.start(inputSequence: channel.stream)
    }

    func feed(_ buffer: AVAudioPCMBuffer) {
        if let format = prepared?.format, let destination = inputBuilder,
           let converted = try? converter.convertBuffer(buffer, to: format) {
            destination.yield(AnalyzerInput(buffer: converted))
        }
    }

    /// Reads the recognizer's results until the stream ends: a final result is added for good, a
    /// volatile one replaces the last volatile one (a revision of the unfinished words, not more words).
    func readResults<S: AsyncSequence>(_ results: S) where S.Element == (text: String, isFinal: Bool) {
        recognizerTask = Task { [weak self] in
            do {
                for try await result in results {
                    guard let self else { return }
                    let snapshot = self.textLock.withLock {
                        if result.isFinal {
                            self.finalized += result.text
                            self.volatile = ""
                        } else {
                            self.volatile = result.text
                        }
                        return self.finalized + self.volatile
                    }
                    self.onTranscript?(snapshot)
                }
            } catch {
                if !Task.isCancelled {
                    NSLog("pFlow: live recognition stopped: \(error.localizedDescription)")
                    self?.textLock.withLock { self?.recognitionFailed = true }
                }
            }
        }
    }

    /// How long the end of a take waits for the results stream to end once the analyzer finished.
    static let resultsDrain: Duration = .milliseconds(1500)

    func finish() async throws -> String {
        inputBuilder?.finish()
        try? await prepared?.analyzer.finalizeAndFinishThroughEndOfInput()
        // The analyzer is done, but its last final result may still be on its way to the reader:
        // the stream is let end (bounded), not cancelled under it, so the last words are kept.
        if let reader = recognizerTask { _ = await Self.drain(reader, within: Self.resultsDrain) }
        recognizerTask = nil

        // Words seen live but never finalized (the stream did not finish them in time) still count:
        // they are the last words the person saw.
        let (text, kept, failed) = textLock.withLock { (finalized + volatile, finalized + volatile, recognitionFailed) }
        prepared = nil
        inputBuilder = nil
        if failed {
            throw TranscriptionError.interrupted(kept: kept.trimmingCharacters(in: .whitespacesAndNewlines))
        }
        return text.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// Lets `task` end by itself within `limit`, else cancels it (and waits for that). True when it
    /// ended by itself.
    static func drain(_ task: Task<Void, Never>, within limit: Duration) async -> Bool {
        await withTaskGroup(of: Bool.self) { group in
            group.addTask { await task.value; return true }
            group.addTask { try? await Task.sleep(for: limit); return false }
            let first = await group.next() ?? false
            if !first { task.cancel() }
            group.cancelAll()
            return first
        }
    }

    /// Reserve the model ahead of time at launch so the first dictation isn't held up by it.
    static func prepareModel(for locale: Locale) async {
        let model = SpeechTranscriber(locale: locale, transcriptionOptions: [],
                                      reportingOptions: [.volatileResults], attributeOptions: [.audioTimeRange])
        try? await ensureModel(for: model, locale: locale)
    }

    private static func ensureModel(for transcriber: SpeechTranscriber, locale: Locale) async throws {
        let tag = locale.identifier(.bcp47)
        let downloaded = await SpeechTranscriber.installedLocales
        let hasModel = downloaded.contains { $0.identifier(.bcp47) == tag }
        if !hasModel, let installation = try await AssetInventory.assetInstallationRequest(supporting: [transcriber]) {
            try await installation.downloadAndInstall()
        }
        let reservations = await AssetInventory.reservedLocales
        if reservations.contains(where: { $0.identifier(.bcp47) == tag }) { return }
        do { try await AssetInventory.reserve(locale: locale) }
        catch { NSLog("pFlow: could not reserve locale \(locale.identifier): \(error.localizedDescription)") }
    }
}
