@preconcurrency import AVFoundation
import Foundation

/// Apple keeps the complete take and supplies the existing live words. Parakeet
/// replaces only the finished text, so a failed local pass never loses Apple's take.
final class ParakeetTranscriber: StreamingTranscriber {
    var onTranscript: ((String) -> Void)? {
        didSet { fallback.onTranscript = onTranscript }
    }
    var onLiveStopped: (() -> Void)? {
        didSet { fallback.onLiveStopped = onLiveStopped }
    }
    private let fallback: StreamingTranscriber
    private let recognize: ([Float]) async throws -> String
    private let queue = DispatchQueue(label: "com.pesh.parakeet.audio")
    private var samples: [Float] = []
    private var converter = BufferConverter()
    private var format: AVAudioFormat?
    private(set) var usedParakeet = false
    private var failed = false
    private var supported = true
    init(fallback: StreamingTranscriber,
         recognize: @escaping ([Float]) async throws -> String = { try await ParakeetRecognition.shared.transcribe($0) }) {
        self.fallback = fallback
        self.recognize = recognize
    }
    func begin(locale: Locale, contextualStrings: [String]) async throws {
        usedParakeet = false
        supported = ParakeetLanguages.supports(locale)
        if !supported { log("Parakeet fallback to Apple: unsupported language", by: .app) }
        try await fallback.begin(locale: locale, contextualStrings: contextualStrings)
    }
    func feed(_ buffer: AVAudioPCMBuffer) {
        fallback.feed(buffer)
        guard supported else { return }
        // Conversion and copying finish before AVAudioEngine reuses its tap buffer.
        queue.sync {
            guard !failed else { return }
            do {
                if format != buffer.format { converter = BufferConverter(); format = buffer.format }
                let target = AVAudioFormat(standardFormatWithSampleRate: 16_000, channels: 1)!
                let converted = try converter.convertBuffer(buffer, to: target)
                guard let channel = converted.floatChannelData?[0] else { failed = true; return }
                samples.append(contentsOf: UnsafeBufferPointer(start: channel, count: Int(converted.frameLength)))
            } catch { failed = true }
        }
    }
    func finish() async throws -> String {
        // Finish the Apple stream even when Parakeet supplies the final text.
        let apple: Result<String, Error>
        do { apple = .success(try await fallback.finish()) }
        catch { apple = .failure(error) }
        defer { queue.sync { samples.removeAll() } }
        try Task.checkCancellation()
        guard supported else { return try apple.get() }
        guard !queue.sync(execute: { failed }) else {
            log("Parakeet fallback to Apple: audio conversion failed", by: .app)
            return try apple.get()
        }
        return try await ParakeetFinalText.choose(primary: {
            let audio = self.queue.sync { self.samples }
            let text = try await self.recognize(audio)
            self.usedParakeet = !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            return text
        }, backup: { try apple.get() }, failed: {
            log("Parakeet fallback to Apple: model unavailable or recognition failed", by: .app)
        })
    }
    private func log(_ line: String, by writer: TroubleshootingLog.Writer) {
        if TroubleshootingLog.isOn { TroubleshootingLog.append(line, by: writer) }
    }
    func cancel() async {
        await fallback.cancel()
        queue.sync { samples.removeAll(); failed = true }
    }
}
