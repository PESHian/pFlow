import Foundation
import Testing
@testable import PFlow

struct ParakeetPolicyTests {
    func scratch() -> (UserDefaults, String) {
        let name = "pflow.parakeet.tests." + UUID().uuidString
        return (UserDefaults(suiteName: name)!, name)
    }
    @Test func freshInstallStartsOnParakeetWithoutNoticeAndChoiceSticks() {
        let (d, name) = scratch(); defer { d.removePersistentDomain(forName: name) }
        #expect(TranscriptionEngine.saved(in: d) == .parakeet)
        #expect(!TranscriptionEngine.takeNotice(in: d))
        for engine in TranscriptionEngine.allCases {
            engine.save(in: d)
            #expect(TranscriptionEngine.saved(in: UserDefaults(suiteName: name)!) == engine)
        }
    }
    @Test func updatesKeepEachListenerAndNoticeNeverReturns() {
        for engine in [TranscriptionEngine.apple, .whisper] {
            let (d, name) = scratch(); defer { d.removePersistentDomain(forName: name) }
            engine.save(in: d)
            #expect(TranscriptionEngine.saved(in: d) == engine)
            #expect(TranscriptionEngine.takeNotice(in: d))
            // Keep and close make no settings change; both count as seen.
            #expect(TranscriptionEngine.saved(in: d) == engine)
            #expect(!TranscriptionEngine.takeNotice(in: UserDefaults(suiteName: name)!))
            TranscriptionEngine.parakeet.save(in: d)
            #expect(TranscriptionEngine.saved(in: d) == .parakeet)
        }
    }
    @Test func olderAppleInstallWithoutSavedEngineStaysOnApple() {
        let (d, name) = scratch(); defer { d.removePersistentDomain(forName: name) }
        d.set(true, forKey: "pflow.loginAttempted")
        #expect(TranscriptionEngine.saved(in: d) == .apple)
        #expect(TranscriptionEngine.takeNotice(in: d))
        #expect(!TranscriptionEngine.takeNotice(in: d))
    }
    @Test func failedDownloadAndQuitKeepSwitchUntilReady() {
        for engine in [TranscriptionEngine.apple, .whisper] {
            let (d, name) = scratch(); defer { d.removePersistentDomain(forName: name) }
            engine.save(in: d)
            _ = TranscriptionEngine.takeNotice(in: d)
            TranscriptionEngine.requestSwitch(in: d)
            // Failed download: no completion; old listener works, intent survives a new defaults instance.
            let relaunched = UserDefaults(suiteName: name)!
            #expect(TranscriptionEngine.saved(in: relaunched) == engine)
            #expect(relaunched.bool(forKey: TranscriptionEngine.pendingSwitchKey))
            #expect(!TranscriptionEngine.takeNotice(in: relaunched))
            #expect(TranscriptionEngine.completeSwitch(in: relaunched))
            #expect(TranscriptionEngine.saved(in: d) == .parakeet)
            #expect(!TranscriptionEngine.completeSwitch(in: d))
        }
    }
    @Test func explicitChoiceCancelsPendingSwitch() {
        let (d, name) = scratch(); defer { d.removePersistentDomain(forName: name) }
        TranscriptionEngine.apple.save(in: d)
        TranscriptionEngine.requestSwitch(in: d)
        TranscriptionEngine.whisper.save(in: d)
        #expect(!TranscriptionEngine.completeSwitch(in: d))
        #expect(TranscriptionEngine.saved(in: d) == .whisper)
    }
    @Test func languagesUseOnlyTheTwentyFiveSupportedCodes() {
        #expect(ParakeetLanguages.supported.count == 25)
        for language in ParakeetLanguages.supported { #expect(ParakeetLanguages.supports(Locale(identifier: language))) }
        for language in ["zh-Hant", "ja", "ar", "xx"] { #expect(!ParakeetLanguages.supports(Locale(identifier: language))) }
    }
    enum Failure: Error { case model }
    @Test func failedOrEmptyPrimaryKeepsCompleteBackupAndLogsReason() async throws {
        for empty in [false, true] {
            var logged = false
            let text = try await ParakeetFinalText.choose(primary: {
                if empty { return "  " }; throw Failure.model
            }, backup: { "The whole take, including its last words." }, failed: { logged = true })
            #expect(text == "The whole take, including its last words.")
            #expect(logged)
        }
    }
    @Test func primaryWinsAndCancellationNeverInsertsBackup() async throws {
        var usedBackup = false
        let text = try await ParakeetFinalText.choose(primary: { "Set up Wix authentication." }, backup: {
            usedBackup = true; return "wicks"
        }, failed: {})
        #expect(text == "Set up Wix authentication.")
        #expect(!usedBackup)
        await #expect(throws: CancellationError.self) {
            try await ParakeetFinalText.choose(primary: { throw CancellationError() }, backup: {
                usedBackup = true; return "wrong"
            }, failed: {})
        }
        #expect(!usedBackup)
    }
}
