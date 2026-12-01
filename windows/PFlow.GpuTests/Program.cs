using PFlow.Windows;

string folder = Path.Combine(Path.GetTempPath(), "pflow-gpu-check-" + Guid.NewGuid()); Directory.CreateDirectory(folder);
int checks = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL " + label); Console.WriteLine("PASS " + label); checks++; }
try {
    for (int restart = 0; restart < 3; restart++) {
        int launches = 0; var messages = new List<string>();
        await using var missing = new GpuFinal((gpu, token) => { launches++; return Task.FromResult<IFinalWorker>(new FakeWorker(1)); },
            token => { GpuLoader.RequireAvailable(_ => false); return Task.FromResult("unreachable"); },
            new float[16000], Path.Combine(folder, "missing-loader"), "v1", messages.Add);
        missing.Prepare(); await missing.Prepared;
        Check(launches == 0 && await missing.TryRun("fictional.wav", "en", "", 1, default) == null, "missing loader restart never launches a helper and falls back to CPU");
        Check(messages.Exists(message => message.Contains("Vulkan loader unavailable")), "missing loader reason logged");
    }
    GpuLoader.RequireAvailable(path => path.EndsWith("vulkan-1.dll"));
    Check(true, "present loader permits the existing device check");
    foreach (string failure in new[] { "loader", "device", "load", "run", "slow", "empty", "mismatch", "slower" }) {
        var messages = new List<string>(); int launches = 0; var gpuWorker = new FakeWorker(1);
        await using var service = new GpuFinal((gpu, token) => {
            launches++;
            if (gpu && failure == "load") throw new IOException("injected load failure");
            return Task.FromResult<IFinalWorker>(gpu ? gpuWorker : new FakeWorker(40));
        }, token => failure is "loader" or "device" ? throw new IOException("injected no Vulkan") : Task.FromResult("fictional device|driver1"),
            new float[16000], Path.Combine(folder, failure), "version1", messages.Add);
        if (failure == "mismatch") gpuWorker.Text = "wrong check words";
        if (failure == "slower") gpuWorker.Delay = 80;
        service.Prepare(); await service.Prepared;
        Check(gpuWorker.CheckPath == null || !File.Exists(gpuWorker.CheckPath), failure + " fictional check file cleaned up");
        int before = gpuWorker.Runs;
        if (failure == "run") gpuWorker.Fail = true;
        if (failure == "slow") gpuWorker.Delay = 2500;
        if (failure == "empty") gpuWorker.Text = "";
        var result = await service.TryRun("fictional.wav", "en", "", 1, default);
        Check(result == null, failure + " yields CPU fallback");
        Check(messages.Count > 0, failure + " logged");
        if (failure is "run" or "slow") {
            Check(gpuWorker.Disposed && gpuWorker.Runs == before + 1, failure + " worker released");
            Check(await service.TryRun("fictional.wav", "en", "", 1, default) == null && gpuWorker.Runs == before + 1, failure + " stays on CPU");
        }
    }
    string cache = Path.Combine(folder, "cache");
    int cpuStarts = 0;
    async Task RunCached(string driver, string version, bool expectCpu) {
        int before = cpuStarts; var fast = new FakeWorker(1); var messages = new List<string>();
        await using var service = new GpuFinal((gpu, token) => { if (!gpu) cpuStarts++; return Task.FromResult<IFinalWorker>(gpu ? fast : new FakeWorker(40)); },
            token => Task.FromResult(driver), new float[16000], cache, version, messages.Add);
        service.Prepare(); await service.Prepared;
        Check((await service.TryRun("fictional.wav", "en", "", 1, default))?.Text == "fictional words", "winning GPU produces final text");
        Check(cpuStarts == before + (expectCpu ? 1 : 0), "cache uses driver and pFlow version");
    }
    await RunCached("driver1", "v1", true); await RunCached("driver1", "v1", false);
    await RunCached("driver2", "v1", true); await RunCached("driver2", "v2", true);
    var waiting = new TaskCompletionSource(); bool canceled = false;
    await using (var service = new GpuFinal(async (gpu, token) => {
        waiting.TrySetResult(); try { await Task.Delay(10000, token); } catch (OperationCanceledException) { canceled = true; throw; }
        return new FakeWorker(1);
    }, token => Task.FromResult("device"), new float[16000], Path.Combine(folder, "interrupted"), "v1", _ => { })) {
        service.Prepare(); await waiting.Task; service.TakeStarted();
        Check(await service.TryRun("fictional.wav", "en", "", 1, default) == null, "take does not wait for calibration");
        await service.Prepared; Check(canceled, "take cancels calibration");
    }
    await using (var service = new GpuFinal((gpu, token) => Task.FromResult<IFinalWorker>(new FakeWorker(gpu ? 1 : 40)),
        token => Task.FromResult("device"), new float[16000], Path.Combine(folder, "cancel"), "v1", _ => { })) {
        service.Prepare(); await service.Prepared; using var cancel = new CancellationTokenSource(); cancel.Cancel();
        bool propagated = false; try { await service.TryRun("fictional.wav", "en", "", 1, cancel.Token); } catch (OperationCanceledException) { propagated = true; }
        Check(propagated, "user cancel does not trigger CPU recognition");
    }
    async Task Regression(int finding) {
        string path = Path.Combine(folder, "review-" + finding);
        if (finding == 5) File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new GpuFinal.Verdict("v1|review-device", true, 40, 1)));
        FakeWorker? current = null; int cpus = 0; int identities = 0;
        TaskCompletionSource entered = new();
        async Task<IFinalWorker> Start(bool gpu, CancellationToken token) {
            if (!gpu) { cpus++; return new FakeWorker(40); }
            if (finding is 1 or 5 && identities == 1) {
                entered.TrySetResult();
                try { await Task.Delay(10000, token); } catch (OperationCanceledException) { throw new IOException("canceled worker pipe closed"); }
            }
            return current = new FakeWorker(1);
        }
        GpuFinal New() => new(Start, _ => { identities++; return Task.FromResult("review-device"); }, new float[16000], path, "v1", _ => { });
        await using (var service = New()) {
            service.Prepare();
            if (finding is 1 or 5) {
                await entered.Task; service.TakeStarted(); await service.Prepared;
                service.Prepare(); Check(identities == 1, "review 1 no preparation during take");
                service.TakeEnded(); await service.Prepared;
                Check((await service.TryRun("fictional.wav", "en", "", 1, default)) != null, "review " + finding + " interrupted preparation retries at idle");
                return;
            }
            await service.Prepared;
            if (finding == 2) {
                string before = File.ReadAllText(path);
                current!.Delay = 10000; using var cancel = new CancellationTokenSource(20);
                try { await service.TryRun("fictional.wav", "en", "", 1, cancel.Token); } catch (OperationCanceledException) { }
                Check(File.ReadAllText(path) == before, "review 2 cancellation stores no failure");
                service.TakeEnded(); await service.Prepared;
                Check((await service.TryRun("fictional.wav", "en", "", 1, default)) != null, "review 2 canceled worker reloads at idle");
                return;
            }
            if (finding == 3) {
                current!.Text = "";
                Check(await service.TryRun("fictional.wav", "en", "", 1, default) == null, "review 3 empty GPU falls back");
                service.CpuCompleted(""); current.Text = "fictional words";
                Check((await service.TryRun("fictional.wav", "en", "", 1, default)) != null, "review 3 silence does not disable GPU");
                current.Text = ""; await service.TryRun("fictional.wav", "en", "", 1, default); service.CpuCompleted("words");
                Check(current.Disposed, "review 3 CPU speech confirms GPU failure");
                return;
            }
            current!.Fail = true; await service.TryRun("fictional.wav", "en", "", 1, default);
        }
        int beforeRetry = cpus;
        await using (var retry = New()) {
            retry.Prepare(); await retry.Prepared;
            Check(cpus == beforeRetry + 1, "review 4 first failed session recalibrates next launch");
            current!.Fail = true; await retry.TryRun("fictional.wav", "en", "", 1, default);
        }
        int beforePinned = cpus;
        await using (var pinned = New()) {
            pinned.Prepare(); await pinned.Prepared;
            Check(await pinned.TryRun("fictional.wav", "en", "", 1, default) == null && cpus == beforePinned,
                "review 4 two failed sessions retain CPU choice");
        }
    }
    if (args.Length > 0) { await Regression(int.Parse(args[0])); }
    else for (int finding = 1; finding <= 5; finding++) await Regression(finding);
    Console.WriteLine($"{checks} checks passed");
} finally { Directory.Delete(folder, true); }

namespace PFlow.Windows {
    internal readonly record struct SpeechMetrics(double RecognitionMs = 0);
    internal sealed class FakeWorker(int delay) : IFinalWorker {
        internal int Delay = delay, Runs; internal bool Fail, Disposed; internal string Text = "fictional words"; internal string? CheckPath;
        public async Task<(string Text, SpeechMetrics Metrics)> Run(string audio, string language, string prompt, CancellationToken cancel, float[]? samples) {
            if (samples != null) throw new Exception("Check must use the same whole-file mode as finished text.");
            if (audio != "fictional.wav") {
                CheckPath = audio; using var file = new BinaryReader(File.OpenRead(audio));
                if (new string(file.ReadChars(4)) != "RIFF" || file.ReadInt32() != 32036 || new string(file.ReadChars(8)) != "WAVEfmt ") throw new Exception("Invalid built-in check WAV");
            }
            Runs++; if (Fail) throw new IOException("injected run failure"); await Task.Delay(Delay, cancel); return (Text, new(Delay));
        }
        public void Dispose() => Disposed = true;
    }
}
