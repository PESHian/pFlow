
namespace PFlow.Windows;

internal sealed class Whisper : IAsyncDisposable
{
    readonly string root;
    readonly string assets;
    readonly SemaphoreSlim modelLock = new(1);
    readonly CancellationTokenSource lifetime = new();
    SpeechWorker? worker;
    ParakeetWorker? parakeet;
    readonly SemaphoreSlim parakeetLock = new(1);
    internal ParakeetPieces? Pieces { get; private set; }
    internal Func<string> SelectedEngine { get; set; } = () => SpeechListeners.Whisper;
    internal string FinishedEngine { get; private set; } = "Whisper small";
    GpuFinal? gpu;
    internal SpeechMetrics LastMetrics { get; private set; }
    internal int? WorkerId => worker?.Id;
    internal int WorkerStartHeartbeats => worker?.StartHeartbeats ?? 0;
    internal double WorkerLoadMs => worker?.LoadMs ?? 0;
    /// Progress frames the current worker sent during finished-text passes.
    internal int WorkerHeartbeats => worker?.Heartbeats ?? 0;
    internal string? SmallDirectory { get; init; }
    internal string? ParakeetDirectory { get; init; }
    internal bool BaseOnly { get; init; }
    internal static Whisper Installed(string root, string choice)
    {
        var store = new ListenerStore(root, Path.Combine(AppContext.BaseDirectory, "models"));
        string? Existing(ListenerPack pack)
        {
            try { return store.Present(pack) ? store.Folder(pack) : null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        }
        return new(root) { SelectedEngine = () => choice, SmallDirectory = Existing(ListenerPack.Small), ParakeetDirectory = Existing(ListenerPack.Parakeet) };
    }
    string SmallPath => SmallDirectory != null ? Path.Combine(SmallDirectory, SpeechModels.Small.FileName)
        : OwnCopy == OwnCopyState.Usable ? OwnCopyPath : PackagePath;
    internal bool SmallFailed { get; private set; }
    bool UseBase => SmallFailed || BaseOnly || SelectedEngine() == SpeechListeners.Base || (SmallDirectory == null && !File.Exists(SmallPath) && LiveModelPresent);
    SpeechModel MainPin => UseBase ? ListenerPack.Base.Files[0] : SpeechModels.Small;
    public string ModelPath => UseBase ? Path.Combine(assets, "models", LiveSpeechModel.FileName) : SmallPath;
    string? SecondModel => UseBase ? null : LiveModelPath;
    string OwnCopyPath => System.IO.Path.Combine(root, SpeechModels.Small.FileName);
    string PackagePath => System.IO.Path.Combine(assets, "models", SpeechModels.Small.FileName);
    internal enum OwnCopyState { None, Usable, WrongSize, Damaged }
    bool ownCopyDamaged;
    internal OwnCopyState OwnCopy => !File.Exists(OwnCopyPath) ? OwnCopyState.None : ownCopyDamaged || DamagedBefore() ? OwnCopyState.Damaged
        : new FileInfo(OwnCopyPath).Length != SpeechModels.Small.Bytes ? OwnCopyState.WrongSize : OwnCopyState.Usable;
    /// A failed checksum is remembered for that very file (its size and last-write time), so a damaged
    /// own copy is not hashed again at every start; a changed file is checked again.
    string VerdictPath => System.IO.Path.Combine(root, "small-own-copy-damaged.txt");
    static string Stamp(FileInfo file) => file.Length + " " + file.LastWriteTimeUtc.Ticks;
    bool DamagedBefore()
    {
        try { return File.Exists(VerdictPath) && File.ReadAllText(VerdictPath).Trim() == Stamp(new FileInfo(OwnCopyPath)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
    internal void MarkOwnCopyDamaged()
    {
        ownCopyDamaged = true;
        try { File.WriteAllText(VerdictPath, Stamp(new FileInfo(OwnCopyPath))); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
    /// For Settings and the diagnostic report: null while nothing is wrong.
    internal string? OwnCopyNote => SmallDirectory == null && !File.Exists(PackagePath) && OwnCopy is OwnCopyState.WrongSize or OwnCopyState.Damaged
        ? "Whisper Small is damaged. Download it again." : null;
    internal string ModelSource => UseBase ? "Whisper Base" : SmallDirectory != null ? "Whisper Small" : OwnCopy switch {
        OwnCopyState.Usable => "pFlow's own copy", OwnCopyState.WrongSize => "the package's (own copy has the wrong size)",
        OwnCopyState.Damaged => "the package's (own copy failed its checksum)", _ => "the package's" };
    /// The small live-words model next to the main model, or null when it is not installed (then live
    /// windows run on the main model and Settings says so). Checked by size and hash when the worker starts.
    public string? LiveModelPath { get { string path = System.IO.Path.Combine(assets, "models", LiveSpeechModel.FileName); return File.Exists(path) ? path : null; } }
    public bool LiveModelPresent => LiveModelPath != null;
    /// Live words really run on the live model: the file is there and the last worker start accepted it.
    public bool LiveModelReady => UseBase ? LiveModelPresent : worker is { Exited: false } w ? w.LiveModelLoaded : LiveModelPresent && !SpeechWorker.LiveModelRejected;
    /// The AVX2 build on x64 processors that have it, else the baseline build (one rule: SpeechEngine.Choose).
    public string Executable => System.IO.Path.Combine(assets, "engine", SpeechEngine.Choose(
        RuntimeInformation.ProcessArchitecture == Architecture.X64, Native.Avx2Ready, Native.AvxReady, name => File.Exists(System.IO.Path.Combine(assets, "engine", name))));
    /// Removes unfinished speech model downloads an earlier version left in pFlow's folder.
    public int SweepPartials() => PartialDownloads.Sweep(root, SpeechModels.Small.FileName) + SpeechModels.RetiredFiles.Sum(file => PartialDownloads.Sweep(root, file));
    /// Deletes the speech models 0.1.25 could download and 0.1.26 removed (SpeechModels.RetiredFiles),
    /// only those exact files in pFlow's own folder, and their unfinished downloads. Returns the names
    /// removed; the log gets the file names only, never a path.
    /// Only a file with the very size and SHA-256 pFlow downloaded is deleted (`retired` stands in for
    /// SpeechModels.Retired in a test); anything else under that name is left and logged.
    public IReadOnlyList<string> RemoveRetiredModels(IReadOnlyList<SpeechModel>? retired = null)
    {
        var removed = new List<string>();
        foreach (var model in retired ?? SpeechModels.Retired) {
            string file = model.FileName, path = System.IO.Path.Combine(root, file);
            try {
                if (File.Exists(path)) {
                    if (!Downloaded(path, model)) InsertionLog.Record("retired speech model name kept: " + file + " is not the file pFlow downloaded (size or checksum differs)");
                    else { File.Delete(path); removed.Add(file); }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { InsertionLog.Record("retired speech model not removed: " + file + " (" + error.GetType().Name + ")"); }
            int partial = PartialDownloads.Sweep(root, file);
            if (partial > 0) removed.Add(file + " (unfinished download x" + partial + ")");
        }
        if (removed.Count > 0) InsertionLog.Record("removed retired speech models: " + string.Join(", ", removed));
        return removed;
    }
    static bool Downloaded(string path, SpeechModel model)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        if (file.Length != model.Bytes) return false;
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)).Equals(model.Sha, StringComparison.OrdinalIgnoreCase);
    }
    internal ParakeetDownload ParakeetModelDownload { get; }
    internal bool ParakeetFilesPresent => ParakeetModelDownload.FilesPresent;
    public bool FilesPresent => File.Exists(ModelPath) && new FileInfo(ModelPath).Length == MainPin.Bytes && File.Exists(Executable);
    /// For Settings: "x64, fast speech engine (AVX2)" and the like (one rule: SpeechEngine.Describe).
    public string EngineDescription => SpeechEngine.Describe(RuntimeInformation.ProcessArchitecture.ToString(), System.IO.Path.GetFileName(Executable), LiveModelReady) + $", threads {SpeechThreads.Final(SpeechWorker.LogicalProcessors)} final / {SpeechThreads.Live(SpeechWorker.LogicalProcessors)} live";
    public Whisper(string root, string? assetsRoot = null) { this.root = root; assets = assetsRoot ?? AppContext.BaseDirectory; ParakeetModelDownload = new(root, System.IO.Path.Combine(assets, "models", ParakeetModel.Folder)); }
    internal void ResetWorker() { worker?.Dispose(); worker = null; }
    /// A live worker is kept for every take; one that was lost is replaced (as 0.1.23 did, one model).
    async Task EnsureWorker(CancellationToken cancel, bool selecting = false)
    {
        if (worker != null && !worker.Exited) return;
        ResetWorker();
        string model = ModelPath; var clock = Stopwatch.StartNew();
        try {
            try { worker = await SpeechWorker.Start(Executable, model, SecondModel, cancel, MainPin); }
            catch (Exception error) when (!selecting && !UseBase && LiveModelPresent &&
                error is InvalidDataException or FileNotFoundException or DirectoryNotFoundException &&
                (SmallDirectory != null || model != OwnCopyPath)) {
                // A failed restart must still finish this take. Never save a fallback as the person's choice.
                SmallFailed = true;
                worker = await SpeechWorker.Start(Executable, ModelPath, null, cancel, MainPin);
            }
            catch (InvalidDataException) when (SmallDirectory == null && model == OwnCopyPath) {
                // pFlow's own copy failed its size or checksum: the package's copy is used from now on.
                MarkOwnCopyDamaged(); InsertionLog.Record("own copy of Whisper small failed its check; using the package's copy");
                worker = await SpeechWorker.Start(Executable, ModelPath, SecondModel, cancel, MainPin);
            }
            Diagnostics.Recorder.Event("worker.start", new DiagField("result", "ready"), new DiagField("ms", clock.ElapsedMilliseconds), new DiagField("loadMs", worker.LoadMs),
                new DiagField("progressFrames", worker.StartHeartbeats), new DiagField("engine", System.IO.Path.GetFileName(Executable)), new DiagField("model", ModelSource),
                new DiagField("liveModel", UseBase ? "main" : LiveModelPath == null ? "missing" : worker.LiveModelLoaded ? "loaded" : "rejected (size or checksum)"),
                new DiagField("threads", SpeechThreads.Final(SpeechWorker.LogicalProcessors) + " final / " + SpeechThreads.Live(SpeechWorker.LogicalProcessors) + " live"));
        } catch (Exception error) {
            Diagnostics.Recorder.Event("worker.start", new DiagField("result", "failed"), new DiagField("ms", clock.ElapsedMilliseconds), new DiagField("reason", PrivateLog.Reason(error)));
            throw;
        }
    }
    readonly object gpuLifecycle = new();
    bool takeActive;
    internal void TakeStarted() { lock (gpuLifecycle) { takeActive = true; gpu?.TakeStarted(); } }
    internal ParakeetPieces? BeginPieces(string language, CancellationToken token)
    {
        if (SelectedEngine() != SpeechListeners.Parakeet ||
            !ParakeetModel.Supports(language, RuntimeInformation.ProcessArchitecture.ToString())) return null;
        return Pieces = new ParakeetPieces((samples, restart, cancel) => TryParakeet(samples, cancel, piece: true, restart: restart), token);
    }
    internal void TakeEnded() { Pieces = null; lock (gpuLifecycle) { takeActive = false; gpu?.TakeEnded(); } }
    internal void PrepareGpu() { lock (gpuLifecycle) PrepareGpuLocked(); }
    void PrepareGpuLocked()
    {
        string executable = System.IO.Path.Combine(assets, "engine", "pflow-whisper-vulkan.exe");
        if (gpu != null || RuntimeInformation.ProcessArchitecture != Architecture.X64 || !File.Exists(executable)) return;
        using var resource = typeof(Whisper).Assembly.GetManifestResourceStream("pFlow.Assets.GpuCheck.pcm");
        if (resource == null) { InsertionLog.Record("GPU self-check clip missing; using CPU"); return; }
        using var data = new MemoryStream(); resource.CopyTo(data); byte[] pcm = data.ToArray();
        var samples = new float[pcm.Length / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
        gpu = new GpuFinal(async (accelerated, token) => await SpeechWorker.Start(accelerated ? executable : Executable, ModelPath, null, token, MainPin),
            async token => {
                GpuLoader.RequireAvailable();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var process = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, Arguments = "--device-info" }) ?? throw new IOException("GPU check could not start.");
                using var kill = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } });
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                string identity = await process.StandardOutput.ReadToEndAsync(timeout.Token); await process.WaitForExitAsync(timeout.Token); await errors;
                if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(identity)) throw new IOException("No Vulkan device.");
                return identity.Trim().Replace('\n', ';').Replace('\r', ' ');
            }, samples, System.IO.Path.Combine(root, UseBase ? "gpu-choice-base.json" : "gpu-choice.json"), typeof(Whisper).Assembly.GetName().Version!.ToString(), InsertionLog.Record);
        if (takeActive) gpu.TakeStarted();
        else gpu.Prepare();
    }
    internal async Task LoadChoice(CancellationToken cancel)
    {
        await EnsureWorker(cancel, selecting: true);
        if (SelectedEngine() == SpeechListeners.Parakeet)
            parakeet = await ParakeetWorker.Start(assets, cancel, ParakeetDirectory);
    }
    internal async Task Prewarm(CancellationToken cancel = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, lifetime.Token);
        await modelLock.WaitAsync(linked.Token);
        try { if (FilesPresent) await EnsureWorker(linked.Token); }
        finally { modelLock.Release(); }
        PrepareGpu();
    }
    public async Task<string> Transcribe(string audio, string language, IEnumerable<string> vocabulary, CancellationToken cancel)
    {
        gpu?.TakeStarted();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, lifetime.Token); cancel = linked.Token;
        if (!File.Exists(Executable)) throw new FileNotFoundException("The Windows speech engine is missing. Install a complete pFlow package.");
        await modelLock.WaitAsync(cancel);
        try {
            // A worker that was lost (failed start, quiet model load, death under the pass) gets one fresh try:
            // the finished text must come whenever recognition can complete. Worker-reported errors and the
            // caller's own cancel are not retried.
            for (int attempt = 1; ; attempt++) {
                try {
                    return await SpeechListeners.Finish(attempt == 1 && SelectedEngine() == SpeechListeners.Parakeet,
                        ParakeetModel.Supports(language, RuntimeInformation.ProcessArchitecture.ToString()),
                        () => FinishParakeet(audio, cancel),
                        async () => { var text = await TranscribeOnce(audio, language, vocabulary, cancel); FinishedEngine = MainPin.Title; return text; },
                        reason => { InsertionLog.Record("Parakeet fallback to Whisper: " + reason); Diagnostics.Recorder.Event("parakeet.fallback", new DiagField("reason", reason), new DiagField("engine", MainPin.Title)); }, cancel);
                }
                catch (SpeechWorkerLost) when (attempt == 1 && !cancel.IsCancellationRequested) { Retries++; ResetWorker(); }
            }
        } catch when (cancel.IsCancellationRequested) { ResetWorker(); throw new OperationCanceledException(cancel); }
        catch { ResetWorker(); throw; }
        finally { modelLock.Release(); }
    }
    /// Finished-text passes that needed a second worker.
    internal int Retries { get; private set; }
    async Task<string> TranscribeOnce(string audio, string language, IEnumerable<string> vocabulary, CancellationToken cancel)
    {
        bool reused = worker != null && !worker.Exited; var watch = Stopwatch.StartNew();
        LastMetrics = default; await EnsureWorker(cancel); double initialization = watch.Elapsed.TotalMilliseconds;
        string prompt = TextProcessing.RecognitionPrompt(vocabulary);
        double seconds = Math.Max(0, (new FileInfo(audio).Length - 44) / 32000.0);
        var accelerated = SmallFailed ? null : await (gpu?.TryRun(audio, language, prompt, seconds, cancel) ?? Task.FromResult<(string Text, SpeechMetrics Metrics)?>(null));
        var result = accelerated ?? await worker!.Transcribe(audio, language, prompt, cancel);
        if (accelerated == null) gpu?.CpuCompleted(result.Text);
        LastMetrics = result.Metrics with { Reused = reused, InitializationMs = initialization };
        string text = result.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) throw new IOException("No speech was found. Check the microphone and try again.");
        return TextProcessing.JoinRecognitionLines(text);
    }
    internal async Task<string> TranscribePiece(float[] samples, string language, IEnumerable<string> vocabulary, CancellationToken cancel)
    {
        await modelLock.WaitAsync(cancel);
        try {
            bool reused = worker != null && !worker.Exited;
            var watch = Stopwatch.StartNew(); await EnsureWorker(cancel);
            double initialization = watch.Elapsed.TotalMilliseconds;
            var terms = string.Join(", ", vocabulary.Where(x => !string.IsNullOrWhiteSpace(x))).Trim();
            var result = await worker!.Transcribe("", language, terms[..Math.Min(terms.Length, 2000)], cancel, samples);
            LastMetrics = result.Metrics with { Reused = reused, InitializationMs = initialization };
            return TextProcessing.JoinRecognitionLines(result.Text.Trim());
        } catch { ResetWorker(); throw; }
        finally { modelLock.Release(); }
    }
    async Task EnsureParakeet(CancellationToken cancel)
    {
        if (parakeet is { Exited: false }) return;
        try {
            var previous = parakeet; parakeet = null; previous?.Dispose();
            parakeet = await ParakeetWorker.Start(assets, cancel, ParakeetDirectory ?? ParakeetModelDownload.DirectoryPath);
            Diagnostics.Recorder.Event("parakeet.start", new DiagField("result", "ready"), new DiagField("loadMs", parakeet.LoadMs), new DiagField("provider", "cpu"));
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (Exception error) { FailParakeet(error); }
    }
    void FailParakeet(Exception error)
    {
        parakeet?.Dispose(); parakeet = null;
        InsertionLog.Record("Parakeet: request failed " + error.GetType().Name);
    }

    Task<string?> FinishParakeet(string audio, CancellationToken cancel) =>
        // WaveRecorder writes a 44-byte header followed by mono 16-bit PCM.
        ParakeetPieces.FinishRecording(Pieces, (new FileInfo(audio).Length - 44) / 2,
            () => TryParakeet(ParakeetWorker.ReadWave(audio), cancel), InsertionLog.Record, cancel);

    async Task<string?> TryParakeet(float[] samples, CancellationToken cancel, bool piece = false, bool restart = false)
    {
        // Separate from modelLock so background work never holds up live Whisper.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, lifetime.Token);
        await parakeetLock.WaitAsync(linked.Token);
        try {
            if (restart) {
                InsertionLog.Record("Parakeet: restarting worker and retrying piece");
                parakeet?.Dispose(); parakeet = null;
            }
            return await ParakeetRequest(samples, linked.Token, piece);
        }
        finally { parakeetLock.Release(); }
    }

    async Task<string?> ParakeetRequest(float[] samples, CancellationToken cancel, bool piece)
    {
        // EnsureParakeet starts a worker if none exists or it exited between requests.
        var watch = Stopwatch.StartNew(); bool reused = parakeet is { Exited: false };
        await EnsureParakeet(cancel); double initialization = watch.Elapsed.TotalMilliseconds;
        if (parakeet == null) return null;
        try {
            parakeet.Background(piece);
            var result = await parakeet.Transcribe(samples, cancel);
            LastMetrics = new(reused, initialization, result.Ms, 0, 0, 0);
            FinishedEngine = "Parakeet v3 int8 (CPU)";
            Diagnostics.Recorder.Event("parakeet.finish", new DiagField("recognitionMs", result.Ms), new DiagField("provider", "cpu"));
            return result.Text;
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested) { parakeet.Dispose(); parakeet = null; throw; }
        catch (Exception error) { FailParakeet(error); return null; }
    }
    /// Live windows sent to the worker; Off never sends any.
    internal int LiveRequests => Volatile.Read(ref liveRequests);
    int liveRequests;
    /// Recognizes one live window with the same verified, warm worker as the
    /// final pass. Returns null when canceled; the final pass waits for the
    /// lock, so a live window can never run alongside or after it unnoticed.
    /// A worker that fails here is ended, so the final pass starts a fresh one.
    /// `started` runs once the window has the worker (after any wait for the lock, e.g. behind a launch
    /// prewarm), so the caller's speed judgement and time limit cover the recognition only.
    internal async Task<IReadOnlyList<WhisperWindowSegment>?> RecognizeLive(LiveWindowRequest request, string language, CancellationToken cancel, Action? started = null)
    {
        using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancel, lifetime.Token)) {
            try { await modelLock.WaitAsync(waiting.Token); } catch (OperationCanceledException) { return null; }
        }
        bool answered = false;
        try {
            if (cancel.IsCancellationRequested) return null;
            if (!File.Exists(Executable)) throw new FileNotFoundException("The Windows speech engine is missing. Install a complete pFlow package.");
            await EnsureWorker(lifetime.Token);
            started?.Invoke();
            Interlocked.Increment(ref liveRequests);
            // The recognizer cancels a window after LiveSession.WindowLimitMs and the worker answers a
            // cancel within milliseconds; 30 s without any reply means the worker is stuck.
            var response = await worker!.RecognizeLive(request, language, TimeSpan.FromSeconds(30), cancel);
            answered = true;
            if (response.Segments != null) return response.Segments;
            if (cancel.IsCancellationRequested) return null;
            throw new IOException(response.Error ?? "Live recognition failed.");
        } catch when (!answered) { ResetWorker(); throw; }
        finally { modelLock.Release(); }
    }
    /// Ends a stuck worker without waiting for the lock; the next request starts a new one.
    internal void EndLiveWorker() => worker?.Abort();
    internal void Abort() { lifetime.Cancel(); worker?.Abort(); parakeet?.Abort(); }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); await modelLock.WaitAsync(); await parakeetLock.WaitAsync();
        try { if (gpu != null) await gpu.DisposeAsync(); ResetWorker(); parakeet?.Dispose(); parakeet = null; } finally { parakeetLock.Release(); modelLock.Release(); }
    }
}
