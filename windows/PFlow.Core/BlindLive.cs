namespace PFlow.Core;

/// Cursor steps are safe only for these single-code-unit live characters.
public static class BlindLive
{
    public const int Cap = 1200;
    public static bool Allowed(string text) => text.Length <= Cap && text.All(c =>
        !char.IsSurrogate(c) && (char.IsLetterOrDigit(c) || " .,?!':;-".Contains(c)));

    public readonly record struct Replacement(int SelectCount, string PasteText);
    public static Replacement Plan(string typed, string final)
    {
        int common = 0;
        while (common < typed.Length && common < final.Length && typed[common] == final[common]) common++;
        if (common == typed.Length) return new(0, final[common..]);
        while (common > 0 && !char.IsWhiteSpace(typed[common - 1])) common--;
        return new(typed.Length - common, final[common..]);
    }
    public static bool Matches(string copied, string expected) => Fold(copied) == Fold(expected);
    static string Fold(string text) => text.Replace('\u00a0', ' ').Replace('‘', '\'').Replace('’', '\'')
        .Replace('“', '"').Replace('”', '"').ToUpperInvariant();
}

/// A record of keys sent, rather than text read back from the destination.
public interface IBlindLiveTextField : ILiveTextField
{
    string TypedText { get; }
    bool Uncertain { get; }
}
