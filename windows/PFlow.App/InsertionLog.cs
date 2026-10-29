namespace PFlow.Windows;

/// One private line per step of a take's insertion, so a failed take on another PC says exactly where it stopped.
/// Never the dictated words, the field's text, the clipboard, or a window title: only app names, control kinds,
/// lengths and messages. W5: the lines are kept only while Settings > Troubleshooting log is on (TroubleshootingLog,
/// in <data folder>\Logs); while it is off nothing is written anywhere.
internal static class InsertionLog
{
    /// The app's troubleshooting log, set when pFlow starts (Program.Start); null in a harness that keeps no files.
    internal static TroubleshootingLog? Log { get; set; }
    /// Tests read the lines as they are made (in the app nothing listens).
    internal static event Action<string>? Written;
    internal static void Record(string line)
    {
        // The same line goes with the take into the saved log file (the recorder keeps it only while the log is on).
        Diagnostics.Recorder.Log(line);
        Append(line);
    }
    /// A line written to the log only: the diagnostic recorder's compact lines come back here.
    internal static void Append(string line)
    {
        var log = Log; var written = Written;
        if (written == null && log is not { On: true }) return;
        string entry = log?.Append(line) ?? TroubleshootingLog.Entry(line, DateTimeOffset.Now);
        written?.Invoke(entry);
    }
    /// An exception as a reason: type and path-free message (one rule: PrivateLog.Reason).
    internal static string Reason(Exception error) => PrivateLog.Reason(error);
    /// A length in place of text: enough to see a mismatch, nothing to read.
    internal static string Length(string? text) => text == null ? "null" : text.Length + " chars";
}
