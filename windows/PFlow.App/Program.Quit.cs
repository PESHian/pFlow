namespace PFlow.Windows;

internal sealed partial class Program
{
    bool quitting;

    async Task QuitOnce(int deadlineMs = 2500)
    {
        if (quitting) return;
        quitting = true;
        // Leave time before Setup and takeover reach their four-second limit.
        // OnExit aborts any engine that didn't finish draining.
        try { await TearDown().WaitAsync(TimeSpan.FromMilliseconds(deadlineMs)); }
        catch (TimeoutException) { }
        finally { Shutdown(); }
    }
}
