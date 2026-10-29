using PFlow.Core;

// W5 (Windows 0.1.29 S4): Settings > Troubleshooting log, the Mac's switch. Off by default and for every settings file
// saved before 0.1.29; while off nothing is written anywhere and the diagnostic recorder keeps nothing; while on, step
// lines in <data folder>\Logs, 1 MB per file plus one older file; off deletes the files and the takes, and again a few
// seconds later; the old always-on files go at the first start. Fictional folders and words only.
internal static class TroubleshootingLogChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }
    static readonly DateTimeOffset At = new(2026, 10, 28, 19, 30, 0, TimeSpan.FromHours(-5));

    public static async Task<int> Run()
    {
        passed = 0;
        string root = Path.Combine(Path.GetTempPath(), "pflow-troubleshooting-fictional-" + Guid.NewGuid().ToString("N"));
        try {
            OldSettings(root);
            StartOff(Path.Combine(root, "off"));
            await OnAndOff(Path.Combine(root, "on"));
            Rotation(Path.Combine(root, "rotation"));
            Lines();
        } finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        Console.WriteLine($"{passed} troubleshooting log checks passed.");
        return passed;
    }

    /// One take's worth of lines, as a take writes them: the recorder's take with its events (the compact lines go to the
    /// log) and pFlow's own step lines (InsertionLog.Record: the recorder keeps the line and the log writes it).
    static void Take(TroubleshootingLog log, DiagnosticRecorder recorder)
    {
        void Record(string line) { recorder.Log(line); log.Append(line); }
        recorder.BeginTake(new DiagField("trigger", "hold"), new DiagField("key", "right-ctrl"), new DiagField("liveText", "off"));
        Record("take: app=notepad field=Document/RichEditD2DPT/Win32 insertable live=off copy=False");
        recorder.Event("capture.detail", new DiagField("app", "notepad"), new DiagField("readable", true));
        Record("insert notepad Document/RichEditD2DPT/Win32: path=type field 12 chars -> expected 40 chars");
        Record("insert notepad Document/RichEditD2DPT/Win32: confirmed (exact) after 50 ms");
        Record("take done: 2.4 s, status=Inserted");
        recorder.EndTake(new DiagField("result", "Inserted"));
    }

    static DiagnosticRecorder Recorder() => new(() => 0, () => At);

    /// A settings file without the field (every install before 0.1.29) reads as off; the switch saves and reads back.
    static void OldSettings(string root)
    {
        Directory.CreateDirectory(root);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "settings-before-live-text.json"), Path.Combine(root, "settings.json"));
        Check("a settings file saved before the switch existed reads as off", !File.ReadAllText(Path.Combine(root, "settings.json")).Contains("troubleshootingLog") && !new StateStore(root).Preferences.TroubleshootingLog);
        string old = Path.Combine(root, "0.1.28"); Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "settings.json"), "{\"enabled\":true,\"activationKey\":\"right-ctrl\",\"liveTextMode\":\"type\",\"templateCatalogVersion\":1}");
        Check("a 0.1.28 settings file reads as off, and a new install is off", !new StateStore(old).Preferences.TroubleshootingLog && !new Preferences().TroubleshootingLog);
        var store = new StateStore(old); store.Preferences.TroubleshootingLog = true; store.SavePreferences();
        Check("turned on, it is saved as \"troubleshootingLog\": true and reads back on",
            File.ReadAllText(Path.Combine(old, "settings.json")).Contains("\"troubleshootingLog\": true") && new StateStore(old).Preferences.TroubleshootingLog);
    }

    /// The first start of 0.1.29 with the log off: the old always-on files go (a report the person saved stays), and then
    /// a take's worth of lines writes no file and leaves nothing in memory.
    static void StartOff(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Updates")); Directory.CreateDirectory(Path.Combine(root, "Reports")); Directory.CreateDirectory(Path.Combine(root, TroubleshootingLog.FolderName));
        File.WriteAllText(Path.Combine(root, "insertion.log"), "2026-10-27 10:00:00.000 -05:00 take: app=notepad (0.1.28's always-on log)\n");
        File.WriteAllText(Path.Combine(root, "Updates", "last-error.txt"), "Stage: Download (0.1.28)");
        File.WriteAllText(Path.Combine(root, "Reports", "pFlow diagnostic report 2026-10-20 101010.txt"), "a report the person saved");
        File.WriteAllText(Path.Combine(root, TroubleshootingLog.FolderName, TroubleshootingLog.FileName), "a line an earlier run left\n");
        Check("the app's own recorder keeps nothing before pFlow starts and reads the switch", !Diagnostics.Recorder.Keeping);
        var recorder = Recorder();
        var log = TroubleshootingLog.Start(root, false, recorder, () => At);
        Check("first start: insertion.log and Updates\\last-error.txt are deleted, the person's saved report stays",
            !File.Exists(Path.Combine(root, "insertion.log")) && !File.Exists(Path.Combine(root, "Updates", "last-error.txt")) && File.Exists(Path.Combine(root, "Reports", "pFlow diagnostic report 2026-10-20 101010.txt")));
        Check("started off: a log an earlier run left is deleted with its folder", !Directory.Exists(log.Folder));
        Take(log, recorder);
        Check("off: a take's worth of lines writes no file anywhere", !Directory.Exists(log.Folder) && Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length == 1);
        Check("off: the recorder keeps nothing (no take, no app line)", !recorder.Keeping && recorder.TakeCount == 0 && recorder.Chars == 0 && !recorder.Recent().Contains("take"));
        string local = Path.Combine(root, "Local");
        Check("the log folder follows the build's identity: pFlow\\Logs for the release, pFlow Dev\\Logs for a dev build",
            TroubleshootingLog.Start(AppIdentity.Release.DataDirectory(local), false, Recorder()).Folder == Path.Combine(local, "pFlow", "Logs")
            && TroubleshootingLog.Start(AppIdentity.Dev.DataDirectory(local), false, Recorder()).Folder == Path.Combine(local, "pFlow Dev", "Logs"));
    }

    /// On: lines land and the recorder keeps the take. Off: the files and the takes go at once; a late line is caught by the
    /// second delete; turning it on again before then keeps the new log.
    static async Task OnAndOff(string root)
    {
        Directory.CreateDirectory(root);
        var recorder = Recorder();
        var log = TroubleshootingLog.Start(root, true, recorder, () => At, TimeSpan.FromMilliseconds(80));
        recorder.Compact = line => log.Append(line);
        Take(log, recorder);
        var lines = log.Lines();
        Check($"on: the take's lines land in Logs\\pFlow.log, stamped, in order ({lines.Count} lines)",
            File.Exists(Path.Combine(root, "Logs", "pFlow.log")) && lines.Count == 7 && lines[0].StartsWith("2026-10-28 19:30:00.000 -05:00 diag take 1 +0 ms take.start", StringComparison.Ordinal)
            && lines[1].EndsWith(" take: app=notepad field=Document/RichEditD2DPT/Win32 insertable live=off copy=False", StringComparison.Ordinal) && lines[^1].Contains("take.end"));
        Check("on: the recorder keeps the take", recorder.Keeping && recorder.TakeCount == 1 && recorder.Recent().Contains("[take 1, began 19:30:00"));
        var again = log.Switch(false);
        Check("off deletes the log files and the recorder's takes at once", !Directory.Exists(log.Folder) && recorder.TakeCount == 0 && recorder.Chars == 0);
        Take(log, recorder);
        Check("after off, a take writes nothing", !Directory.Exists(log.Folder) && recorder.TakeCount == 0);
        Directory.CreateDirectory(log.Folder); File.WriteAllText(Path.Combine(log.Folder, TroubleshootingLog.FileName), "a late line from a write that began before the switch\n");
        await again;
        Check("about 3 s later the files are deleted again (a late line goes too)", !Directory.Exists(log.Folder));
        var second = log.Switch(false);
        await log.Switch(true);
        log.Append("take: app=chrome (after on again)");
        await second;
        Check("turned on again before the second delete: the new log stays", log.On && log.Lines().Count == 1 && recorder.Keeping);
        File.WriteAllText(Path.Combine(log.Folder, "notes.txt"), "a file of the person's own in the folder");
        await log.Switch(false);
        Check("off deletes only the log's own files: another file in the folder (and so the folder) stays",
            File.Exists(Path.Combine(log.Folder, "notes.txt")) && !File.Exists(Path.Combine(log.Folder, TroubleshootingLog.FileName)));
    }

    /// 1 MB per file: then it becomes the one older file and a new one starts; a third file never appears.
    static void Rotation(string root)
    {
        Directory.CreateDirectory(root);
        var log = TroubleshootingLog.Start(root, true, Recorder(), () => At);
        string line = "take: app=notepad field=Edit/Edit/Win32 insertable live=off copy=False " + new string('x', 400);
        Check("1 MB per file, as the Mac", TroubleshootingLog.MaxBytes == 1_000_000);
        string current = Path.Combine(log.Folder, TroubleshootingLog.FileName), older = Path.Combine(log.Folder, TroubleshootingLog.OlderFileName);
        int perFile = 0;
        while (!File.Exists(current) || new FileInfo(current).Length < TroubleshootingLog.MaxBytes) log.Append(line + " #" + perFile++);
        Check("one file until it reaches 1 MB", File.Exists(current) && !File.Exists(older) && new FileInfo(current).Length >= TroubleshootingLog.MaxBytes);
        log.Append(line + " #next");
        Check("at 1 MB it becomes the older file and a new one starts with the next line",
            File.Exists(older) && new FileInfo(older).Length >= TroubleshootingLog.MaxBytes && File.ReadAllLines(current).Length == 1 && File.ReadAllText(current).Contains("#next"));
        for (int i = 0; i < perFile + 5; i++) log.Append(line + " @" + i);
        var kept = log.Lines();
        Check($"never more than two files, about 2 MB in all; the oldest lines went first ({Directory.GetFiles(log.Folder).Length} files, {kept.Count} lines)",
            Directory.GetFiles(log.Folder).Length == 2 && new FileInfo(current).Length < TroubleshootingLog.MaxBytes && !kept.Any(l => l.EndsWith(" #0", StringComparison.Ordinal))
            && kept[^1].EndsWith(" @" + (perFile + 4), StringComparison.Ordinal) && kept.Select(l => l.Length).Sum() <= 2 * TroubleshootingLog.MaxBytes + 2000);
    }

    /// One line stays one line: no path, no control character, never a paragraph; the stamp is the same on every PC.
    static void Lines()
    {
        string entry = TroubleshootingLog.Entry("insert failed: IOException: Could not open 'C:\\Users\\Fictional Person\\Documents\\notes.txt'\r\nat line two", At);
        Check("a line's path is replaced and its line breaks become spaces", entry == "2026-10-28 19:30:00.000 -05:00 insert failed: IOException: Could not open '<path>'  at line two");
        Check("a line is cut at 1,000 characters", TroubleshootingLog.Entry(new string('a', 5000), At).Length == 31 + TroubleshootingLog.MaxLineLength + 1);
        Check("the file the dialog suggests is named like the Mac's", TroubleshootingLog.SuggestedName(new DateTime(2026, 10, 28, 19, 30, 0)) == "pFlow log 2026-10-28 1930.txt");
    }
}
