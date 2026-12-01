using PFlow.Core;
using PFlow.Windows;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

internal static partial class Program
{
    /// W5: Settings > Troubleshooting with the real SettingsWindow and a fictional data folder. The first start deletes the
    /// old always-on files and keeps a report the person saved; off by default; the switch turns the app's log on and off
    /// (files and takes gone at once); "Save log…" only while on; the file it writes (TroubleshootingSave.Write, the
    /// dialog's path standing in) has the PC's facts, the step lines and the take, and nowhere in it a word from History or
    /// the dictionary, a path, the account or the computer name.
    static void NativeTroubleshooting()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        string root = Path.Combine(Path.GetTempPath(), "pflow-troubleshooting-fictional-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var appRecorder = Diagnostics.Recorder; var recorder = new DiagnosticRecorder(); Diagnostics.Recorder = recorder;
        try {
            string oldLog = Path.Combine(root, "insertion.log"), oldError = Path.Combine(root, "Updates", "last-error.txt"), report = Path.Combine(root, "Reports", "pFlow diagnostic report 2026-10-01 120000.txt");
            File.WriteAllText(oldLog, "a fictional always-on line from 0.1.28\n");
            Directory.CreateDirectory(Path.GetDirectoryName(oldError)!); File.WriteAllText(oldError, "a fictional update failure");
            Directory.CreateDirectory(Path.GetDirectoryName(report)!); File.WriteAllText(report, "a fictional report the person saved");
            var store = new StateStore(root);
            // Fictional words in places a careless header could read: History and the dictionary. None may reach the file.
            string[] markers = ["Quorvane", "Tessaly", "Marigold", "lighthouse"];
            store.Add(new Transcript(Guid.NewGuid(), "Marigold lighthouse keeper Quorvane", DateTimeOffset.Now, 2.4, "Windows default microphone", 4, "notepad", "notepad", "Inserted"));
            store.Preferences.DictionaryTerms.Add("Tessaly"); store.SavePreferences();
            var log = TroubleshootingLog.Start(root, store.Preferences.TroubleshootingLog, recorder); InsertionLog.Log = log; recorder.Compact = InsertionLog.Append;
            Check("first start of 0.1.29: the old insertion.log and last-error.txt are gone, a report the person saved stays, the log is off",
                !File.Exists(oldLog) && !File.Exists(oldError) && File.Exists(report) && !log.On && !recorder.Keeping);
            using var hook = new KeyboardHook(_ => { }) { Enabled = false };
            var whisper = new Whisper(root, root);
            var settings = new SettingsWindow(store, whisper, new LocalTextModel(root), hook, () => { }, () => false) { ShowActivated = false, Width = 420, Height = 740 };
            try {
                settings.Show(); settings.UpdateLayout(); Drain();
                var toggle = Descendants<CheckBox>(settings).Single(c => c.Content as string == TroubleshootingSave.Title);
                bool SaveShown() => Descendants<Button>(settings).Any(b => b.Content as string == TroubleshootingSave.ButtonLabel && b.IsVisible);
                InsertionLog.Record("take: app=notepad field=Edit/Edit/Win32 insertable (a fictional step line)");
                Check("off: the switch is off, no Save log, and a step line writes nothing anywhere", toggle.IsChecked == false && !SaveShown() && !Directory.Exists(log.Folder) && recorder.Chars == 0);
                toggle.IsChecked = true; Drain();
                recorder.BeginTake(new DiagField("trigger", "hold"));
                InsertionLog.Record("take: app=notepad field=Edit/Edit/Win32 insertable live=off copy=False");
                recorder.EndTake(new DiagField("result", "Inserted"));
                Check("on: saved as on, the step line and the take's start and end land in Logs\\pFlow.log, the take is kept, Save log shows",
                    store.Preferences.TroubleshootingLog && log.On && log.Lines().Count == 3 && recorder.TakeCount == 1 && SaveShown());
                TroubleshootingSave.ShowInExplorer = false;
                string saved = Path.Combine(root, "saved", "pFlow log fictional.txt"); Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                string line = TroubleshootingSave.Write(saved, log, whisper, store, hook.ActivationKey);
                string text = File.ReadAllText(saved);
                string[] facts = ["pflow.version: ", "pflow.build: ", "pflow.installedIn: ", "pflow.uptimeMinutes: ", "windows.build: ", "windows.architecture: ", "cpu.name: ", "cpu.cores: ", "memory: ",
                    "monitors: ", "touch.points: ", "keyboard.layouts: ", "engine.worker: ", "model.small: ", "model.live: ", "settings.activationKey: "];
                Check("Save log writes one file: the PC's facts (the old report's) first, then the log lines and the take",
                    line == "Saved: pFlow log fictional.txt" && text.StartsWith("pFlow troubleshooting log", StringComparison.Ordinal) && facts.All(text.Contains)
                    && facts.All(fact => text.IndexOf(fact, StringComparison.Ordinal) < text.IndexOf("[log]", StringComparison.Ordinal)) && text.Contains("take: app=notepad") && text.Contains("[take 1,"));
                Console.WriteLine($"SAVE LOG grep: markers {markers.Count(m => text.Contains(m, StringComparison.OrdinalIgnoreCase))}, drive paths {Regex.Matches(text, @"[A-Za-z]:\\").Count}");
                Check("the whole saved file holds no fictional word from History or the dictionary, no path, no account or computer name",
                    !markers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase)) && !Regex.IsMatch(text, @"[A-Za-z]:\\") && !text.Contains(@"\Users")
                    && !Regex.IsMatch(text, @"\b" + Regex.Escape(Environment.UserName) + @"\b") && !text.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase));
                toggle.IsChecked = false; Drain();
                Check("off again: the files and the take are gone, Save log hidden; the saved file stays (it is the person's)",
                    !Directory.Exists(log.Folder) && recorder.TakeCount == 0 && !SaveShown() && File.Exists(saved) && !store.Preferences.TroubleshootingLog);
            } finally { settings.Close(); }
        } finally { InsertionLog.Log = null; Diagnostics.Recorder = appRecorder; TroubleshootingSave.ShowInExplorer = true; Directory.Delete(root, true); }
    }
}
