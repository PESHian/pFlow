import Foundation

/// Deterministic first pass over a transcript using the user's dictionary.
enum DictionaryCorrection {
    struct Candidate: Codable, Sendable {
        let id: Int
        let start: Int
        let heard: String
        let write: String
        let forms: [String]
        let context: String
    }
    private final class ResourceMarker {}
    private static let englishWords: Set<String> = {
        guard let url = Bundle(for: ResourceMarker.self).url(forResource: "DictionaryEnglishWords", withExtension: "txt"),
              let words = try? String(contentsOf: url, encoding: .utf8) else { return [] }
        return Set(words.split(separator: "\n").map(String.init))
    }()
    static func isOrdinary(_ phrase: String) -> Bool {
        let words = phrase.lowercased().split(whereSeparator: { !$0.isLetter })
        return !words.isEmpty && words.allSatisfy { englishWords.contains(String($0)) }
    }
    private static func ordinaryForms(_ heard: String) -> [String] {
        let lower = heard.lowercased()
        guard !lower.contains(" ") else { return [lower] }
        let variants = [lower, lower + "s", lower + "es",
            lower.hasSuffix("s") ? String(lower.dropLast()) : lower,
            lower.hasSuffix("es") ? String(lower.dropLast(2)) : lower,
            lower.hasSuffix("y") ? String(lower.dropLast()) + "ies" : lower,
            lower.hasSuffix("ies") ? String(lower.dropLast(3)) + "y" : lower]
        return Array(Set(variants.filter { englishWords.contains($0) })).sorted()
    }
    static func candidates(in text: String, rules: [DictionaryReplacement]) -> [Candidate] {
        replacementEdits(in: text, rules: rules).enumerated().compactMap { index, edit in
            let ns = text as NSString
            let matched = ns.substring(with: edit.0)
            let begin = max(0, edit.0.location - 160)
            let end = min(ns.length, NSMaxRange(edit.0) + 160)
            let context = ns.substring(with: NSRange(location: begin, length: end - begin))
            if matched.caseInsensitiveCompare(edit.1) != .orderedSame, isOrdinary(matched) {
                return Candidate(id: index, start: edit.0.location, heard: matched, write: edit.1, forms: [matched], context: context)
            }
            // Only a distinctive Write name may be read back as an ordinary word.
            // Ordinary Write words such as US/us have no case or reverse alias.
            guard matched.caseInsensitiveCompare(edit.1) == .orderedSame, !isOrdinary(edit.1),
                  let rule = rules.first(where: { $0.replacement.caseInsensitiveCompare(matched) == .orderedSame && isOrdinary($0.heard) }) else { return nil }
            return Candidate(id: index, start: edit.0.location, heard: rule.heard, write: edit.1, forms: ordinaryForms(rule.heard), context: context)
        }
    }
    @MainActor
    private final class JudgmentRace {
        var continuation: CheckedContinuation<[Int: String], Never>?
        var job: Task<Void, Never>?
        var timer: Task<Void, Never>?
        func finish(_ value: [Int: String]) {
            guard let continuation else { return }
            self.continuation = nil
            job?.cancel()
            timer?.cancel()
            job = nil
            timer = nil
            continuation.resume(returning: value)
        }
    }

    static func parakeetChoices(in text: String, rules: [DictionaryReplacement]) -> [Int: String] {
        let ns = text as NSString
        return Dictionary(uniqueKeysWithValues: replacementEdits(in: text, rules: rules).enumerated().compactMap { index, edit in
            let heard = ns.substring(with: edit.0)
            return isOrdinary(heard) && heard.caseInsensitiveCompare(edit.1) != .orderedSame ? (index, heard) : nil
        })
    }

    static func logCounts(in text: String, rules: [DictionaryReplacement], choices: [Int: String]) {
        let ns = text as NSString
        let edits = replacementEdits(in: text, rules: rules)
        let cases = edits.filter { ns.substring(with: $0.0) != $0.1 && ns.substring(with: $0.0).caseInsensitiveCompare($0.1) == .orderedSame }.count
        let swaps = edits.enumerated().filter { ns.substring(with: $0.element.0) != (choices[$0.offset] ?? $0.element.1) }.count
        if TroubleshootingLog.isOn { TroubleshootingLog.append("dictionary counts: matched=\(edits.count) case=\(cases) swaps=\(swaps)", by: .app) }
    }

    /// A late model never holds up insertion or changes the decision afterward.
    @MainActor
    static func choices(in text: String, rules: [DictionaryReplacement], limit: Duration = .seconds(1),
                      stop: @escaping @MainActor () -> Bool = { false },
                      judge: @escaping @MainActor (String, [Candidate]) async -> [Int: String]) async -> [Int: String] {
        let candidates = candidates(in: text, rules: rules)
        guard !candidates.isEmpty, candidates.count <= 24, !Task.isCancelled else {
            if TroubleshootingLog.isOn { TroubleshootingLog.append("dictionary meaning not asked: no eligible candidates or cancelled", by: .app) }
            return [:]
        }
        if TroubleshootingLog.isOn { TroubleshootingLog.append("dictionary meaning asked: \(candidates.count)", by: .app) }
        let valid = Dictionary(uniqueKeysWithValues: candidates.map { ($0.id, $0.forms) })
        let race = JudgmentRace()
        return await withTaskCancellationHandler {
            await withCheckedContinuation { continuation in
                race.continuation = continuation
                race.job = Task { @MainActor in
                    let result = await judge(text, candidates)
                    if race.continuation != nil, TroubleshootingLog.isOn { TroubleshootingLog.append("dictionary meaning answered: \(result.count)", by: .app) }
                    race.finish(result.allSatisfy { valid[$0.key]?.contains($0.value) == true } ? result : [:])
                }
                race.timer = Task { @MainActor in
                    let deadline = ContinuousClock.now + limit
                    do {
                        while ContinuousClock.now < deadline && !stop() {
                            try await Task.sleep(for: .milliseconds(20))
                        }
                        if race.continuation != nil, TroubleshootingLog.isOn { TroubleshootingLog.append("dictionary meaning timed out or stopped", by: .app) }
                        race.finish([:])
                    } catch { }
                }
            }
        } onCancel: {
            Task { @MainActor in race.finish([:]) }
        }
    }

    /// One pass over the original text: longest phrase wins, inserted values
    /// are literal and never trigger another rule. Match Unicode word boundaries.
    static func applyReplacements(in text: String, rules: [DictionaryReplacement], choices: [Int: String] = [:]) -> String {
        let ns = text as NSString
        var result = ""
        var cursor = 0
        for (index, edit) in replacementEdits(in: text, rules: rules).enumerated() {
            let (range, replacement) = edit
            result += ns.substring(with: NSRange(location: cursor, length: range.location - cursor))
            result += choices[index] ?? replacement
            cursor = NSMaxRange(range)
        }
        return result + ns.substring(from: cursor)
    }

    static func applyReplacements(in text: NSAttributedString, rules: [DictionaryReplacement], choices: [Int: String] = [:]) -> NSAttributedString {
        let result = NSMutableAttributedString(attributedString: text)
        for (index, edit) in replacementEdits(in: text.string, rules: rules).enumerated().reversed() {
            let (range, replacement) = edit
            result.replaceCharacters(in: range, with: choices[index] ?? replacement)
        }
        return result
    }

    private static func replacementEdits(in text: String, rules: [DictionaryReplacement]) -> [(NSRange, String)] {
        let valid = rules.filter { !$0.heard.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            && !$0.replacement.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
        // Explicit Heard rules take priority over case aliases. All matches use
        // the original text, so replacement strings never cascade into another rule.
        let aliases = valid.filter { !isOrdinary($0.replacement) }
            .map { DictionaryReplacement(heard: $0.replacement, replacement: $0.replacement) }
        let ordered = (valid + aliases).sorted { $0.heard.count > $1.heard.count }
        guard !ordered.isEmpty else { return [] }
        let patterns = ordered.map { rule in
            rule.heard.split(whereSeparator: \.isWhitespace)
                .map { NSRegularExpression.escapedPattern(for: String($0)) }.joined(separator: "\\s+")
        }
        let pattern = "(?<![\\p{L}\\p{M}\\p{N}_])(?:" + patterns.joined(separator: "|") + ")(?![\\p{L}\\p{M}\\p{N}_])"
        guard let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) else { return [] }
        let ns = text as NSString
        return regex.matches(in: text, range: NSRange(location: 0, length: ns.length)).map { match in
            let matched = ns.substring(with: match.range)
            let key = matched.split(whereSeparator: \.isWhitespace).joined(separator: " ")
            let rule = ordered.first { $0.heard.split(whereSeparator: \.isWhitespace).joined(separator: " ")
                .caseInsensitiveCompare(key) == .orderedSame }
            return (match.range, rule?.replacement ?? matched)
        }
    }
    /// Replaces any word that differs from a learned term only in its first
    /// letter, e.g. "nora" -> "Mora". A swapped first consonant is the
    /// most common way dictation mangles a name, and requiring everything after
    /// the first letter to match keeps this from touching unrelated words. Runs
    /// on device with no model, so it costs nothing.
    static func correctFirstLetterMisses(in text: String, terms: [String], excluding phrases: [String] = []) -> String {
        // Single words only (phrases are handled by biasing and the AI pass), and
        // at least four letters so short common words don't collide.
        let candidates = terms.filter { !$0.contains(" ") && $0.count >= 4 }
        guard !candidates.isEmpty else { return text }

        let regex = try? NSRegularExpression(pattern: "\\p{L}{4,}")
        guard let regex else { return text }

        let ns = text as NSString
        let protected = Set(phrases.flatMap { $0.lowercased().components(separatedBy: CharacterSet.alphanumerics.inverted) })
        var result = ""
        var cursor = 0
        for match in regex.matches(in: text, range: NSRange(location: 0, length: ns.length)) {
            let range = match.range
            result += ns.substring(with: NSRange(location: cursor, length: range.location - cursor))
            let word = ns.substring(with: range)
            result += protected.contains(word.lowercased()) ? word : replacement(for: word, in: candidates) ?? word
            cursor = range.location + range.length
        }
        result += ns.substring(with: NSRange(location: cursor, length: ns.length - cursor))
        return result
    }

    private static func replacement(for word: String, in terms: [String]) -> String? {
        let lowerWord = word.lowercased()
        for term in terms where term.count == word.count {
            let lowerTerm = term.lowercased()
            guard lowerTerm != lowerWord else { return nil } // already the term (any case)
            if lowerTerm.first != lowerWord.first, lowerTerm.dropFirst() == lowerWord.dropFirst() {
                return term
            }
        }
        return nil
    }
}
