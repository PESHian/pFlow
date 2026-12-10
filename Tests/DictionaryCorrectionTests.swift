import Testing
@testable import PFlow

struct DictionaryCorrectionTests {

}

extension DictionaryCorrectionTests {
    @Test func initialSoundRepairRequiresSameSuffixAndLongEnoughWord() {
        let cases: [(String, [String], String)] = [
            ("(zeshtech), ZESHTECH", ["Peshtech"], "(Peshtech), Peshtech"),
            ("peshtech stays", ["Peshtech"], "peshtech stays"),
            ("zeshtechs xeshteck", ["Peshtech"], "zeshtechs xeshteck"),
            ("cat bat", ["bat"], "cat bat"), ("zeshtech", [], "zeshtech")]
        for (speech, dictionary, expected) in cases {
            #expect(DictionaryCorrection.correctFirstLetterMisses(in: speech, terms: dictionary) == expected)
        }
    }
}
