import Foundation
import Testing
@testable import PFlow

struct SpeechLocaleTests {
    private let english = ["en-AU", "en-GB", "en-US", "es-ES"].map { Locale(identifier: $0) }

    @Test func exactExtensionWinsBeforeBaseRegionAndOtherLanguagesNeverMatch() {
        let extended = Locale(identifier: "en_US@rg=eszzzz")
        #expect(SpeechLocale.bestMatch(for: extended, in: english + [extended])?.identifier(.bcp47) == extended.identifier(.bcp47))
        #expect(SpeechLocale.bestMatch(for: Locale(identifier: "fr-CA"), in: english) == nil)
        #expect(SpeechLocale.bestMatch(for: Locale(identifier: "en-GB"), in: [Locale(identifier: "en-US"), Locale(identifier: "en-GB")])?.identifier(.bcp47) == "en-GB")
    }

}

extension SpeechLocaleTests {
    @Test func localeSelectionMatrix() {
        let candidates = ["de-DE", "en-GB", "en-US"].map { Locale(identifier: $0) }
        let requests: [(String, String?)] = [("en-US", "en-US"), ("en_US@rg=dezzzz", "en-US"),
            ("en-NZ", "en-GB"), ("it-IT", nil)]
        for (request, expected) in requests {
            for order in [candidates, Array(candidates.reversed()), [candidates[2], candidates[0], candidates[1]]] {
                let chosen = SpeechLocale.bestMatch(for: Locale(identifier: request), in: order)
                #expect(chosen?.identifier(.bcp47) == expected)
            }
        }
        #expect(SpeechLocale.bestMatch(for: .current, in: []) == nil)
    }
}
