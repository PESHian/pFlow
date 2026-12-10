namespace PFlow.LiveTests;

internal static class DocsMatch
{
    internal static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n');

    internal static bool Exact(string actual, string expected, bool allowSingleSentenceSpace = false)
    {
        string a = NormalizeLineEndings(actual);
        string e = NormalizeLineEndings(expected);
        if (a == e) return true;
        return allowSingleSentenceSpace && a == e + " ";
    }
}
