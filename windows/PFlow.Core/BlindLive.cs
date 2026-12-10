namespace PFlow.Core;

/// Cursor steps are safe only for these single-code-unit live characters.
public static class BlindLive
{
    public const int Cap = 1200;
    public static bool Offered(bool standIn, bool enabled) => standIn && enabled;
    public static bool CanLand(bool uncertain, bool personActed, bool focused) => !uncertain && !personActed && focused;
    public readonly record struct KeyStroke(ushort Key, bool Up = false);
    public static KeyStroke[] SelectKeys(int count)
    {
        if (count is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(count));
        var keys = new List<KeyStroke> { new(0x10) };
        for (int i = 0; i < count; i++) { keys.Add(new(0x25)); keys.Add(new(0x25, true)); }
        keys.Add(new(0x10, true));
        return [.. keys];
    }
    public static bool Allowed(string text) => text.Length <= Cap && text.All(c =>
        !char.IsSurrogate(c) && (char.IsLetterOrDigit(c) || " .,?!':;-".Contains(c)));

    public readonly record struct Replacement(int SelectCount, string PasteText);
    public static Replacement Plan(string typed, string final)
    {
        int common = 0;
        while (common < typed.Length && common < final.Length && typed[common] == final[common]) common++;
        if (common == typed.Length && common > 0) common = Math.Max(0, common - 32);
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
