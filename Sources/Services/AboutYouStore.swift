import Foundation
import Observation

/// What a person tells pFlow about themselves and their work, on Templates › About you.
/// Saved only on this Mac. It shapes reports and what pFlow listens for; the log never sees it.
struct AboutYou: Codable, Equatable {
    /// As it goes on reports ("Officer Sam Rivera").
    var name = ""
    var jobTitle = ""
    /// As typed, with the person's own label ("Badge 4471").
    var idNumber = ""
    var organization = ""
    var team = ""
    /// Lists as typed, with commas, semicolons or new lines between entries.
    var people = ""
    var places = ""
    var workWords = ""
    /// How the person wants Apple Intelligence to write ("Past tense. Short sentences.").
    var howReportsRead = ""

    /// Who, then where: the lines a section filled from About you shows, as typed.
    var detailLines: [String] {
        let who = [name, jobTitle, idNumber].map(Self.clean).filter { !$0.isEmpty }.joined(separator: ", ")
        let place = [organization, team].map(Self.clean).filter { !$0.isEmpty }.joined(separator: ", ")
        return [who, place].filter { !$0.isEmpty }
    }

    var hasDetails: Bool { !detailLines.isEmpty }

    /// What Apple Intelligence is told about the speaker, as typed. A detail with a number is told only
    /// with words ("Badge 4471", "Shift 2"): a number alone ("4471") could pass for any count or year.
    private var spokenDetails: [(String, String)] {
        [("Name", name), ("Job title", jobTitle), ("ID or badge number", idNumber), ("Organization", organization), ("Team, unit or shift", team)]
            .map { ($0.0, Self.clean($0.1)) }
            .filter { detail in
                let value = detail.1
                let digits = value.unicodeScalars.filter { CharacterSet.decimalDigits.contains($0) }.count
                return !value.isEmpty && (digits == 0 || value.contains { $0.isLetter })
            }
    }

    /// Words a report may use that the dictation did not say: the speaker's details, without their
    /// numbers. A number counts as said only inside one of `knownPhrases`.
    var knownWords: String {
        spokenDetails.map { $0.1.components(separatedBy: .decimalDigits).joined(separator: " ") }.joined(separator: "\n")
    }

    /// The speaker's details that hold a number. Written exactly so ("Badge 4471", "Shift 2") a
    /// report may have them; "2 suspects" still has to be said.
    var knownPhrases: [String] { spokenDetails.map(\.1).filter { $0.rangeOfCharacter(from: .decimalDigits) != nil } }

    /// Everything Apple Intelligence is told about the speaker, one detail a line.
    var detailsAsTold: String { spokenDetails.map(\.1).joined(separator: "\n") }

    /// Names, places and words pFlow listens for in every dictation. Only for the recognizer:
    /// as a first-letter fix "Mike" would turn every "like" into a name.
    var listenFor: [String] {
        var seen = Set<String>()
        return ([name, organization, team].map(Self.clean) + Self.entries(people) + Self.entries(places) + Self.entries(workWords))
            .filter { !$0.isEmpty && seen.insert($0.lowercased()).inserted }
    }

    /// For Apple Intelligence: who "I" is. Without it a report named whoever came up as its
    /// officer, the suspect too. Worded from tries on the model itself (2026-11-09): "the speaker,
    /// who wrote this report, is ..." lost the name in the writer's section, and asking for that
    /// section to be left empty named another officer.
    var speakerNote: String {
        let who = spokenDetails.map(\.1).joined(separator: ", ")
        let me = "In the dictation, I, me and my mean the speaker, unless the speaker is quoting someone."
        guard !who.isEmpty else { return "The speaker wrote this report. \(me) Never name anyone else as the speaker or the writer." }
        return "The speaker wrote this report. Speaker: \(who). \(me) A section about who wrote the report, or about the reporting officer, is about the speaker."
    }

    /// The person's own writing rules, under the template's. Numbers stay as said: one written
    /// another way would read as never said.
    var styleNote: String? {
        let style = Self.clean(howReportsRead)
        return style.isEmpty ? nil
            : "How the speaker wants reports to read, unless the template instructions say otherwise: \(style) Keep numbers, times and dates as dictated."
    }

    /// What pFlow itself writes in a section set to `fill`. Empty: nothing to write.
    func body(for fill: SectionFill, at date: Date) -> String {
        let when = date.formatted(date: .long, time: .shortened)
        switch fill {
        case .aboutYou: return detailLines.joined(separator: "\n")
        case .today: return when
        case .aboutYouAndToday: return (detailLines + [when]).joined(separator: "\n")
        }
    }

    /// The dictionary's words first, then About you's, each once.
    static func listenFor(dictionary: [String], aboutYou: AboutYou) -> [String] {
        var seen = Set<String>()
        return (dictionary + aboutYou.listenFor).filter { seen.insert($0.lowercased()).inserted }
    }

    static func entries(_ text: String) -> [String] {
        text.components(separatedBy: CharacterSet(charactersIn: ",;\n")).map(clean).filter { !$0.isEmpty }
    }

    /// One line, one space between words: a detail must read the same wherever it is matched.
    private static func clean(_ text: String) -> String {
        text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
    }
}

extension AboutYou {
    // Any field may be missing: a copy saved by an older or a later pFlow still opens.
    init(from decoder: Decoder) throws {
        let saved = try decoder.container(keyedBy: CodingKeys.self)
        func text(_ key: CodingKeys) -> String { (try? saved.decodeIfPresent(String.self, forKey: key)) ?? "" }
        self.init(name: text(.name), jobTitle: text(.jobTitle), idNumber: text(.idNumber), organization: text(.organization),
                  team: text(.team), people: text(.people), places: text(.places), workWords: text(.workWords),
                  howReportsRead: text(.howReportsRead))
    }
}

/// What pFlow writes in a template section itself, with no model.
enum SectionFill: String, CaseIterable {
    case aboutYou, today, aboutYouAndToday
}

@MainActor
@Observable
final class AboutYouStore {
    static let key = "pflow.aboutYou"
    private let defaults: UserDefaults
    private(set) var profile: AboutYou

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        profile = defaults.data(forKey: Self.key).flatMap { try? JSONDecoder().decode(AboutYou.self, from: $0) } ?? AboutYou()
    }

    func save(_ value: AboutYou) {
        profile = value
        guard let data = try? JSONEncoder().encode(value) else { return }
        defaults.set(data, forKey: Self.key)
    }
}
