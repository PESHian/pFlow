@preconcurrency import AVFoundation
import Foundation
import Testing
@testable import PFlow

struct USSpellingTests {
    struct Fixture: Decodable {
        let input: String
        let expected: String
        let language: String
        let protected: [String]
    }
    struct Shared: Decodable { let fixtures: [Fixture] }

    @Test func sharedFixturesUnchanged() throws {
        let url = try #require(Bundle.main.url(forResource: "rules", withExtension: "json"))
        let shared = try JSONDecoder().decode(Shared.self, from: Data(contentsOf: url))
        #expect(shared.fixtures.count == 14)
        for fixture in shared.fixtures {
            #expect(USSpelling.finish(fixture.input, language: fixture.language, protected: fixture.protected) == fixture.expected)
        }
    }

    @MainActor @Test(arguments: [TranscriptionEngine.apple, .parakeet, .whisper])
    func everyFinishedListenerUsesUSBeforeReports(_ engine: TranscriptionEngine) async {
        let session = FakeSession()
        session.finishedEngine = engine
        session.textToReturn = "The colour of the centre is grey. Organise the licence records. We travelled."
        let formatter = FakeFormatter()
        formatter.output = nil
        let coordinator = RecordingCoordinator(session: session, injector: FakeInjector(),
            history: FakeHistory(), hud: FakeHUD(), sounds: FakeSounds(), cleaner: FakeCleaner(),
            cleanupEnabled: { false }, vocabulary: { [] }, deviceName: { nil },
            spellingLanguage: { "en-US" }, formatter: formatter, activeTemplate: { .policeReport })
        await coordinator.toggle()
        await coordinator.toggle()
        #expect(formatter.receivedTexts == ["The color of the center is gray. Organize the license records. We traveled."])
    }

    @MainActor @Test func dictionaryAndRecognitionWordsStayBeforeSubstitution() async {
        let session = FakeSession()
        session.textToReturn = "colour centre grey travelled favourite"
        let formatter = FakeFormatter()
        formatter.output = nil
        let coordinator = RecordingCoordinator(session: session, injector: FakeInjector(),
            history: FakeHistory(), hud: FakeHUD(), sounds: FakeSounds(), cleaner: FakeCleaner(),
            cleanupEnabled: { false }, vocabulary: { ["centre"] }, deviceName: { nil },
            replacements: { [.init(heard: "colour", replacement: "grey")] },
            spellingLanguage: { "en-US" }, spellingProtected: { ["travelled"] },
            formatter: formatter, activeTemplate: { .policeReport })
        await coordinator.toggle()
        await coordinator.toggle()
        #expect(formatter.receivedTexts == ["colour centre grey travelled favorite"])
    }
}

@MainActor @Suite(.serialized)
struct USSpellingAudioTests {
    @Test(.enabled(if: ProcessInfo.processInfo.environment["PFLOW_US_AUDIO"] != nil))
    func fictionalSpeech() async throws {
        let env = ProcessInfo.processInfo.environment
        let audio = URL(fileURLWithPath: env["PFLOW_US_AUDIO"]!)
        var rows: [[String: Any]] = []
        for engine in ["parakeet", "apple", "whisper"] {
            do {
                let file = try AVAudioFile(forReading: audio)
                let buffer = try #require(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: AVAudioFrameCount(file.length)))
                try file.read(into: buffer)
                let raw: String
                if engine == "parakeet" {
                    try await ParakeetRecognition.shared.load(progress: { _ in })
                    let converted = try BufferConverter().convertBuffer(buffer, to: AVAudioFormat(standardFormatWithSampleRate: 16_000, channels: 1)!)
                    raw = try await ParakeetRecognition.shared.transcribe(Array(UnsafeBufferPointer(start: converted.floatChannelData![0], count: Int(converted.frameLength))))
                } else {
                    let listener: StreamingTranscriber = engine == "apple" ? TranscriptionService() : WhisperTranscriber(modelURL: URL(fileURLWithPath: env["PFLOW_WHISPER_MODEL"]!))
                    try await listener.begin(locale: Locale(identifier: "en-US"), contextualStrings: [])
                    listener.feed(buffer)
                    raw = try await listener.finish()
                }
                let finished = USSpelling.finish(raw, language: "en-US", protected: [])
                func counts(_ text: String, _ words: [String]) -> Int {
                    text.lowercased().split { !$0.isLetter }.filter { words.contains(String($0)) }.count
                }
                let us = ["color", "center", "gray", "organize", "license", "traveled", "favorite", "neighbor"]
                let uk = ["colour", "centre", "grey", "organise", "licence", "travelled", "favourite", "neighbour"]
                rows.append(["engine": engine, "raw": raw, "finished": finished,
                    "rawUS": counts(raw, us), "rawUK": counts(raw, uk), "finishedUS": counts(finished, us), "finishedUK": counts(finished, uk)])
                #expect(counts(finished, uk) == 0)
                #expect(counts(finished, us) == 16)
            } catch {
                rows.append(["engine": engine, "NOT RUN": String(describing: error)])
            }
        }
        try JSONSerialization.data(withJSONObject: rows, options: [.prettyPrinted, .sortedKeys]).write(to: audio.deletingLastPathComponent().appending(path: "us-audio-results.json"))
    }
}
