namespace PFlow.LiveTests;

internal static class DocsMatch
{
    internal static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n');

    internal static string TrimSingleTerminator(string text)
    {
        if (text.EndsWith("\r\n", StringComparison.Ordinal)) return text[..^2];
        if (text.EndsWith('\n') || text.EndsWith('\r')) return text[..^1];
        return text;
    }

    internal static bool Exact(string actual, string expected, bool allowSingleSentenceSpace = false)
    {
        string a = NormalizeLineEndings(actual);
        string e = NormalizeLineEndings(expected);
        if (a == e) return true;
        return allowSingleSentenceSpace && a == e + " ";
    }
}
