using System.Text.RegularExpressions;

namespace PFlow.Core;

public sealed record TemplateCommand(DictationTemplate Template, string Text)
{
    // Port of the Mac's explicit prefix command. A report mentioned inside a narration never switches templates.
    public static TemplateCommand? Parse(string source, IEnumerable<DictationTemplate> templates)
    {
        var catalog = templates.ToList();
        if (Regex.IsMatch(source, @"^\s*(?:template|templar|templet)(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return ParseTemplate(source, catalog);
        var matches = new List<(DictationTemplate Template, int End, bool Exact)>();
        foreach (var template in catalog) foreach (var alias in new[] { template.Name }.Concat(template.VoiceTriggers ?? []).Distinct(StringComparer.OrdinalIgnoreCase)) {
            string phrase = string.Join(@"[\s\-\u2011\u2013\u2014]+", Regex.Split(alias.Trim(), @"[\s\-\u2011\u2013\u2014]+").Select(Regex.Escape));
            if (phrase.Length == 0) continue;
            string pattern = @"^\s*(?:(?:okay|ok|please)[,.:]?\s+)?(?:(?:write|format)\s+(?:this\s+)?(?:as\s+)?|use\s+|this\s+is\s+)(?:(?:a|an|the)\s+)?" + phrase + @"(?![\p{L}\p{N}_])(?:\s+template\b)?";
            var match = Regex.Match(source, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success) matches.Add((template, match.Length, alias == template.Name));
        }
        if (matches.Count == 0) return null;
        int end = matches.Max(x => x.End); var best = matches.Where(x => x.End == end).ToList();
        if (best.Any(x => x.Exact)) best = best.Where(x => x.Exact).ToList();
        if (best.Select(x => x.Template.Id).Distinct().Count() != 1) return null;
        string text = source[end..].Trim();
        if (text.Length > 0 && ".,:;!?…\u2014\u2013-".Contains(text[0])) {
            string rest = text[1..].TrimStart();
            bool number = rest.Length > 0 && (char.IsDigit(rest[0]) || rest.Length > 1 && ".,".Contains(rest[0]) && char.IsDigit(rest[1]));
            if (!(number && ".,\u2013-".Contains(text[0]))) text = text[1..].TrimStart();
        }
        return new(best[0].Template, text);
    }
    static string[] Words(string value) => Regex.Matches(value.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value).ToArray();
    static bool Same(string a, string b) {
        string Stem(string w) => w.Length > 3 && w.EndsWith("s", StringComparison.Ordinal) ? w[..^1] : w;
        return a == b || Stem(a) == Stem(b) || a == b + "es" || b == a + "es";
    }
    static bool Covers(List<string> said, string[] name) => said.Count > 0 && name.Length > 0 && name.All(n => said.Any(w => Same(w, n))) && said.All(w => name.Any(n => Same(w, n)));
    static bool Starts(List<string> said, string[] name) => said.Count <= name.Length && said.Select((w, i) => Same(w, name[i])).All(x => x);
    static bool Runs(List<string> said, string[] name) => said.Count > 0 && said.Count <= name.Length && Enumerable.Range(0, name.Length - said.Count + 1).Any(i => Starts(said, name[i..]));

    static TemplateCommand? ParseTemplate(string source, List<DictationTemplate> templates)
    {
        int start = Regex.Match(source, @"^\s*(?:template|templar|templet)(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Length;
        // The explicit Template command uses names only; legacy openings still accept voice triggers.
        var names = templates.Select(t => new[] { t.Name }.Concat(t.Name.Equals("General notes", StringComparison.OrdinalIgnoreCase) ? new[] { "notes" } : Array.Empty<string>()).Select(Words).ToArray()).ToArray();
        var vocab = names.Select(ns => {
            var words = new List<string>();
            foreach (string w in ns.SelectMany(n => n)) if (!words.Any(k => Same(w, k))) words.Add(w);
            return words;
        }).ToArray();
        var matched = vocab.Select(v => new bool[v.Count]).ToArray();
        var said = new List<string>(); var namedOnce = new HashSet<int>();
        int end = start, previous = start;
        foreach (Match m in Regex.Matches(source[start..], @"[\p{L}\p{N}]+")) {
            int at = start + m.Index;
            string gap = source[previous..at];
            if (previous != start && !gap.All(c => char.IsWhiteSpace(c) && c != '\r' && c != '\n' || "-\u2011'\u2019".Contains(c))) break;
            if (char.IsDigit(m.Value[0]) && gap.Any(c => "-+\u2013\u2212.,".Contains(c))) break;
            previous = at + m.Length;
            string word = m.Value.ToLowerInvariant();
            foreach (int i in Enumerable.Range(0, templates.Count)) if (names[i].Any(n => Covers(said, n) || said.Count > 0 && Runs(said, n) && Same(said[^1], n[^1]))) namedOnce.Add(i);
            var next = new List<string>(said) { word };
            bool adds = false;
            for (int i = 0; i < templates.Count; i++) {
                bool candidate = namedOnce.Count == 0 ? next.All(w => vocab[i].Any(k => Same(w, k)))
                    : names[i].Any(n => Starts(next, n) || namedOnce.Contains(i) && Runs(next, n));
                if (!candidate) continue;
                for (int j = 0; j < vocab[i].Count; j++) if (!matched[i][j] && Same(word, vocab[i][j])) { matched[i][j] = true; adds = true; }
            }
            if (adds) { said.Add(word); end = previous; }
            else if (said.Count > 0 || !new[] { "a", "an", "the", "my", "our" }.Contains(word)) break;
        }
        if (said.Count == 0) return null;
        var ranked = templates.Select((t, i) => new {
            Template = t, Score = vocab[i].Count(k => said.Any(w => Same(w, k))),
            Exact = names[i].Any(n => Covers(said, n)) ? 1 : 0,
            Unsaid = Words(t.Name).Count(k => !said.Any(w => Same(w, k)))
        }).Where(x => x.Score > 0).OrderByDescending(x => x.Score).ThenByDescending(x => x.Exact).ThenBy(x => x.Unsaid).ToList();
        if (ranked.Count == 0) return null;
        var best = ranked[0];
        if (ranked.Where(x => x.Score == best.Score && x.Exact == best.Exact && x.Unsaid == best.Unsaid).Select(x => x.Template.Id).Distinct().Count() != 1) return null;
        string body = source[end..].Trim();
        if (body.Length > 0 && ".,:;!?…\u2014\u2013-".Contains(body[0])) {
            string rest = body[1..]; string magnitude = rest.TrimStart();
            bool decimalNumber = ".,".Contains(body[0]) && rest.Length > 0 && char.IsDigit(rest[0]);
            bool signedNumber = "-\u2013\u2212".Contains(body[0]) && magnitude.Length > 0 && (char.IsDigit(magnitude[0]) || magnitude.Length > 1 && ".,".Contains(magnitude[0]) && char.IsDigit(magnitude[1]));
            if (!decimalNumber && !signedNumber) body = rest.Trim();
        }
        string firstWord = body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (body.Length > 0 && char.IsLower(body[0]) && !firstWord.Any(char.IsUpper)) body = char.ToUpperInvariant(body[0]) + body[1..];
        return new(best.Template, body);
    }

}
