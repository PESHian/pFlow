import Foundation
import Testing
@testable import PFlow

final class ScratchDefaults {
    let folder: URL
    let name: String
    let defaults: UserDefaults

    init(_ prefix: String) {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("pflow-test-defaults-\(UUID().uuidString)", isDirectory: true)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        name = folder.appendingPathComponent(prefix).path
        defaults = UserDefaults(suiteName: name)!
    }

    deinit {
        defaults.removePersistentDomain(forName: name)
        try? FileManager.default.removeItem(at: folder)
    }

    static var preferencesFolder: URL {
        URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent("Library/Preferences", isDirectory: true)
    }
}

struct ScratchDefaultsTests {
    @Test func aScratchDomainLeavesNothingBehind() async throws {
        let before = Set((try? FileManager.default.contentsOfDirectory(atPath: ScratchDefaults.preferencesFolder.path)) ?? [])
        var folder: URL?
        do {
            let scratch = ScratchDefaults("pflow.im.tests")
            folder = scratch.folder
            scratch.defaults.set("com.apple.keylayout.ABC", forKey: InputMethodCleanup.restoreKey)
            scratch.defaults.synchronize()
            #expect(UserDefaults(suiteName: scratch.name)?.string(forKey: InputMethodCleanup.restoreKey) == "com.apple.keylayout.ABC")
        }
        try await Task.sleep(for: .seconds(1))
        let after = Set((try? FileManager.default.contentsOfDirectory(atPath: ScratchDefaults.preferencesFolder.path)) ?? [])
        #expect(after.subtracting(before).filter { $0.hasPrefix("pflow.im.") }.isEmpty, "no pflow.im.* domain in ~/Library/Preferences")
        #expect(!FileManager.default.fileExists(atPath: folder!.path), "the scratch folder is gone")
    }

    /// The test host is a Debug build: its own app ID and cleanup targets, never pFlow's real ones.
    @Test func theTestHostIsNotTheRealApp() throws {
        #expect(Bundle.main.bundleIdentifier == "com.pesh.pflow.debug")
        #expect(TroubleshootingLog.appIdentifier == "com.pesh.pflow.debug")
        #expect(InputMethodCleanup.sourceID == "com.pesh.inputmethod.pFlow.debug")
        #expect(InputMethodCleanup.bundleName == "pFlow Dictation Debug.app", "never touches the real pFlow Dictation.app")
        let embeddedDir = Bundle.main.bundleURL.appendingPathComponent("Contents/Library/Input Methods")
        #expect(FileManager.default.fileExists(atPath: embeddedDir.appendingPathComponent("pFlow Dictation Debug.app").path), "Debug helper is embedded")
        #expect(!FileManager.default.fileExists(atPath: embeddedDir.appendingPathComponent("pFlow Dictation.app").path), "Release helper is never embedded in Debug")
    }
}
