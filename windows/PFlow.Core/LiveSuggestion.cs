namespace PFlow.Core;

/// An addition immediately after the caret is outside pFlow's span. Keep the
/// original suffix in the ownership view, so dismissing a suggestion on select
/// does not change that span. No range after the caret is ever selected or written.
public static class LiveSuggestion
{
    public static string View(string value, TextSpan? caret, string? expected, TextSpan expectedCaret)
    {
        if (expected == null || caret is not { Length: 0 } at || at.Start < expectedCaret.Start || at.Start < 0 || at.Start > value.Length
            || expectedCaret.Start < 0 || expectedCaret.Start > expected.Length) return value;
        string suffix = expected[expectedCaret.Start..];
        string tail = value[at.Start..];
        if (tail.Length <= suffix.Length || !tail.EndsWith(suffix, StringComparison.Ordinal)) return value;
        return value[..at.Start] + suffix;
    }
}
