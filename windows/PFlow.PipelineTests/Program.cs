global using PFlow.Core;
global using System.Diagnostics;
using PFlow.Windows;

var root = Path.Combine(Path.GetTempPath(), "pflow-pipeline-" + Guid.NewGuid());
try {
    foreach (bool primary in new[] { true, false }) {
        var store = new StateStore(Path.Combine(root, primary.ToString()));
        store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
        store.Preferences.UseLocalAI = true; store.Preferences.Templates.Clear();
        store.Preferences.DictionaryReplacements = [new() { Heard = "wicks", Replacement = "Wix" }, new() { Heard = "Senten", Replacement = "Sinton" }];
        var whisper = new Whisper { FinishedEngine = primary ? "Parakeet v3" : "Whisper small" };
        var model = new LocalTextModel();
        var pipeline = new DictationPipeline(store, whisper, model);
        int pieces = 0;
        var result = await pipeline.Prepare("fictional.wav", 3, root, (_, _) => {}, default,
            _ => { pieces++; return Task.FromResult<string?>("stale live text"); });
        string expected = primary ? "Candle wicks. Wix login. Sinton." : "Candle Wix. Wix login. Sinton.";
        if (result.Text != expected || whisper.Calls != 1 || pieces != 0 || model.Calls != (primary ? 0 : 1))
            throw new Exception($"Pipeline routing failed: primary={primary}, text={result.Text}, calls={model.Calls}");
    }
    Console.WriteLine("pipeline: Parakeet and actual-fallback routing PASS");
} finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

namespace PFlow.Windows {
    // Only external workers and rendering are faked. Prepare, Shape, SpeechListeners
    // and DictionarySpelling above are the exact production implementations.
    internal sealed partial class DictationPipeline(StateStore store, Whisper whisper, LocalTextModel textModel) { }
    internal sealed class Whisper {
        internal string FinishedEngine { get; set; } = "";
        internal int Calls;
        internal string SelectedEngine() => SpeechListeners.Parakeet;
        internal Task<string> Transcribe(string audio, string language, IEnumerable<string> terms, CancellationToken cancel) {
            Calls++; return Task.FromResult("Candle wicks. WIX login. Senten.");
        }
    }
    internal sealed class LocalTextModel {
        internal bool FilesPresent => true;
        internal int Calls;
        internal Task<IReadOnlyDictionary<int, string>> DictionaryChoices(string source, IReadOnlyList<DictionarySpelling.Candidate> candidates, string folder, CancellationToken cancel) {
            Calls++; return Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>());
        }
        internal Task<(string Text, string Rtf)?> Report(string text, DictationTemplate template, string folder, CancellationToken cancel) => throw new Exception("No report expected");
    }
    internal static class RichText { internal static (string Text, string Rtf) Render(string text, DictationTemplate template) => throw new Exception("No rendering expected"); }
    internal static class InsertionLog { internal static void Record(string line) {} }
}
