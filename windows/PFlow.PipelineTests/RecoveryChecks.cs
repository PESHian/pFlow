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
        foreach (string mode in new[] { "tap", "breath", "quiet", "empty then error", "no request", "crash", "timeout",
            "cancel late", "live", "both error", "only primary error", "GPU empty", "piece then error", "piece then words", "all pieces empty" }) {
            using var cancel = new CancellationTokenSource();
            var worker = new Whisper();
            async Task<string> Backup() {
                if (mode == "only primary error") throw new IOException();
                if (mode == "GPU empty") worker.Finals.GpuEmpty();
                var reply = await worker.Finals.Whisper<int>(() => {
                    if (mode == "cancel late") cancel.Cancel();
                    if (mode == "timeout") throw new OperationCanceledException();
                    if (mode is "tap" or "breath" or "quiet") return Task.FromResult((mode == "breath" ? " " : "", 0));
                    throw new IOException();
                });
                return reply.Text;
            }
            int requests = 0;
            async Task<string?> Request() {
                var reply = await worker.Finals.ParakeetRequest(() => {
                    requests++;
                    if (mode is "both error" or "only primary error" || (mode == "piece then error" && requests > 1)) throw new IOException();
                    return Task.FromResult((mode == "piece then words" && requests > 1 ? "Useful words" : "", 0d));
                });
                return reply.Text;
            }
            var pieces = new ParakeetPieces((_, _, _) => Request(), cancel.Token);
            const int samples = 32 * 16000;
            if (mode.StartsWith("piece") || mode == "all pieces empty") pieces.Append(new short[samples]);
            worker.Final = token => mode == "no request" ? throw new IOException() : SpeechListeners.Finish(
                mode is "empty then error" or "both error" or "only primary error" || pieces.Cuts > 0, true,
                () => worker.Finals.Parakeet(pieces, samples, Request, _ => {}, token), Backup, _ => {}, token);
            var test = new DictationPipeline(store, worker, new LocalTextModel());
            try {
                if (mode == "piece then words") {
                    var good = await test.Prepare("audio.wav", 32, root, (_,_)=>{}, cancel.Token);
                    Check(good.Text.Contains("Useful words") && requests == 2, "empty scrap never loses words");
                    continue;
                }
                var live = await test.Run("audio.wav", 2, new InsertionTarget(""), root, IntPtr.Zero, (_,_)=>{},cancel.Token,
                    mode == "live" ? "Partial words" : null);
                Check(mode == "live" && live.Prompt?.Text == "Partial words", "preserve live words");
            } catch (RecognitionFailure error) {
                var cards = new FailedRecordings(store, (_,_) => throw new Exception());
                if (error.Retryable) cards.Keep(FailedTake.Capture(store, new InsertionTarget(""), SpeechListeners.Base), cancel.Token);
                Check((cards.Card != null) == (mode is "timeout" or "crash" or "both error" or "only primary error" or "piece then error") && mode != "cancel late", mode);
                if (mode == "piece then error") Check(requests == 3, "empty then two worker failures");
            } catch (OperationCanceledException) { Check(mode == "cancel late", "late cancellation"); }
        }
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
        foreach (bool update in new[] { false, true }) {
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
            await PFlow.Windows.Program.ExitWithRecording(exits, update);
            Check(closed.Task.IsCompleted && exits.Card == null && !File.Exists(pending.Audio), update ? "update quit" : "sign out");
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
