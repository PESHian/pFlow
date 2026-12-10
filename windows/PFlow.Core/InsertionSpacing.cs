using System.Globalization;
using System.Text;

namespace PFlow.Core;

// MIT Mac InsertionSpacing port. Destination padding never changes History or words.
public static class InsertionSpacing
{
    public readonly record struct Padding(string Before, string After)
    {
        public string Apply(string text) => Before + text + After;
    }
    public static Padding AtCaret(string text, string value, int start, int length)
    {
        var none = new Padding("", "");
        if (text.Length == 0 || length != 0 || start < 0 || start > value.Length) return none;
        int[] boundaries = StringInfo.ParseCombiningCharacters(value);
        int index = start == value.Length ? boundaries.Length : Array.BinarySearch(boundaries, start);
        if (index < 0) return none;
        string? left = index > 0 ? value[boundaries[index - 1]..start] : null;
        string? right = start < value.Length ? StringInfo.GetNextTextElement(value, start) : null;
        if (left != null && right != null && IsWord(left) && IsWord(right)) return none;
        int[] incoming = StringInfo.ParseCombiningCharacters(text);
        string first = StringInfo.GetNextTextElement(text), last = text[incoming[^1]..];
        return new(left != null && NeedsGap(left, first) ? " " : "", right != null && NeedsGap(last, right) ? " " : "");
    }
    /// The text to write (padded against the text around the caret), its rich form padded the same way, and what
    /// the field must read afterwards. W3: in a field that began as an empty editor's placeholder (`emptyEditor`),
    /// the text around the caret is what pFlow sees (EditorPlaceholder.Seen): no space goes next to a placeholder,
    /// and the words are then all of the field.
    public static (string Text, string? Rtf, string Expected) Prepare(FieldState destination, string text, string? rtf, EditorPlaceholder.Start? emptyEditor)
    {
        var seen = EditorPlaceholder.Seen(destination, emptyEditor);
        var padding = AtCaret(text, seen.Text, seen.Start, seen.Length);
        text = padding.Apply(text);
        return (text, rtf == null ? null : RichText.Pad(rtf, padding.Before, padding.After), seen.Inserted(text));
    }

    public static Padding ForUnreadable(string text, BeforeCaret before)
    {
        if (text.Length == 0) return new("", "");
        string first = StringInfo.GetNextTextElement(text);
        string lead = before == BeforeCaret.NeedsGap && NeedsGap("a", first) ? " " : "";
        string trail = EndsSentence(text) ? " " : "";
        return new(lead, trail);
    }

    public static bool EndsSentence(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        int i = text.Length - 1;
        if (text[i] is '\n' or '\r' || char.IsWhiteSpace(text[i])) return false;
        while (i >= 0 && "\"'\u201D\u2019\u00BB".Contains(text[i], StringComparison.Ordinal)) i--;
        return i >= 0 && text[i] is '.' or '!' or '?';
    }

    public static bool LeftNeedsGap(string value, int start)
    {
        if (value.Length == 0 || start <= 0 || start > value.Length) return false;
        int[] boundaries = StringInfo.ParseCombiningCharacters(value);
        int index = start == value.Length ? boundaries.Length : Array.BinarySearch(boundaries, start);
        if (index <= 0) return false;
        string left = value[boundaries[index - 1]..start];
        return NeedsGap(left, "a");
    }

    public static (string Text, string? Rtf) PrepareForDelivery(
        string text, string? rtf, FieldState? readable, EditorPlaceholder.Start? emptyEditor,
        CaretSpacing spacing, long window)
    {
        var (paddedText, paddedRtf, markMismatched) = PrepareForDelivery(text, rtf, readable, emptyEditor, spacing.State, spacing.ReadsMismatched(window));
        if (markMismatched) spacing.MarkReadsMismatched(window);
        return (paddedText, paddedRtf);
    }

    public static (string Text, string? Rtf, bool MarkWindowMismatched) PrepareForDelivery(
        string text, string? rtf, FieldState? readable, EditorPlaceholder.Start? emptyEditor,
        BeforeCaret before, bool windowMarkedMismatched = false)
    {
        if (text.Length == 0) return (text, rtf, false);
        FieldState? seen = readable != null ? EditorPlaceholder.Seen(readable, emptyEditor) : null;
        bool hasNonEmptyRead = seen != null && seen.Text.Length > 0 && !seen.Text.All(EditorPlaceholder.IsResidue);
        bool factKnown = before != BeforeCaret.Unknown;
        bool markMismatched = false;

        // A read is usable only when non-empty after placeholder filtering and this window is not marked.
        bool usable = hasNonEmptyRead && !windowMarkedMismatched;
        if (factKnown && hasNonEmptyRead) {
            bool factNeedsGap = before == BeforeCaret.NeedsGap;
            bool readNeedsGap = LeftNeedsGap(seen!.Text, seen.Start);
            if (factNeedsGap != readNeedsGap) {
                markMismatched = true;
                usable = false;
            }
        }

        Padding fromRead = usable ? AtCaret(text, seen!.Text, seen.Start, seen.Length) : new("", "");
        string lead;
        if (factKnown) {
            string first = StringInfo.GetNextTextElement(text);
            lead = before == BeforeCaret.NeedsGap && NeedsGap("a", first) ? " " : "";
        } else {
            lead = usable ? fromRead.Before : "";
        }
        string trail = usable ? fromRead.After : (EndsSentence(text) ? " " : "");
        var padding = new Padding(lead, trail);
        return (padding.Apply(text), rtf == null ? null : RichText.Pad(rtf, padding.Before, padding.After), markMismatched);
    }
    static bool IsWord(string value) => value.EnumerateRunes().Any(Rune.IsLetterOrDigit);
    /// Chinese and Japanese are written without spaces between words.
    public static bool UsesUnspacedScript(string value) => value.EnumerateRunes().Any(r => r.Value is >= 0x2E80 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF);
    static bool NeedsGap(string left, string right) => !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right)
        && !"([{‘“_-/'\\@#".Contains(left, StringComparison.Ordinal) && !".,;:!?%)]}’”_-/'\\@#".Contains(right, StringComparison.Ordinal)
        && !UsesUnspacedScript(left) && !UsesUnspacedScript(right);
}
