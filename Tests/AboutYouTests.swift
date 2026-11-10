import Foundation
import Testing
@testable import Yap

/// Notes what Apple Intelligence was asked, and with what instructions.
@MainActor
private final class AskedDrafting: TemplateDrafting {
    var isAvailable = true
    var asked: [String] = []
    var told: [String] = []
    var reply: (ReportSection) -> String = { _ in "" }

    func all(_ text: String, sections: [ReportSection], instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> [String] {
        asked += sections.map(\.title)
        told.append(instructions)
        return sections.map(reply)
    }

    func one(_ text: String, section: ReportSection, instructions: String, vocabulary: [String], mode: IntelligenceMode) async throws -> String {
        asked.append(section.title)
        told.append(instructions)
        return reply(section)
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
        fake.reply = { _ in "A red bike was taken from a porch on Elm Street." }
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
        #expect(told.contains("Name: Officer Sam Rivera. Job title: Patrol officer. ID or badge number: Badge 4471. Organization: Maple Hollow Police Department. Team, unit or shift: Night shift."))
        #expect(told.contains("I, me and my mean the speaker"))
        #expect(told.contains("Never name anyone else as the speaker."))
        #expect(told.contains("How the speaker wants reports to read, unless the template instructions say otherwise: Past tense. Short sentences."))
        #expect(told.hasSuffix("Template instructions: Write a factual report."))
        // The world is for listening only: in every request it would make them longer and offer names to put in.
        for name in ["Lee Park", "Amy Chen", "Tess Ngata", "Pine Valley", "Narcan"] { #expect(!told.contains(name)) }
    }

    @Test func withNoDetailsTheWriterIsLeftEmptyNotGuessed() async throws {
        let fake = AskedDrafting()
        _ = await formatter(fake, AboutYou()).format(take, using: template([reportingOfficer, narrative]), vocabulary: [])
        let told = try #require(fake.told.first)
        #expect(told.contains("I, me and my mean the speaker"))
        #expect(told.contains("the speaker's name is not in the dictation, leave that section empty"))
        #expect(!told.contains("The speaker's details"))
        #expect(!told.contains("How the speaker wants"))
    }

    @Test func theSpeakersOwnDetailsAreNotMadeUp() async throws {
        let fake = AskedDrafting()
        fake.reply = { _ in "Officer Sam Rivera, Badge 4471, Maple Hollow Police Department" }
        let mine = try #require(await formatter(fake, rivera).format(take, using: template([reportingOfficer, narrative]), vocabulary: ["Rivera"]))
        #expect(mine.contains("REPORTING OFFICER\nOfficer Sam Rivera, Badge 4471, Maple Hollow Police Department\n"))
        // Without About you the same answer has a number and a name nobody said.
        let nobody = try #require(await formatter(fake, AboutYou()).format(take, using: template([reportingOfficer, narrative]), vocabulary: ["Rivera"]))
        #expect(nobody.contains("REPORTING OFFICER\n\(DictationTemplate.notSortedText)"))
    }

    @Test func aNumberNextToTheBadgeIsStillCaught() async throws {
        let fake = AskedDrafting()
        fake.reply = { _ in "Officer Sam Rivera, Badge 4472" }
        let report = try #require(await formatter(fake, rivera).format(take, using: template([reportingOfficer, narrative]), vocabulary: []))
        #expect(report.contains("REPORTING OFFICER\n\(DictationTemplate.notSortedText)"))
    }

    @Test func aboutYouNeverReachesTheLog() async throws {
        let fake = AskedDrafting()
        fake.reply = { _ in "Officer Sam Rivera, Badge 4471" }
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
