import Foundation
import SwiftData
import Testing
@testable import PFlow

struct LegacyIdentityTests {
    @Test func settingsAndFilesCarryOverOnceWithoutOverwritingOrDeleting() throws {
        let domain = "pflow.migration.test.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(domain)
        defer { defaults.removePersistentDomain(forName: domain); try? FileManager.default.removeItem(at: root) }
        let source = root.appendingPathComponent("Application Support/\(LegacyIdentity.releaseID)/Models")
        try FileManager.default.createDirectory(at: source, withIntermediateDirectories: true)
        try Data("fictional downloaded model".utf8).write(to: source.appendingPathComponent("model.bin"))
        defaults.set("new choice", forKey: "transcriptionEngine")
        let old: [String: Any] = ["transcriptionEngine": "whisper", "dictionary": ["Pesh"], "templates": "fictional", "noticeSeen": true, "pendingSwitch": true, "troubleshootingLog": true]
        try LegacyIdentity.carryOver(defaults: defaults, old: old, library: root)
        #expect(defaults.string(forKey: "transcriptionEngine") == "new choice")
        #expect(defaults.stringArray(forKey: "dictionary") == ["Pesh"])
        #expect(defaults.bool(forKey: "noticeSeen") && defaults.bool(forKey: "pendingSwitch"))
        #expect(defaults.bool(forKey: "troubleshootingLog"))
        let target = root.appendingPathComponent("Application Support/pFlow/Models/model.bin")
        #expect(try Data(contentsOf: target) == Data(contentsOf: source.appendingPathComponent("model.bin")))
        defaults.removeObject(forKey: "dictionary")
        try LegacyIdentity.carryOver(defaults: defaults, old: old, library: root)
        #expect(defaults.object(forKey: "dictionary") == nil)
        #expect(FileManager.default.fileExists(atPath: source.appendingPathComponent("model.bin").path))
    }

    @Test func freshInstallDoesNotEnableLogging() throws {
        let domain = "pflow.migration.test.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        try LegacyIdentity.carryOver(defaults: defaults, old: [:], library: URL(fileURLWithPath: "/nonexistent-pflow-test"))
        #expect(!defaults.bool(forKey: "troubleshootingLog"))
    }
}
