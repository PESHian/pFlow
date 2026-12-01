import Foundation
import AVFoundation
import Testing
@testable import PFlow

struct ParakeetTranscriberTests {
    final class Backup: StreamingTranscriber {
        var onTranscript: ((String) -> Void)?
        var onLiveStopped: (() -> Void)?
        var frames = 0
        var canceled = false
        func begin(locale: Locale, contextualStrings: [String]) async throws {}
        func feed(_ buffer: AVAudioPCMBuffer) { frames += Int(buffer.frameLength); onTranscript?("live words") }
        func finish() async throws -> String { "The whole Apple take, including the end." }
        func cancel() async { canceled = true }
    }
    enum Failure: Error { case forced }
    @Test func failedParakeetKeepsAppleAudioAndExistingLiveWords() async throws {
        let backup = Backup()
        let engine = ParakeetTranscriber(fallback: backup, recognize: { samples in
            #expect(samples.count == 1600)
            throw Failure.forced
        })
        var live = ""
        engine.onTranscript = { live = $0 }
        try await engine.begin(locale: Locale(identifier: "en-US"), contextualStrings: ["Wix"])
        let format = AVAudioFormat(standardFormatWithSampleRate: 16_000, channels: 1)!
        let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 1600)!
        buffer.frameLength = 1600
        memset(buffer.floatChannelData![0], 0, 1600 * MemoryLayout<Float>.size)
        engine.feed(buffer)
        #expect(try await engine.finish() == "The whole Apple take, including the end.")
        #expect(!engine.usedParakeet)
        #expect(backup.frames == 1600)
        #expect(live == "live words")
    }
    @Test func successfulParakeetMarksItsOwnWords() async throws {
        let engine = ParakeetTranscriber(fallback: Backup(), recognize: { _ in "Candle wicks." })
        try await engine.begin(locale: Locale(identifier: "en-US"), contextualStrings: [])
        #expect(try await engine.finish() == "Candle wicks.")
        #expect(engine.usedParakeet)
    }
    @Test func unsupportedLanguageNeverCallsParakeet() async throws {
        let engine = ParakeetTranscriber(fallback: Backup(), recognize: { _ in
            Issue.record("Unsupported language reached Parakeet")
            return "wrong"
        })
        try await engine.begin(locale: Locale(identifier: "ja-JP"), contextualStrings: [])
        #expect(try await engine.finish() == "The whole Apple take, including the end.")
    }
}
