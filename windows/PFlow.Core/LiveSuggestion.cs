namespace PFlow.Core;

/// An addition immediately after the caret is outside pFlow's span. Keep the
/// original suffix in the ownership view, so dismissing a suggestion on select
/// does not change that span. No range after the caret is ever selected or written.
public static class LiveSuggestion
{
    /// Where the view is anchored while pFlow's own words are selected: the caret pFlow left, read right before it
    /// selected them, when that caret is at or after the end of the selection (pFlow's own space can sit between
    /// them); otherwise the end of the selection. A suggestion sits at that caret, never at the end of the words.
    public static TextSpan SelectAnchor(TextSpan range, TextSpan? caretBefore) =>
        caretBefore is { Length: 0 } caret && caret.Start >= range.End ? caret : new TextSpan(range.End, 0);

    public static bool Settled(bool requireQuiet, string raw, string view) => !requireQuiet || raw == view;

    public static string View(string value, TextSpan? caret, string? expected, TextSpan expectedCaret)
    {
        if (expected == null || caret is not { Length: 0 } at || at.Start < 0 || at.Start > value.Length
            || expectedCaret.Start < 0 || expectedCaret.Start > expected.Length) return value;
        // A caret inside pFlow's own words, all still there as typed: what follows the caret is pFlow's, never a suggestion.
        if (at.Start < expectedCaret.Start && value.StartsWith(expected[..expectedCaret.Start], StringComparison.Ordinal)) return value;
        string suffix = expected[expectedCaret.Start..];
        string tail = value[at.Start..];
        if (tail.Length <= suffix.Length || !tail.EndsWith(suffix, StringComparison.Ordinal)) return value;
        return value[..at.Start] + suffix;
    }
}
