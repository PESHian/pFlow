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
