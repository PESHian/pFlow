using PFlow.Core;

static class DictionarySpellingChecks
{
    static void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL dictionary " + name); Console.WriteLine("PASS dictionary " + name); }
    public static async Task Run()
    {
        var log = new List<string>(); int parakeetCalls = 0;
        DictionaryEntry[] parakeetRules = [new() { Heard = "wicks", Replacement = "Wix" }, new() { Heard = "Senten", Replacement = "Sinton" }];
        var kept = await DictionarySpelling.Resolve("Candle wicks. WIX login. Senten.", parakeetRules,
            (_, _, _) => { parakeetCalls++; throw new Exception("Parakeet must not ask"); }, parakeet: true, log: log.Add);
        Check(kept == "Candle wicks. Wix login. Sinton." && parakeetCalls == 0, "Parakeet trusts words, fixes case and invented names without model");
        Check(log.Any(x => x == "dictionary counts: matched=3 case=1 swaps=2") && log.Any(x => x.EndsWith("Parakeet: 1")), "Parakeet counts only log");
        Check(!log.Any(x => x.Contains("Candle") || x.Contains("WIX") || x.Contains("Senten")), "no take words logged");
        foreach (string heard in new[] { "wick", "wicks" }) {
            DictionaryEntry[] rules = [new() { Heard = heard, Replacement = "Wix" }];
            Check(TextProcessing.Replace("Set up WIX authentication. set up wix authentication.", rules) == "Set up Wix authentication. set up Wix authentication.", heard + " case");
            Check(TextProcessing.Replace("éWIX WIXland _WIX WIX_", rules) == "éWIX WIXland _WIX WIX_", "boundaries");
            int calls = 0;
            var judged = await DictionarySpelling.Resolve($"The {heard} site needs a login page. I lit several {heard} on a candle.", rules,
                (source, candidates, token) => {
                    calls++; Check(candidates.Count == 2 && candidates[0].Id == 0 && candidates[1].Id == 1, "occurrence IDs");
                    return Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string> { [1] = heard });
                });
            Check(judged == $"The Wix site needs a login page. I lit several {heard} on a candle." && calls == 1, heard + " meaning");
            Check(await DictionarySpelling.Resolve(heard, rules, null) == "Wix", "offline fallback");
            Check(await DictionarySpelling.Resolve(heard, rules, (_, _, _) => Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>())) == "Wix", "unsure fallback");
            Check(await DictionarySpelling.Resolve(heard, rules, (_, _, _) => Task.FromException<IReadOnlyDictionary<int, string>>(new IOException())) == "Wix", "error fallback");
            Check(await DictionarySpelling.Resolve(heard, rules, (_, _, _) => Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string> { [99] = heard })) == "Wix", "invalid ID fallback");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Check(await DictionarySpelling.Resolve(heard, rules, (_, _, _) => new TaskCompletionSource<IReadOnlyDictionary<int, string>>().Task,
                limit: TimeSpan.FromMilliseconds(25)) == "Wix", "timeout fallback");
            Check(watch.Elapsed < TimeSpan.FromSeconds(1), "hard deadline");
            var reverse = await DictionarySpelling.Resolve("I lit several Wix on a candle.", rules, (_, candidates, _) => {
                Check(candidates.Count == 1 && candidates[0].Forms.Contains("wicks"), "reverse forms");
                return Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string> { [0] = "wicks" });
            });
            Check(reverse == "I lit several wicks on a candle.", heard + " reverse candle");
            Check(await DictionarySpelling.Resolve("I lit several Wix on a candle.", rules, null) == "I lit several Wix on a candle.", "reverse offline");
            Check(await DictionarySpelling.Resolve("Set up Wix authentication.", rules, (_, _, _) => Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>())) == "Set up Wix authentication.", "reverse name stays");
            Check(await DictionarySpelling.Resolve("Wix", rules, (_, _, _) => Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string> { [0] = "invented phrase" })) == "Wix", "model cannot invent words");
            int unmatchedCalls = 0;
            foreach (string source in new[] { "No match" }) {
                await DictionarySpelling.Resolve(source, rules, (_, _, _) => { unmatchedCalls++; return Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>()); });
            }
            Check(unmatchedCalls == 0, "no model for no match");
        }
        DictionaryEntry[] us = [new() { Heard = "you ess", Replacement = "US" }];
        Check(TextProcessing.Replace("Tell us about it. you ess", us) == "Tell us about it. US", "ordinary case guard");
        int inventedCalls = 0;
        Check(await DictionarySpelling.Resolve("Senten", [new() { Heard = "Senten", Replacement = "Sinton" }],
            (_, _, _) => { inventedCalls++; return Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>()); }) == "Sinton" && inventedCalls == 0, "invented word no model");
        Check(DictionarySpelling.IsOrdinary("wicks") && DictionarySpelling.IsOrdinary("us") && !DictionarySpelling.IsOrdinary("Senten"), "word resource");
        var hints = new Preferences { DictionaryTerms = ["Pesh"], DictionaryReplacements = [new() { Heard = "wicks", Replacement = "Wix" }, new() { Heard = "wick", Replacement = "Wix" }] };
        Check(hints.RecognitionTerms.SequenceEqual(new[] { "Pesh", "Wix" }), "recognition hints include deduped Write names");
        Check(TextProcessing.RecognitionPrompt(hints.RecognitionTerms) == "Pesh, Wix", "Whisper prompt includes Write name");
        string longTake = string.Concat(Enumerable.Repeat("Other fictional words. ", 150)) + "I lit several Wix on a candle.";
        Check((await DictionarySpelling.Resolve(longTake, [new() { Heard = "wick", Replacement = "Wix" }], (_, candidates, _) => {
            Check(candidates[0].Context.Contains("several Wix on a candle") && candidates[0].Context.Length < 400, "long take local context");
            return Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string> { [0] = "wicks" });
        })).EndsWith("several wicks on a candle."), "long take meaning");
        using var canceled = new CancellationTokenSource();
        var pending = DictionarySpelling.Resolve("wicks", [new() { Heard = "wicks", Replacement = "Wix" }],
            (_, _, _) => new TaskCompletionSource<IReadOnlyDictionary<int, string>>().Task, canceled.Token);
        canceled.Cancel();
        try { await pending; Check(false, "take cancellation"); } catch (OperationCanceledException) { Check(true, "take cancellation"); }
    }
}
