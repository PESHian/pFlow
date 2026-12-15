using System.Text.Json;
using PFlow.Windows;

internal static class NoteChecks
{
    public static async Task Run(string root)
    {
        using var table = JsonDocument.Parse(File.ReadAllText(SharedData.PathOf("listener-notes.json")));
        var store = new StateStore(Path.Combine(root,"notes"));
        store.Preferences.Cleanup = false;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var cases = table.RootElement.GetProperty("cases");
        var tone = Enumerable.Range(0, 16000).Select(i => (short)(6000 * Math.Sin(i * Math.PI / 40))).ToArray();
        string Draft(LiveSession session, string reply)
        {
            session.Append(tone);
            var request = session.Next() ?? throw new Exception("missing live request");
            return session.Complete(request, [new(0, 500, reply, 0)])!.Text;
        }
        foreach (var row in cases.EnumerateArray()) {
            string raw = row.GetProperty("raw").GetString()!, expected = row.GetProperty("text").GetString()!;
            var prefs = new Preferences {
                DictionaryTerms = row.TryGetProperty("dictionary", out var terms) ? terms.Deserialize<List<string>>()! : [],
                DictionaryReplacements = row.TryGetProperty("replacements", out var repl) ? repl.Deserialize<List<DictionaryEntry>>(options)! : []
            };
            if (ListenerNotes.Filter(raw, prefs) != expected) throw new Exception("note case " + row);
            if (Draft(new LiveSession(1, preferences: prefs), raw) != expected) throw new Exception("live note case " + row);
        }
        foreach (bool fallback in new[] { false, true })
        foreach (string label in new[] { "[BLANK_AUDIO]", "(guns firing)" }) {
            var worker = new Whisper { SelectedEngine = () => fallback ? SpeechListeners.Parakeet : SpeechListeners.Base };
            worker.Final = token => SpeechListeners.Finish(fallback, true,
                () => worker.Finals.Parakeet(null, 100, () => Task.FromResult<string?>(""), _ => {}, token),
                async () => (await worker.Finals.Whisper<int>(() =>
                    Task.FromResult((label,0)))).Text, _ => {}, token);
            var pipeline = new DictationPipeline(store, worker, new LocalTextModel());
            try {
                await pipeline.Run("audio.wav",3,new InsertionTarget(""),root,0,(_,_)=>{},default);
                throw new Exception("note reached delivery");
            } catch (RecognitionFailure failure) when (!failure.Retryable && !worker.Finals.AllFailed && store.History.Count == 0) { }
        }
        var live = new LiveSession(2);
        if (Draft(live, "[Music]") != "" || Draft(live, "Hello [BLANK_AUDIO] there") != "Hello there")
            throw new Exception("label reached draft");
        var failed = new Whisper { Final = _ => Task.FromException<string>(new IOException()) };
        var saved = await new DictationPipeline(store, failed, new LocalTextModel())
            .Run("audio.wav", 3, new InsertionTarget(""), root, 0, (_, _) => {}, default, live.Close());
        if (live.Text != "Hello there" || store.History.Single().Text != live.Text ||
            saved.Prompt is not { Card: DeliveryCard.CopyOnly, Text: "Hello there" })
            throw new Exception("live notes must not reach History or Copy");

        store.Preferences.DictionaryTerms = ["[WIP]"];
        var mixed = new Whisper { Final = _ => Task.FromResult("Keep [WIP] [noise] (when ready) today.") };
        var prepared = await new DictationPipeline(store, mixed, new LocalTextModel())
            .Prepare("audio.wav", 3, root, (_, _) => {}, default);
        if (prepared.Text != "Keep [WIP] (when ready) today.") throw new Exception("notes before shaping");
        Console.WriteLine($"listener notes: {cases.GetArrayLength()} shared, 4 empty results PASS");
    }
}
