import Foundation

/// Both apps read the same words, exceptions, and fixture cases from rules.json.
enum USSpelling {
    struct Rules: Decodable {
        let pairs: [String: String]
        let abbreviations: [String]
    }
    static let rules: Rules? = {
        guard let url = Bundle.main.url(forResource: "rules", withExtension: "json"),
              let data = try? Data(contentsOf: url),
              let rules = try? JSONDecoder().decode(Rules.self, from: data) else {
            NSLog("pFlow: US spelling rules unavailable; keeping the recognized text")
            return nil
        }
        return rules
    }()

    static func finish(_ text: String, language: String, protected phrases: [String], rules: Rules? = rules) -> String {
        guard let rules else { return text }
        let language = language.lowercased().replacingOccurrences(of: "_", with: "-")
        guard language == "en" || language.hasPrefix("en-") else { return text }
        let source = text as NSString
        func matches(_ pattern: String) -> [NSTextCheckingResult] {
            let regex = try! NSRegularExpression(pattern: pattern, options: [.caseInsensitive])
            return regex.matches(in: text, range: NSRange(location: 0, length: source.length))
        }
        guard matches(#"\b(?:spelled|spelt|spelling|spell\s+\p{L}+)\b"#).isEmpty else { return text }
        var protected = matches(#""[^"]*"|“[^”]*”|‘[^’]*’|(?<![\p{L}])'[^'\r\n]+'|(?:https?://|www\.)\S+|[\w.+-]+@[\w.-]+"#).map(\.range)
        for phrase in Set(phrases) where !phrase.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let escaped = NSRegularExpression.escapedPattern(for: phrase)
            protected += matches(#"(?<![\p{L}\p{M}\p{N}_])"# + escaped + #"(?![\p{L}\p{M}\p{N}_])"#).map(\.range)
        }
        let abbreviations = rules.abbreviations.map(NSRegularExpression.escapedPattern).joined(separator: "|")
        let abbreviation = try! NSRegularExpression(pattern: #"\b(?:"# + abbreviations + #")\.\s*$"#, options: [.caseInsensitive])
        let sentenceEnd = try! NSRegularExpression(pattern: #"[.!?]\s+$"#)
        let result = NSMutableString(string: text)
        for word in matches(#"[\p{L}\p{M}\p{N}_]+"#).reversed() {
            let original = source.substring(with: word.range)
            guard !protected.contains(where: { NSIntersectionRange($0, word.range).length > 0 }),
                  let us = rules.pairs[original.lowercased()], original != original.uppercased() else { continue }
            var replacement = us
            if original != original.lowercased() {
                guard original == original.prefix(1).uppercased() + original.dropFirst().lowercased() else { continue }
                let before = source.substring(to: word.range.location)
                let range = NSRange(location: 0, length: (before as NSString).length)
                guard abbreviation.firstMatch(in: before, range: range) == nil,
                      before.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || before.hasSuffix("\n") || sentenceEnd.firstMatch(in: before, range: range) != nil else { continue }
                replacement = us.prefix(1).uppercased() + us.dropFirst()
            }
            result.replaceCharacters(in: word.range, with: replacement)
        }
        return result as String
    }
}
