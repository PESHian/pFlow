using System.IO;
using System.Text.Json;
using PFlow.Core;
using PFlow.Windows;

internal static partial class Program
{
    static async Task<int> Windows043(string mode, string assets, string root, string audio)
    {
        Directory.CreateDirectory(root);
        var model = new LocalTextModel(root, assets);
        var speech = new ListenerStore(root, Path.Combine(assets, "models"));
        var pack = ListenerPack.Parakeet;
        if (mode == "download") {
            if (!model.FilesPresent) await model.Download(new Progress<double>(), default);
            await model.Prewarm();
            if (await speech.Import(pack, default) == null)
                await speech.Download(pack, new Progress<long>(p => File.WriteAllText(Path.Combine(root, "parakeet-progress.txt"), ((double)p / pack.Bytes).ToString(System.Globalization.CultureInfo.InvariantCulture))), default);
            if (await speech.Import(ListenerPack.Small, default) == null)
                await speech.Download(ListenerPack.Small, null, default);
            if (!await speech.Valid(pack, speech.Folder(pack), default)) throw new Exception("Parakeet verification failed");
            Console.WriteLine("PASS pinned Qwen and Parakeet downloads verified"); return 0;
        }
        var smallFolder = await speech.Import(ListenerPack.Small, default) ?? throw new Exception("Provide the Small fixture first");
        var outputs = new Dictionary<string, object>();
        foreach (string listener in new[] { SpeechListeners.Base, SpeechListeners.Parakeet, SpeechListeners.Whisper }) {
            await using var whisper = new Whisper(root, assets) { SelectedEngine = () => listener, SmallDirectory = smallFolder, ParakeetDirectory = speech.Present(pack) ? speech.Folder(pack) : null };
            string raw = await whisper.Transcribe(audio, "en", [], default);
            if (listener == SpeechListeners.Base && (whisper.FinishedEngine != "Whisper Base" || Path.GetFileName(whisper.ModelPath) != LiveSpeechModel.FileName)) throw new Exception("Base did not finish");
            if (string.IsNullOrWhiteSpace(raw)) throw new Exception("Empty fictional recognition");
            if (listener == SpeechListeners.Parakeet && !whisper.FinishedEngine.StartsWith("Parakeet")) throw new Exception("Parakeet fell back in its own proof");
            string finished = USSpelling.Finish(raw, "en", []);
            outputs[listener] = new { raw, finished, engine = whisper.FinishedEngine };
        }
        string temporary = Path.Combine(root, "restart-" + Guid.NewGuid());
        Directory.CreateDirectory(temporary);
        try {
            string small = Path.Combine(temporary, SpeechModels.Small.FileName);
            File.Copy(Path.Combine(smallFolder,SpeechModels.Small.FileName),small);
            await using var restarting = new Whisper(root,assets) { SmallDirectory = temporary };
            await restarting.LoadChoice(default);
            restarting.TakeStarted();
            restarting.ResetWorker();
            using (var output = File.OpenWrite(small)) output.WriteByte(0);
            File.SetLastWriteTimeUtc(small, DateTime.UtcNow.AddMinutes(-5));
            var recovered = await restarting.Transcribe(audio,"en",[],default);
            if (string.IsNullOrWhiteSpace(recovered) || restarting.FinishedEngine != "Whisper Base" || !restarting.SmallFailed)
                throw new Exception("Small restart did not finish on Base");
            restarting.TakeEnded();
        } finally { Directory.Delete(temporary,true); }
        var report = await model.Report("The fictional meeting is at the gray center. We will organize the license records tomorrow.", DictationTemplate.GeneralNotes(), root, default);
        if (report == null || !report.Value.Text.Contains("gray center", StringComparison.Ordinal)) throw new Exception("General notes did not keep the fictional facts");
        outputs["report"] = new { completed = true, text = report.Value.Text };
        File.WriteAllText(Path.Combine(root, "043-engine-results.json"), JsonSerializer.Serialize(outputs, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS actual Parakeet, Whisper and General notes report"); return 0;
    }
}
