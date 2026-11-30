import Foundation
import Testing
@testable import PFlow

struct ExactReplacementTests {
    @Test func parakeetKeepsOrdinaryWordsButFixesCaseAndInventedNames() {
        let text = "Candle wicks. WIX login. Senten."
        let rules: [DictionaryReplacement] = [.init(heard: "wicks", replacement: "Wix"), .init(heard: "Senten", replacement: "Sinton")]
        let kept = DictionaryCorrection.parakeetChoices(in: text, rules: rules)
        #expect(DictionaryCorrection.applyReplacements(in: text, rules: rules, choices: kept) == "Candle wicks. Wix login. Sinton.")
        #expect(DictionaryCorrection.applyReplacements(in: text, rules: rules) == "Candle Wix. Wix login. Sinton.")
    }

    @Test func writeCaseWinsWithoutChangingOrdinaryWords() {
        for heard in ["wick", "wicks"] {
            let rules = [DictionaryReplacement(heard: heard, replacement: "Wix")]
            #expect(DictionaryCorrection.applyReplacements(in: "Set up WIX authentication. set up wix authentication.", rules: rules)
                == "Set up Wix authentication. set up Wix authentication.")
            #expect(DictionaryCorrection.applyReplacements(in: "éWIX WIXland _WIX WIX_", rules: rules) == "éWIX WIXland _WIX WIX_")
        }
        let us = [DictionaryReplacement(heard: "you ess", replacement: "US")]
        #expect(DictionaryCorrection.applyReplacements(in: "Tell us about it. you ess", rules: us) == "Tell us about it. US")
        #expect(DictionaryCorrection.isOrdinary("wicks"))
        #expect(DictionaryCorrection.isOrdinary("us"))
        #expect(!DictionaryCorrection.isOrdinary("Senten"))
    }

    @Test func ordinaryOccurrencesCanBeKeptWithoutAffectingOtherOccurrencesOrStyles() {
        let text = "The wicks site needs a login page. I lit several wicks on a candle."
        let rules = [DictionaryReplacement(heard: "wicks", replacement: "Wix")]
        let candidates = DictionaryCorrection.candidates(in: text, rules: rules)
        #expect(candidates.map(\.id) == [0, 1])
        let expected = "The Wix site needs a login page. I lit several wicks on a candle."
        #expect(DictionaryCorrection.applyReplacements(in: text, rules: rules, choices: [1: "wicks"]) == expected)
        let key = NSAttributedString.Key("fixture.heading")
        let styled = NSAttributedString(string: text, attributes: [key: true])
        let corrected = DictionaryCorrection.applyReplacements(in: styled, rules: rules, choices: [1: "wicks"])
        #expect(corrected.string == expected)
        #expect(corrected.attribute(key, at: 0, effectiveRange: nil) as? Bool == true)
        #expect(DictionaryCorrection.candidates(in: "Senten no match", rules: [.init(heard: "Senten", replacement: "Sinton")]).isEmpty)
        #expect(DictionaryCorrection.candidates(in: "No match", rules: rules).isEmpty)
        #expect(DictionaryCorrection.applyReplacements(in: "wicks", rules: rules) == "Wix")
    }

    @Test @MainActor func fakeJudgmentOnlyRunsForOrdinaryMatchesAndFallsBack() async {
        let rules = [DictionaryReplacement(heard: "wicks", replacement: "Wix")]
        var calls = 0
        let keeps = await DictionaryCorrection.choices(in: "The wicks site. Candle wicks.", rules: rules) { _, candidates in
            calls += 1
            #expect(candidates.map(\.id) == [0, 1])
            return [1: "wicks"]
        }
        #expect(keeps == [1: "wicks"] && calls == 1)
        for text in ["No match"] {
            let skipped = await DictionaryCorrection.choices(in: text, rules: rules) { _, _ in calls += 1; return [:] }
            #expect(skipped.isEmpty)
        }
        let invented = await DictionaryCorrection.choices(in: "Senten", rules: [.init(heard: "Senten", replacement: "Sinton")]) { _, _ in
            calls += 1; return [:]
        }
        #expect(invented.isEmpty && calls == 1)
        let invalid = await DictionaryCorrection.choices(in: "wicks", rules: rules) { _, _ in [99: "wicks"] }
        #expect(invalid.isEmpty)
        let unsure = await DictionaryCorrection.choices(in: "wicks", rules: rules) { _, _ in [:] }
        #expect(unsure.isEmpty)
        let start = ContinuousClock.now
        let timedOut = await DictionaryCorrection.choices(in: "wicks", rules: rules, limit: .milliseconds(20)) { _, _ in
            // Ignore cancellation long enough to prove insertion doesn't await the loser.
            await withCheckedContinuation { continuation in
                Task { try? await Task.sleep(for: .milliseconds(300)); continuation.resume() }
            }
            return [0: "wicks"]
        }
        #expect(timedOut.isEmpty)
        #expect(ContinuousClock.now - start < .milliseconds(250))
        #expect(DictionaryCorrection.applyReplacements(in: "wicks", rules: rules, choices: timedOut) == "Wix")
    }

    @Test @MainActor func reverseMeaningUsesOnlyListedOrdinaryForms() async {
        for heard in ["wick", "wicks"] {
            let rules = [DictionaryReplacement(heard: heard, replacement: "Wix")]
            let text = "I lit several Wix on a candle."
            let choices = await DictionaryCorrection.choices(in: text, rules: rules) { _, candidates in
                #expect(candidates.count == 1)
                #expect(candidates[0].forms.contains("wicks"))
                return [0: "wicks"]
            }
            #expect(DictionaryCorrection.applyReplacements(in: text, rules: rules, choices: choices) == "I lit several wicks on a candle.")
            #expect(DictionaryCorrection.applyReplacements(in: text, rules: rules) == text)
            let name = "Set up Wix authentication."
            let uncertain = await DictionaryCorrection.choices(in: name, rules: rules) { _, _ in [:] }
            #expect(DictionaryCorrection.applyReplacements(in: name, rules: rules, choices: uncertain) == name)
            let invalid = await DictionaryCorrection.choices(in: "Wix", rules: rules) { _, _ in [0: "invented phrase"] }
            #expect(invalid.isEmpty)
        }
    }

    @Test @MainActor func longTakesStillCheckTheMatchedWordsInContext() async {
        let text = String(repeating: "Other fictional words. ", count: 150) + "I lit several Wix on a candle."
        let choices = await DictionaryCorrection.choices(in: text, rules: [.init(heard: "wick", replacement: "Wix")]) { _, candidates in
            #expect(candidates[0].context.contains("several Wix on a candle"))
            #expect(candidates[0].context.count < 400)
            return [0: "wicks"]
        }
        #expect(choices == [0: "wicks"])
    }

    @Test @MainActor func whisperHintsIncludeWriteNamesOnce() throws {
        let suite = "pflow.dictionary.fixture." + UUID().uuidString
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = VocabularyStore(defaults: defaults)
        store.add("Pesh")
        store.addReplacement(heard: "wick", replacement: "Wix")
        store.addReplacement(heard: "wicks", replacement: "Wix")
        #expect(store.recognitionTerms == ["Pesh", "Wix"])
        #expect(VocabularyStore.whisperPrompt(store.recognitionTerms) == "Pesh, Wix")
        #expect(VocabularyStore(defaults: defaults).recognitionTerms == ["Pesh", "Wix"])
    }

    @Test func correctsRequestedNamesAndPhrasesWithoutTouchingOtherWords() {
        let rules = [DictionaryReplacement(heard: "Senten", replacement: "Sinton"),
                     DictionaryReplacement(heard: "sent in", replacement: "Sinton")]
        #expect(DictionaryCorrection.applyReplacements(in: "SENTEN said sent  in. Sentences and Sentenland stay.", rules: rules)
            == "Sinton said Sinton. Sentences and Sentenland stay.")
    }

    @Test func longestPhraseWinsAndReplacementTextDoesNotCascade() {
        let rules = [DictionaryReplacement(heard: "sent", replacement: "mailed"),
                     DictionaryReplacement(heard: "sent in", replacement: "Sinton"),
                     DictionaryReplacement(heard: "Sinton", replacement: "Other")]
        #expect(DictionaryCorrection.applyReplacements(in: "sent in, then sent.", rules: rules) == "Sinton, then mailed.")
    }

    @Test func treatsRegexAndReplacementCharactersLiterallyAndRespectsUnicode() {
        let rules = [DictionaryReplacement(heard: "C++", replacement: "$1\\SDK"),
                     DictionaryReplacement(heard: "Senten", replacement: "Sinton")]
        #expect(DictionaryCorrection.applyReplacements(in: "C++ and éSenten and Senten's.", rules: rules)
            == "$1\\SDK and éSenten and Sinton's.")
        #expect(DictionaryCorrection.applyReplacements(in: "keep me", rules: [.init(heard: " ", replacement: "oops")]) == "keep me")
    }

    @Test func explicitSourceIsProtectedFromAutomaticFirstLetterCorrection() {
        #expect(DictionaryCorrection.correctFirstLetterMisses(in: "nora and genten", terms: ["Mora", "Senten"], excluding: ["nora"])
            == "nora and Senten")
    }
}
