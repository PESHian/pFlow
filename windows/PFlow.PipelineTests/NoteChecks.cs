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
        foreach (var row in cases.EnumerateArray()) {
            string raw = row.GetProperty("raw").GetString()!, expected = row.GetProperty("text").GetString()!;
            var prefs = new Preferences {
                DictionaryTerms = row.TryGetProperty("dictionary", out var terms) ? terms.Deserialize<List<string>>()! : [],
                DictionaryReplacements = row.TryGetProperty("replacements", out var repl) ? repl.Deserialize<List<DictionaryEntry>>(options)! : []
            };
            if (ListenerNotes.Filter(raw, prefs) != expected) throw new Exception("note case " + row);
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
        store.Preferences.DictionaryTerms = ["[WIP]"];
        var mixed = new Whisper { Final = _ => Task.FromResult("Keep [WIP] [noise] (when ready) today.") };
        var prepared = await new DictationPipeline(store, mixed, new LocalTextModel())
            .Prepare("audio.wav", 3, root, (_, _) => {}, default);
        if (prepared.Text != "Keep [WIP] (when ready) today.") throw new Exception("notes before shaping");
        Console.WriteLine($"listener notes: {cases.GetArrayLength()} shared, 4 empty results PASS");
    }
}
