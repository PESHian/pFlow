using PFlow.Windows;

static class RecoveryChecks
{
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
        foreach (string mode in new[] { "empty", "empty then error", "no request", "crash", "timeout", "cancel late", "live" }) {
            using var cancel = new CancellationTokenSource();
            var worker = new Whisper();
            worker.Final = token => {
                if (mode != "no request") worker.Finals.Attempted = true;
                if (mode is "empty then error" or "empty") worker.Finals.Answer("");
                if (mode == "cancel late") cancel.Cancel();
                if (mode == "timeout") throw new OperationCanceledException();
                throw new IOException();
            };
            var test = new DictationPipeline(store, worker, new LocalTextModel());
            try {
                var live = await test.Run("audio.wav", 2, new InsertionTarget(""), root, IntPtr.Zero, (_,_)=>{},cancel.Token,
                    mode == "live" ? "Partial words" : null);
                Check(mode == "live" && live.Prompt?.Text == "Partial words", "preserve live words");
            } catch (RecognitionFailure error) {
                Check(error.Retryable == (mode is "timeout" or "crash") && mode != "cancel late", mode);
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
        await queue.TryAgain(one.Id);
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
        var last = New(6); queue.Keep(last, default);
        release = new();
        retry = queue.TryAgain(last.Id);
        queue.End();
        release.SetResult("Late reply");
        await retry;
        Check(!File.Exists(last.Audio) && queue.Card == null && store.History.Count == count+1, "quit during retry");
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
        var stale = New(7);
        _ = PFlow.Windows.Program.LoadStartupStore(store.DirectoryPath, new LocalTextModel());
        Check(!File.Exists(stale.Audio) && File.Exists(Path.Combine(store.DirectoryPath, "history.json")), "crash sweep");
        foreach (bool update in new[] { false, true }) {
            var pending = New(8);
            var exits = new FailedRecordings(store, (_,_) => throw new Exception());
            exits.Keep(pending, default);
            await PFlow.Windows.Program.ExitWithRecording(exits, update);
            Check(exits.Card == null && !File.Exists(pending.Audio), update ? "update quit" : "sign out");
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
        empty.End();
        Console.WriteLine($"failed recording: {checks} checks PASS");
    }
}
