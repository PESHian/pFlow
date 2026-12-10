import Testing
@testable import PFlow

struct FillerRemovalTests {
    private func strip(_ text: String) -> String { FillerRemoval.strip(text) }

    /// A unit after a number is never a filler: dropping it silently changes the number (hunt H1).
    @Test func keepsUnitsAfterNumbers() {
        #expect(strip("the bolt is 10 mm long") == "the bolt is 10 mm long")
        #expect(strip("um the bolt is 10 mm long") == "The bolt is 10 mm long")
        #expect(strip("set it to 2.5 mm, um, then 40 hm and 5 um") == "Set it to 2.5 mm, then 40 hm and 5 um")
        #expect(strip("mm that's 10mm") == "That's 10mm")
        #expect(strip("hmm, mm, okay") == "Okay", "real fillers still go")
    }

    /// Only a real sentence start is capitalized: not inside a web address or a number, not after
    /// an abbreviation (hunt H8).
    @Test func capitalizesOnlyRealSentenceStarts() {
        #expect(strip("um, go to pesh.tech, i.e. the site") == "Go to pesh.tech, i.e. the site")
        #expect(strip("uh it costs 3.50 now. um see Dr. smith e.g. today! uh ok") == "It costs 3.50 now. See Dr. smith e.g. today! Ok")
        #expect(strip("um no. we can't") == "No. We can't", "\"No.\" ends a sentence (review M2)")
    }

    @Test func onlyRemovedTokensTriggerSpacingAndNamesStayIntact() {
        #expect(strip("  human\t_summary  ") == "  human\t_summary  ")
        #expect(strip("um, human summary. uh, then 5\tmm.") == "Human summary. Then 5\tmm.")
        #expect(strip("hmm, um, ready? uh, yes!") == "Ready? Yes!")
    }

}

extension FillerRemovalTests {
    @Test func hesitationBoundariesAndEmptyResult() {
        let cases = [("uh, send um the file", "Send the file"),
                     ("umm hmm uh", ""), ("human summer humming", "human summer humming"),
                     ("UM, I use HTTP", "I use HTTP"), ("ready. uh send it", "Ready. Send it")]
        for (speech, edited) in cases { #expect(FillerRemoval.strip(speech) == edited) }
    }
}
