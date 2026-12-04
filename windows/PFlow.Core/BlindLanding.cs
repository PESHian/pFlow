namespace PFlow.Core;

/// Select only the changed tail; prove that tail belongs to this take before replacing it.
public static class BlindLanding
{
    public static async Task<bool> Run(string typed, string final, Func<bool> safe,
        Func<int, bool> select, Func<Task<string?>> copy, Func<string, Task> paste, Action collapse, Func<Task> restore, Func<bool>? dispatched = null, Func<bool>? cleanupSafe = null)
    {
        try { return await Apply(typed, final, safe, select, copy, paste, collapse, dispatched, cleanupSafe); }
        finally { await restore(); }
    }
    static async Task<bool> Apply(string typed, string final, Func<bool> safe,
        Func<int, bool> select, Func<Task<string?>> copy, Func<string, Task> paste, Action collapse, Func<bool>? dispatched, Func<bool>? cleanupSafe)
    {
        if (!safe()) return false;
        var plan = BlindLive.Plan(typed, final);
        if (plan.PasteText.Length == 0) return false;
        bool highlighted = false;
        try {
            if (plan.SelectCount > 0) {
                if (!safe()) return false;
                highlighted = true;
                if (!select(plan.SelectCount)) return false;
                string? copied = await copy();
                if (copied == null || !BlindLive.Matches(copied, typed[^plan.SelectCount..])) return false;
            }
            if (!safe()) return false;
            await paste(plan.PasteText);
            highlighted = false;
            return true;
        } finally { if (highlighted && dispatched?.Invoke() != true && (cleanupSafe ?? safe)()) collapse(); }
    }
}
