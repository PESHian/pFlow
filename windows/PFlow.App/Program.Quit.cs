namespace PFlow.Windows;

internal sealed partial class Program
{
    public Program() => SessionEnding += (_, _) => EndSessions();

    bool quitting;
    FailedRecordings? failures;

    void EndSessions()
    {
        quitting = true;
        failures?.End();
    }

    async Task QuitOnce(int deadlineMs = 2500)
    {
        if (quitting) return;
        EndSessions();
        // Leave time before older installers reach their four-second limit.
        // OnExit aborts any engine that didn't finish draining.
        try { await TearDown().WaitAsync(TimeSpan.FromMilliseconds(deadlineMs)); }
        catch (TimeoutException) { }
        finally { Shutdown(); }
    }
}
