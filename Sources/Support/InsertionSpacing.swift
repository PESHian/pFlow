import ApplicationServices
import Foundation

/// What is known about the character immediately before the caret (no text stored).
enum BeforeCaret: String, Equatable {
    case unknown = "Unknown"
    case gap = "Gap"
    case noGapAfter = "NoGapAfter"
    case space = "Space"
    case lineBreak = "LineBreak"
}

enum SpacingReadKind: String, Equatable {
    case none = "none"
    case empty = "empty"
    case residueOnly = "residue-only"
    case usable = "usable"
}

enum SpacingFactMode: Equatable {
    case watched
    case unwatched
}

/// Snapshot of a readable field's value and caret selection for spacing only.
struct CaretFieldState: Equatable {
    let text: String
    let selection: NSRange
}

struct DeliverySpacing: Equatable {
    let text: String
    let formatted: NSAttributedString?
    let readKind: SpacingReadKind
    let readLength: Int
    let fact: BeforeCaret
    let factMode: SpacingFactMode

    /// Word-free log line matching Windows PFlow.Core.DeliverySpacing.LogSummary.
    func logSummary() -> String {
        let decided: String
        if factMode == .unwatched {
            decided = readKind == .usable ? "read" : (fact != .unknown ? "fact:\(fact.rawValue)" : "none")
        } else {
            decided = fact != .unknown ? "fact:\(fact.rawValue)" : (readKind == .usable ? "read" : "none")
        }
        return "spacing: read=\(readKind.rawValue) len=\(readLength) fact=\(fact.rawValue) decided=\(decided)"
    }
}

/// Identifies a top-level window for spacing resets without storing window titles or text.
enum SpacingWindowToken: Equatable {
    case none
    case id(Int)
    case ax(pid: pid_t, window: AXUIElement?)

    static func == (lhs: SpacingWindowToken, rhs: SpacingWindowToken) -> Bool {
        switch (lhs, rhs) {
        case (.none, .none): return true
        case (.id(let a), .id(let b)): return a == b
        case (.ax(let ap, let aw), .ax(let bp, let bw)):
            guard ap == bp else { return false }
            switch (aw, bw) {
            case (nil, nil): return true
            case (let a?, let b?): return CFEqual(a, b)
            default: return false
            }
        default: return false
        }
    }
}

/// Tracks the spacing kind immediately before the caret across keys, clicks, pastes, and window switches.
/// Mirrors Windows PFlow.Core.CaretSpacing exactly; no typed characters are ever stored.
final class CaretSpacing: @unchecked Sendable {
    private let lock = NSLock()
    private var lastWindow: SpacingWindowToken = .none
    private var current: BeforeCaret = .unknown

    var state: BeforeCaret { lock.withLock { current } }

    func onWindowChanged(_ window: SpacingWindowToken) {
        lock.withLock {
            if window == lastWindow && window != .none { return }
            lastWindow = window
            current = .unknown
        }
    }

    func onWindowChanged(_ id: Int) {
        onWindowChanged(.id(id))
    }

    func onClick() {
        lock.withLock { current = .unknown }
    }

    static func clickInOwnWindow(_ point: CGPoint, ownVisibleWindows: [CGRect]) -> Bool {
        ownVisibleWindows.contains { $0.contains(point) }
    }

    /// A dead key (<= 0), more than one character (> 1), control char, surrogate, or macOS
    /// Private Use Area function/arrow key (U+F700...U+F8FF) gives nil (Unknown).
    static func singleTypedChar(count: Int, chars: String) -> Character? {
        guard count == 1, chars.count == 1, let ch = chars.first else { return nil }
        for scalar in ch.unicodeScalars {
            if scalar.value <= 0x1F || scalar.value == 0x7F || (0x80...0x9F).contains(scalar.value) { return nil }
            if (0xF700...0xF8FF).contains(scalar.value) { return nil }
        }
        return ch
    }

    /// macOS modifier-only key codes (Shift, Control, Option, Command, Caps Lock, Fn).
    static func isModifierOnly(_ keyCode: Int64) -> Bool {
        (54...63).contains(keyCode) || keyCode == 0x3F
    }

    /// Backspace (51), Forward Delete (117), Escape (53), Arrows (123-126), Home/End/PageUp/Down.
    static func isNavigationOrEdit(_ keyCode: Int64) -> Bool {
        switch keyCode {
        case 51, 53, 115, 116, 117, 119, 121, 123, 124, 125, 126: return true
        default: return false
        }
    }

    /// Classifies one Mac key press into a spacing kind and drops the character immediately.
    func onKeyDown(keyCode: Int64, command: Bool, control: Bool, typedChar: Character?) {
        lock.withLock {
            if Self.isModifierOnly(keyCode) { return }
            if command || control { current = .unknown; return }
            if Self.isNavigationOrEdit(keyCode) { current = .unknown; return }
            if keyCode == 49 || keyCode == 48 { current = .space; return } // Space, Tab
            if keyCode == 36 || keyCode == 76 { current = .lineBreak; return } // Return, Enter
            if let ch = typedChar {
                for scalar in ch.unicodeScalars where scalar.value <= 0x1F || scalar.value == 0x7F || (0x80...0x9F).contains(scalar.value) || (0xF700...0xF8FF).contains(scalar.value) {
                    current = .unknown
                    return
                }
                current = InsertionSpacing.classifyBefore(ch)
                return
            }
            current = .unknown
        }
    }

    func onPasted(_ pastedText: String, window: SpacingWindowToken) {
        lock.withLock {
            lastWindow = window
            guard !pastedText.isEmpty else { return }
            current = InsertionSpacing.classifyLast(pastedText)
        }
    }

    func onPasted(_ pastedText: String, window id: Int) {
        onPasted(pastedText, window: .id(id))
    }
}

/// Adds only the separators needed at the destination; history and kept copies keep the original words.
enum InsertionSpacing {
    struct Padding: Equatable {
        let before: String
        let after: String
        func apply(_ text: String) -> String { before + text + after }
    }

    static func atCaret(_ text: String, value: String, selection: NSRange) -> Padding {
        let none = Padding(before: "", after: "")
        guard !text.isEmpty, selection.length == 0 else { return none }
        let length = (value as NSString).length
        guard selection.location >= 0, selection.location <= length,
              let range = Range(selection, in: value),
              range.lowerBound.samePosition(in: value.unicodeScalars) != nil else { return none }
        let left = value[..<range.lowerBound].last
        let right = value[range.upperBound...].first
        if left.map(isWord) == true && right.map(isWord) == true { return none }
        let prefix = (left != nil && text.first != nil && needsGap(left!, text.first!)) ? " " : ""
        let suffix = (right != nil && text.last != nil && needsGap(text.last!, right!)) ? " " : ""
        return Padding(before: prefix, after: suffix)
    }

    static func endsSentence(_ text: String) -> Bool {
        guard let last = text.last else { return false }
        if last == "\n" || last == "\r" || last.isWhitespace { return false }
        let closers: Set<Character> = ["\"", "'", "\u{201D}", "\u{2019}", "\u{00BB}"]
        var idx = text.endIndex
        while idx > text.startIndex {
            let prev = text.index(before: idx)
            if closers.contains(text[prev]) { idx = prev } else { break }
        }
        guard idx > text.startIndex else { return false }
        let ch = text[text.index(before: idx)]
        return ch == "." || ch == "!" || ch == "?"
    }

    static func classifyBefore(_ ch: Character) -> BeforeCaret {
        if ch == "\n" || ch == "\r" || ch == "\r\n" { return .lineBreak }
        if ch.isWhitespace { return .space }
        return needsGap(ch, "a") ? .gap : .noGapAfter
    }

    static func classifyLast(_ text: String) -> BeforeCaret {
        guard let last = text.last else { return .unknown }
        return classifyBefore(last)
    }

    static func prepareForDelivery(
        _ text: String,
        formatted: NSAttributedString? = nil,
        readable: CaretFieldState?,
        emptyEditor: EditorPlaceholder.Start?,
        before: BeforeCaret,
        factMode: SpacingFactMode = .watched
    ) -> DeliverySpacing {
        let seen = readable.map { EditorPlaceholder.seen($0, start: emptyEditor) }
        let readLength = readable.map { ($0.text as NSString).length } ?? 0
        let readKind = classifyRead(readable: readable, seen: seen)
        let matchingFormatted = formatted?.string == text ? formatted : nil
        guard !text.isEmpty else {
            return DeliverySpacing(text: text, formatted: matchingFormatted, readKind: readKind, readLength: readLength, fact: before, factMode: factMode)
        }

        let usable = readKind == .usable
        let fromRead = usable ? atCaret(text, value: seen!.text, selection: seen!.selection) : Padding(before: "", after: "")
        let useFact = factMode == .unwatched ? (!usable && before != .unknown) : (before != .unknown)
        let lead: String
        if useFact {
            lead = (before == .gap && text.first != nil && needsGap("a", text.first!)) ? " " : ""
        } else {
            lead = usable ? fromRead.before : ""
        }
        let trail = usable ? fromRead.after : (endsSentence(text) ? " " : "")
        let padding = Padding(before: lead, after: trail)
        let paddedText = padding.apply(text)
        let paddedFormatted: NSAttributedString?
        if let matchingFormatted {
            let styled = NSMutableAttributedString(string: padding.before)
            styled.append(matchingFormatted)
            styled.append(NSAttributedString(string: padding.after))
            paddedFormatted = styled
        } else {
            paddedFormatted = nil
        }
        return DeliverySpacing(text: paddedText, formatted: paddedFormatted, readKind: readKind, readLength: readLength, fact: before, factMode: factMode)
    }

    /// Backwards-compatible wrapper for direct caret-only spacing tests.
    static func prepare(_ text: String, formatted: NSAttributedString? = nil,
                        value: String?, selection: NSRange?) -> (text: String, formatted: NSAttributedString?) {
        let state: CaretFieldState? = (value != nil && selection != nil) ? CaretFieldState(text: value!, selection: selection!) : nil
        let result = prepareForDelivery(text, formatted: formatted, readable: state, emptyEditor: nil, before: .unknown, factMode: .watched)
        return (result.text, result.formatted)
    }

    private static func classifyRead(readable: CaretFieldState?, seen: CaretFieldState?) -> SpacingReadKind {
        guard let readable, let seen else { return .none }
        if seen.text.isEmpty {
            return !readable.text.isEmpty && readable.text.unicodeScalars.allSatisfy(EditorPlaceholder.isResidue)
                ? .residueOnly : .empty
        }
        return seen.text.unicodeScalars.allSatisfy(EditorPlaceholder.isResidue) ? .residueOnly : .usable
    }

    private static func isWord(_ character: Character) -> Bool {
        character.isLetter || character.isNumber
    }

    static func needsGap(_ left: Character, _ right: Character) -> Bool {
        guard !left.isWhitespace, !right.isWhitespace,
              !"([{‘“_-/'\\@#".contains(left),
              !".,;:!?%)]}’”_-/'\\@#".contains(right),
              !usesUnspacedScript(left), !usesUnspacedScript(right) else { return false }
        return true
    }

    static func usesUnspacedScript(_ character: Character) -> Bool {
        character.unicodeScalars.contains {
            (0x2E80...0x9FFF).contains($0.value) || (0xF900...0xFAFF).contains($0.value)
                || (0x20000...0x323AF).contains($0.value)
        }
    }
}
