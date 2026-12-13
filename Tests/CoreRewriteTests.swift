import AppKit
import Foundation
import Testing
@testable import PFlow

struct CoreRewriteTests {
    @Test func testHarnessSignalsPreventNormalStartupIndependently() {
        #expect(!RuntimeMode.testHarness(environment: [:], hasTestClass: false))
        #expect(RuntimeMode.testHarness(environment: ["XCTestConfigurationFilePath": ""], hasTestClass: false))
        #expect(RuntimeMode.testHarness(environment: [:], hasTestClass: true))
        #expect(!RuntimeMode.testHarness(environment: ["UNRELATED": "XCTestCase"], hasTestClass: false))
    }

    @Test func disabledSoundIsSilentAndChangingTheSettingAppliesToBothCuesImmediately() {
        var cues: [SystemSoundPlayer.Cue] = []
        let player = SystemSoundPlayer { _, cue in cues.append(cue) }
        var enabled = false
        player.enabled = { enabled }
        player.playStart()
        player.playStop()
        #expect(cues.isEmpty)
        enabled = true
        player.playStart()
        player.playStop()
        #expect(cues == [.start, .stop])
        enabled = false
        player.playStop()
        #expect(cues.count == 2)
    }

    @Test func startupDefaultsRespectSavedFalseValuesAndTheSavedLanguage() throws {
        let suite = "pflow-core-rewrite-\(UUID().uuidString)"
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let fresh = AppStartupSettings(defaults: defaults)
        #expect(fresh.sounds && fresh.menuBar && fresh.cleanup)
        #expect(!fresh.dock && !fresh.log && fresh.language == "system")
        for key in ["soundsEnabled", "showInMenuBar", "cleanupEnabled"] { defaults.set(false, forKey: key) }
        defaults.set(true, forKey: "showInDock")
        defaults.set(true, forKey: TroubleshootingLog.defaultsKey)
        defaults.set("en-US", forKey: "dictationLanguage")
        let saved = AppStartupSettings(defaults: defaults)
        #expect(!saved.sounds && !saved.menuBar && !saved.cleanup)
        #expect(saved.dock && saved.log && saved.language == "en-US")
    }

    @Test func objectiveCBridgeReportsTheExceptionAndSuccessfulCallsReturnNoError() {
        var called = false
        let success = AudioExceptionBoundary.run { called = true }
        #expect(called && success == nil)
        let thrown = AudioExceptionBoundary.run {
            NSException(name: .invalidArgumentException, reason: "Fictional invalid audio format", userInfo: nil).raise()
        }
        let failure = thrown.map { $0 as NSError }
        #expect(failure?.domain == "com.pesh.pflow.AudioException")
        #expect(failure?.code == 1)
        #expect(failure?.localizedDescription == "Fictional invalid audio format")
        #expect(failure?.userInfo["ExceptionName"] as? String == NSExceptionName.invalidArgumentException.rawValue)
    }
}
