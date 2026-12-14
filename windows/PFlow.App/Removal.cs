namespace PFlow.Windows;

// Independent failures must not hide one another or leave unrelated personal data behind.
internal sealed class Removal
{
    readonly List<string> left = [];
    internal bool Complete => left.Count == 0;
    internal string Message => Complete ? UninstallEntry.Done : string.Join(Environment.NewLine, left);
    internal void LiveWordsStayed() => left.Add("To finish removing pFlow, uninstall “pFlow Live Words” in Windows Settings > Apps > Installed apps.");
    internal void Attempt(Action action, string? message = null)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            string line = message ?? "pFlow could not be removed completely: " + PrivateLog.Scrub(e.Message);
            if (!left.Contains(line)) left.Add(line);
        }
    }
    internal void DeleteData(string data)
    {
        if (!Directory.Exists(data)) return;
        string listeners = Path.Combine(data, "Listeners");
        Attempt(() => ListenerStore.RemoveForUninstall(data),
            $"pFlow couldn’t remove all the listener files. The remaining files are in {listeners}.");
        string note = $"pFlow couldn’t remove all your data. The remaining files are in {data}.";
        Attempt(() => {
            foreach (var entry in new DirectoryInfo(data).EnumerateFileSystemInfos()) {
                if (entry.Name.Equals("Listeners", StringComparison.OrdinalIgnoreCase)) continue;
                Attempt(() => {
                    if (entry is DirectoryInfo directory) directory.Delete(true);
                    else entry.Delete();
                }, note);
            }
            if (!Directory.Exists(listeners)) Directory.Delete(data);
        }, note);
    }
}
