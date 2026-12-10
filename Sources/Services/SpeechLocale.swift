import Foundation

// Rank supported tags by specificity; ties use the tag itself so an unordered
// platform collection cannot change the selected model between launches.
enum SpeechLocale {
    static func bestMatch<Candidates: Sequence>(for locale: Locale, in candidates: Candidates) -> Locale?
    where Candidates.Element == Locale {
        let requestedTag = locale.identifier(.bcp47)
        let requestedLanguage = locale.language.languageCode
        let requestedRegion = locale.language.region
        func rank(_ candidate: Locale) -> Int {
            if candidate.identifier(.bcp47) == requestedTag { return 0 }
            guard requestedLanguage != nil, candidate.language.languageCode == requestedLanguage else { return 3 }
            return requestedRegion != nil && candidate.language.region == requestedRegion ? 1 : 2
        }
        return candidates.filter { rank($0) < 3 }.min { left, right in
            let l = rank(left), r = rank(right)
            return l == r ? left.identifier(.bcp47) < right.identifier(.bcp47) : l < r
        }
    }
}
