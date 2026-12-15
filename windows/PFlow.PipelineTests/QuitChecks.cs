namespace PFlow.Windows;

internal sealed partial class Program
{
    readonly TaskCompletionSource drain = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int teardowns, shutdowns;
    Task TearDown() { teardowns++; return drain.Task; }
    void Shutdown() => shutdowns++;

    internal enum Exit { Logoff, Shutdown, Update }
    event Action<object, Exit>? SessionEnding;
    internal static async Task ExitWithRecording(FailedRecordings queue, Exit reason)
    {
        var app = new Program { failures = queue };
        if (reason == Exit.Update) {
            app.drain.SetResult();
            await app.QuitOnce();
        } else app.SessionEnding?.Invoke(app, reason); // Before OnExit or the startup sweep.
    }

    internal static async Task CheckQuit()
    {
        var app = new Program();
        var first = app.QuitOnce(1000);
        var second = app.QuitOnce();
        if (app.teardowns != 1 || app.shutdowns != 0) throw new Exception("second Quit reentered teardown");
        await Task.Delay(30);
        if (app.shutdowns != 0) throw new Exception("slow teardown cut short");
        app.drain.SetResult();
        await Task.WhenAll(first, second);
        if (app.shutdowns != 1) throw new Exception("expected one shutdown");

        var stuck = new Program();
        var elapsed = Stopwatch.StartNew();
        var wait = stuck.QuitOnce(60);
        await stuck.QuitOnce();
        await wait.WaitAsync(TimeSpan.FromSeconds(2));
        if (elapsed.ElapsedMilliseconds < 45 || stuck.shutdowns != 1 || stuck.teardowns != 1 || stuck.drain.Task.IsCompleted)
            throw new Exception("stuck teardown must get its deadline, then shut down once");
        stuck.drain.SetResult();
        await stuck.QuitOnce();
        if (stuck.shutdowns != 1) throw new Exception("late completion repeated shutdown");

        var failed = new Program();
        failed.drain.SetException(new IOException("take file still open"));
        try { await failed.QuitOnce(); } catch (IOException) { }
        await failed.QuitOnce();
        if (failed.shutdowns != 1 || failed.teardowns != 1) throw new Exception("failed teardown must still shut down once");
        Console.WriteLine("quit: repeated, slow, stuck and failed teardown PASS");
    }
}
