using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PFlow.Windows;

internal interface IFinalWorker : IDisposable
{
    Task<(string Text, SpeechMetrics Metrics)> Run(string audio, string language, string prompt, CancellationToken cancel, float[]? samples);
}

// The optional final worker never shares the live worker's queue. Calibration is canceled as soon
// as a take needs either engine; a take never waits for a benchmark or a GPU model load.
internal sealed class GpuFinal : IAsyncDisposable
{
    readonly Func<bool, CancellationToken, Task<IFinalWorker>> start;
    readonly Func<CancellationToken, Task<string>> identity;
    readonly float[] clip;
    readonly string cachePath, version;
    readonly Action<string> log;
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? checking;
    Task? preparation;
    volatile IFinalWorker? ready;
    readonly object state = new();
    int failureSessions;
    bool emptyResult;
    internal bool AnsweredEmpty => emptyResult;
    double cpuMs;
    volatile bool stopped, takeStarted;
    string? key;
    internal sealed record Verdict(string Key, bool Gpu, double CpuMs, double GpuMs, int FailureSessions = 0);
    internal GpuFinal(Func<bool, CancellationToken, Task<IFinalWorker>> start,
        Func<CancellationToken, Task<string>> identity, float[] clip, string cachePath, string version, Action<string> log)
    { this.start = start; this.identity = identity; this.clip = clip; this.cachePath = cachePath; this.version = version; this.log = log; }

    internal void Prepare()
    {
        lock (state) {
            if (preparation is { IsCompleted: false } || ready != null || stopped || takeStarted || lifetime.IsCancellationRequested) return;
            checking?.Dispose();
            checking = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            preparation = Check(checking.Token);
        }
    }
    internal void TakeStarted()
    {
        lock (state) {
            takeStarted = true;
            if (ready == null) checking?.Cancel();
        }
    }
    internal void TakeEnded()
    {
        lock (state) {
            takeStarted = false;
            _ = ResumeWhenIdle(preparation ?? Task.CompletedTask);
        }
    }
    async Task ResumeWhenIdle(Task pending)
    {
        await pending;
        Prepare();
    }
    void Save(Verdict verdict)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!); File.WriteAllText(cachePath, JsonSerializer.Serialize(verdict)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log("GPU choice could not be saved (" + e.GetType().Name + ")"); }
    }
    async Task Check(CancellationToken cancel)
    {
        IFinalWorker? gpu = null; string? checkFile = null;
        try {
            key = version + "|" + await identity(cancel);
            Verdict? cached = null;
            try { cached = JsonSerializer.Deserialize<Verdict>(File.ReadAllText(cachePath)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            if (cached?.Key == key) failureSessions = cached.FailureSessions;
            if (cached?.Key == key && (cached.Gpu || cached.FailureSessions != 1) && double.IsFinite(cached.CpuMs) && cached.CpuMs > 0) {
                log($"GPU self-check cached device={key} choice={(cached.Gpu ? "GPU" : "CPU")} cpuMs={cached.CpuMs:F0} gpuMs={cached.GpuMs:F0}");
                if (!cached.Gpu) return;
                cpuMs = cached.CpuMs;
                gpu = await start(true, cancel);
            } else {
                gpu = await start(true, cancel);
                checkFile = WriteCheckClip();
                using var cpu = await start(false, cancel);
                // Compile driver pipelines before either timed pass.
                await gpu.Run(checkFile, "en", "", cancel, null);
                await cpu.Run(checkFile, "en", "", cancel, null);
                // Both workers have loaded before either timed pass. Wall time includes pipe overhead.
                var watch = Stopwatch.StartNew();
                var baseline = await cpu.Run(checkFile, "en", "", cancel, null); cpuMs = watch.Elapsed.TotalMilliseconds;
                watch.Restart(); var candidate = await gpu.Run(checkFile, "en", "", cancel, null); double gpuMs = watch.Elapsed.TotalMilliseconds;
                bool wins = gpuMs < cpuMs && !string.IsNullOrWhiteSpace(baseline.Text) && candidate.Text.Trim() == baseline.Text.Trim();
                cancel.ThrowIfCancellationRequested();
                log($"GPU self-check device={key} choice={(wins ? "GPU" : "CPU")} cpuMs={cpuMs:F0} gpuMs={gpuMs:F0} sameText={candidate.Text.Trim() == baseline.Text.Trim()}");
                Save(new(key, wins, cpuMs, gpuMs, failureSessions));
                if (!wins) return;
            }
            lock (state) { cancel.ThrowIfCancellationRequested(); ready = gpu; gpu = null; }
        } catch (Exception) when (cancel.IsCancellationRequested) { log("GPU self-check stopped; CPU stays ready"); }
        catch (Exception e) { Disable("load or device check", e); }
        finally {
            gpu?.Dispose();
            if (checkFile != null) try { File.Delete(checkFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log("Fictional GPU check clip could not be removed (" + e.GetType().Name + ")"); }
        }
    }
    string WriteCheckClip()
    {
        string path = Path.Combine(Path.GetTempPath(), "pflow-gpu-fictional-" + Guid.NewGuid() + ".wav");
        try {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new BinaryWriter(file);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write(clip.Length * 2 + 36);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000);
            writer.Write((short)2); writer.Write((short)16); writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(clip.Length * 2);
            foreach (float sample in clip) writer.Write((short)Math.Clamp((int)(sample * 32768), -32768, 32767));
            return path;
        } catch { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } throw; }
    }
    void Disable(string reason, Exception e)
    {
        stopped = true; ready?.Dispose(); ready = null;
        log("GPU fallback to CPU: " + reason + " (" + e.GetType().Name + (e is FileNotFoundException ? ": Vulkan loader unavailable" : "") + ")");
        if (key != null && cpuMs > 0) Save(new(key, false, cpuMs, 0, Math.Min(2, failureSessions + 1)));
    }
    internal async Task<(string Text, SpeechMetrics Metrics)?> TryRun(string audio, string language, string prompt, double seconds, CancellationToken cancel)
    {
        emptyResult = false;
        TakeStarted();
        var gpu = ready;
        if (gpu == null || stopped) return null;
        // Progress frames cannot keep a hung or newly slow driver alive forever. The calibration
        // predicts CPU time; after this budget the untouched take goes through the CPU worker.
        double budgetMs = Math.Clamp(cpuMs * Math.Max(1, seconds / (clip.Length / 16000.0)) * 1.5 + 1000, 1000, 300000);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel, lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(budgetMs));
        try {
            var watch = Stopwatch.StartNew();
            var result = await gpu.Run(audio, language, prompt, deadline.Token, null);
            if (string.IsNullOrWhiteSpace(result.Text)) { emptyResult = true; return null; }
            if (failureSessions != 0 && key != null) { failureSessions = 0; Save(new(key, true, cpuMs, 0)); }
            log($"GPU final device={key} ms={watch.Elapsed.TotalMilliseconds:F0} budgetMs={budgetMs:F0}");
            return result;
        } catch (Exception e) when (!cancel.IsCancellationRequested && !lifetime.IsCancellationRequested) { Disable("failed or too-slow run", e); return null; }
        catch { ready?.Dispose(); ready = null; log("GPU run canceled; reload at idle"); throw; }
    }
    internal void CpuCompleted(string text)
    {
        if (!emptyResult) return;
        emptyResult = false;
        if (!string.IsNullOrWhiteSpace(text)) Disable("GPU missed speech found by CPU", new IOException("GPU returned no text."));
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        if (preparation != null) await preparation;
        ready?.Dispose(); ready = null; checking?.Dispose(); lifetime.Dispose();
    }
    internal Task Prepared => preparation ?? Task.CompletedTask;
}
