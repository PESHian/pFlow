using System.Runtime.InteropServices;

namespace PFlow.Windows;

internal enum FolderUse { Elsewhere, Here, OtherSession, CannotInspect }

internal static class RunningCopy
{
    internal static FolderUse Check(string folder, string? path, int session, int current)
    {
        if (path == null) return session == current ? FolderUse.CannotInspect : FolderUse.Elsewhere;
        if (!UninstallEntry.RunsFrom(path, folder)) return FolderUse.Elsewhere;
        return session == current ? FolderUse.Here : FolderUse.OtherSession;
    }

    internal static FolderUse Check(string folder, Process process)
    {
        using var self = Process.GetCurrentProcess();
        int session;
        try { session = process.SessionId; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return FolderUse.CannotInspect; }
        return Check(folder, CloseRunning.PathOf(process), session, self.SessionId);
    }
}

internal static class PreviousInstalls
{
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    internal static void AfterStart(Func<bool> busy, Action<string> log) => _ = Task.Run(async () => {
        try {
            // The helper watches for an early exit for two seconds before accepting the restart.
            await Task.Delay(5000);
            if (busy() || SHGetKnownFolderPath(new Guid("5CD7AEE2-2219-4A67-B85D-6C9CE15660CB"), 0, IntPtr.Zero, out var raw) != 0) return;
            string? programs;
            try { programs = Marshal.PtrToStringUni(raw); } finally { Marshal.FreeCoTaskMem(raw); }
            if (programs != null) Sweep(programs, Environment.ProcessPath, PreviousFiles.For, Running, busy, log);
        } catch { } // Maintenance is optional. An unreadable tree can wait until another start.
    });

    static bool Running(string folder, IEnumerable<string> files)
    {
        foreach (var exe in files.Where(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe))) {
                using (process) {
                    if (RunningCopy.Check(folder, process) != FolderUse.Elsewhere) return true;
                }
            }
        }
        return false;
    }

    static void Ordinary(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
    }

    internal static void Sweep(string programs, string? me, Func<string, bool, HashSet<string>?> inventory,
        Func<string, IEnumerable<string>, bool> running, Func<bool> busy, Action<string> log)
    {
        var parent = new DirectoryInfo(programs);
        string install = Path.Combine(parent.FullName, "pFlow");
        if (!string.Equals(me, Path.Combine(install, "pFlow.exe"), StringComparison.OrdinalIgnoreCase)) return;
        for (var dir = parent; dir != null; dir = dir.Parent) Ordinary(dir.FullName);
        Ordinary(install);
        using var transaction = InstallLock.Enter(InstallLock.Swap);
        if (transaction == null) return;
        string record = Path.Combine(install, "previous-install.txt");
        string? keep = null;
        foreach (string file in new[] { record, install + ".rollback" }) {
            if (!File.Exists(file)) continue;
            Ordinary(file);
            if (new FileInfo(file).Length > 80) continue;
            string name = File.ReadAllText(file).TrimEnd('\r', '\n');
            if (UninstallEntry.IsPrevious(name) && Directory.Exists(Path.Combine(programs, name))) { keep = name; break; }
        }
        var dirs = parent.GetDirectories();
        var previous = dirs.Where(d => UninstallEntry.IsPrevious(d.Name)).ToArray();
        bool recorded = previous.Any(d => d.Name.Equals(keep, StringComparison.OrdinalIgnoreCase));
        var latest = previous.Select(d => d.CreationTimeUtc).DefaultIfEmpty().Max();
        foreach (var dir in dirs) {
            if (busy()) return;
            bool removing = UninstallEntry.IsRemoving(dir.Name);
            bool staging = UninstallEntry.IsStaging(dir.Name);
            if (!removing && !staging && (!UninstallEntry.IsPrevious(dir.Name) ||
                (recorded ? dir.Name.Equals(keep, StringComparison.OrdinalIgnoreCase) : dir.CreationTimeUtc == latest))) continue;
            try {
                string path = dir.FullName;
                var first = Inspect(path, removing || staging, inventory);
                if (busy()) return;
                if (running(path, first.Keys)) { log($"kept {dir.Name} possibly in use"); continue; }
                if (!removing) {
                    string target = Path.Combine(parent.FullName, "pFlow.removing-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(path, target);
                    path = target;
                }
                var final = Inspect(path, true, inventory);
                if (!first.SequenceEqual(final) || running(path, final.Keys)) { log($"kept {dir.Name} changed or in use"); continue; }
                // Never recurse into anything discovered later. Delete the version witness last,
                // so an interrupted removal can still be checked against its original catalogue.
                foreach (string name in final.Keys.OrderBy(n => n == Marker ? 2 : n == "pFlow.exe" ? 1 : 0).ThenByDescending(n => n.Length)) {
                    if (busy()) return;
                    string entry = Path.Combine(path, name);
                    for (var p = entry; p != null; p = Path.GetDirectoryName(p)) Ordinary(p);
                    if (final[name].Size < 0) Directory.Delete(entry);
                    else {
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(entry, attributes & ~FileAttributes.ReadOnly);
                        File.Delete(entry);
                    }
                }
                Directory.Delete(path);
                log($"removed {dir.Name} entries={final.Count} bytes={final.Values.Sum(v => Math.Max(0, v.Size))}");
            } catch (Exception error) { log($"kept {dir.Name} check or removal failed {error.GetType().Name}"); }
        }
    }

    const string Marker = "staging-version.txt";

    static SortedDictionary<string, (long Size, long Time)> Inspect(string path, bool removing, Func<string, bool, HashSet<string>?> inventory)
    {
        var entries = new SortedDictionary<string, (long Size, long Time)>(StringComparer.Ordinal);
        Ordinary(path);
        string exe = Path.Combine(path, "pFlow.exe");
        if (UninstallEntry.IsRemoving(Path.GetFileName(path)) && !Directory.EnumerateFileSystemEntries(path).Any()) return entries;
        string marker = Path.Combine(path, Marker);
        HashSet<string> files;
        if (removing && File.Exists(marker)) {
            Ordinary(marker);
            if (new FileInfo(marker).Length > 64 || File.ReadAllText(marker).Split('|') is not [var number, var arch])
                throw new IOException();
            files = PreviousFiles.For(Version.Parse(number), arch, partial: true) ?? throw new IOException();
            files.Add(Marker);
        } else {
            Ordinary(exe);
            files = inventory(exe, removing) ?? throw new IOException();
        }
        var dirs = files.SelectMany(name => name.Select((c, i) => c == '/' ? name[..i] : null).OfType<string>()).ToHashSet();
        void Visit(DirectoryInfo folder)
        {
            foreach (var entry in folder.EnumerateFileSystemInfos()) {
                Ordinary(entry.FullName);
                string name = Path.GetRelativePath(path, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                if (entry is DirectoryInfo child) {
                    if (!dirs.Contains(name)) throw new IOException();
                    entries.Add(name, (-1, 0)); // NTFS can refresh a directory timestamp on rename.
                    Visit(child);
                } else {
                    if (!files.Contains(name)) throw new IOException();
                    using var handle = File.Open(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.None);
                    entries.Add(name, (handle.Length, File.GetLastWriteTimeUtc(handle.SafeFileHandle).Ticks));
                }
            }
        }
        Visit(new DirectoryInfo(path));
        if (!removing && !files.All(entries.ContainsKey)) throw new IOException();
        return entries;
    }
}
