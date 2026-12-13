using PFlow.Core;

static class ParakeetPiecesChecks
{
    public static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
        const int rate = 16000;
        short[] Voice(int seconds) => Enumerable.Repeat((short)2000, seconds * rate).ToArray();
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
        async Task<string?> Request(float[] samples, CancellationToken token) {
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
        shortTake.Append(Voice(20)); int whole = 0;
        string Whole() { whole++; return "full"; }
        Check((await shortTake.Finish(20 * rate, default) ?? Whole()) == "full" && whole == 1 && calls == 3, "short take uses whole once");
        var failed = new ParakeetPieces((_, _) => throw new IOException(), default);
        Pause(failed); failed.Append(Voice(3));
        Check((await failed.Finish(345 * rate / 10, default) ?? Whole()) == "full" && whole == 2, "failed piece uses whole");
        using var cancel = new CancellationTokenSource();
        var canceled = new ParakeetPieces(Request, cancel.Token);
        Pause(canceled); cancel.Cancel();
        try { await canceled.Finish(315 * rate / 10, default); throw new Exception("canceled text returned"); }
        catch (OperationCanceledException) { Check(true, "cancel discards"); }
        Console.WriteLine($"{checks} Parakeet piece checks passed");
    }
}
