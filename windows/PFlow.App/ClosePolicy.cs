namespace PFlow.Windows;

// Shared by Setup and the newer copy. The running app already understands
// the uninstall quit request. Only the separate uninstall command removes anything.
internal static class ClosePolicy
{
    internal enum Stage { Waiting, Slow, Older }
    internal enum Choice { Wait, Stop, Force }

    internal static bool Run(Version? version, Func<int, bool> exited, Action request, Func<Stage, Choice> show,
        Action force, Func<long> now)
    {
        bool listens = version == null || version >= new Version(0, 1, 20);
        long start = now(), next = start;
        while (!exited(0)) {
            long elapsed = now() - start;
            if (listens && now() >= next) {
                request();
                // A .55 receiver stops waiting after 85 seconds. Keep watching and
                // renew the request while the person has chosen to wait.
                next = version == null || version >= new Version(2026, 1, 55) ? now() + 90000 : long.MaxValue;
            }
            if (!listens || elapsed >= 1000) {
                var answer = show(!listens ? Stage.Older : elapsed < 90000 ? Stage.Waiting : Stage.Slow);
                if (answer == Choice.Stop) return false;
                if (answer == Choice.Force) {
                    if (!exited(0)) force();
                    if (!exited(5000)) throw new IOException();
                    return true;
                }
            }
            if (exited(100)) return true;
        }
        return true;
    }

    // Older listeners finish quitting even after the person cancels the install.
    internal static Func<bool>? Watch(Version? version, Func<int, bool> exited) =>
        version != null && (version < new Version(0, 1, 20) || version >= new Version(2026, 1, 55)) ? null : () => exited(95000);

    internal static void Restore(Func<bool>? watch, bool closed, Action reopen, Func<IDisposable?> enter)
    {
        if (watch?.Invoke() != true && !closed) return;
        using var installer = enter();
        if (installer != null) reopen();
    }

    internal static async Task<bool> Ready(Func<bool> busy, Func<bool> requested, Func<int, Task> delay)
    {
        for (int i = 0; i < 170 && busy() && requested(); i++) await delay(500);
        return requested() && !busy();
    }
}
