using System.Text.Json;

namespace PFlow.Windows;

internal sealed record FailedTake(Guid Id, string Folder, Preferences Settings, string App, string AppId)
{
    internal string Audio => Path.Combine(Folder, "audio.wav");
    internal double Seconds { get; set; }
    internal async Task<DictationPipeline.Prepared> Replay(StateStore store, LocalTextModel textModel,
        Func<string, string, Whisper> open, CancellationToken cancel)
    {
        await using var listener = open(store.DirectoryPath, Settings.SpeechListener);
        using var stop = cancel.Register(listener.Abort);
        if (listener.BeginPieces(Settings.Language, cancel) is { } pieces)
            await Task.Run(() => pieces.ReadRecording(Audio, cancel), cancel);
        var pipeline = new DictationPipeline(store, listener, textModel, snapshot: Settings);
        return await pipeline.Prepare(Audio, Seconds, Folder, (_, _) => { }, cancel);
    }

    internal static FailedTake Capture(StateStore store, IInsertionTarget target, string listener)
    {
        // Keep the original language, dictionary and template even if Settings changes before replay.
        var settings = JsonSerializer.Deserialize<Preferences>(JsonSerializer.SerializeToUtf8Bytes(store.Preferences))!;
        settings.SpeechListener = listener;
        var id = Guid.NewGuid();
        return new(id, Path.Combine(store.DirectoryPath, "recording-" + id), settings, target.ApplicationName, target.ApplicationId);
    }
}

internal sealed record RecoveryCard(Guid Id, string Title, string Reason, string Hint, string? Words = null, bool Trying = false);

// Owned by the dispatcher. The recorder has already closed the file before ownership can pass here.
internal sealed class FailedRecordings(StateStore store, Func<FailedTake, CancellationToken, Task<DictationPipeline.Prepared>> replay,
    TimeProvider? clock = null)
{
    readonly Queue<FailedTake> waiting = new();
    const string Kept = "pFlow still has the recording. It is gone when you quit pFlow.";
    RecoveryCard? recovered;
    CancellationTokenSource? attempt;
    TaskCompletionSource? finished;
    Task<DictationPipeline.Prepared>? work;
    int lost;
    bool again, recording, ended;
    Guid trying;
    internal event Action? Changed;
    internal bool Busy => attempt != null;

    internal RecoveryCard? Card {
        get {
            if (ended || recording) return null;
            if (recovered != null) return recovered;
            if (!waiting.TryPeek(out var first)) return null;
            string hint = lost > 0 ? (lost == 1 ? "pFlow couldn't keep the last recording." : $"pFlow couldn't keep {lost} recordings.")
                + " 3 recordings are waiting. Try one again or delete it."
                : waiting.Count > 1 ? $"{waiting.Count} recordings waiting. Oldest first." : "";
            return new(first.Id, "pFlow couldn't turn your recording into words",
                (again ? "Still no words. " : "") + Kept, hint, Trying: Busy);
        }
    }

    internal async Task BeginCapture()
    {
        recording = true;
        // HeldAudio keeps the opening ten seconds. Give an active retry a short chance to finish.
        if (finished == null) return;
        var active = attempt;
        try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(2), clock ?? TimeProvider.System); }
        catch (TimeoutException) { if (attempt == active) active?.Cancel(); }
    }

    internal void EndCapture() { recording = false; Changed?.Invoke(); }

    internal bool Keep(FailedTake take, CancellationToken token)
    {
        if (ended || token.IsCancellationRequested) return false;
        if (waiting.Count == 3) { lost++; return false; }
        waiting.Enqueue(take);
        return true;
    }

    internal void Dismiss(Guid id)
    {
        if (recovered?.Id != id) return;
        recovered = null;
        Changed?.Invoke();
    }

    internal void Delete(Guid id)
    {
        if (Card is not { Words: null } card || card.Id != id) return;
        var take = waiting.Dequeue();
        again = false; lost = 0;
        if (trying == id) attempt!.Cancel();
        Remove(take.Folder);
        Changed?.Invoke();
    }

    internal async Task TryAgain(Guid id)
    {
        if (Busy || Card is not { Words: null } card || card.Id != id) return;
        var take = waiting.Peek();
        trying = id;
        lost = 0;
        using var cancel = attempt = new CancellationTokenSource(TimeSpan.FromHours(1));
        var done = finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Changed?.Invoke();
        try {
            work = replay(take, cancel.Token);
            var result = await work;
            if (ended || cancel.IsCancellationRequested || string.IsNullOrWhiteSpace(result.Text)) return;
            waiting.Dequeue();
            string status = "Saved in History";
            try {
                store.Add(new Transcript(id, result.Text, DateTimeOffset.Now, take.Seconds, "Windows default microphone",
                    result.SpokenWords, take.App, take.AppId, "Saved in History"));
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                status = "Couldn't save to History. Copy your words now.";
            }
            recovered = new(id, "Your words are ready", status,
                result.TemplateOutcome is TemplateTakeOutcome.None or TemplateTakeOutcome.Succeeded ? ""
                    : "pFlow couldn’t finish cleaning up your words. Copy them now.", result.Text);
        } catch (Exception) { /* No result. The original stays available. */ }
        finally {
            bool kept = waiting.TryPeek(out var first) && first == take;
            again = kept && !cancel.IsCancellationRequested;
            if (!kept) Remove(take.Folder);
            work = null; attempt = null; finished = null; trying = default;
            done.SetResult();
            if (!ended) Changed?.Invoke();
        }
    }

    internal void End()
    {
        if (ended) return;
        ended = true;
        attempt?.Cancel();
        // OnExit cannot pump the dispatcher. Only wait for the background listener to close its file.
        if (work is { IsCompleted: false } pending)
            Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(1), clock ?? TimeProvider.System)).GetAwaiter().GetResult();
        while (waiting.TryDequeue(out var take)) Remove(take.Folder);
        recovered = null;
    }

    internal static void Sweep(string directory)
    {
        foreach (var folder in Directory.EnumerateDirectories(directory, "recording-*"))
            if (Guid.TryParseExact(Path.GetFileName(folder)["recording-".Length..], "D", out _)) Remove(folder);
    }

    static void Remove(string folder)
    {
        try {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
            File.Delete(Path.Combine(folder, "audio.wav"));
            Directory.Delete(folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Startup sweeps interrupted deletes.
    }
}
