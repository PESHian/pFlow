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

    /// What a report may say that the dictation did not: the speaker's own details.
    var known: String { detailLines.joined(separator: "\n") }

    /// Names, places and words pFlow listens for in every dictation. Only for the recognizer:
    /// as a first-letter fix "Mike" would turn every "like" into a name.
    var listenFor: [String] {
        var seen = Set<String>()
        return ([name, organization, team].map(Self.clean) + Self.entries(people) + Self.entries(places) + Self.entries(workWords))
            .filter { !$0.isEmpty && seen.insert($0.lowercased()).inserted }
    }

    /// For Apple Intelligence: who "I" is. Without it a report named whoever came up as its
    /// officer, the suspect too.
    var speakerNote: String {
        let fields = [("Name", name), ("Job title", jobTitle), ("ID or badge number", idNumber),
                      ("Organization", organization), ("Team, unit or shift", team)]
            .map { ($0.0, Self.clean($0.1)) }.filter { !$0.1.isEmpty }
        let speaker = "The speaker wrote this report. In the dictation, I, me and my mean the speaker, unless the speaker is quoting someone."
        guard !fields.isEmpty else {
            return speaker + " If a section asks who wrote, reported or narrated this and the speaker's name is not in the dictation, leave that section empty."
        }
        let details = fields.map { "\($0.0): \($0.1)." }.joined(separator: " ")
        return speaker + " The speaker's details: \(details) Never name anyone else as the speaker."
            + " Use the speaker's details for a section that asks who wrote, reported or narrated this. Elsewhere, write about the speaker only as the dictation does."
    }

    /// The person's own writing rules, under the template's.
    var styleNote: String? {
        let style = Self.clean(howReportsRead)
        return style.isEmpty ? nil : "How the speaker wants reports to read, unless the template instructions say otherwise: \(style)"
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

    private static func clean(_ text: String) -> String {
        text.components(separatedBy: .newlines).joined(separator: " ").trimmingCharacters(in: .whitespaces)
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
