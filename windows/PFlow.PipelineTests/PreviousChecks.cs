using PFlow.Core;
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
        var fixtureExe = Path.Combine(scratch, "pFlow.exe");
        Check(RunningCopy.Check(scratch, null, 1, 2) == FolderUse.Elsewhere, "unreadable other account");
        Check(RunningCopy.Check(scratch, null, 2, 2) == FolderUse.CannotInspect, "unreadable same session");
        Check(RunningCopy.Check(scratch, fixtureExe, 2, 2) == FolderUse.Here, "local quit");
        Check(RunningCopy.Check(scratch, fixtureExe, 1, 2) == FolderUse.OtherSession, "another session cannot hear local quit");
        Check(RunningCopy.Check(scratch, scratch + "-other/pFlow.exe", 2, 2) == FolderUse.Elsewhere, "unrelated path");
        foreach (var (machine, count) in new[] { ("arm64", 719), ("amd64", 737), ("i386", 496) }) {
            var old = PreviousFiles.For(new Version(0, 1, 42), machine)!;
            Check(old.Count == count + 2 && !old.Contains("sounds/sounds.json") && old.Contains("BUILD.txt"), machine);
            var current = PreviousFiles.For(new Version(2026, 1, 52), machine)!;
            Check(current.Contains("sounds/sounds.json") && !current.Contains("BUILD.txt") && !current.Contains("text-engine/ggml-rpc.dll"), machine);
        }
        foreach (string machine in new[] { "arm64", "amd64", "i386" }) {
            var next = new Version(2026, 1, 60);
            var models = "models/";
            string root = Directory.CreateDirectory(Path.Combine(scratch, machine)).FullName;
            string folder = Directory.CreateDirectory(Path.Combine(root, models)).FullName;
            var normal = PreviousFiles.For(next,machine)!;
            Check(normal.Where(p => p.StartsWith(models)).SequenceEqual([models + LiveSpeechModel.FileName]), "Base only");
            File.WriteAllText(Path.Combine(root,"package-hashes.json"),"");
            File.WriteAllText(Path.Combine(folder,SpeechModels.Small.FileName),"");
            HashSet<string> Layout() => PreviousFiles.Layout(root,next,machine,false)!;
            Check(Layout().Where(p => p.StartsWith(models)).SequenceEqual([models + SpeechModels.Small.FileName]), "legacy Small only");
            File.WriteAllText(Path.Combine(folder,LiveSpeechModel.FileName),"");
            Check(Layout().Count(p => p.StartsWith(models)) == 2, "legacy two Whisper models");
            if (machine != "i386") Directory.CreateDirectory(Path.Combine(folder, ParakeetModel.Folder));
            var carried = Layout();
            foreach (var origin in new[] { new Version(0,1,42), new Version(2026,1,48), new Version(2026,1,52), new Version(2026,1,57) }) {
                var expected = PreviousFiles.For(origin,machine)!.Where(p => p.StartsWith(models)).ToHashSet();
                Check(expected.SetEquals(carried.Where(p => p.StartsWith(models))), "complete legacy models " + origin);
                Check(expected.IsSubsetOf(PreviousFiles.For(next,machine,true)!), "interrupted carry");
            }
            File.Delete(Path.Combine(root,"package-hashes.json"));
            Check(!Layout().Contains(models + SpeechModels.Small.FileName), "Setup cannot carry optional files");
        }
        Check(PreviousFiles.For(new Version(9999, 1, 1), "arm64") == null, "future");
        string programs = Directory.CreateDirectory(Path.Combine(scratch, "Programs")).FullName;
        string app = Directory.CreateDirectory(Path.Combine(programs, "pFlow")).FullName;
        string exe = Path.Combine(app, "pFlow.exe"), record = Path.Combine(app, "previous-install.txt");
        string[] files = ["pFlow.exe", "pFlow.dll", "engine/pflow-whisper.exe", "a"];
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
        bool queried = false;
        PreviousInstalls.Sweep(programs, exe, (path, partial) => {
            busy = true;
            return Inventory(path, partial);
        }, (_, _) => queried = true, () => busy, _ => { });
        Check(busy && !queried && Directory.Exists(newer), "stop immediately after inventory when busy");
        busy = false;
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
        string Stage() => "pFlow.new-" + Guid.NewGuid().ToString("N");
        var legacyStage = Make("pFlow.new");
        var marked = Directory.CreateDirectory(Path.Combine(programs, Stage())).FullName;
        File.WriteAllText(Path.Combine(marked, "staging-version.txt"), "2026.1.55|arm64");
        File.WriteAllText(Path.Combine(marked, "pFlow.dll"), "partial");
        var mixed = Directory.CreateDirectory(Path.Combine(programs, Stage())).FullName;
        File.Copy(Path.Combine(marked, "staging-version.txt"), Path.Combine(mixed, "staging-version.txt"));
        File.WriteAllText(Path.Combine(mixed, "pFlow.dll"), "partial");
        File.WriteAllText(Path.Combine(mixed, "private.txt"), "keep");
        var blocked = Make(Stage());
        using (var entered = new ManualResetEventSlim())
        using (var close = new ManualResetEventSlim()) {
            var installer = new Thread(() => {
                using var held = InstallLock.Enter(InstallLock.Swap)!;
                entered.Set(); close.Wait();
            });
            installer.Start(); entered.Wait();
            try {
                Sweep();
                Check(Directory.Exists(blocked) && Directory.Exists(legacyStage) && Directory.Exists(marked), "no cleanup during swap");
            } finally { close.Set(); installer.Join(); }
        }
        using (var abandoned = new Mutex(false, InstallLock.Swap)) {
            var installer = new Thread(() => abandoned.WaitOne());
            installer.Start(); installer.Join();
            Sweep();
            Check(!Directory.Exists(legacyStage) && !Directory.Exists(blocked) && !Directory.Exists(marked), "abandoned swap and interrupted stages");
        }
        Check(Directory.Exists(mixed) && File.Exists(Path.Combine(mixed, "pFlow.dll"))
            && File.ReadAllText(Path.Combine(mixed, "private.txt")) == "keep", "marked stage with unknown file stays whole");
        var unknownStage = Make(Stage());
        File.WriteAllText(Path.Combine(unknownStage, "private.txt"), "keep");
        var lookalike = Make("pFlow.new-bad");
        var unmarked = Make("pFlow.new");
        File.Delete(Path.Combine(unmarked, "pFlow.exe"));
        var linked = Path.Combine(programs, Stage());
        Link(linked, unknownStage);
        Sweep();
        Check(Directory.Exists(linked) && Directory.Exists(lookalike) && Directory.Exists(unmarked)
            && files.All(f => File.Exists(Path.Combine(unknownStage, f))), "unknownStage, junction, unmarked and lookalike stages");
        Directory.Delete(linked);
        File.Delete(record);
        File.WriteAllText(app + ".rollback", Path.GetFileName(keep));
        var later = Make();
        Sweep();
        Check(Directory.Exists(keep) && !Directory.Exists(later), "durable rollback after a missing app folder");
        File.Delete(app + ".rollback");
        File.WriteAllText(record, Path.GetFileName(keep));
        var incomplete = Make();
        File.Delete(Path.Combine(incomplete, files[1]));
        Sweep();
        Check(Directory.Exists(incomplete), "missing file preserves previous copy");

        var shared = Make();
        using (File.Open(Path.Combine(shared, files[1]), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
            Sweep();
            Check(Directory.Exists(shared), "even a shared reader prevents removal");
        }
        File.SetAttributes(Path.Combine(shared, files[1]), FileAttributes.ReadOnly);
        Sweep();
        Check(!Directory.Exists(shared) && !Directory.EnumerateDirectories(programs, "pFlow.removing-*").Any(),
            "verified read-only file removed");

        var alias = Path.Combine(scratch, "alias");
        Link(alias, programs);
        var guarded = Make();
        try {
            PreviousInstalls.Sweep(alias, Path.Combine(alias, "pFlow", "pFlow.exe"), Inventory,
                (_, _) => false, () => false, _ => { });
        } catch (IOException) { }
        Directory.Delete(alias);
        Check(Directory.Exists(guarded), "linked Programs parent");

        string? removing = null;
        void Interrupt(Func<bool> pause) => PreviousInstalls.Sweep(programs, exe, Inventory,
            (path, _) => { if (UninstallEntry.IsRemoving(Path.GetFileName(path))) removing = path; return false; },
            () => removing != null && pause(), _ => { });
        Interrupt(() => !File.Exists(Path.Combine(removing!, "a")));
        Check(removing != null && File.Exists(Path.Combine(removing, "pFlow.exe")) &&
            !File.Exists(Path.Combine(removing, "a")), "pause between entries with executable last");
        Sweep();
        Check(!Directory.Exists(removing), "resume after pause");

        var outside = Directory.CreateDirectory(Path.Combine(scratch, "outside")).FullName;
        var targetFile = Path.Combine(outside, "pflow-whisper.exe");
        File.WriteAllText(targetFile, "untouched");
        Make();
        removing = null;
        bool swapped = false;
        Interrupt(() => {
            if (!swapped) {
                var dir = Path.Combine(removing!, "engine");
                Directory.Delete(dir, true);
                Link(dir, outside);
                swapped = true;
            }
            return false;
        });
        Check(swapped && File.Exists(targetFile), "junction planted after inspection");
        Directory.Delete(Path.Combine(removing!, "engine"));
        Sweep();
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
