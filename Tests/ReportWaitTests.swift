import Foundation
import Testing
@testable import PFlow

/// A report's wait has an end: Escape twice ends it, and the cleanup of the full dictation has its own
/// share of the time (review 2026-11-11). Either way every word is in the report.
@MainActor
private final class EndlessDrafting: TemplateDrafting {
    var isAvailable = true
    var asked = 0
    func all(_ text: String, sections: [ReportSection], instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> [String] {
        asked += 1
        while true { try await Task.sleep(for: .milliseconds(10)) }
    }
    func one(_ text: String, section: ReportSection, instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> String {
        asked += 1
        while true { try await Task.sleep(for: .milliseconds(10)) }
    }
}

@MainActor
private final class QuickDrafting: TemplateDrafting {
    var isAvailable = true
    func all(_ text: String, sections: [ReportSection], instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> [String] {
        sections.map { _ in "A red bike was taken." }
    }
    func one(_ text: String, section: ReportSection, instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> String {
        "A red bike was taken."
    }
}

private let take = "I drove to Elm Street after the call came in. Tess Ngata said a red bike was taken from her porch overnight."
private let template = DictationTemplate(name: "Wait fixture", title: "Event Report", headingStyle: .uppercase, missingText: "Nothing said.",
    sections: [ReportSection(title: "Summary", instructions: "What happened.", summarize: true),
               ReportSection(title: "Narrative", instructions: "Everything.", includeFullDictation: true)])

@MainActor
@Suite(.serialized, .timeLimit(.minutes(1)))
struct ReportWaitTests {
    @Test func escapeTwiceEndsTheWaitAndKeepsEveryWord() async throws {
        let drafting = EndlessDrafting()
        let formatter = TemplateFormatter(cleanNarrative: { text, _, _ in text }, drafting: drafting)
        let started = ContinuousClock.now
        let making = Task { await formatter.format(take, using: template, vocabulary: []) }
        while drafting.asked == 0 { try await Task.sleep(for: .milliseconds(10)) }
        formatter.stopWaiting()
        let report = try #require(await making.value)
        #expect(ContinuousClock.now - started < .seconds(5))
        #expect(report.contains("SUMMARY\n\(DictationTemplate.notSortedText)"))
        #expect(report.contains("NARRATIVE\nI drove to Elm Street"))
        #expect(drafting.asked == 1, "nothing more is asked once the person stops the wait")
    }

    @Test func aRequestStillRunningAtTheEndOfTheReportsTimeIsCut() async throws {
        let formatter = TemplateFormatter(cleanNarrative: { text, _, _ in text }, drafting: EndlessDrafting())
        formatter.budget = .milliseconds(400)
        let started = ContinuousClock.now
        let report = try #require(await formatter.format(take, using: template, vocabulary: []))
        #expect(ContinuousClock.now - started < .seconds(5))
        #expect(report.contains("SUMMARY\n\(DictationTemplate.notSortedText)"))
    }

    @Test func aCleanupThatGoesOnIsCutAtItsShareAndTheRestIsSorted() async throws {
        let formatter = TemplateFormatter(cleanNarrative: { text, _, _ in
            // As the real cleanup: stopped, it gives back the words as they were.
            while !Task.isCancelled { try? await Task.sleep(for: .milliseconds(10)) }
            return text
        }, drafting: QuickDrafting())
        formatter.cleanupBudget = .milliseconds(300)
        formatter.budget = .seconds(30)
        let started = ContinuousClock.now
        let report = try #require(await formatter.format(take, using: template, vocabulary: []))
        // Cut at its own share, not at the report's 30 s: the sorting still had its time.
        #expect(ContinuousClock.now - started < .seconds(5))
        #expect(report.contains("SUMMARY\nA red bike was taken."))
        #expect(report.contains("NARRATIVE\nI drove to Elm Street"))
    }

    @Test func aTakeCancelledWhileItsReportIsAskedForMakesNoReport() async throws {
        let drafting = EndlessDrafting()
        let formatter = TemplateFormatter(cleanNarrative: { text, _, _ in text }, drafting: drafting)
        let making = Task { await formatter.format(take, using: template, vocabulary: []) }
        while drafting.asked == 0 { try await Task.sleep(for: .milliseconds(10)) }
        making.cancel()
        #expect(await making.value == nil)
    }
}
