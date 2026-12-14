using PFlow.Windows;

static class PreviousChecks
{
    public static void Run(string scratch)
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Retention: " + label);
            checks++;
        }
        foreach (var (machine, count) in new[] { ("arm64", 719), ("amd64", 737), ("i386", 496) }) {
            var old = PreviousFiles.For(new Version(0, 1, 42), machine)!;
            Check(old.Count == count + 2 && !old.Contains("sounds/sounds.json") && old.Contains("BUILD.txt"), machine);
            var current = PreviousFiles.For(new Version(2026, 1, 52), machine)!;
            Check(current.Contains("sounds/sounds.json") && !current.Contains("BUILD.txt") && !current.Contains("text-engine/ggml-rpc.dll"), machine);
        }
        Check(PreviousFiles.For(new Version(2026, 1, 54), "arm64") == null, "future");
        string programs = Directory.CreateDirectory(Path.Combine(scratch, "Programs")).FullName;
        string app = Directory.CreateDirectory(Path.Combine(programs, "pFlow")).FullName;
        string exe = Path.Combine(app, "pFlow.exe"), record = Path.Combine(app, "previous-install.txt");
        string[] files = ["pFlow.exe", "pFlow.dll", "engine/pflow-whisper.exe"];
        string Make(string? name = null)
        {
            string folder = Path.Combine(programs, name ?? "pFlow.previous-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, "engine"));
            foreach (string file in files) File.WriteAllText(Path.Combine(folder, file), "program");
            return folder;
        }
        bool busy = false;
        string? running = null;
        HashSet<string>? Inventory(string path, bool _) => File.ReadAllText(path) == "program" ? files.ToHashSet() : null;
        void Sweep(string? path = null) => PreviousInstalls.Sweep(programs, path ?? exe, Inventory,
            (folder, _) => folder == running, () => busy, _ => { });
        string[] Backups() => Directory.GetDirectories(programs).Where(p => p != app).ToArray();
        string keep = Make();
        for (int i = 0; i < 10; i++) {
            var old = keep;
            keep = Make();
            File.WriteAllText(record, Path.GetFileName(keep));
            Sweep();
            Check(Backups().SequenceEqual([keep]) && !Directory.Exists(old), "update " + i);
        }
        var newer = Make();
        Sweep(Path.Combine(scratch, "pFlow.exe"));
        Check(Backups().Length == 2, "portable copy");
        busy = true; Sweep(); busy = false;
        Check(Backups().Length == 2, "not ready");
        Sweep();
        Check(Backups().SequenceEqual([keep]), "record beats a newer folder");
        foreach (bool stale in new[] { false, true }) {
            if (stale) File.WriteAllText(record, Path.GetFileName(newer)); else File.Delete(record);
            Thread.Sleep(30);
            var latest = Make();
            if (OperatingSystem.IsWindows()) Directory.SetCreationTimeUtc(keep, DateTime.UtcNow.AddDays(-1));
            Sweep();
            Check(Backups().SequenceEqual([latest]), stale ? "stale record" : "no record");
            keep = latest;
        }
        if (OperatingSystem.IsWindows()) {
            var tied = Make();
            Directory.SetCreationTimeUtc(tied, Directory.GetCreationTimeUtc(keep));
            Sweep();
            Check(Backups().Length == 2, "creation tie");
        }
        File.WriteAllText(record, Path.GetFileName(keep));
        var changed = Make();
        PreviousInstalls.Sweep(programs, exe, Inventory, (folder, _) => {
            if (folder == changed) File.AppendAllText(Path.Combine(folder, "pFlow.dll"), "changed");
            return false;
        }, () => false, _ => { });
        var interrupted = Directory.GetDirectories(programs, "pFlow.removing-*").Single();
        Check(files.All(f => File.Exists(Path.Combine(interrupted, f))), "changed after inventory");
        File.WriteAllText(Path.Combine(interrupted, "owner.txt"), "unrecognized");
        var foreign = Make("Other");
        var similar = Make("pFlow.previous-" + new string('z', 32));
        var partial = Make("pFlow.removing-" + Guid.NewGuid().ToString("N"));
        File.Delete(Path.Combine(partial, files[1]));
        var unknown = Make();
        var added = Path.Combine(unknown, "engine/personal.txt");
        File.WriteAllText(added, "leave me");
        var extraDir = Make(); Directory.CreateDirectory(Path.Combine(extraDir, "photos"));
        var future = Make(); File.WriteAllText(Path.Combine(future, files[0]), "future");
        var locked = Make();
        running = Make();
        using (File.Open(Path.Combine(locked, files[1]), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Sweep();
        Check(Directory.Exists(locked), "locked file");
        Check(Directory.Exists(running), "running copy");
        Check(!Directory.Exists(partial), "interrupted delete");
        Check(files.All(f => File.Exists(Path.Combine(interrupted, f))), "unknown file protects interrupted removal");
        Check(File.Exists(added) && files.All(f => File.Exists(Path.Combine(unknown, f))), "unknown file protects entire tree");
        foreach (var path in new[] { foreign, similar, extraDir, future, keep }) Check(Directory.Exists(path), Path.GetFileName(path));
        running = null;
        var link = Path.Combine(programs, "pFlow.previous-" + Guid.NewGuid().ToString("N"));
        var nested = Make();
        Directory.Delete(Path.Combine(nested, "engine"), true);
        void Link(string target, string source)
        {
            if (OperatingSystem.IsWindows()) {
                using var cmd = Process.Start("cmd.exe", $"/c mklink /J \"{target}\" \"{source}\"")!;
                cmd.WaitForExit();
                Check(cmd.ExitCode == 0, "junction");
            } else Directory.CreateSymbolicLink(target, source);
        }
        Link(link, foreign);
        Link(Path.Combine(nested, "engine"), Path.Combine(foreign, "engine"));
        Sweep();
        Check(Directory.Exists(link) && Directory.Exists(nested) && files.All(f => File.Exists(Path.Combine(foreign, f))), "root and nested links");
        Check(!Directory.Exists(locked), "later retry");
        Directory.Delete(link);
        Directory.Delete(Path.Combine(nested, "engine"));
        Console.WriteLine($"retention: {checks} checks PASS");
    }
}
