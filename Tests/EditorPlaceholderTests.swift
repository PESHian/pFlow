import Foundation
import Testing
@testable import PFlow

struct EditorPlaceholderTests {
    @Test func thePlaceholderRuleAppliesOnlyInWebContent() {
        #expect(EditorPlaceholder.start(value: "\n", placeholderText: nil, markedEmpty: false, webContent: true) != nil)
        #expect(EditorPlaceholder.start(value: "Reply", placeholderText: "Reply", markedEmpty: false, webContent: true) != nil)
        #expect(EditorPlaceholder.start(value: "Write a message\n", placeholderText: nil, markedEmpty: true, webContent: true) != nil)
        #expect(EditorPlaceholder.start(value: "\n", placeholderText: nil, markedEmpty: false, webContent: false) == nil,
                "a native line break is the person's")
        #expect(EditorPlaceholder.start(value: "Search", placeholderText: "Search", markedEmpty: false, webContent: false) == nil,
                "native text equal to the placeholder is typed text")
        #expect(EditorPlaceholder.start(value: "Dear Sam,", placeholderText: nil, markedEmpty: false, webContent: true) == nil)
    }

    @Test func viewStripsResidueAndAdjustsSelection() {
        let empty = EditorPlaceholder.view("Write a message", selection: NSRange(location: 15, length: 0), placeholderText: "Write a message")
        #expect(empty.value.isEmpty && empty.selection == NSRange(location: 0, length: 0) && empty.leading == 0)

        let residue = EditorPlaceholder.view("\u{200B}\nHello\n", selection: NSRange(location: 7, length: 0), placeholderText: nil)
        #expect(residue.value == "Hello")
        #expect(residue.leading == 2)
        #expect(residue.selection == NSRange(location: 5, length: 0))
    }

    @Test func seenTurnsPlaceholderFieldIntoEmptyStateForSpacing() {
        let raw = CaretFieldState(text: "Write a message", selection: NSRange(location: 15, length: 0))
        let start = EditorPlaceholder.Start(text: "Write a message")
        let seen = EditorPlaceholder.seen(raw, start: start)
        #expect(seen.text.isEmpty && seen.selection == NSRange(location: 0, length: 0))
    }

    @Test func residueClassificationCoversInvisibleCharactersAndLineBreaks() {
        for scalar in ["\n", "\r", "\u{2028}", "\u{2029}", "\u{200B}", "\u{FEFF}", "\u{2060}"].compactMap(\.unicodeScalars.first) {
            #expect(EditorPlaceholder.isResidue(scalar))
        }
        #expect(!EditorPlaceholder.isResidue(" "))
        #expect(!EditorPlaceholder.isResidue("a"))
    }
}
