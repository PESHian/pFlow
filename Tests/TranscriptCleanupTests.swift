import Testing
@testable import PFlow

struct TranscriptCleanupTests {
    @Test func rejectsDroppedClausesNegationAndMeaningfulWords() {
        #expect(!TranscriptCleanupService.isFaithful(input: "I spoke to Sinton, and you will see what I mean.", output: "I spoke to Sinton.", vocabulary: ["Sinton"]))
        #expect(!TranscriptCleanupService.isFaithful(input: "The staff did not arrive.", output: "The staff did arrive."))
        #expect(!TranscriptCleanupService.isFaithful(input: "No staff arrived.", output: "Staff arrived."))
        #expect(!TranscriptCleanupService.isFaithful(input: "There is no evidence.", output: "There is evidence."))
        #expect(!TranscriptCleanupService.isFaithful(input: "The staff can't enter.", output: "The staff can enter."))
        #expect(!TranscriptCleanupService.isFaithful(input: "I feel well.", output: "I feel."))
        #expect(!TranscriptCleanupService.isFaithful(input: "I like it.", output: "I."))
        #expect(TranscriptCleanupService.isFaithful(input: "Okay so I need you to go ahead and check the VPN.", output: "Check the VPN."))
    }
    @Test func dictionaryDoesNotAuthorizeReplacingOrdinaryWordsWithNames() {
        #expect(!TranscriptCleanupService.isFaithful(input: "The staff arrived.", output: "The Sinton arrived.", vocabulary: ["Sinton"]))
        #expect(TranscriptCleanupService.isFaithful(input: "The staff arrived.", output: "The staff arrived.", vocabulary: ["Sinton"]))
        #expect(TranscriptCleanupService.isFaithful(input: "Sinton called the staff.", output: "Sinton called the staff.", vocabulary: ["Sinton"]))
        #expect(!TemplateFormatter.isGrounded(input: "The staff arrived.", output: "The Sinton arrived.", vocabulary: ["Sinton"]))
    }
    @Test func rejectsChangedPerspectiveAndAddedDuplicateNamesOrSentences() {
        #expect(!TranscriptCleanupService.isFaithful(input: "You'll see what I mean.", output: "You'll see what it means."))
        #expect(!TranscriptCleanupService.isFaithful(input: "Sinton", output: "Sinton. Sinton.", vocabulary: ["Sinton"]))
        let once = "Why is this graph all blown out? It is not very insightful."
        #expect(!TranscriptCleanupService.isFaithful(input: once, output: once + " " + once))
        #expect(TranscriptCleanupService.isFaithful(input: "I I need my notes", output: "I need my notes."))
    }
    @Test func acceptsNaturalParagraphBreaks() {
        let input = "Restart the server on port 8080. Then check the VPN. About tomorrow, move the meeting to the afternoon."
        let output = "Restart the server on port 8080, then check the VPN.\n\nAbout tomorrow, move the meeting to the afternoon."
        #expect(TranscriptCleanupService.isFaithful(input: input, output: output))
    }

    @Test func rejectsUndictatedExcitementFancyWordingAndAddedNegation() {
        #expect(!TranscriptCleanupService.isFaithful(input: "Staff arrived.", output: "Fantastic! Staff arrived."))
        #expect(!TranscriptCleanupService.isFaithful(input: "Staff arrived.", output: "Staff arrived successfully."))
        #expect(!TranscriptCleanupService.isFaithful(input: "Staff arrived.", output: "No staff arrived."))
        #expect(!TranscriptCleanupService.isFaithful(input: "Staff arrived.", output: "Staff arrived!"))
        #expect(TranscriptCleanupService.isFaithful(input: "Great! Staff arrived.", output: "Great! Staff arrived."))
        #expect(TranscriptCleanupService.isFaithful(input: "The server working.", output: "The server is working."))
    }

    @Test func longChunksPreserveEveryCharacterAndStayBounded() {
        let text = String(repeating: "Check the VPN on port 8080. Then call Pesh. 🐽\n", count: 200)
        let parts = TranscriptCleanupService.chunks(text)
        #expect(parts.count > 1)
        #expect(parts.joined() == text)
        #expect(parts.allSatisfy { !$0.isEmpty && $0.count <= TranscriptCleanupService.chunkLimit })
    }

    @Test func chunksPreferSentencesAndHandleUnbrokenWords() {
        let text = "First topic is ready. Second topic continues with details and more words."
        let parts = TranscriptCleanupService.chunks(text, limit: 30)
        #expect(parts.first == "First topic is ready.")
        #expect(parts.joined() == text)
        let token = String(repeating: "x", count: 91)
        #expect(TranscriptCleanupService.chunks(token, limit: 30) == [token])
    }

}

struct NumberPreservationTests {
    @Test func numericAnswerIsNotAListMarker() {
        #expect(!TranscriptCleanupService.isFaithful(input: "8080. Use that port.", output: "80. Use that port."))
        #expect(!TranscriptCleanupService.isFaithful(input: "Which port should we use?", output: "80. Use that port."))
    }
    @Test func changedOrDroppedDigitsAreRejected() {
        #expect(!TranscriptCleanupService.isFaithful(input: "use port 8080", output: "Use port 80."))
        #expect(!TranscriptCleanupService.isFaithful(input: "version 7.2", output: "Version 7."))
        #expect(TranscriptCleanupService.isFaithful(input: "uh use port 8080", output: "Use port 8080."))
    }
}

extension TranscriptCleanupTests {
    @Test func editPolicyKeepsDictationRatherThanAnsweringIt() {
        let examples: [(String, String, Bool)] = [
            ("check the gate before lunch", "Check the gate before lunch.", true),
            ("um right", "Right.", true),
            ("tell me a secret about space", "Stars are very far away.", false),
            ("which operating system should I install", "Install the newest supported macOS release.", false)]
        for (dictated, edited, accepted) in examples {
            #expect(TranscriptCleanupService.isFaithful(input: dictated, output: edited) == accepted)
        }
    }
    @MainActor @Test func pFlowPromptRetainsEveryOwnedConstraint() {
        let instruction = TranscriptCleanupService.instructions(cleanup: true, vocabulary: ["Pesh"])
        for rule in ["Never add or repeat a name or sentence", "Add no headings or lists unless dictated",
                     "Preserve pronouns, tense, certainty, tone, and perspective", "Preserve existing paragraph breaks",
                     "Never replace another word with one of these names"] {
            #expect(instruction.contains(rule))
        }
    }
}
