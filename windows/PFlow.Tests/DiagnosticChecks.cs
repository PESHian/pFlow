using PFlow.Core;

internal static class DiagnosticChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }

    public static void Run()
    {
        passed = 0;
        var saved = Diagnostics.Recorder;
        long now = 0;
        var recorder = new DiagnosticRecorder(() => now, () => new DateTimeOffset(2026, 10, 23, 9, 30, 0, TimeSpan.FromHours(-5)));
        string folder = Path.Combine(Path.GetTempPath(), "pflow-diagnostics-fictional-" + Guid.NewGuid().ToString("N"));
        var log = TroubleshootingLog.Start(folder, true, recorder, () => new DateTimeOffset(2026, 10, 23, 9, 30, 0, TimeSpan.FromHours(-5)));
        var compact = new List<string>(); recorder.Compact = line => { compact.Add(line); log.Append(line); };
        void Record(string line) { recorder.Log(line); log.Append(line); }
        Diagnostics.Recorder = recorder;
        try {
            string[] fixture = ["Marigold", "lighthouse", "keeper", "Tessaly", "Quorvane", "copper", "kettle"];
            const string title = "Quorvane budget draft - Notepad", path = @"C:\Users\Tessaly Marigold\Documents\quorvane notes.txt";
            recorder.Event("worker.start", new DiagField("result", "ready"), new DiagField("ms", 1840));
            Record("insert failed: IOException: Could not open '" + path + "'");
            recorder.BeginTake(new DiagField("trigger", "hold"), new DiagField("key", "right-ctrl"), new DiagField("liveText", "type"));
            Record("take: app=notepad field=Document/RichEditD2DPT/Win32 live=type copy=False");
            Record("insert failed: IOException: The file " + path + " is in use");
            Record("take failed: " + PrivateLog.Reason(new IOException("Could not read " + path)));
            var session = new LiveSession(3, clock: () => now);
            var pcm = new short[16_000 * 3]; for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(i % 40 < 20 ? 6000 : -6000);
            session.Append(pcm);
            foreach (long took in new long[] { 900, 7000, 9500 }) {
                now += 1000;
                var request = session.Next()!;
                session.Begin(request); now += took;
                session.Complete(request, [new WhisperWindowSegment(0, 1000, fixture[(int)(took % 7)] + " " + fixture[1], 0.01)]);
                var verdict = session.LastVerdict!.Value;
                recorder.Detail("live.window", new DiagField("seq", verdict.Sequence), new DiagField("audioMs", verdict.AudioMs), new DiagField("tookMs", verdict.TookMs),
                    new DiagField("limitMs", verdict.LimitMs), new DiagField("slow", verdict.Slow), new DiagField("slowInARow", verdict.SlowRun), new DiagField("words", DiagnosticRecorder.Words(session.Text)));
                now += took; session.Append(pcm);
            }
            Check("slow windows are recorded without ending live words",
                session.SlowWindows == 2 && session.LastVerdict is { Slow: true, SlowRun: 2, TooSlow: false, LimitMs: 9000, TookMs: 9500, Judged: true });
            now += 500;
            recorder.EndTake(new DiagField("result", "Inserted"), new DiagField("finalPassMs", 1234.56));

            DiagField[] header = [new("pflow.version", "2026.1.47"), new("pflow.build", "pFlow Dev (test build)"), new("pflow.architecture", "X64"), new("pflow.installedIn", path),
                new("pflow.integrity", "medium"), new("pflow.elevated", false), new("pflow.uptimeMinutes", 42.25), new("windows.edition", "Professional"), new("windows.version", "24H2"),
                new("windows.build", "26100.4061"), new("windows.architecture", "X64"), new("windows.userAccountControl", true), new("cpu.name", "Fictional Core 5 125U"), new("cpu.logicalProcessors", 14),
                new("cpu.cores", "12 cores, 14 threads"), new("cpu.avx2", true), new("cpu.avx2Ready", true),
                new("memory", "16024 MB total, 7311 MB free"), new("power", "plugged in, 81% battery"), new("pflow.powerThrottled", "Windows decides"), new("monitors", "2: 1920x1080 at 125%"),
                new("touch.points", 10), new("keyboard.layouts", "0409-0409"), new("engine.worker", @"C:\Users\Tessaly Marigold\AppData\Local\Programs\pFlow\engine\pflow-whisper-avx2.exe"),
                new("engine.description", "x64, fast speech engine (AVX2)"), new("engine.workerRunning", true), new("engine.workerPowerThrottled", "Windows decides"), new("engine.workerLoadMs", 812.4),
                new("engine.liveRequests", 37), new("model.small", "present"), new("model.smallSource", "package"), new("model.live", "present"),
                new("model.liveReady", true), new("model.liveRejectedAtLastStart", false), new("settings.liveText", "type"), new("settings.activationKey", "right-ctrl"), new("settings.language", "en"),
                new("settings.copyToClipboard", false)];
            string report = log.Report(header);
            string logFile = string.Join("\n", Directory.GetFiles(log.Folder).Select(File.ReadAllText));
            string everything = report + string.Join("\n", compact) + logFile;
            Check("saved report has header, log lines, and take events with scrubbed paths",
                report.StartsWith("pFlow troubleshooting log" + Environment.NewLine, StringComparison.Ordinal)
                && header.All(field => report.Contains(Environment.NewLine + field.Key + ": "))
                && report.IndexOf("settings.copyToClipboard: no", StringComparison.Ordinal) < report.IndexOf("[log]", StringComparison.Ordinal)
                && report.Contains("pflow.installedIn: \"<path> notes.txt\"") && report.Contains("engine.worker: <path>")
                && report.IndexOf("[log]", StringComparison.Ordinal) < report.IndexOf("[pFlow, ms since it started]", StringComparison.Ordinal)
                && report.Contains("-05:00 take: app=notepad field=Document/RichEditD2DPT/Win32 live=type copy=False")
                && report.Contains("-05:00 diag take 1 +0 ms take.start trigger=hold"));
            Check("report keeps every live window with its verdict",
                report.Split('\n').Count(l => l.Contains(" live.window ")) == 3 && report.Contains("tookMs=7000 limitMs=6000 slow=yes slowInARow=1"));
            Check("take summary counts its steps in the log",
                compact.Any(l => l.StartsWith("diag take 1 ") && l.Contains("take.end") && l.Contains("live.window=3")));
            Check("log excludes per-window detail lines",
                !compact.Any(l => l.Contains(" live.window ")) && !logFile.Contains(" live.window "));
            Check("no fixture word appears in the saved file or log",
                !fixture.Any(word => everything.Contains(word, StringComparison.OrdinalIgnoreCase)));
            Check("no window title, path or account name appears anywhere",
                !everything.Contains(title) && !everything.Contains(@"C:\") && System.Text.RegularExpressions.Regex.Matches(everything, @"[A-Za-z]:\\").Count == 0
                && !everything.Contains("Users") && !everything.Contains("Documents") && !everything.Contains("AppData") && everything.Contains("<path>"));
            Check("timestamps are milliseconds since the take began",
                report.Contains("[take 1, began 09:30:00, ms since it began]") && report.Contains("+0 ms take.start trigger=hold"));

            for (int i = 0; i < 25; i++) { recorder.BeginTake(); for (int j = 0; j < 4100; j++) recorder.Detail("live.window", new DiagField("seq", j), new DiagField("label", new string('x', 200))); recorder.EndTake(); }
            Check($"only the last {DiagnosticRecorder.MaxTakes} takes are kept", recorder.TakeCount <= DiagnosticRecorder.MaxTakes);
            Check($"report stays within about 2 MB ({recorder.Chars} characters)", recorder.Chars <= DiagnosticRecorder.MaxChars + 200_000);
            Check("value cut at 160 characters", DiagnosticRecorder.Value(new string('a', 500)).Length <= DiagnosticRecorder.MaxValueLength + 1);
            Check("control characters never break a line", !DiagnosticRecorder.Value("one\ntwo\rthree").Contains('\n'));
            Check("logs name only known apps; others are 'other'", PrivateLog.AppLabel("Notepad") == "Notepad" && PrivateLog.AppLabel("msedge") == "msedge"
                && PrivateLog.AppLabel("vdagent") == "vdagent" && PrivateLog.AppLabel("QuorvaneLedger") == "other" && PrivateLog.AppLabel(null) == "other");
            Check("CJK input languages compose text; English and German do not",
                InputLanguages.Composes(0x0411) && InputLanguages.Composes(0x0804) && InputLanguages.Composes(0x0404) && InputLanguages.Composes(0x0412) && !InputLanguages.Composes(0x0409) && !InputLanguages.Composes(0x0407));
        } finally { Diagnostics.Recorder = saved; if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        Console.WriteLine($"{passed} diagnostic checks passed.");
    }
}
