import Foundation
import FoundationModels
import Testing
@testable import PFlow

@MainActor
private final class FakeDrafting: TemplateDrafting {
    var isAvailable = true
    var onAll: (Int, String, [ReportSection]) throws -> [String] = { _, _, sections in sections.map { _ in "" } }
    var onOne: (String, ReportSection) throws -> String = { _, _ in "" }
    var allCalls = 0
    var oneCalls = 0

    func all(_ text: String, sections: [ReportSection], instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> [String] {
        allCalls += 1
        return try onAll(allCalls, text, sections)
    }

    func one(_ text: String, section: ReportSection, instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> String {
        oneCalls += 1
        return try onOne(text, section)
    }
}

/// Fictional report, long enough that the words alone would be one block a page long.
private let report = """
    I went to the Baker Street depot at noon. Morgan Lee met me at the gate and walked me to the yard. \
    The fence on the north side was cut and a blue van was missing from the lot. Lee said the van was parked there at closing and that nobody had a key to it but the manager. \
    I looked at the gate camera with Lee and it showed the van leaving just after midnight. The driver wore a green jacket and a cap and did not stop at the gate. \
    Lee gave me a copy of the video and a list of the tools that were in the van. I took pictures of the fence and of the tire marks near the gate. \
    I went to the office and spoke with the manager, Sam Ortiz, who said a former worker had asked about the van last week. Ortiz gave me the name of the worker and a phone number. \
    I called the number and nobody answered, so I left a message. I put the van into the system as stolen and asked the other units to watch for it. \
    The report goes to the day shift for follow up. Nothing else was found in the yard and I cleared the call.
    """

private func words(_ text: String) -> [String] {
    text.lowercased().components(separatedBy: CharacterSet.alphanumerics.inverted).filter { !$0.isEmpty }
}

private let officer = ReportSection(title: "Officer", instructions: "Who wrote this.")
private let summary = ReportSection(title: "Summary", instructions: "What happened.", summarize: true)
private let narrative = ReportSection(title: "Narrative", instructions: "Everything.", includeFullDictation: true)

private func eventTemplate(_ sections: [ReportSection]) -> DictationTemplate {
    DictationTemplate(name: "Event fixture", title: "Event Report", headingStyle: .uppercase, missingText: "Nothing said.", sections: sections)
}

private let officerText = "Morgan Lee met me at the gate."
private let summaryText = "A blue van was missing from the lot."

@MainActor
@Suite(.serialized)
struct TemplateReportMissTests {
    private func reloaded(bold: Bool = false, bullets: Bool = false, summary: Bool = false) throws -> DictationTemplate {
        let scratch = ScratchDefaults("report.switches")
        var section = officer
        section.bullets = bullets
        section.summarize = summary
        var draft = eventTemplate([section])
        draft.boldHeadings = bold
        TemplateStore(defaults: scratch.defaults).save(draft)
        let templates = TemplateStore(defaults: scratch.defaults).templates
        return try #require(templates.first { $0.id == draft.id })
    }

    @Test(arguments: [false, true]) func savedBoldChoiceStylesHeadings(_ on: Bool) throws {
        let styled = try reloaded(bold: on).renderStyled([officerText])
        let bold = styled.attribute(TemplateTextStyle.heading, at: 0, effectiveRange: nil)
        #expect((bold != nil) == on)
    }

    @Test(arguments: [false, true]) func savedBulletChoiceFormatsItems(_ on: Bool) async throws {
        let saved = try reloaded(bullets: on)
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in [officerText] }
        let result = try #require(await formatter(fake).format(report, using: saved, vocabulary: []))
        #expect(result.contains("• " + officerText) == on)
    }

    @Test(arguments: [false, true]) func savedSummaryChoiceChangesInstructions(_ on: Bool) throws {
        let saved = try reloaded(summary: on)
        let prompt = AppleIntelligenceDrafting.allPrompt(report, sections: saved.sections, instructions: "", vocabulary: [])
        #expect(prompt.contains(on ? "Summarize in one or two short sentences." : "Retain all relevant details."))
    }

    private func formatter(_ fake: FakeDrafting) -> TemplateFormatter {
        // The log lines a test looks for are its own, not ones an earlier test wrote.
        ReasonLog.note("test: a report starts")
        return TemplateFormatter(cleanNarrative: { text, _, _ in text }, drafting: fake)
    }

    private func logged(_ line: String) -> Bool {
        let lines = ReasonLog.recent
        guard let mark = lines.lastIndex(of: "test: a report starts") else { return false }
        return lines[mark...].contains(line)
    }

    @Test func aRequestThatRunsOutOfTimeStillComesOutInTheLayoutWithParagraphs() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in throw ModelStopped.silent }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary, narrative]), vocabulary: []))
        #expect(result.hasPrefix("Event Report\n\nOFFICER\nNot sorted.\n\nSUMMARY\nNot sorted.\n\nNARRATIVE\n"))
        let body = String(result.dropFirst("Event Report\n\nOFFICER\nNot sorted.\n\nSUMMARY\nNot sorted.\n\nNARRATIVE\n".count))
        #expect(words(body) == words(report), "every word, once")
        #expect(body.components(separatedBy: "\n\n").count >= 2, "not one big paragraph")
        #expect(fake.oneCalls == 0, "a stuck model is not asked again")
        #expect(logged("template sections not sorted: silent"))
    }

    @Test func noWordIsLostWhenNoSectionKeepsTheFullDictation() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in throw ModelStopped.tooLong }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary]), vocabulary: []))
        let head = "Event Report\n\nOFFICER\nNot sorted.\n\nSUMMARY\nNot sorted.\n\nFULL DICTATION\n"
        #expect(result.hasPrefix(head))
        #expect(words(String(result.dropFirst(head.count))) == words(report))
        #expect(!result.contains("Nothing said."), "it was said; it could not be sorted")
    }

    @Test func aSectionWithNothingSaidStillUsesTheTemplatesOwnText() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in [officerText, ""] }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary]), vocabulary: []))
        #expect(result == "Event Report\n\nOFFICER\n\(officerText)\n\nSUMMARY\nNothing said.")
    }

    @Test func withoutAppleIntelligenceTheLayoutStaysAndTheModelIsNotAsked() async throws {
        let fake = FakeDrafting()
        fake.isAvailable = false
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, narrative]), vocabulary: []))
        #expect(result.hasPrefix("Event Report\n\nOFFICER\nNot sorted.\n\nNARRATIVE\n"))
        #expect(fake.allCalls == 0)
        #expect(logged("template sections not sorted: notAvailable"))
    }

    @Test func theSafetyFilterIsAnsweredOneSectionAtATime() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in throw LanguageModelSession.GenerationError.guardrailViolation(.init(debugDescription: "fixture")) }
        fake.onOne = { _, section in section.title == "Officer" ? "Officer: " + officerText : summaryText }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary, narrative]), vocabulary: []))
        #expect(result.hasPrefix("Event Report\n\nOFFICER\n\(officerText)\n\nSUMMARY\n\(summaryText)\n\nNARRATIVE\n"), "and the heading it repeated is gone")
        #expect(fake.oneCalls == 2)
        #expect(!result.contains("Not sorted."))
        #expect(logged("template sections not sorted: safetyFilter"))
        #expect(logged("template sections asked for one at a time"))
    }

    @Test func aSectionThatStillHasNoAnswerIsTheOnlyOneNotSorted() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in throw LanguageModelSession.GenerationError.guardrailViolation(.init(debugDescription: "fixture")) }
        fake.onOne = { _, section in
            if section.title == "Officer" { throw TemplateMiss.modelError }
            return summaryText
        }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary, narrative]), vocabulary: []))
        #expect(result.hasPrefix("Event Report\n\nOFFICER\nNot sorted.\n\nSUMMARY\n\(summaryText)\n\nNARRATIVE\n"))
    }

    @Test func aSectionAskedAloneIsCheckedLikeAnyOther() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in throw LanguageModelSession.GenerationError.guardrailViolation(.init(debugDescription: "fixture")) }
        fake.onOne = { _, section in section.title == "Officer" ? officerText : "A blue van worth 9000 was missing from the lot." }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary, narrative]), vocabulary: []))
        #expect(result.hasPrefix("Event Report\n\nOFFICER\n\(officerText)\n\nSUMMARY\nNot sorted.\n\nNARRATIVE\n"))
        #expect(!result.contains("9000"))
    }

    @Test func aSectionAskedAloneThatHasNothingSaysSo() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in throw LanguageModelSession.GenerationError.refusal(.init(transcriptEntries: []), .init(debugDescription: "fixture")) }
        fake.onOne = { _, _ in "NONE" }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary]), vocabulary: []))
        // Nothing found for any section, and no section keeps the words: they go in whole (review 2026-11-11).
        #expect(result.hasPrefix("Event Report\n\nOFFICER\nNothing said.\n\nSUMMARY\nNothing said.\n\nFULL DICTATION\nI went to the Baker Street depot"))
        #expect(TemplateFormatter.sectionBody(" NONE. ", title: "Officer") == "")
        // "None." can be the answer itself ("There were no injuries").
        #expect(TemplateFormatter.sectionBody(" None. ", title: "Injuries") == "None.")
        #expect(TemplateFormatter.sectionBody("None of the staff saw it.", title: "Officer") == "None of the staff saw it.")
        // The model's own lead-in goes; a dictated line that starts the same way stays.
        #expect(TemplateFormatter.sectionBody("Sure! Here is the summary: A van was taken.", title: "Summary") == "A van was taken.")
        #expect(TemplateFormatter.sectionBody("Here's the Officer section: Morgan Lee.", title: "Officer") == "Morgan Lee.")
        #expect(TemplateFormatter.sectionBody("Of course Mr. Lee said: I never touched it.", title: "Summary") == "Of course Mr. Lee said: I never touched it.")
        #expect(TemplateFormatter.sectionBody("Here's what Lee told me: the van was gone.", title: "Summary") == "Here's what Lee told me: the van was gone.")
    }

    @Test func sectionsThatOnlySayNoneStillKeepTheWords() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in throw LanguageModelSession.GenerationError.refusal(.init(transcriptEntries: []), .init(debugDescription: "fixture")) }
        // Answers that pass the check that a section uses only what was said, and still say there is nothing.
        // ("None." itself fails that check unless "none" was said, and a section that fails it keeps the words anyway.)
        fake.onOne = { _, section in section.title == "Officer" ? "No." : "N/A" }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary]), vocabulary: []))
        #expect(result.hasPrefix("Event Report\n\nOFFICER\nNo.\n\nSUMMARY\nN/A\n\nFULL DICTATION\nI went to the Baker Street depot"), "\(result)")
    }

    @Test func aNumberThatWasNeverSaidCostsOnlyItsOwnSection() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in [officerText, "A blue van worth 9000 was missing from the lot."] }
        let result = try #require(await formatter(fake).format(report, using: eventTemplate([officer, summary, narrative]), vocabulary: []))
        #expect(result.hasPrefix("Event Report\n\nOFFICER\n\(officerText)\n\nSUMMARY\nNot sorted.\n\nNARRATIVE\n"))
        #expect(!result.contains("9000"))
        #expect(logged("template sections not sorted: notGrounded"))
    }

    @Test func aSectionShortOfOnePieceOfALongTakeIsNotSorted() async throws {
        let fake = FakeDrafting()
        let long = report + " " + report + " " + report
        fake.onAll = { call, _, _ in
            if call == 2 { throw TemplateMiss.modelError }
            return [officerText, summaryText]
        }
        let result = try #require(await formatter(fake).format(long, using: eventTemplate([officer, summary, narrative]), vocabulary: []))
        #expect(fake.allCalls == 2)
        #expect(result.hasPrefix("Event Report\n\nOFFICER\nNot sorted.\n\nSUMMARY\nNot sorted.\n\nNARRATIVE\n"))
        #expect(!result.contains(officerText + "\n"), "a section with a piece missing does not print the rest")
    }

    @Test func aStuckModelIsNotAskedForTheRestOfALongTake() async throws {
        let fake = FakeDrafting()
        let long = report + " " + report + " " + report
        fake.onAll = { _, _, _ in throw ModelStopped.silent }
        _ = try #require(await formatter(fake).format(long, using: eventTemplate([officer, narrative]), vocabulary: []))
        #expect(fake.allCalls == 1)
    }

    @Test func aSummaryThatCannotBeShortenedKeepsWhatItHas() async throws {
        let fake = FakeDrafting()
        let long = report + " " + report + " " + report
        let second = "Lee gave me a copy of the video."
        fake.onAll = { call, _, sections in
            if sections.count == 1 { throw TemplateMiss.modelError }
            return [officerText, call == 1 ? summaryText : second]
        }
        let result = try #require(await formatter(fake).format(long, using: eventTemplate([officer, summary, narrative]), vocabulary: []))
        #expect(result.contains("SUMMARY\n\(summaryText)\n\n\(second)"))
    }

    @Test func aReportPastItsTimeStopsAskingAndKeepsEveryWord() async throws {
        let fake = FakeDrafting()
        var time = ContinuousClock.now
        let long = Array(repeating: report, count: 5).joined(separator: " ")
        fake.onAll = { _, _, _ in
            time += .seconds(200)
            return [officerText, summaryText]
        }
        let made = formatter(fake)
        made.now = { time }
        let result = try #require(await made.format(long, using: eventTemplate([officer, summary, narrative]), vocabulary: []))
        #expect(fake.allCalls == 2, "the third piece would have started after 240 seconds")
        #expect(result.hasPrefix("Event Report\n\nOFFICER\nNot sorted.\n\nSUMMARY\nNot sorted.\n\nNARRATIVE\n"))
        #expect(words(String(result.dropFirst("Event Report\n\nOFFICER\nNot sorted.\n\nSUMMARY\nNot sorted.\n\nNARRATIVE\n".count))) == words(long))
        #expect(logged("template sections not sorted: tooSlow"))
    }

    @Test func aPlainAnswerLosesTheModelsOwnLeadInAndItsStars() {
        #expect(TemplateFormatter.sectionBody("Here is the summary:\n\(summaryText)", title: "Summary") == summaryText)
        #expect(TemplateFormatter.sectionBody("Sure, here is the text: \(summaryText)", title: "Summary") == summaryText)
        #expect(TemplateFormatter.sectionBody("The following tools were taken: a saw.", title: "Summary") == "The following tools were taken: a saw.")
        #expect(TemplateFormatter.sectionBody("Here the van was parked.", title: "Summary") == "Here the van was parked.")
        #expect(TemplateFormatter.sectionBody("\"\"", title: "Summary") == "")
        #expect(TemplateFormatter.sectionBody("**Sam Ortiz** - Manager - **Age 40**", title: "Officer") == "Sam Ortiz - Manager - Age 40")
        #expect(TemplateFormatter.normalizeDrafts(["**Sam Ortiz** - Manager"], sections: [officer]) == ["Sam Ortiz - Manager"])
    }

    @Test func thePlainTextModeIsNeverUsedForTheCloud() {
        let settings = IntelligenceSettings(defaults: UserDefaults(suiteName: "pflow.rework.\(UUID())")!, cloudAuthorization: { false })
        #expect(settings.reworkSession(instructions: "fixture", using: .privateCloud) == nil)
    }

    @Test func aCancelledTakeMakesNoReport() async throws {
        let fake = FakeDrafting()
        fake.onAll = { _, _, _ in throw CancellationError() }
        let made = formatter(fake)
        // The take is cancelled: the task making its report, whatever it is waiting on.
        let making = Task { await made.format(report, using: eventTemplate([officer, narrative]), vocabulary: []) }
        making.cancel()
        #expect(await making.value == nil)
    }

    @Test func eachKindOfRefusalIsToldApart() {
        let context = LanguageModelSession.GenerationError.Context(debugDescription: "fixture")
        #expect(TemplateMiss(LanguageModelSession.GenerationError.guardrailViolation(context)) == .safetyFilter)
        #expect(TemplateMiss(LanguageModelSession.GenerationError.exceededContextWindowSize(context)) == .tooBig)
        #expect(TemplateMiss(LanguageModelSession.GenerationError.decodingFailure(context)) == .modelError)
        #expect(TemplateMiss(ModelStopped.silent) == .silent)
        #expect(TemplateMiss(ModelStopped.tooLong) == .tooSlow)
        #expect(TemplateMiss(CancellationError()) == .tooSlow)
        #expect(TemplateMiss.safetyFilter.askEachSection && TemplateMiss.refused.askEachSection && TemplateMiss.tooBig.askEachSection)
        #expect(!TemplateMiss.silent.askEachSection && !TemplateMiss.notGrounded.askEachSection && !TemplateMiss.modelError.askEachSection)
    }
}

@MainActor
@Suite(.serialized)
struct ModelPatienceTests {
    /// Each pause moves a made-up clock on by a second, so these never depend on how busy the Mac is.
    private final class Clock { var time = ContinuousClock.now }

    private func patience(_ clock: Clock, silence: Int = 20, longest: Int = 150) -> ModelPatience {
        var patience = ModelPatience()
        patience.silence = .seconds(silence)
        patience.longest = .seconds(longest)
        patience.now = { clock.time }
        patience.pause = {
            clock.time += .seconds(1)
            await Task.yield()
        }
        return patience
    }

    @Test func wordsThatKeepComingAreNotCutOffAtTheSilenceLimit() async throws {
        let clock = Clock()
        let start = clock.time
        let value = try await patience(clock).run { wordsCame in
            while clock.time - start < .seconds(60) {
                wordsCame()
                await Task.yield()
            }
            return "finished"
        }
        #expect(value == "finished")
    }

    @Test func aRequestThatGoesSilentIsStopped() async throws {
        let clock = Clock()
        let start = clock.time
        await #expect(throws: ModelStopped.silent) {
            try await patience(clock).run { _ -> String in
                try await Task.sleep(for: .seconds(30))
                return "never"
            }
        }
        #expect(clock.time - start >= .seconds(20))
        #expect(clock.time - start < .seconds(40))
    }

    @Test func silenceIsCountedFromTheLastWords() async throws {
        let clock = Clock()
        let start = clock.time
        await #expect(throws: ModelStopped.silent) {
            try await patience(clock).run { wordsCame -> String in
                while clock.time - start < .seconds(30) { wordsCame(); await Task.yield() }
                try await Task.sleep(for: .seconds(30))
                return "never"
            }
        }
        #expect(clock.time - start >= .seconds(45), "the words at 29 seconds restarted the wait")
    }

    @Test func aRequestThatNeverEndsIsStoppedAtTheLongest() async throws {
        let clock = Clock()
        let start = clock.time
        await #expect(throws: ModelStopped.tooLong) {
            try await patience(clock, longest: 90).run { wordsCame -> String in
                while true {
                    try Task.checkCancellation()
                    wordsCame()
                    await Task.yield()
                }
            }
        }
        #expect(clock.time - start >= .seconds(90))
    }

    @Test func theModelsOwnErrorIsPassedOn() async {
        let clock = Clock()
        await #expect(throws: TemplateMiss.refused) {
            try await patience(clock).run { _ -> String in throw TemplateMiss.refused }
        }
    }
}
