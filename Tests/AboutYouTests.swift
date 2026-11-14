import Foundation
import Testing
@testable import Yap

/// Notes what Apple Intelligence was asked, and with what instructions.
@MainActor
private final class AskedDrafting: TemplateDrafting {
    var isAvailable = true
    var asked: [String] = []
    var told: [String] = []
    /// The section, and which request this is (1 for the first).
    var reply: (ReportSection, Int) -> String = { _, _ in "" }

    func all(_ text: String, sections: [ReportSection], instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> [String] {
        asked += sections.map(\.title)
        told.append(instructions)
        return sections.map { reply($0, told.count) }
    }

    func one(_ text: String, section: ReportSection, instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> String {
        asked.append(section.title)
        told.append(instructions)
        return reply(section, told.count)
    }
}

/// Fictional people and places only.
private let rivera = AboutYou(name: "Officer Sam Rivera", jobTitle: "Patrol officer", idNumber: "Badge 4471",
                              organization: "Maple Hollow Police Department", team: "Night shift",
                              people: "Sgt. Lee Park, Dr. Amy Chen\nTess Ngata", places: "Elm Street; Pine Valley", workWords: "Narcan, Code 3",
                              howReportsRead: "Past tense. Short sentences.")

private let take = "I drove to Elm Street after the call came in. Tess Ngata said a red bike was taken from her porch overnight. I wrote down what she said and cleared the call."

private let reportingOfficer = ReportSection(title: "Reporting officer", instructions: "Who wrote this report.")
private let summary = ReportSection(title: "Summary", instructions: "What happened.", summarize: true)
private let narrative = ReportSection(title: "Narrative", instructions: "Everything.", includeFullDictation: true)
private let riverasLines = "Officer Sam Rivera, Patrol officer, Badge 4471\nMaple Hollow Police Department, Night shift"

private func section(_ title: String, _ fill: SectionFill) -> ReportSection {
    ReportSection(title: title, fill: fill.rawValue)
}

private func template(_ sections: [ReportSection]) -> DictationTemplate {
    DictationTemplate(name: "About you fixture", title: "Event Report", instructions: "Write a factual report.",
                      headingStyle: .uppercase, missingText: "Nothing said.", sections: sections)
}

/// A fixed moment, so the date a section shows is known.
private let moment = Date(timeIntervalSince1970: 1_786_190_400)

@MainActor
@Suite(.serialized)
struct AboutYouTests {
    private func formatter(_ fake: AskedDrafting, _ you: AboutYou) -> TemplateFormatter {
        let formatter = TemplateFormatter(cleanNarrative: { text, _, _ in text }, drafting: fake)
        formatter.aboutYou = { you }
        formatter.today = { moment }
        return formatter
    }

    @Test func aSectionSetToAboutYouShowsTheDetailsAsTypedAndIsNeverAsked() async throws {
        let fake = AskedDrafting()
        fake.reply = { _, _ in "A red bike was taken from a porch on Elm Street." }
        let report = try #require(await formatter(fake, rivera).format(take, using: template([section("Reporting officer", .aboutYou), summary, narrative]),
                                                                     vocabulary: []))
        #expect(report.contains("REPORTING OFFICER\n\(riverasLines)\n\nSUMMARY\nA red bike"))
        #expect(fake.asked == ["Summary"])
    }

    @Test func todaysDateIsWrittenByPFlow() async throws {
        let fake = AskedDrafting()
        let when = moment.formatted(date: .long, time: .shortened)
        let report = try #require(await formatter(fake, rivera).format(take, using: template([section("Written", .today), section("Signed", .aboutYouAndToday), narrative]),
                                                                     vocabulary: []))
        #expect(report.contains("WRITTEN\n\(when)\n\nSIGNED\n\(riverasLines)\n\(when)\n\nNARRATIVE\nI drove"))
        #expect(fake.asked.isEmpty, "nothing here needs Apple Intelligence")
    }

    @Test func anEmptyAboutYouGivesTheTemplatesOwnText() async throws {
        let fake = AskedDrafting()
        let report = try #require(await formatter(fake, AboutYou()).format(take, using: template([section("Reporting officer", .aboutYou), narrative]), vocabulary: []))
        #expect(report.contains("REPORTING OFFICER\nNothing said.\n\nNARRATIVE"))
        #expect(fake.asked.isEmpty)
    }

    @Test func filledSectionsStayWhenAppleIntelligenceIsOff() async throws {
        let fake = AskedDrafting()
        fake.isAvailable = false
        let report = try #require(await formatter(fake, rivera).format(take, using: template([section("Reporting officer", .aboutYou), summary, narrative]), vocabulary: []))
        #expect(report.contains("REPORTING OFFICER\n\(riverasLines)\n\nSUMMARY\n\(DictationTemplate.notSortedText)"))
    }

    @Test func appleIntelligenceIsToldWhoTheSpeakerIsAndHowReportsShouldRead() async throws {
        let fake = AskedDrafting()
        _ = await formatter(fake, rivera).format(take, using: template([reportingOfficer, narrative]), vocabulary: [])
        let told = try #require(fake.told.first)
        #expect(told.hasPrefix("The speaker wrote this report. Speaker: Officer Sam Rivera, Patrol officer, Badge 4471, Maple Hollow Police Department, Night shift."
            + " In the dictation, I, me and my mean the speaker, unless the speaker is quoting someone."
            + " A section about who wrote or prepared the report is about the speaker.\n"))
        #expect(told.contains("How the speaker wants reports to read, unless the template instructions say otherwise: Past tense. Short sentences. Keep numbers, times and dates as dictated."))
        #expect(told.hasSuffix("Template instructions: Write a factual report."))
        // The world is for listening only: in every request it would make them longer and offer names to put in.
        for name in ["Lee Park", "Amy Chen", "Tess Ngata", "Pine Valley", "Narcan"] { #expect(!told.contains(name)) }
    }

    @Test func anEmptyAboutYouChangesNothing() async throws {
        let fake = AskedDrafting()
        _ = await formatter(fake, AboutYou()).format(take, using: template([reportingOfficer, narrative]), vocabulary: [])
        #expect(fake.told == ["Template instructions: Write a factual report."])
        // Only the way reports read, and nothing about the speaker.
        let styleOnly = AskedDrafting()
        _ = await formatter(styleOnly, AboutYou(howReportsRead: "Short sentences.")).format(take, using: template([reportingOfficer, narrative]), vocabulary: [])
        #expect(styleOnly.told.first?.hasPrefix("How the speaker wants reports to read") == true)
    }

    @Test func theSpeakersOwnDetailsAreNotMadeUp() async throws {
        let fake = AskedDrafting()
        fake.reply = { _, _ in "Officer Sam Rivera, Patrol officer, Maple Hollow Police Department" }
        let mine = try #require(await formatter(fake, rivera).format(take, using: template([reportingOfficer, narrative]), vocabulary: ["Rivera"]))
        #expect(mine.contains("REPORTING OFFICER\nOfficer Sam Rivera, Patrol officer, Maple Hollow Police Department\n"))
        // Without About you the same answer has a name nobody said.
        let nobody = try #require(await formatter(fake, AboutYou()).format(take, using: template([reportingOfficer, narrative]), vocabulary: ["Rivera"]))
        #expect(nobody.contains("REPORTING OFFICER\n\(DictationTemplate.notSortedText)"))
    }

    @Test func aNumberFromAboutYouCountsOnlyAsTyped() async throws {
        var shiftTwo = rivera
        shiftTwo.team = "Shift 2"
        let fake = AskedDrafting()
        fake.reply = { section, _ in section.title == "Summary" ? "2 people saw the bike taken from Elm Street." : "Officer Sam Rivera, Badge 4471, Shift 2" }
        let report = try #require(await formatter(fake, shiftTwo).format(take, using: template([reportingOfficer, summary, narrative]), vocabulary: []))
        #expect(report.contains("REPORTING OFFICER\nOfficer Sam Rivera, Badge 4471, Shift 2\n\nSUMMARY\n\(DictationTemplate.notSortedText)"))
        // Not as typed, the number reads as made up.
        for unlike in ["Officer Sam Rivera, badge number 4471", "Officer Sam Rivera, Badge 44710", "Officer Sam Rivera, Shift 20"] {
            fake.reply = { _, _ in unlike }
            let other = try #require(await formatter(fake, shiftTwo).format(take, using: template([reportingOfficer, narrative]), vocabulary: []))
            #expect(other.contains("REPORTING OFFICER\n\(DictationTemplate.notSortedText)"), "\(unlike)")
        }
        // A number alone could pass for any count or year, so Apple Intelligence never hears it.
        let bare = AboutYou(name: "Officer Sam Rivera", idNumber: "4471", team: "7")
        #expect(bare.speakerNote?.hasPrefix("The speaker wrote this report. Speaker: Officer Sam Rivera. ") == true && bare.knownPhrases.isEmpty)
        #expect(TemplateFormatter.without(["Shift 2"], in: "Shift 20, shift 2 and Shift  2.") == "Shift 20,   and  .")
        // Written in another case it is still the detail typed (review 2026-11-11).
        fake.reply = { _, _ in "Officer Sam Rivera, badge 4471" }
        let recased = try #require(await formatter(fake, shiftTwo).format(take, using: template([reportingOfficer, narrative]), vocabulary: []))
        #expect(recased.contains("REPORTING OFFICER\nOfficer Sam Rivera, badge 4471\n"))
    }

    @Test func onlyARepeatOfYourOwnDetailsIsDropped() {
        let told = rivera.detailsAsTold
        #expect(TemplateFormatter.onlyDetails("Sam Rivera, Maple Hollow Police Department", known: told))
        #expect(!TemplateFormatter.onlyDetails("Officer Jo Li, Maple Hollow Police Department", known: told), "another officer")
        #expect(!TemplateFormatter.onlyDetails("Night shift, 22:00 to 06:00", known: told), "times nobody typed")
        #expect(!TemplateFormatter.onlyDetails("", known: told))
    }

    @Test func anyJobWorksTheSame() {
        let tech = AboutYou(name: "Sam Rivera", jobTitle: "Field technician", idNumber: "Employee ID 4471", organization: "Bright Path Home Services")
        #expect(tech.speakerNote?.hasPrefix("The speaker wrote this report. Speaker: Sam Rivera, Field technician, Employee ID 4471, Bright Path Home Services. ") == true)
        #expect(tech.knownPhrases == ["Employee ID 4471"])
        #expect(tech.detailLines == ["Sam Rivera, Field technician, Employee ID 4471", "Bright Path Home Services"])
        #expect(!(tech.speakerNote ?? "").lowercased().contains("officer"))
    }

    @Test func withAboutYouEmptyTheRequestIsTheOneBeforeAboutYou() {
        let sections = [ReportSection(title: "Summary", instructions: "What happened.", summarize: true)]
        let asked = AppleIntelligenceDrafting.allPrompt(take, sections: sections,
                                                        instructions: TemplateFormatter.guidance(template(sections), about: AboutYou()), vocabulary: ["Ngata"])
        // Word for word what 0.3.21 sent (its TemplateFormatter, commit 3ce872a).
        #expect(asked == """
            Template instructions: Write a factual report.
            Preserve these names only if already dictated; never substitute them for other words: Ngata
            Sections in order:
            1. Summary: What happened. Summarize in one or two short sentences. Use blank lines between changes of topic or stage of events. Group 2–5 related sentences per paragraph, not one sentence per paragraph.
            Fill each named section field. Use an empty string for each missing field; never write "unknown" or "not provided". Do not repeat section titles inside bodies.
            <dictation>
            \(take)
            </dictation>
            """)
    }

    @Test func aSectionFilledByPFlowTellsAnOlderCopyWhatItIs() {
        var officer = ReportSection(title: "Prepared by")
        officer.source = .filled(.aboutYou)
        #expect(officer.instructions == SectionFill.aboutYou.olderCopyInstructions)
        var own = ReportSection(title: "Prepared by", instructions: "My own words.")
        own.source = .filled(.today)
        #expect(own.instructions == "My own words.", "the person's own instructions stay")
        // Going back, through Everything too: the fill's instructions go with it, the person's own stay.
        officer.source = .everything
        #expect(officer.instructions.isEmpty, "an older copy is not asked for a fill that is gone")
        officer.source = .filled(.today)
        #expect(officer.instructions == SectionFill.today.olderCopyInstructions)
        officer.source = .sorted
        #expect(officer.instructions.isEmpty)
        own.source = .everything
        #expect(own.instructions == "My own words.")
    }

    @Test func aHeadingRepeatedAsTheFirstLineIsDropped() {
        #expect(TemplateFormatter.removeRepeatedHeading("**Evidence**\n- glass pipe\n- scale", title: "Evidence") == "- glass pipe\n- scale")
        #expect(TemplateFormatter.removeRepeatedHeading("### Evidence:\nA glass pipe.", title: "Evidence") == "A glass pipe.")
        #expect(TemplateFormatter.removeRepeatedHeading("Evidence was taken to the station.\nNothing else.", title: "Evidence")
                == "Evidence was taken to the station.\nNothing else.")
        #expect(TemplateFormatter.removeRepeatedHeading("**Evidence:** glass pipe", title: "Evidence") == "glass pipe")
        #expect(TemplateFormatter.removeRepeatedHeading("**Evidence**", title: "Evidence") == "")
        #expect(TemplateFormatter.removeRepeatedHeading("Evidence room: shelf four", title: "Evidence") == "Evidence room: shelf four")
    }

    @Test func everySectionFilledStillKeepsTheWords() async throws {
        let fake = AskedDrafting()
        let report = try #require(await formatter(fake, rivera).format(take, using: template([section("Reporting officer", .aboutYou), section("Written", .today)]),
                                                                     vocabulary: []))
        #expect(report.contains("\n\n\(DictationTemplate.fullDictationHeading.uppercased())\nI drove to Elm Street"))
        #expect(fake.asked.isEmpty)
    }

    @Test func aLongTakeNamesTheWriterOnce() async throws {
        let long = String(repeating: take + " ", count: 14)
        #expect(TranscriptCleanupService.chunks(long).count == 2)
        let events = ReportSection(title: "Events", instructions: "What happened, in order.")
        let fake = AskedDrafting()
        fake.reply = { section, request in
            switch (section.title, request) {
            case ("Reporting officer", 1): return "Officer Sam Rivera, Patrol officer"
            case ("Reporting officer", _): return "Sam Rivera, Maple Hollow Police Department"
            case (_, 1): return "A red bike was taken from a porch."
            default: return "Tess Ngata said it was taken overnight."
            }
        }
        let report = try #require(await formatter(fake, rivera).format(long, using: template([reportingOfficer, events, narrative]), vocabulary: []))
        #expect(fake.told.count == 2 && fake.told.allSatisfy { $0.contains("Officer Sam Rivera") }, "every part knows who I is")
        #expect(report.contains("REPORTING OFFICER\nOfficer Sam Rivera, Patrol officer\n\nEVENTS\n"))
        #expect(report.contains("A red bike was taken from a porch.") && report.contains("Tess Ngata said it was taken overnight."))
    }

    @Test func aSectionHasOneSourceAtATime() {
        var fresh = ReportSection(title: "Officer")
        #expect(fresh.source == .sorted)
        fresh.source = .filled(.aboutYou)
        #expect(fresh.fill == "aboutYou" && fresh.includeFullDictation == nil, "a copy that never had the setting does not get it")
        fresh.source = .everything
        #expect(fresh.includeFullDictation == true && fresh.fill == nil && fresh.filled == nil)
        fresh.source = .filled(.today)
        #expect(fresh.includeFullDictation == false && fresh.source == .filled(.today))
        fresh.source = .sorted
        #expect(fresh.includeFullDictation == false && fresh.fill == nil)
        #expect(ReportSection(title: "Officer", fill: "caseNumber").source == .sorted)
        #expect(ReportSection(title: "Narrative", includeFullDictation: true, fill: "today").source == .everything)
    }

    @Test func aboutYouNeverReachesTheLog() async throws {
        let fake = AskedDrafting()
        fake.reply = { _, _ in "Officer Sam Rivera, Badge 4471" }
        ReasonLog.note("test: about you starts")
        _ = await formatter(fake, rivera).format(take, using: template([section("Signed", .aboutYouAndToday), reportingOfficer, summary, narrative]),
                                                 vocabulary: [])
        let lines = ReasonLog.recent
        let mark = try #require(lines.lastIndex(of: "test: about you starts"))
        for line in lines[mark...] {
            for word in ["Rivera", "4471", "Maple", "Ngata", "Elm", "Past tense"] { #expect(!line.contains(word), "\(line)") }
        }
    }

    @Test func aKindFromALaterPFlowIsSortedLikeAnyOther() async throws {
        let fake = AskedDrafting()
        var later = reportingOfficer
        later.fill = "caseNumber"
        _ = await formatter(fake, rivera).format(take, using: template([later, narrative]), vocabulary: [])
        #expect(fake.asked == ["Reporting officer"])
    }

    @Test func pFlowListensForYourWorldOnceEach() {
        #expect(rivera.listenFor == ["Officer Sam Rivera", "Maple Hollow Police Department", "Night shift", "Sgt. Lee Park", "Dr. Amy Chen",
                                     "Tess Ngata", "Elm Street", "Pine Valley", "Narcan", "Code 3"])
        let both = AboutYou.listenFor(dictionary: ["tess ngata", "Frigade"], aboutYou: rivera)
        #expect(Array(both.prefix(3)) == ["tess ngata", "Frigade", "Officer Sam Rivera"])
        #expect(both.filter { $0.lowercased() == "tess ngata" }.count == 1)
        #expect(AboutYou().listenFor.isEmpty)
    }

    @Test func aboutYouIsKeptOnThisMac() {
        let scratch = ScratchDefaults("pflow.about-you")
        let store = AboutYouStore(defaults: scratch.defaults)
        #expect(store.profile == AboutYou())
        store.save(rivera)
        #expect(AboutYouStore(defaults: scratch.defaults).profile == rivera)
    }

    @Test func aCopyFromAnOlderOrLaterPFlowStillOpens() throws {
        let scratch = ScratchDefaults("pflow.about-you")
        scratch.defaults.set(Data(#"{"name":"Officer Sam Rivera","shoeSize":"9"}"#.utf8), forKey: AboutYouStore.key)
        #expect(AboutYouStore(defaults: scratch.defaults).profile == AboutYou(name: "Officer Sam Rivera"))
        let saved = #"{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","title":"Officer","instructions":"","bullets":false,"summarize":false"#
        let older = try JSONDecoder().decode(ReportSection.self, from: Data((saved + "}").utf8))
        #expect(older.fill == nil && older.filled == nil)
        let later = try JSONDecoder().decode(ReportSection.self, from: Data((saved + #","fill":"caseNumber"}"#).utf8))
        #expect(later.fill == "caseNumber" && later.filled == nil, "kept as it was, and sorted like any other section")
    }
}
