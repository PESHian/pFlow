using System.Text.RegularExpressions;

namespace PFlow.Core;

public static class ListenerNotes
{
    const string Square = @"\[[^\[\]()\r\n]+\]";
    const string Round = @"\([^()\[\]\r\n]+\)";
    static readonly Regex OnlyNotes = new(@"\A(?:(?:" + Square + "|" + Round + @")\s*)+\z", RegexOptions.NonBacktracking);
    static readonly Regex Inline = new(@"[ \t]*(" + Square + @")[ \t]*", RegexOptions.NonBacktracking);

    internal static bool Only(string text) => OnlyNotes.IsMatch(text);

    public static string Filter(string raw, Preferences preferences)
    {
        string text = raw.Trim();
        if (!text.Contains('[')) return Only(text) ? "" : text;
        bool Protected(string token)
        {
            bool Has(string value) => value.Contains(token, StringComparison.OrdinalIgnoreCase);
            return preferences.DictionaryTerms.Any(Has) ||
                preferences.DictionaryReplacements.Any(entry => Has(entry.Heard) || Has(entry.Replacement));
        }

        bool kept = false;
        int lastRemovedEnd = -1;
        string filtered = Inline.Replace(text, match => {
            string token = match.Groups[1].Value;
            if (Protected(token)) { kept = true; return match.Value; }
            int end = match.Index + match.Length;
            bool adjacent = lastRemovedEnd == match.Index;
            lastRemovedEnd = end;
            if (adjacent || match.Index == 0 || end == text.Length || char.IsWhiteSpace(text[match.Index-1])
                || char.IsWhiteSpace(text[end]) || ",.;:!?".Contains(text[end])) return "";
            return " ";
        });
        return !kept && Only(text) ? "" : filtered.Trim();
    }
}
