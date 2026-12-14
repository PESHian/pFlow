namespace PFlow.Windows;

internal sealed partial class Program
{
    readonly TaskCompletionSource drain = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int teardowns, shutdowns;
    Task TearDown() { teardowns++; return drain.Task; }
    void Shutdown() => shutdowns++;

    internal static async Task CheckQuit()
    {
        var app = new Program();
        var first = app.QuitOnce();
        var second = app.QuitOnce();
        if (app.teardowns != 1 || app.shutdowns != 0) throw new Exception("second Quit reentered teardown");
        app.drain.SetResult();
        await Task.WhenAll(first, second);
        if (app.shutdowns != 1) throw new Exception("expected one shutdown");

        var failed = new Program();
        failed.drain.SetException(new IOException("take file still open"));
        try { await failed.QuitOnce(); } catch (IOException) { }
        await failed.QuitOnce();
        if (failed.shutdowns != 1 || failed.teardowns != 1) throw new Exception("failed teardown must still shut down once");
        Console.WriteLine("quit: repeated and failed teardown PASS");
    }
}
