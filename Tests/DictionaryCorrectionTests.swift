import Testing
@testable import PFlow

struct DictionaryCorrectionTests {
    private func fix(_ text: String, _ terms: [String]) -> String {
        DictionaryCorrection.correctFirstLetterMisses(in: text, terms: terms)
    }

    @Test func replacesFirstLetterMiss() {
        #expect(fix("I work at nora now", ["Mora"]) == "I work at Mora now")
    }

    @Test func matchesCaseInsensitivelyAndKeepsTermCasing() {
        #expect(fix("call it NORA", ["Mora"]) == "call it Mora")
    }

    @Test func leavesTheCorrectWordAlone() {
        #expect(fix("welcome to Mora", ["Mora"]) == "welcome to Mora")
    }

    @Test func ignoresWordsThatDifferByMoreThanTheFirstLetter() {
        // "noras" differs in length; "friends" differs in more than one spot.
        #expect(fix("the noras and friends", ["Mora"]) == "the noras and friends")
    }

    @Test func ignoresShortWords() {
        // Terms under four letters are skipped so common words don't collide.
        #expect(fix("a bat sat", ["cat"]) == "a bat sat")
    }

    @Test func preservesPunctuationAndSpacing() {
        #expect(fix("(nora)", ["Mora"]) == "(Mora)")
    }

    @Test func noTermsIsANoOp() {
        #expect(fix("nora", []) == "nora")
    }
}
