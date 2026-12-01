using System.Reflection;
using System.Text.Json;
using PFlow.Windows;

if (args.Contains("--fake-worker")) {
    using var input = new BinaryReader(Console.OpenStandardInput());
    foreach (var words in new[] { "", "Set up Wix authentication." }) {
        int n = input.ReadInt32(); input.ReadBytes(n * 4);
        Console.WriteLine(JsonSerializer.Serialize(new { status = "result", text = words, recognitionMs = 1 }));
        Console.Out.Flush();
    }
    // Stay alive until the test disposes the private helper.
    input.ReadInt32(); return;
}
ProcessStartInfo StartSelf() {
    var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    start.ArgumentList.Add("--fake-worker"); return start;
}
using (var process = Process.Start(StartSelf())!)
using (var worker = (ParakeetWorker)Activator.CreateInstance(typeof(ParakeetWorker), BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { process, new List<FileStream>() }, null)!) {
    var first = await worker.Transcribe(new float[160], default);
    if (first.Text != "" || worker.Exited) throw new Exception("empty take must keep a healthy helper");
    var second = await worker.Transcribe(new float[160], default);
    if (second.Text != "Set up Wix authentication." || worker.Exited) throw new Exception("next take must still use Parakeet");
    Console.WriteLine("PASS empty result then normal result on same helper");
}
var model = new LocalTextModel(Path.Combine(Path.GetTempPath(), "pflow-fictional-absent-model"));
var watch = Stopwatch.StartNew();
var choices = await model.DictionaryChoices("I lit several wicks on a candle.", [new(0, 14, "wicks", "Wix", ["wicks"], "candle")], Path.GetTempPath(), default);
if (choices.Count != 0 || watch.ElapsedMilliseconds > 250 || !PFlow.Windows.Diagnostics.Recorder.Names.Contains("dictionary.fallback") || model.Hashes != 0)
    throw new Exception("cold meaning check must immediately log fallback without accessing the model");
Console.WriteLine("PASS cold meaning check skips model and logs fallback promptly");
using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
try { await model.DictionaryChoices("fictional", [], Path.GetTempPath(), cancelled.Token); throw new Exception("ignored cancellation"); } catch (OperationCanceledException) { }

namespace PFlow.Windows {
    // OS-only scheduling is outside these pipe and allocation policy checks.
    static class FileSize { internal static string Describe(long bytes) => bytes.ToString(); }
    static class Native { internal static int[] CoreClasses() => []; internal static int EngineThreads(int[] cores) => 2; }
    static class SpeechWorker { internal static int LogicalProcessors => 2; }
    static class Diagnostics { internal static RecorderStub Recorder = new(); }
    sealed class RecorderStub { internal HashSet<string> Names = []; internal void Event(string name, params DiagField[] fields) => Names.Add(name); }
}
