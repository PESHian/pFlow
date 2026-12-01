import Foundation
import Testing
@testable import PFlow

/// General notes on a real Mac with Apple Intelligence, the way the owner uses it: Right Command held
/// for the take, Type mode, cleanup on, Apple Speech hearing a fictional recording, the real coordinator
/// and the real formatter (no fakes but the app the text goes into). Runs only when
/// PFLOW_GENERAL_NOTES_AUDIO names a folder of .aiff recordings. A file whose name has "button" is a
/// round-button take (General notes selected); "tuning" says "Template tuning note" (Fine tuning note
/// is picked over General and Detailed notes); "plain" says an older phrase that no longer switches;
/// the others say "Template" and a word of General notes. Writes the finished text of every take to
/// PFLOW_GENERAL_NOTES_REPORT/general-notes.json (fictional words only).
@MainActor
@Suite(.serialized)
struct GeneralNotesOnThisMacTests {
    private static let env = ProcessInfo.processInfo.environment
    private static let audio = env["PFLOW_GENERAL_NOTES_AUDIO"]

    @Test(.enabled(if: audio != nil))
    func generalNotesByTheRoundButtonAndBySpokenCommand() async throws {
        let folder = URL(fileURLWithPath: Self.audio!)
        let locale = try #require(await TranscriptionService.resolvedLocale(for: Locale(identifier: "en-US")))
        await DictationSession.prewarm(locale: locale)
        #expect(IntelligenceSettings.shared.isAvailable, "Apple Intelligence is on for this Mac")
        let general = DictationTemplate.general
        let detailed = DictationTemplate(name: "Detailed notes", sections: [ReportSection(title: "Notes", includeFullDictation: true)])
        let tuning = DictationTemplate(name: "Fine tuning note", title: "Tuning",
                                       sections: [ReportSection(title: "Changes", instructions: "What was changed, one per line.", bullets: true)])
        var takes: [[String: Any]] = []
        let files = try FileManager.default.contentsOfDirectory(atPath: folder.path).filter { $0.hasSuffix(".aiff") }.sorted()
        for file in files {
            let capture = FileCapture(url: folder.appending(path: file))
            let session = DictationSession(locale: locale, capture: capture,
                                           appleEngine: { TranscriptionService(fastResults: false) },
                                           appleLiveEngine: { TranscriptionService(fastResults: true) })
            session.selectedEngine = { .apple }
            let injector = FakeInjector()
            let hud = FakeHUD()
            let button = file.contains("button")
            var selected: DictationTemplate?
            let coordinator = RecordingCoordinator(
                session: session, injector: injector, history: FakeHistory(), hud: hud, sounds: FakeSounds(),
                cleaner: TranscriptCleanupService(), cleanupEnabled: { true }, vocabulary: { [] }, deviceName: { nil },
                formatter: TemplateFormatter(), activeTemplate: { button ? general : nil },
                availableTemplates: { [general, detailed, tuning] }, selectTemplate: { selected = $0 }, liveTextMode: { .typeInApp })
            let logStart = ReasonLog.recent.count
            var keys = RightCommandActivation()
            let key = ProcessInfo.processInfo.systemUptime
            keys.press(at: key).forEach(coordinator.handle)
            while (capture.startedAt ?? 0) < key || !capture.finished { try await Task.sleep(for: .milliseconds(5)) }
            let release = ProcessInfo.processInfo.systemUptime
            keys.release(at: release).forEach(coordinator.handle)
            while coordinator.state != .idle {
                try await Task.sleep(for: .milliseconds(20))
                if ProcessInfo.processInfo.systemUptime - release > 180 { Issue.record("\(file): no end after 3 minutes"); break }
            }
            let finished = injector.delivered.first ?? ""
            let log = Array(ReasonLog.recent.suffix(max(0, ReasonLog.recent.count - logStart)))
            let commandOnly = file.contains("only")
            let expected = file.contains("tuning") ? tuning : general
            takes.append(["file": file, "finished": finished, "log": log, "templateNames": hud.templateNames.map { $0 ?? "-" },
                          "selected": selected?.name ?? "", "secondsAfterRelease": ProcessInfo.processInfo.systemUptime - release])
            if file.contains("plain") {
                #expect(!finished.contains("SUMMARY") && !finished.isEmpty, "\(file): plain dictation")
                #expect(log.contains("no spoken template command"), "\(file)")
                #expect(hud.templateNames.allSatisfy { $0 == nil }, "\(file)")
                continue
            }
            if commandOnly {
                #expect(selected?.name == expected.name, "\(file)")
                #expect(finished.isEmpty, "\(file)")
                #expect(hud.phases.last == .templateOn, "\(file)")
            } else if expected.id == tuning.id {
                #expect(finished.contains("Tuning\n") && finished.contains("Changes"), "\(file)")
                #expect(log.contains("template formatting done") && log.contains("template take: chosen by voice"), "\(file)")
            } else {
                for heading in ["Notes\n", "SUMMARY", "KEY POINTS", "DETAILS", "NEXT STEPS"] {
                    #expect(finished.contains(heading), "\(file): \(heading)")
                }
                #expect(!finished.localizedCaseInsensitiveContains("template"), "\(file): the command is not in the report")
                #expect(log.contains("template formatting done"), "\(file)")
                #expect(log.contains(button ? "template take: the selected template" : "template take: chosen by voice"), "\(file)")
            }
            #expect(hud.templateNames.first == expected.name, "\(file)")
        }
        if let out = Self.env["PFLOW_GENERAL_NOTES_REPORT"] {
            try FileManager.default.createDirectory(atPath: out, withIntermediateDirectories: true)
            let data = try JSONSerialization.data(withJSONObject: takes, options: [.prettyPrinted, .sortedKeys])
            try data.write(to: URL(fileURLWithPath: out).appending(path: "general-notes.json"))
        }
    }
}
