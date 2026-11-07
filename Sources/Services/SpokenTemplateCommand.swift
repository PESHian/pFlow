import Foundation

struct SpokenTemplateCommand {
    let template: DictationTemplate
    let text: String

    /// What the start of a take says about templates, for the troubleshooting log. Never the words.
    enum Finding: Equatable {
        case found
        /// The take starts with "Template" but no template has the spoken name that follows.
        case unknownName
        /// Two templates share the spoken name that follows: neither is chosen.
        case twoTemplates
        case none

        var logLine: StaticString {
            switch self {
            case .found: return "spoken template command found"
            case .unknownName: return "take starts with \u{201C}Template\u{201D} but no template has the spoken name after it"
            case .twoTemplates: return "spoken template command fits two templates: none chosen"
            case .none: return "no spoken template command"
            }
        }
    }

    static func parse(_ text: String, templates: [DictationTemplate]) -> SpokenTemplateCommand? {
        lookup(text, templates: templates).command
    }

    /// Only an explicit command at the beginning of a recording selects a
    /// format. Mentioning a report inside the narrative does not switch it.
    ///
    /// The way pFlow shows: "Template" and the template's spoken name, first
    /// thing in the take ("Template notes", "Template: Notes.", "template, note").
    /// The older phrases ("Use the general notes template") keep working.
    static func lookup(_ text: String, templates: [DictationTemplate]) -> (command: SpokenTemplateCommand?, finding: Finding) {
        let ns = text as NSString
        let all = NSRange(location: 0, length: ns.length)
        if Self.templateWord.firstMatch(in: text, range: all) != nil {
            var matches: [(template: DictationTemplate, end: Int)] = []
            for template in templates {
                guard let name = Self.namePattern(template.sayName),
                      let regex = try? NSRegularExpression(pattern: #"^\s*"# + Self.templateSaid + #"[^\p{L}\p{N}]+"# + name,
                                                           options: .caseInsensitive),
                      let match = regex.firstMatch(in: text, range: all) else { continue }
                matches.append((template, NSMaxRange(match.range)))
            }
            guard let longest = matches.map(\.end).max() else { return (nil, .unknownName) }
            let best = matches.filter { $0.end == longest }
            guard Set(best.map { $0.template.id }).count == 1, let selected = best.first else { return (nil, .twoTemplates) }
            var body = Self.body(of: text, after: selected.end)
            // "Template notes today I met..." without a pause: the dictation starts its own sentence.
            // Never a word with a capital in it already ("iPhone", "pH").
            let firstWord = body.prefix { !$0.isWhitespace }
            if let first = body.first, first.isLowercase, !firstWord.contains(where: \.isUppercase) {
                body = first.uppercased() + body.dropFirst()
            }
            return (SpokenTemplateCommand(template: selected.template, text: body), .found)
        }
        guard let older = phrased(text, templates: templates) else { return (nil, .none) }
        return (older, .found)
    }

    /// Two spoken names a take cannot tell apart ("Notes" and "note", "box" and "boxes"): the same
    /// pattern a take is matched with takes the other's words whole.
    static func sameSpokenName(_ a: String, _ b: String) -> Bool {
        func takes(_ name: String, _ other: String) -> Bool {
            let spoken = words(other).joined(separator: " ")
            guard !spoken.isEmpty, let pattern = namePattern(name),
                  let regex = try? NSRegularExpression(pattern: "^" + pattern + "$", options: .caseInsensitive) else { return false }
            return regex.firstMatch(in: spoken, range: NSRange(location: 0, length: (spoken as NSString).length)) != nil
        }
        return takes(a, b) || takes(b, a)
    }

    /// A spoken name's words as a take may write them, each one whole; nil for a name with no words.
    private static func namePattern(_ name: String) -> String? {
        let words = words(name)
        guard !words.isEmpty else { return nil }
        return words.map(word).joined(separator: #"[^\p{L}\p{N}]+"#) + #"(?![\p{L}\p{N}])"#
    }

    /// "Template" as Apple Speech writes it: "Template", and "Templar" (a British voice, 2026-11-03)
    /// or "Templet". Never "Temple" ("Temple notes from Sunday") or "Templates" ("Templates. Note
    /// that..."): ordinary sentences.
    private static let templateSaid = #"(?:template|templar|templet)"#

    /// That word first in the take, whatever follows.
    private static let templateWord = try! NSRegularExpression(pattern: #"^\s*"# + templateSaid + #"(?![\p{L}\p{N}_])"#,
                                                               options: .caseInsensitive)

    /// The words of a spoken name, without case or punctuation ("Follow-up" is "follow", "up").
    static func words(_ name: String) -> [String] {
        name.lowercased().components(separatedBy: CharacterSet.alphanumerics.inverted).filter { !$0.isEmpty }
    }

    /// One word of a spoken name as Apple Speech may write it: "notes" or "note", "report" or "reports".
    private static func word(_ word: String) -> String {
        var base = word
        if base.count > 3, base.hasSuffix("s") { base.removeLast() }
        return NSRegularExpression.escapedPattern(for: base) + "(?:s|es)?"
    }

    /// The phrases pFlow 0.3.21 and older taught: "Use the general notes template", "Write this as ...",
    /// "This is a ...", by the template's name or its voice phrases.
    private static func phrased(_ text: String, templates: [DictationTemplate]) -> SpokenTemplateCommand? {
        var matches: [(template: DictationTemplate, end: Int, exactName: Bool)] = []
        let ns = text as NSString
        let polite = #"^\s*(?:(?:okay|ok|please)[,.:]?\s+)?"#
        let article = #"(?:(?:a|an|the)\s+)?"#
        let boundary = #"(?![\p{L}\p{N}_])"#
        /// `loose`: "note" or "notes" for each word, as people say it and Apple Speech writes it
        /// ("This is a general note", owner 2026-11-07). For names of two words or more, and in
        /// "use ..." only where the word "template" follows ("Use the general note about parking" stays).
        func phrase(_ alias: String, loose: Bool = false) -> String? {
            let words = alias.components(separatedBy: CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: "-‑–—")))
                .filter { !$0.isEmpty }
            return words.isEmpty ? nil : words.map { loose ? word($0) : NSRegularExpression.escapedPattern(for: $0) }
                .joined(separator: #"[\s\-‑–—]+"#)
        }
        for template in templates {
            let aliases = Set([template.name] + (template.voiceTriggers ?? []))
            let alternatives = aliases.compactMap { phrase($0) }.sorted { $0.count > $1.count }.joined(separator: "|")
            let repeatedUse = #"(?:[.,:;!?—–-]\s*|\s+)(?:(?:so|and)\s+)?(?:please\s+)?use\s+"#
                + article + "(?:" + alternatives + ")" + boundary + #"(?:\s+template\b)?"#
            for alias in aliases {
                guard let name = phrase(alias) else { continue }
                let target = article + name + boundary
                // "General note" for "General notes"; a one-word name ("Notes") stays exact.
                let severalWords = alias.split(whereSeparator: { $0.isWhitespace || "-‑–—".contains($0) }).count > 1
                let said = severalWords ? article + (phrase(alias, loose: true) ?? name) + boundary : target
                var patterns = [
                    polite + #"(?:write|format)\s+(?:this\s+)?(?:as\s+)?"# + said,
                    polite + #"use\s+"# + target + #"(?:\s+template\b)?"#,
                    polite + #"this\s+is\s+"# + said + "(?:" + repeatedUse + ")?"
                ]
                if let loose = phrase(alias, loose: true) {
                    patterns.append(polite + #"use\s+"# + article + loose + boundary + #"\s+template\b"#)
                }
                for pattern in patterns {
                    guard let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive),
                          let match = regex.firstMatch(in: text, range: NSRange(location: 0, length: ns.length)) else { continue }
                    matches.append((template, NSMaxRange(match.range), alias == template.name))
                }
            }
        }
        guard let longest = matches.map(\.end).max() else { return nil }
        var best = matches.filter { $0.end == longest }
        if best.contains(where: \.exactName) { best = best.filter(\.exactName) }
        guard Set(best.map { $0.template.id }).count == 1, let selected = best.first else { return nil }
        return SpokenTemplateCommand(template: selected.template, text: body(of: text, after: selected.end))
    }

    /// The dictation after the command, without at most one command separator. Never trims
    /// narrative punctuation: a leading minus/decimal can be a fact, and the final period is speech.
    private static func body(of text: String, after end: Int) -> String {
        var body = (text as NSString).substring(from: end).trimmingCharacters(in: .whitespacesAndNewlines)
        if let first = body.first, ".,:;!?…—–-".contains(first) {
            let rest = body.dropFirst()
            let isDecimal = ".,".contains(first) && rest.first?.isNumber == true
            let magnitude = rest.trimmingCharacters(in: .whitespacesAndNewlines)
            let isSignedNumber = "-–−".contains(first)
                && (magnitude.first?.isNumber == true
                    || (magnitude.first.map { ".,".contains($0) } == true
                        && magnitude.dropFirst().first?.isNumber == true))
            if !isDecimal && !isSignedNumber {
                body = rest.trimmingCharacters(in: .whitespacesAndNewlines)
            }
        }
        return body
    }
}
