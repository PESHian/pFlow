import Foundation

enum FillerRemoval {
    static let words = ["uhhh", "uhh", "uhm", "umm", "mmm", "hmm", "ehh", "uh", "um", "hm", "mm", "mh"]
    static let abbreviations: Set<String> = ["mr", "mrs", "ms", "dr", "prof", "st", "jr", "sr", "vs", "approx", "fig"]

    static func strip(_ text: String) -> String {
        let source = text as NSString
        guard let tokens = try? NSRegularExpression(pattern: #"\b\p{L}+\b,?"#) else { return text }
        let fillers = Set(words)
        let removals = tokens.matches(in: text, range: NSRange(location: 0, length: source.length)).filter { match in
            let raw = source.substring(with: match.range).lowercased()
            let word = raw.hasSuffix(",") ? String(raw.dropLast()) : raw
            guard fillers.contains(word) else { return false }
            let preceding = source.substring(to: match.range.location)
            if let last = preceding.last {
                if last.asciiValue.map({ (48...57).contains($0) }) == true { return false }
                if (last == " " || last == "\t"), preceding.dropLast().last?.asciiValue.map({ (48...57).contains($0) }) == true { return false }
            }
            return true
        }
        if removals.isEmpty { return text }
        let result = NSMutableString(string: text)
        for match in removals.reversed() { result.deleteCharacters(in: match.range) }
        let repairs: [(String, String)] = [
            (#"[ \t]{2,}"#, " "), (#",\s*,"#, ","),
            (#"\s+([,.!?;:])"#, "$1"), (#"([,.!?;:])\1+"#, "$1"), (#"^[\s,]+"#, "")
        ]
        let spaced = repairs.reduce(result as String) { value, repair in
            value.replacingOccurrences(of: repair.0, with: repair.1, options: .regularExpression)
        }.trimmingCharacters(in: .whitespacesAndNewlines)
        return sentenceCase(spaced)
    }

    private static func sentenceCase(_ text: String) -> String {
        var answer = ""
        var token = ""
        var startsSentence = true
        let characters = Array(text)
        for (offset, character) in characters.enumerated() {
            let replacement = startsSentence && character.isLetter ? String(character).uppercased() : String(character)
            answer += replacement
            if character.isLetter {
                startsSentence = false
            } else if ".!?".contains(character) {
                let nextIsSpace = offset + 1 < characters.count && characters[offset + 1].isWhitespace
                let title = character == "." && (token.contains(".") || abbreviations.contains(token.lowercased()))
                startsSentence = nextIsSpace && !title
            } else if !character.isWhitespace { startsSentence = false }
            if character.isWhitespace { token = "" } else { token += String(character) }
        }
        return answer
    }
}
