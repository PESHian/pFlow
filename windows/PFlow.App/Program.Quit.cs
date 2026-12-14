namespace PFlow.Windows;

internal sealed partial class Program
{
    bool quitting;

    async Task QuitOnce()
    {
        if (quitting) return;
        quitting = true;
        try { await TearDown(); }
        finally { Shutdown(); }
    }
}
