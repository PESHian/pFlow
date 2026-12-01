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

    @Test func existingFoldersMergeAllLegacySourcesWithoutOverwriting() throws {
        let scratch = ScratchDefaults("pflow.merge.fixture")
        let fm = FileManager.default, root = scratch.folder
        for parent in ["Application Support", "Caches"] {
            for name in [LegacyIdentity.releaseID, LegacyIdentity.oldFolderName] {
                let source = root.appendingPathComponent(parent + "/" + name + "/Models")
                try fm.createDirectory(at: source, withIntermediateDirectories: true)
                try Data(name.utf8).write(to: source.appendingPathComponent(name + ".bin"))
                try Data("old".utf8).write(to: source.appendingPathComponent("keep.bin"))
                let targetName = parent == "Caches" && name == LegacyIdentity.releaseID ? "com.pesh.pflow" : "pFlow"
                let target = root.appendingPathComponent(parent + "/" + targetName + "/Models")
                try fm.createDirectory(at: target, withIntermediateDirectories: true)
                try Data("new".utf8).write(to: target.appendingPathComponent("keep.bin"))
            }
        }
        try LegacyIdentity.carryOver(defaults: scratch.defaults, old: ["soundsEnabled": false], library: root)
        for parent in ["Application Support", "Caches"] {
            for name in [LegacyIdentity.releaseID, LegacyIdentity.oldFolderName] {
                let targetName = parent == "Caches" && name == LegacyIdentity.releaseID ? "com.pesh.pflow" : "pFlow"
                let target = root.appendingPathComponent(parent + "/" + targetName + "/Models")
                #expect(try Data(contentsOf: target.appendingPathComponent(name + ".bin")) == Data(name.utf8))
                #expect(try Data(contentsOf: target.appendingPathComponent("keep.bin")) == Data("new".utf8))
                #expect(fm.fileExists(atPath: root.appendingPathComponent(parent + "/" + name + "/Models/keep.bin").path))
            }
        }
    }

    @Test func failedMergeDoesNotMarkCompleteAndRetryKeepsExistingSettings() throws {
        let scratch = ScratchDefaults("pflow.merge.failure")
        let fm = FileManager.default, root = scratch.folder
        let source = root.appendingPathComponent("Application Support/" + LegacyIdentity.oldFolderName)
        try fm.createDirectory(at: source, withIntermediateDirectories: true)
        try Data("model".utf8).write(to: source.appendingPathComponent("model.bin"))
        let target = root.appendingPathComponent("Application Support/pFlow")
        try Data("blocking file".utf8).write(to: target)
        #expect(throws: (any Error).self) {
            try LegacyIdentity.carryOver(defaults: scratch.defaults, old: ["soundsEnabled": true], library: root)
        }
        #expect(!scratch.defaults.bool(forKey: LegacyIdentity.marker))
        #expect(fm.fileExists(atPath: source.appendingPathComponent("model.bin").path))
        scratch.defaults.set(false, forKey: "soundsEnabled")
        try fm.removeItem(at: target)
        try LegacyIdentity.carryOver(defaults: scratch.defaults, old: ["soundsEnabled": true], library: root)
        #expect(scratch.defaults.bool(forKey: LegacyIdentity.marker))
        #expect(!scratch.defaults.bool(forKey: "soundsEnabled"))
        #expect(try Data(contentsOf: target.appendingPathComponent("model.bin")) == Data("model".utf8))
    }

    @Test @MainActor func realDictionaryTemplatesAndListenerSettingsReadBack() throws {
        let old = ScratchDefaults("pflow.old.fixture"), fresh = ScratchDefaults("pflow.new.fixture")
        defer { withExtendedLifetime((old, fresh)) {} }
        let vocabulary = VocabularyStore(defaults: old.defaults)
        vocabulary.add("Pesh")
        vocabulary.addReplacement(heard: "wicks", replacement: "Wix")
        let template = DictationTemplate.general
        old.defaults.set(try JSONEncoder().encode([template]), forKey: TemplateStore.savedKey)
        old.defaults.set(2, forKey: TemplateStore.catalogKey)
        old.defaults.set(template.id.uuidString, forKey: "pflow.template.active")
        TranscriptionEngine.whisper.save(in: old.defaults)
        old.defaults.set(true, forKey: TranscriptionEngine.noticeKey)
        old.defaults.set(true, forKey: TranscriptionEngine.pendingSwitchKey)
        old.defaults.set(false, forKey: "troubleshootingLog")
        let saved = try #require(old.defaults.persistentDomain(forName: old.name))
        try LegacyIdentity.carryOver(defaults: fresh.defaults, old: saved, library: fresh.folder)
        let read = VocabularyStore(defaults: fresh.defaults)
        #expect(read.terms == ["Pesh"] && read.replacements == vocabulary.replacements)
        let templates = TemplateStore(defaults: fresh.defaults)
        #expect(templates.templates.map(\.id) == [template.id])
        #expect(templates.activeID == template.id)
        #expect(TranscriptionEngine.saved(in: fresh.defaults) == .whisper)
        #expect(fresh.defaults.bool(forKey: TranscriptionEngine.pendingSwitchKey))
        #expect(!TranscriptionEngine.takeNotice(in: fresh.defaults))
        #expect(!fresh.defaults.bool(forKey: "troubleshootingLog"))
    }

    @Test @MainActor func historyWrittenByTheRetiredModuleStillOpens() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("pflow-history-carryover-\(UUID())")
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let source = root.appendingPathComponent("fixture.swift"), tool = root.appendingPathComponent("fixture")
        let model = try String(contentsOf: TestSources.root.appendingPathComponent("Sources/Models/Transcript.swift"), encoding: .utf8)
        let main = #"""
        @main struct Fixture {
            @MainActor static func main() throws {
                let config = ModelConfiguration(url: URL(fileURLWithPath: CommandLine.arguments[1]))
                let container = try ModelContainer(for: Transcript.self, configurations: config)
                container.mainContext.insert(Transcript(text: "Fictional carried history.", durationSeconds: 3))
                try container.mainContext.save()
            }
        }
        """#
        try (model + "\n" + main).write(to: source, atomically: true, encoding: .utf8)
        try MacUpdateInstaller.run("/usr/bin/xcrun", ["swiftc", "-parse-as-library", "-module-name", LegacyIdentity.oldFolderName, source.path, "-o", tool.path])
        let store = root.appendingPathComponent("default.store")
        try MacUpdateInstaller.run(tool.path, [store.path])
        let config = ModelConfiguration(url: store)
        let container = try ModelContainer(for: Transcript.self, configurations: config)
        let history = try container.mainContext.fetch(FetchDescriptor<Transcript>())
        #expect(history.map(\.text) == ["Fictional carried history."])
        #expect(history.first?.durationSeconds == 3)
    }

    @Test func freshInstallDoesNotEnableLogging() throws {
        let domain = "pflow.migration.test.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: domain)!
        defer { defaults.removePersistentDomain(forName: domain) }
        try LegacyIdentity.carryOver(defaults: defaults, old: [:], library: URL(fileURLWithPath: "/nonexistent-pflow-test"))
        #expect(!defaults.bool(forKey: "troubleshootingLog"))
    }
}
