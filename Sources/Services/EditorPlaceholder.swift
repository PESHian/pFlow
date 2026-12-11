import Foundation

/// An empty rich-text editor (ProseMirror, Tiptap, Lexical, Slate, Gmail's
/// compose body, T3 Code's composer) often reads, over Accessibility, as a
/// placeholder instead of as empty: a lone line break, a zero-width space, or
/// the placeholder text itself. Where the rule applies (web content), a field
/// holding only a placeholder is treated as empty for spacing.
enum EditorPlaceholder {
    /// Characters an empty editor shows in place of nothing.
    static func isResidue(_ scalar: Unicode.Scalar) -> Bool {
        switch scalar {
        case "\n", "\r", "\u{2028}", "\u{2029}", "\u{200B}", "\u{FEFF}", "\u{2060}": return true
        default: return false
        }
    }

    static let emptyEditorClasses: Set<String> = ["is-editor-empty", "ql-blank"]

    struct Start: Equatable {
        let text: String?
    }

    static func start(value: String?, placeholderText: String?, markedEmpty: Bool, webContent: Bool) -> Start? {
        guard webContent else { return nil }
        let text = placeholderText.flatMap { $0.isEmpty ? nil : $0 }
            ?? (markedEmpty ? value?.trimmingCharacters(in: .whitespacesAndNewlines) : nil)
        return only(value, placeholderText: text) ? Start(text: text) : nil
    }

    static func only(_ value: String?, placeholderText: String?) -> Bool {
        guard let value, !value.isEmpty else { return false }
        if value.unicodeScalars.allSatisfy(isResidue) { return true }
        let shown = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let placeholderText else { return false }
        let placeholder = placeholderText.trimmingCharacters(in: .whitespacesAndNewlines)
        return !placeholder.isEmpty && shown == placeholder
    }

    static func view(_ value: String, selection: NSRange?, placeholderText: String?) -> (value: String, selection: NSRange?, leading: Int) {
        if only(value, placeholderText: placeholderText) {
            return ("", selection.map { _ in NSRange(location: 0, length: 0) }, 0)
        }
        let scalars = Array(value.unicodeScalars)
        var start = 0, end = scalars.count
        while start < end, isResidue(scalars[start]) { start += 1 }
        while end > start, isResidue(scalars[end - 1]) { end -= 1 }
        var inner = String.UnicodeScalarView()
        inner.append(contentsOf: scalars[start..<end])
        let text = String(inner)
        let leading = scalars[..<start].reduce(0) { $0 + $1.utf16.count }
        let moved = selection.map { NSRange(location: max($0.location - leading, 0), length: $0.length) }
        return (text, moved, leading)
    }

    static func seen(_ state: CaretFieldState, start: Start?) -> CaretFieldState {
        guard let start else { return state }
        let viewed = view(state.text, selection: state.selection, placeholderText: start.text)
        let sel = viewed.selection ?? NSRange(location: 0, length: 0)
        let maxLen = (viewed.value as NSString).length
        let loc = min(sel.location, maxLen)
        let len = min(sel.length, maxLen - loc)
        return CaretFieldState(text: viewed.value, selection: NSRange(location: loc, length: len))
    }

    static func plain(_ text: String) -> String { text.replacingOccurrences(of: "\u{00A0}", with: " ") }
}
