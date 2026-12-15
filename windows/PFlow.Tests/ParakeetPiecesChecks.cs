using PFlow.Core;

static class ParakeetPiecesChecks
{
    public static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
        const int rate = 16000;
        short[] Voice(int seconds) => Enumerable.Repeat((short)2000, seconds * rate).ToArray();
        // Two pauses around a forced cut. Nonconstant samples expose a shifted boundary.
        var input = new short[126 * rate];
        for (int i = 0; i < input.Length; i++) input[i] = (short)(1000 + i % 12347);
        Array.Clear(input, 31 * rate, rate / 2);
        Array.Clear(input, 86 * rate + rate / 20, rate / 10);
        Array.Clear(input, 118 * rate, rate / 2);
        string wav = Path.GetTempFileName();
        try {
            using (var output = File.Create(wav)) {
                output.Position = 44;
                output.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(input.AsSpan()));
            }
            int offset = 0;
            var replay = new ParakeetPieces((samples, _, _) => {
                foreach (float sample in samples)
                    if (sample != input[offset++] / 32768f) throw new Exception("replay skipped or repeated samples");
                return Task.FromResult<string?>("ok");
            }, default);
            await replay.ReadRecording(wav, default);
            Check(await replay.Finish(input.Length, default) != null && offset == input.Length, "replay reads exact recording in pieces");
        } finally { File.Delete(wav); }
        // MemoryStream reads synchronously. The only reason to stop reading is the pending piece.
        using (var audio = new MemoryStream(new byte[44 + 64 * rate * 2])) {
            var held = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var limited = new ParakeetPieces((_, _, _) => held.Task, default);
            var reading = limited.ReadRecording(audio, default);
            Check(!reading.IsCompleted && audio.Position < audio.Length && limited.Cuts == 1, "wait for each piece before reading more");
            held.SetResult("ok");
            await reading;
            Check(limited.Cuts == 2, "resume after worker answers");
        }
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int consumed = 0;
        var memory = new ParakeetPieces((samples, _, _) => {
            foreach (var sample in samples)
                if (sample != input[consumed++] / 32768f) throw new Exception("PCM mismatch");
            return gate.Task;
        }, default);
        var feeding = memory.FeedAsync(input, default);
        Check(!feeding.IsCompleted && memory.Cuts == 1, "PCM waits for the listener");
        gate.SetResult("ok");
        await feeding;
        Check(await memory.Finish(input.Length, default) != null && consumed == input.Length, "PCM and WAV partition equally");
        try { await memory.FeedAsync(input, new CancellationToken(true)); throw new Exception("ignored replay cancel"); }
        catch (OperationCanceledException) { }
        var quiet = new ParakeetPieces((_, _, _) => Task.FromResult<string?>(""), default);
        quiet.Append(new short[32 * rate]);
        Check(await quiet.Finish(32 * rate, default) == "", "completed quiet recording is empty, not a worker failure");
        var coverage = new FinishedPiecePlanner(parakeet: true);
        coverage.Append(input);
        var piecesOut = new List<FinishedPiece>();
        while (coverage.Next() is { } part) {
            Check(part.Start == (piecesOut.LastOrDefault()?.End ?? 0), "piece starts at previous end");
            piecesOut.Add(part);
        }
        long end = piecesOut.Last().End;
        Check(coverage.Tail(end - 1) == null && coverage.Tail(input.LongLength + 1) == null,
            "reject tail before last piece or beyond captured samples");
        foreach (long kept in new[] { end, end + 1, input.LongLength - 317, input.LongLength }) {
            var tail = coverage.Tail(kept)!;
            Check(tail.Start == end && tail.End == kept, "tail spans exactly the kept remainder");
            Check(piecesOut.Append(tail).SelectMany(p => p.Samples)
                .SequenceEqual(input.Take((int)kept).Select(sample => sample / 32768f)), "sample-for-sample partition");
        }
        Check(piecesOut.Count == 3 && piecesOut[1].End is >= 86 * rate and < 87 * rate, "forced cut between pauses");
        var planner = new FinishedPiecePlanner(parakeet: true);
        planner.Append(Voice(29)); planner.Append(new short[rate]);
        Check(planner.Next() == null, "wait for 30 seconds");
        planner.Append(Voice(1)); planner.Append(new short[rate * 3 / 10]);
        var cut = planner.Next();
        Check(cut != null && cut.End >= 31 * rate && cut.End <= 31.3 * rate, "first pause");
        var full = Voice(60);
        Array.Clear(full, 55 * rate, rate / 10);
        var forced = new FinishedPiecePlanner(parakeet: true); forced.Append(full);
        Check(forced.Next() is { } low && low.End >= 55 * rate && low.End <= 55.1 * rate, "quietest of last ten seconds");
        int calls = 0, active = 0, peak = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string?> Request(float[] samples, bool restart, CancellationToken token) {
            peak = Math.Max(peak, Interlocked.Increment(ref active));
            int index = ++calls;
            entered.TrySetResult();
            try { if (index == 1) await first.Task.WaitAsync(token); return " word" + index + " "; }
            finally { Interlocked.Decrement(ref active); }
        }
        var pieces = new ParakeetPieces(Request, default);
        void Pause(ParakeetPieces p) { p.Append(Voice(31)); p.Append(new short[rate / 2]); }
        Pause(pieces);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Pause(pieces); pieces.Append(Voice(2));
        Check(calls == 1, "only one request in flight");
        first.SetResult();
        var answer = await pieces.Finish(65 * rate, default);
        Check(peak == 1 && answer == "word1 word2 word3", "ordered replies and final tail");
        var shortTake = new ParakeetPieces(Request, default);
        shortTake.Append(Voice(20));
        int wholeCalls = 0, backupCalls = 0;
        Task<string> Route(ParakeetPieces? job, long kept) => SpeechListeners.Finish(true, true,
            () => ParakeetPieces.FinishRecording(job, kept, () => { wholeCalls++; return Task.FromResult<string?>("whole"); }, _ => { }, default),
            () => { backupCalls++; return Task.FromResult("backup"); }, _ => { }, default);
        Check(await Route(shortTake, 20 * rate) == "whole" && wholeCalls == 1, "short audio uses one full request");
        Check(await Route(null, 300 * rate) == "whole" && wholeCalls == 2, "five minutes allowed");
        Check(await Route(null, 300 * rate + 1) == "backup" && wholeCalls == 2 && backupCalls == 1, "over five minutes skips whole Parakeet");
        foreach (bool tailFails in new[] { false, true }) {
            var attempts = new List<(float[] Audio, bool Restart)>();
            var retry = new ParakeetPieces((samples, restart, _) => {
                attempts.Add((samples, restart));
                bool tail = samples.Length < 10 * rate;
                if (tail == tailFails && !restart) return Task.FromResult<string?>(tail ? null : "");
                return Task.FromResult<string?>(tail ? "second" : "first");
            }, default);
            Pause(retry); retry.Append(Voice(3));
            Check(await Route(retry, 345 * rate / 10) == "first second", "continue after successful retry");
            int i = tailFails ? 1 : 0;
            Check(attempts.Count == 3 && attempts.Count(a => a.Restart) == 1 && attempts[i+1].Restart &&
                ReferenceEquals(attempts[i].Audio, attempts[i+1].Audio), "restart for exactly the same samples");
        }
        int failures = 0;
        var failed = new ParakeetPieces((_, _, _) => { failures++; throw new IOException(); }, default);
        Pause(failed); failed.Append(Voice(3));
        Check(await Route(failed, 345 * rate / 10) == "backup" && failures == 2 && backupCalls == 2 && wholeCalls == 2,
            "two failures go directly to whole Whisper even below five minutes");
        using var stopped = new CancellationTokenSource();
        int canceledCalls = 0;
        var interrupted = new ParakeetPieces((_, _, _) => {
            canceledCalls++; stopped.Cancel(); return Task.FromResult<string?>(null);
        }, stopped.Token);
        Pause(interrupted);
        try { await interrupted.Finish(315 * rate / 10, default); throw new Exception("canceled text returned"); }
        catch (OperationCanceledException) { Check(canceledCalls == 1, "cancel prevents restart"); }
        using var cancel = new CancellationTokenSource();
        var canceled = new ParakeetPieces(Request, cancel.Token);
        Pause(canceled); cancel.Cancel();
        try { await canceled.Finish(315 * rate / 10, default); throw new Exception("canceled text returned"); }
        catch (OperationCanceledException) { Check(true, "cancel discards"); }
        Console.WriteLine($"{checks} Parakeet piece checks passed");
    }
}
