import Foundation
import Testing
@testable import PFlow

@Suite(.serialized)
struct TroubleshootingLogTests {
    private func scratch() -> URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("pflow-log-test-\(UUID().uuidString)", isDirectory: true)
    }

    @Test func offKeepsNothingAndOnKeepsTheLine() throws {
        let folder = scratch()
        defer { TroubleshootingLog.testing = nil; try? FileManager.default.removeItem(at: folder) }
        let scratch = ScratchDefaults("log.switch")
        scratch.defaults.set(false, forKey: TroubleshootingLog.defaultsKey)
        TroubleshootingLog.testing = (AppStartupSettings(defaults: scratch.defaults).log, folder)
        ReasonLog.note("troubleshooting test: a line while the log is off")
        scratch.defaults.set(true, forKey: TroubleshootingLog.defaultsKey)
        TroubleshootingLog.testing = (AppStartupSettings(defaults: scratch.defaults).log, folder)
        ReasonLog.note("troubleshooting test: a line while the log is on")
        let lines = TroubleshootingLog.lines(in: folder)
        #expect(lines.contains { $0.hasSuffix("pFlow  troubleshooting test: a line while the log is on") })
        #expect(!lines.contains { $0.contains("a line while the log is off") })
    }

    @Test func linesComeOutOldestFirst() {
        let folder = scratch()
        defer { try? FileManager.default.removeItem(at: folder) }
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        TroubleshootingLog.append("spacing: read=none len=0 fact=Unknown decided=none", by: .app, now: start, in: folder)
        TroubleshootingLog.append("insertion result: pasted", by: .app, now: start + 1, in: folder)
        let lines = TroubleshootingLog.lines(in: folder)
        #expect(lines.map { $0.dropFirst(25) } == [
            "pFlow  spacing: read=none len=0 fact=Unknown decided=none",
            "pFlow  insertion result: pasted",
        ])
    }

    @Test func aFullFileRollsOverAndBothAreKept() throws {
        let folder = scratch()
        defer { try? FileManager.default.removeItem(at: folder) }
        let start = Date(timeIntervalSince1970: 1_800_000_000)
        TroubleshootingLog.append(String(repeating: "x", count: TroubleshootingLog.maxBytes), by: .app, now: start, in: folder)
        TroubleshootingLog.append("insertion result: pasted", by: .app, now: start + 1, in: folder)
        TroubleshootingLog.flush()
        #expect(FileManager.default.fileExists(atPath: TroubleshootingLog.older(.app, in: folder).path))
        let lines = TroubleshootingLog.lines(in: folder)
        #expect(lines.count == 2)
        #expect(lines.last?.hasSuffix("insertion result: pasted") == true)
        let size = try FileManager.default.attributesOfItem(atPath: TroubleshootingLog.current(.app, in: folder).path)[.size] as? Int
        #expect((size ?? .max) < 100)
    }

    @Test func turningItOffDeletesTheLog() {
        let folder = scratch()
        TroubleshootingLog.append("insertion result: pasted", by: .app, in: folder)
        TroubleshootingLog.clear(in: folder)
        TroubleshootingLog.flush()
        #expect(!FileManager.default.fileExists(atPath: folder.path))
        #expect(TroubleshootingLog.lines(in: folder).isEmpty)
    }

    @Test func theSavedFileSaysWhatItIs() {
        let text = TroubleshootingLog.report(lines: ["2027-01-15 08:00:00.000  pFlow  insertion result: pasted"],
                                             version: "2026.3.28 (72)", system: "27.0.0", saved: Date(timeIntervalSince1970: 1_800_000_000))
        #expect(text.hasPrefix("pFlow troubleshooting log\npFlow 2026.3.28 (72) · macOS 27.0.0 · saved "))
        #expect(text.contains("never your words"))
        #expect(text.hasSuffix("pFlow  insertion result: pasted\n"))
        #expect(TroubleshootingLog.report(lines: [], version: "2026.3.28 (72)", system: "27.0.0").hasSuffix("(no lines yet)\n"))
    }
}
