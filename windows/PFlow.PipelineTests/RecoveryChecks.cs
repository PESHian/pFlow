using System.Text.Json;
using PFlow.Windows;

static class RecoveryChecks
{
    sealed class Clock : TimeProvider
    {
        internal TimeSpan Due;
        internal Action? Fire, OnWait;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime;
            Fire = () => callback(state);
            OnWait?.Invoke();
            return new Timer(_ => { });
        }
    }

    sealed record Table(string Rule, Case[] Cases);
    sealed record Case(string Name, Reply[] Listeners, bool Card, bool Cancelled = false,
        bool CaptureIncomplete = false, bool Quit = false, bool LiveWordsKept = false, string? WindowsNotApplicable = null);
    sealed record Reply(string Listener, string Result, string[]? Pieces = null);

    static Case[] SharedCases()
    {
        string path = SharedData.PathOf("failed-recordings.json");
        var table = JsonSerializer.Deserialize<Table>(File.ReadAllText(path), new JsonSerializerOptions {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        });
        if (table?.Cases is not { Length: > 0 } cases || cases.DistinctBy(c => c.Name).Count() != cases.Length)
            throw new InvalidDataException("Missing or duplicate recovery cases");
        return cases;
    }

    static async Task<bool> RunCase(Case test, StateStore store, string root)
    {
        void Require(bool ok) { if (!ok) throw new InvalidDataException("Unsupported or unconsumed reply in " + test.Name); }
        var worker = new Whisper();
        var finals = worker.Finals;
        var cards = new FailedRecordings(store, (_, _) => throw new Exception());
        using var cancel = new CancellationTokenSource();
        var replies = new Queue<Reply>(test.Listeners);
        Require(!test.CaptureIncomplete || replies.Count == 0);
        foreach (var r in replies) {
            Require(r.Listener is "whisper" or "parakeet" or "whisperGpu");
            Require(r.Result is "words" or "empty" or "error" or "timedOut" or "cannotStart" || (r.Listener == "whisper" && r.Result == "noteOnly"));
            if (r.Listener == "whisperGpu") Require(r.Result == "empty");
            if (r.Pieces != null) Require(r.Listener == "parakeet" && r.Pieces.Length == 2 &&
                r.Pieces.All(p => p is "words" or "emptyWithoutSpeech" or "error"));
        }
        Require(replies.Count > 0);
        static string Answer(string result) => result switch {
            "words" => "Useful words", "noteOnly" => "[noise]", "empty" or "emptyWithoutSpeech" => "",
            "timedOut" => throw new OperationCanceledException(), _ => throw new IOException()
        };

        string? pieceResult = null;
        int pieceCalls = 0;
        async Task<string?> Primary()
        {
            var r = replies.Dequeue();
            if (r.Result == "cannotStart") throw new InvalidDataException();
            int calls = 0;
            async Task<string?> Request(string result) {
                calls++;
                var reply = await finals.ParakeetRequest(() => Task.FromResult((Answer(result), 0d)));
                return reply.Text;
            }
            if (r.Pieces == null) return await finals.Parakeet(null, 32000, () => Request(r.Result), _ => {}, cancel.Token);
            // A quiet 32 s file produces one cut and a tail. A failed piece fails its worker retry too.
            var pieces = new ParakeetPieces((samples, _, _) => Request(r.Pieces[samples.Length > 10 * 16000 ? 0 : 1]), cancel.Token);
            pieces.Append(new short[32 * 16000]);
            var text = await finals.Parakeet(pieces, 32 * 16000, () => throw new Exception(), _ => {}, cancel.Token);
            pieceResult = text switch { null => "error", "" => "empty", _ => "words" };
            pieceCalls = calls;
            return text;
        }
        async Task<string> Backup() {
            if (replies.TryPeek(out var gpu) && gpu.Listener == "whisperGpu") {
                replies.Dequeue();
                finals.GpuEmpty();
            }
            while (replies.TryPeek(out var r) && r.Listener == "whisper") {
                replies.Dequeue();
                try {
                    if (r.Result == "cannotStart") throw new InvalidDataException();
                    var answer = await finals.Whisper<int>(() => Task.FromResult((Answer(r.Result), 0)));
                    return answer.Text;
                } catch (IOException) when (r.Result == "error" && replies.Count > 0) { /* Lost-worker retry. */ }
            }
            throw new IOException("No worker available");
        }
        worker.Final = async token => {
            try {
                return await SpeechListeners.Finish(replies.TryPeek(out var r) && r.Listener == "parakeet",
                    true, Primary, Backup, _ => {}, token);
            } finally {
                if (test.Cancelled) cancel.Cancel();
                if (test.Quit) cards.End();
            }
        };
        var pipeline = new DictationPipeline(store, worker, new LocalTextModel());
        bool words = false;
        try {
            if (test.LiveWordsKept) {
                int before = store.History.Count;
                const string draft = "Partial words";
                var target = new InsertionTarget("");
                var live = await pipeline.Run("audio.wav", 32, target, root,
                    IntPtr.Zero, (_,_) => {}, cancel.Token, draft);
                Require(finals.AllFailed == test.Listeners.All(r => r.Result is "error" or "cannotStart" or "timedOut"));
                Require(!target.ClipboardPrepared && live.Prompt is { Text: draft, Card: DeliveryCard.CopyOnly, Reason: LiveTake.KeptStatus });
                Require(store.History.Count == before + 1 &&
                    store.History[0] is { Text: draft, InsertionStatus: LiveTake.KeptStatus });
            } else {
                var result = await pipeline.Prepare("audio.wav", 32, root, (_,_) => {}, cancel.Token);
                words = result.Text.Contains("Useful words");
            }
        } catch (OperationCanceledException) when (test.Cancelled) { }
        catch (RecognitionFailure error) when (!test.LiveWordsKept) {
            Require(!test.Cancelled);
            if (error.Retryable) cards.Keep(FailedTake.Capture(store, new InsertionTarget(""), SpeechListeners.Base), cancel.Token);
        }
        Require(replies.Count == 0 && words == test.Listeners.Any(r => r.Result == "words"));
        if (test.Listeners.FirstOrDefault() is { Pieces: not null } first)
            Require(pieceResult == first.Result && pieceCalls == (first.Result == "error" ? 3 : 2));
        return cards.Card != null;
    }

    internal static async Task Run(string root)
    {
        var store = new StateStore(Path.Combine(root, "retry"));
        var engine = new Whisper { Final = _ => Task.FromException<string>(new IOException("worker lost")) };
        var pipeline = new DictationPipeline(store, engine, new LocalTextModel());
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try {
            await pipeline.Prepare("audio.wav", 2, root, (_, _) => { }, canceled.Token);
            throw new Exception("ignored cancellation");
        } catch (OperationCanceledException) { }
        catch (RecognitionFailure) { throw new Exception("cancel became a failed recording"); }
        int checks = 0;
        void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL recovery " + name); checks++; }

        Check(engine.Calls == 0, "no request after cancel");
        var cases = SharedCases();
        int skipped = 0;
        foreach (var test in cases) {
            if (test.WindowsNotApplicable is { } reason) {
                if (test.Listeners.Length != 0 || test.Card || reason.Length == 0 ||
                    test.Name is not ("capture incomplete" or "no listener started"))
                    throw new InvalidDataException("Unexpected Windows exclusion " + test.Name);
                Console.WriteLine($"Not applicable on Windows: {test.Name}. {reason}");
                skipped++;
            } else Check(await RunCase(test, store, root) == test.Card, test.Name);
        }
        Console.WriteLine($"shared failed-recording cases: {cases.Length - skipped} PASS, {skipped} not applicable");

        store.Preferences.Cleanup = false;
        store.Preferences.CopyDictationToClipboard = true;
        store.Preferences.Language = "en";
        var template = new DictationTemplate { Name = "Dispatch" };
        store.Preferences.Templates = [template];
        store.Preferences.ActiveTemplateId = template.Id;
        store.Preferences.DictionaryReplacements = [new() { Heard = "wicks", Replacement = "Wix" }];
        FailedTake New(int n) {
            var take = FailedTake.Capture(store, new InsertionTarget(""), SpeechListeners.Whisper);
            take.Seconds = 1600;
            Directory.CreateDirectory(take.Folder);
            File.WriteAllBytes(take.Audio, [(byte)n]);
            return take;
        }
        var failedStarts = new FailedRecordings(store, (_, _) => throw new Exception());
        for (int i = 1; i <= 4; i++) {
            var take = New(i);
            try {
                await pipeline.Prepare(take.Audio, 2, take.Folder, (_, _) => {}, default);
                throw new Exception("startup refusal returned words");
            }
            catch (RecognitionFailure error) when (error.Retryable) {
                Check(failedStarts.Keep(take, default) == (i <= 3), "failed start retained or full");
                Check(failedStarts.Card?.Hint == (i switch {
                    1 => "", 2 => "2 recordings waiting. Oldest first.", 3 => "3 recordings waiting. Oldest first.",
                    _ => "pFlow couldn't keep the last recording. 3 recordings are waiting. Try one again or delete it."
                }), "an earlier card must not mask another failed start");
            }
        }
        failedStarts.End();
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        Whisper? active = null;
        var queue = new FailedRecordings(store, (take, token) => take.Replay(store, new LocalTextModel(), (_, choice) => {
            calls++;
            return active = new Whisper { SelectedEngine = () => choice, Final = _ => release.Task };
        }, token));
        var one = New(1); var two = New(2); var three = New(3);
        Check(!queue.Keep(one, canceled.Token), "cancel wins before publication");
        Check(queue.Keep(one, default) && queue.Keep(two, default), "two failures");
        Check(queue.Card?.Hint == "2 recordings waiting. Oldest first.", "two waiting");
        var retry = queue.TryAgain(one.Id);
        Check(queue.TryAgain(one.Id).IsCompletedSuccessfully, "second try returns immediately");
        Check(calls == 1 && active?.Audio == one.Audio && queue.Card?.Trying == true, "one replay first file");
        var gate = queue.BeginCapture();
        Check(!gate.IsCompleted && queue.Card == null, "recording waits and hides");
        release.SetException(new IOException());
        await retry; await gate;
        Check(queue.Card == null, "late result waits for card");
        queue.EndCapture();
        Check(queue.Card?.Reason.StartsWith("Still no words.") == true && File.Exists(one.Audio), "failure remains");
        Check(queue.Keep(three, default) && !queue.Keep(New(4), default), "overflow preserves queue");
        Check(queue.Card?.Hint.StartsWith("pFlow couldn't keep the last recording.") == true, "overflow notice");
        queue.BeginCapture().GetAwaiter().GetResult(); queue.EndCapture();
        Check(!queue.Keep(New(5), default) && queue.Card?.Hint.StartsWith("pFlow couldn't keep 2 recordings.") == true, "repeat overflow");
        store.Preferences.Language = "de"; store.Preferences.SpeechListener = "base";
        store.Preferences.ActiveTemplateId = null; template.Name = "Changed";
        store.Preferences.DictionaryReplacements.Clear();
        int count = store.History.Count;
        ClipboardLease.KeptCopy = null;
        release = new();
        release.SetResult("Candle wicks.");
        await queue.TryAgain(one.Id);
        await queue.TryAgain(one.Id);
        Check(active?.Language == "en" && active.SelectedEngine() == SpeechListeners.Whisper && active.Disposed,
            "original language and listener, closed after replay");
        Check(queue.Card?.Words == "Dispatch\nCandle Wix." && queue.Card.Id == one.Id && !File.Exists(one.Audio), "original template and dictionary");
        Check(store.History.Count == count + 1 && store.History[0].Id == one.Id && ClipboardLease.KeptCopy == null, "save once no copy");
        queue.Dismiss(one.Id);
        queue.Delete(one.Id);
        Check(queue.Card?.Id == two.Id && File.Exists(two.Audio), "stale delete");
        release = new();
        retry = queue.TryAgain(two.Id);
        queue.Delete(two.Id);
        release.SetResult("Late reply");
        await retry;
        Check(!File.Exists(two.Audio) && queue.Card?.Id == three.Id && store.History.Count == count+1, "delete during retry");
        queue.Delete(three.Id);
        Check(queue.Card == null && !File.Exists(three.Audio), "delete idle");
        var clock = new Clock();
        var stuck = new TaskCompletionSource<DictationPipeline.Prepared>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken running = default;
        var interrupt = new FailedRecordings(store, (_, token) => { running = token; return stuck.Task; }, clock);
        var last = New(6);
        interrupt.Keep(last, default);
        retry = interrupt.TryAgain(last.Id);
        gate = interrupt.BeginCapture();
        Check(!gate.IsCompleted && !running.IsCancellationRequested && clock.Due == TimeSpan.FromSeconds(2), "two second handoff");
        clock.Fire!();
        await gate.WaitAsync(TimeSpan.FromSeconds(3));
        Check(running.IsCancellationRequested && !retry.IsCompleted, "capture does not wait for a stuck worker");
        stuck.SetResult(new("Stale", null, 1));
        await retry;
        interrupt.EndCapture();
        Check(interrupt.Card is { Trying: false, Reason: "pFlow still has the recording. It is gone when you quit pFlow." }
            && File.Exists(last.Audio) && store.History.Count == count+1, "interrupted retry is not another failure");
        interrupt.End();
        var late = new TaskCompletionSource<DictationPipeline.Prepared>();
        var ignoring = new FailedRecordings(store, (_, _) => late.Task);
        var deleted = New(11); var next = New(12);
        ignoring.Keep(deleted, default); ignoring.Keep(next, default);
        retry = ignoring.TryAgain(deleted.Id);
        ignoring.Delete(deleted.Id);
        Check(!File.Exists(deleted.Audio), "delete immediately even if listener ignores cancellation");
        late.SetResult(new("Late reply", null, 2));
        await retry;
        Check(ignoring.Card?.Id == next.Id && store.History.Count == count+1, "stale callback cannot publish or advance");
        ignoring.End();
        if (!OperatingSystem.IsWindows()) {
            var outside = Directory.CreateDirectory(Path.Combine(root, "outside"));
            var unrelated = Path.Combine(outside.FullName, "audio.wav");
            File.WriteAllBytes(unrelated, [1]);
            Directory.CreateSymbolicLink(Path.Combine(store.DirectoryPath, "recording-" + Guid.NewGuid()), outside.FullName);
            FailedRecordings.Sweep(store.DirectoryPath);
            Check(File.Exists(unrelated), "never sweep through a linked recording folder");
        }
        var other = Directory.CreateDirectory(Path.Combine(store.DirectoryPath, "recording-" + Guid.NewGuid() + "-other"));
        var stale = New(7);
        _ = PFlow.Windows.Program.LoadStartupStore(store.DirectoryPath, new LocalTextModel());
        Check(Directory.Exists(other.FullName), "leave other recording folders alone");
        Check(!File.Exists(stale.Audio) && File.Exists(Path.Combine(store.DirectoryPath, "history.json")), "crash sweep");
        foreach (var reason in Enum.GetValues<PFlow.Windows.Program.Exit>()) {
            var pending = New(8);
            var closed = new TaskCompletionSource<DictationPipeline.Prepared>(TaskCreationOptions.RunContinuationsAsynchronously);
            var exitClock = new Clock();
            bool stopped = false;
            var exits = new FailedRecordings(store, (_, token) => {
                token.Register(() => stopped = true);
                return closed.Task;
            }, exitClock);
            exits.Keep(pending, default);
            retry = exits.TryAgain(pending.Id);
            exitClock.OnWait = () => {
                Check(stopped && File.Exists(pending.Audio) && exitClock.Due == TimeSpan.FromSeconds(1), "stop before drain before delete");
                closed.SetResult(new("Late result", null, 2));
            };
            await PFlow.Windows.Program.ExitWithRecording(exits, reason);
            Check(closed.Task.IsCompleted && exits.Card == null && !File.Exists(pending.Audio), reason.ToString());
            await retry;
            Check(store.History.Count == count+1, "no publication after exit");
        }
        var saveError = New(9);
        var retrySave = new FailedRecordings(store, (_,_) => Task.FromResult(new DictationPipeline.Prepared(
            "Useful words", null, 2, TemplateTakeOutcome.SavedReadyFailed)));
        retrySave.Keep(saveError, default);
        Directory.CreateDirectory(Path.Combine(store.DirectoryPath, "history.json.new"));
        await retrySave.TryAgain(saveError.Id);
        Check(retrySave.Card is { Words: "Useful words", Reason: "Couldn't save to History. Copy your words now.",
            Hint: "pFlow couldn’t finish cleaning up your words. Copy them now." }, "save and cleanup failures keep the words");
        Check(!File.Exists(saveError.Audio), "recording removed after recovery even if save fails");

        var spoken = New(10);
        var spokenPipeline = new DictationPipeline(store, new Whisper { Final = _ => Task.FromResult("Template notes. Call Sam.") },
            new LocalTextModel(), snapshot: spoken.Settings);
        spoken.Settings.Templates = [new() { Name = "Notes" }];
        var formatted = await spokenPipeline.Prepare(spoken.Audio, 2, spoken.Folder, (_,_)=>{}, default);
        Check(formatted.Text == "Notes\nCall Sam.", "spoken template used on retry");
        var empty = new FailedRecordings(store, (_,_) => Task.FromResult(new DictationPipeline.Prepared("",null,0)));
        empty.Keep(spoken, default);
        await empty.TryAgain(spoken.Id);
        Check(empty.Card?.Reason.StartsWith("Still no words.") == true && File.Exists(spoken.Audio), "empty retry keeps recording");
        var broken = new DictationPipeline(store, new Whisper { Final = _ => Task.FromResult("Plain words") },
            new LocalTextModel { FailAvailability = true }, snapshot: spoken.Settings);
        var plain = await broken.Prepare(spoken.Audio, 2, spoken.Folder, (_,_)=>{}, default);
        Check(plain.Text == "Plain words" && plain.TemplateOutcome == TemplateTakeOutcome.SavedReadyFailed, "plain after cleanup error");
        empty.End();
        Console.WriteLine($"failed recording: {checks} checks PASS");
    }
}
