import Foundation

/// The one way a take picks a template: "Template" first, then a word or two that describe it.
/// pFlow picks the template whose name has the most of those words (owner 2026-11-07: "Template
/// note" is General notes; with Fine tuning note there too, "Template tuning note" is that one).
/// Nothing else switches: "This is a general note" or "Use the notes template" is plain dictation.
struct SpokenTemplateCommand {
    let template: DictationTemplate
    let text: String

    /// What the start of a take says about templates, for the troubleshooting log. Never the words.
    enum Finding: Equatable {
        case found
        /// The take starts with "Template" but no template has the words that follow.
        case unknownName
        /// Two templates fit the words that follow equally well: neither is chosen.
        case twoTemplates
        case none

        var logLine: StaticString {
            switch self {
            case .found: return "spoken template command found"
            case .unknownName: return "take starts with \u{201C}Template\u{201D} but no template has the words after it"
            case .twoTemplates: return "spoken template command fits two templates equally: none chosen"
            case .none: return "no spoken template command"
            }
        }
    }

    static func parse(_ text: String, templates: [DictationTemplate]) -> SpokenTemplateCommand? {
        lookup(text, templates: templates).command
    }

    /// Only "Template" as the very first word counts; a mention later in the take never switches.
    static func lookup(_ text: String, templates: [DictationTemplate]) -> (command: SpokenTemplateCommand?, finding: Finding) {
        let ns = text as NSString
        guard let start = templateWord.firstMatch(in: text, range: NSRange(location: 0, length: ns.length)) else {
            return (nil, .none)
        }
        let described = description(in: text, after: NSMaxRange(start.range), templates: templates)
        guard !described.words.isEmpty else { return (nil, .unknownName) }
        guard let chosen = nearest(to: described.words, in: templates) else { return (nil, .twoTemplates) }
        var body = body(of: text, after: described.end)
        // "Template notes today I met..." without a pause: the dictation starts its own sentence.
        // Never a word with a capital in it already ("iPhone", "pH").
        let firstWord = body.prefix { !$0.isWhitespace }
        if let first = body.first, first.isLowercase, !firstWord.contains(where: \.isUppercase) {
            body = first.uppercased() + body.dropFirst()
        }
        return (SpokenTemplateCommand(template: chosen, text: body), .found)
    }

    /// What to say after "Template" to pick this template, as the Templates screen shows it: its
    /// spoken name, else its whole name. Nil when neither picks it (another one has the same words).
    static func phrase(for template: DictationTemplate, among templates: [DictationTemplate]) -> String? {
        for said in [template.sayName, template.name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()]
        where !words(said).isEmpty {
            if parse("Template " + said, templates: templates)?.template.id == template.id { return said }
        }
        return nil
    }

    /// "Template" as Apple Speech writes it: "Template", and "Templar" (a British voice, 2026-11-03)
    /// or "Templet". Never "Temple" ("Temple notes from Sunday") or "Templates" ("Templates. Note
    /// that..."): ordinary sentences.
    private static let templateWord = try! NSRegularExpression(pattern: #"^\s*(?:template|templar|templet)(?![\p{L}\p{N}_])"#,
                                                               options: .caseInsensitive)

    private static let wordPattern = try! NSRegularExpression(pattern: #"[\p{L}\p{N}]+"#)

    /// Small words a description may have between its words ("Template the fine tuning note").
    private static let fillers: Set<String> = ["a", "an", "the", "my", "our"]

    /// The words right after "Template" that are words of some template's name: each one adds a word
    /// the templates have not matched yet. It ends at the first other word, or at a pause Apple
    /// Speech wrote (a period, comma, colon...). `end` is where the dictation itself begins.
    /// Each next word must fit one template together with the words before it ("Template tuning note
    /// general update": Fine tuning note). Once the words name a template whole, a next word goes on
    /// only toward a name said from its start ("Template notes summary") or along the named one's own
    /// name in its order ("Template force report" for Use of force report, spoken "force"); else it is
    /// the dictation's, even a word of that name ("Template notes General Motors called", "Template force
    /// report use of force was necessary", review 2026-11-11).
    private static func description(in text: String, after start: Int, templates: [DictationTemplate])
        -> (words: [String], end: Int) {
        let ns = text as NSString
        let vocabularies = templates.map(vocabulary)
        let names = templates.map { [words($0.sayName), words($0.name)] }
        var matched = vocabularies.map { Array(repeating: false, count: $0.count) }
        var said: [String] = []
        var end = start
        var previous = start
        // The templates the words named whole at some point: past that, never back to words in any order.
        var namedOnce: Set<Int> = []
        for match in wordPattern.matches(in: text, range: NSRange(location: start, length: ns.length - start)) {
            let gap = ns.substring(with: NSRange(location: previous, length: match.range.location - previous))
            // Past the first word, only spaces, hyphens ("fine-tuning") or an apostrophe go between its words.
            if previous != start, !gap.allSatisfy({ $0.isWhitespace && !$0.isNewline || "-\u{2011}'\u{2019}".contains($0) }) { break }
            previous = NSMaxRange(match.range)
            let word = ns.substring(with: match.range).lowercased()
            // The templates this word may go on with: until one is named whole, those that have every word said
            // so far and this one too; after, the one named, or one whose name goes on in the order said.
            namedOnce.formUnion(names.indices.filter { index in names[index].contains { covers(said, $0) } })
            let candidates = namedOnce.isEmpty
                ? vocabularies.indices.filter { index in (said + [word]).allSatisfy { w in vocabularies[index].contains { sameWord(w, $0) } } }
                : names.indices.filter { index in
                    names[index].contains { startsInOrder(said + [word], $0) }
                        || namedOnce.contains(index) && names[index].contains { runsInOrder(said + [word], $0) }
                }
            var adds = false
            for index in candidates {
                for (position, known) in vocabularies[index].enumerated() where !matched[index][position] && sameWord(word, known) {
                    matched[index][position] = true
                    adds = true
                }
            }
            if adds {
                said.append(word)
                end = previous
            } else if !fillers.contains(word) {
                break
            }
        }
        return (said, end)
    }

    /// The template the words describe best: the most of its words said; then one whose spoken name
    /// or name is exactly what was said; then the one with the fewest of its words left unsaid.
    /// Nil when two are still level.
    private static func nearest(to said: [String], in templates: [DictationTemplate]) -> DictationTemplate? {
        let ranked: [(template: DictationTemplate, rank: [Int])] = templates.compactMap { template in
            let vocabulary = vocabulary(template)
            let score = vocabulary.filter { known in said.contains { sameWord($0, known) } }.count
            guard score > 0 else { return nil }
            let name = words(template.name)
            let exact = covers(said, words(template.sayName)) || covers(said, name)
            let unsaid = name.filter { known in !said.contains { sameWord($0, known) } }.count
            return (template, [score, exact ? 1 : 0, -unsaid])
        }
        guard let best = ranked.map(\.rank).max(by: { $0.lexicographicallyPrecedes($1) }) else { return nil }
        let top = ranked.filter { $0.rank == best }
        guard Set(top.map { $0.template.id }).count == 1 else { return nil }
        return top.first?.template
    }

    /// The words said are exactly this name's words, in any order.
    private static func covers(_ said: [String], _ name: [String]) -> Bool {
        !said.isEmpty && !name.isEmpty && name.allSatisfy { known in said.contains { sameWord($0, known) } }
            && said.allSatisfy { word in name.contains { sameWord(word, $0) } }
    }

    /// The words said stand together in this name, in its order ("force report" in "Use of force report").
    private static func runsInOrder(_ said: [String], _ name: [String]) -> Bool {
        guard !said.isEmpty, said.count <= name.count else { return false }
        return (0...(name.count - said.count)).contains { start in
            zip(said, name[start...]).allSatisfy { sameWord($0, $1) }
        }
    }

    /// The words said are the first words of this name, in its order.
    private static func startsInOrder(_ said: [String], _ name: [String]) -> Bool {
        said.count <= name.count && zip(said, name).allSatisfy { sameWord($0, $1) }
    }

    /// Every word a template answers to: its name's and its spoken name's, each once.
    private static func vocabulary(_ template: DictationTemplate) -> [String] {
        var all: [String] = []
        for word in words(template.name) + words(template.sayName) where !all.contains(where: { sameWord($0, word) }) {
            all.append(word)
        }
        return all
    }

    /// The words of a name, without case or punctuation ("Follow-up" is "follow", "up").
    static func words(_ name: String) -> [String] {
        name.lowercased().components(separatedBy: CharacterSet.alphanumerics.inverted).filter { !$0.isEmpty }
    }

    /// One word as Apple Speech may write it: "note" or "notes", "box" or "boxes" (never "notesy").
    static func sameWord(_ a: String, _ b: String) -> Bool {
        func base(_ word: String) -> String { word.count > 3 && word.hasSuffix("s") ? String(word.dropLast()) : word }
        return a == b || base(a) == base(b) || a == b + "es" || b == a + "es"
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
