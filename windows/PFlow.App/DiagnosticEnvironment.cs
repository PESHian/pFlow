using Microsoft.Win32;
using System.Runtime.Intrinsics.X86;

namespace PFlow.Windows;

/// The short header "Save log…" starts with (W5): this copy of pFlow, Windows and the settings that change what a take
/// does; and the per-take facts about the app being dictated into. Names, numbers and yes/no only: never the user name,
/// the computer name, a path, a window title or any text.
internal static class DiagnosticEnvironment
{
    internal static IEnumerable<DiagField> Header(StateStore store, string activationKey)
    {
        var fields = new List<DiagField>();
        void Add(string key, Func<object?> value)
        {
            try { fields.Add(new(key, value())); }
            catch (Exception error) { fields.Add(new(key, "unreadable (" + error.GetType().Name + ")")); }
        }
        const string windows = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        Add("pflow.version", () => UpdateWindow.CurrentVersion);
        Add("pflow.build", () => ThisCopy.Identity.IsRelease ? "release" : "pFlow Dev (test build)");
        Add("pflow.architecture", () => RuntimeInformation.ProcessArchitecture);
        Add("windows.version", () => Registry.GetValue(windows, "DisplayVersion", null));
        Add("windows.build", () => Registry.GetValue(windows, "CurrentBuild", null) + "." + Registry.GetValue(windows, "UBR", null));
        Add("windows.architecture", () => RuntimeInformation.OSArchitecture);
        Add("settings.liveText", () => LiveTextModes.Resolve(store.Preferences.LiveTextMode));
        Add("settings.activationKey", () => activationKey);
        Add("settings.language", () => store.Preferences.Language);
        Add("settings.copyToClipboard", () => store.Preferences.CopyDictationToClipboard);
        return fields;
    }

    /// Facts about the app a take dictates into, read at take start (after the recorder runs).
    internal static DiagField[] Take(InsertionTarget target) =>
        [.. target.Diagnose(), new("power", Safe(Power)), new("pflow.powerThrottled", Safe(() => Throttled(Process.GetCurrentProcess().Handle)))];

    static object? Safe(Func<object?> read) { try { return read(); } catch (Exception error) { return "unreadable (" + error.GetType().Name + ")"; } }

    internal static string IntegrityName(int? level) => level switch {
        null => "unknown", < 0x1000 => "untrusted", < 0x2000 => "low", < 0x3000 => "medium", < 0x4000 => "high", _ => "system"
    };

    static string Power()
    {
        if (!GetSystemPowerStatus(out var status)) return "unknown";
        string source = status.AcLine switch { 0 => "battery", 1 => "plugged in", _ => "unknown source" };
        string battery = status.Percent == 255 ? "no battery reading" : status.Percent + "% battery";
        return source + ", " + battery + (status.SaverOn != 0 ? ", battery saver ON" : "");
    }

    /// Whether Windows runs a process in efficiency mode (power throttling of execution speed), as far
    /// as the process itself asked: "no" means pFlow left it to Windows' default.
    static string Throttled(IntPtr process)
    {
        var state = new PowerThrottling { Version = 1 };
        if (!GetProcessInformation(process, 4, ref state, Marshal.SizeOf<PowerThrottling>())) return "unknown";
        return (state.ControlMask & 1) == 0 ? "Windows decides" : (state.StateMask & 1) != 0 ? "efficiency mode ON" : "efficiency mode OFF";
    }

    /// A keyboard layout handle as its language and layout ids, marked when its language types through a
    /// composing input method (Japanese, Chinese, Korean).
    internal static string Layout(IntPtr layout)
    {
        long value = layout.ToInt64();
        string text = (value & 0xFFFF).ToString("x4") + "-" + ((value >> 16) & 0xFFFF).ToString("x4");
        return InputLanguages.Composes((int)(value & 0xFFFF)) ? text + " (composing input method)" : text;
    }

    internal static string ForegroundLayout(IntPtr window) => Layout(GetKeyboardLayout(Native.GetWindowThreadProcessId(window, out _)));

    /// The Downloads folder, where the save dialog opens; null when Windows does not say.
    internal static string? Downloads()
    {
        try {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var raw) != 0) return null;
            try { return Marshal.PtrToStringUni(raw); } finally { Marshal.FreeCoTaskMem(raw); }
        } catch (Exception error) when (error is EntryPointNotFoundException or COMException) { return null; }
    }
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    [StructLayout(LayoutKind.Sequential)] struct PowerStatus { public byte AcLine, Flag, Percent, SaverOn; public int Seconds, FullSeconds; }
    [StructLayout(LayoutKind.Sequential)] struct PowerThrottling { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr process, int kind, ref PowerThrottling information, int size);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
}

/// Settings > Troubleshooting > "Save log…" (W5, the Mac's Save log…), only while the log is on: a save dialog that
/// opens in Downloads, then one file, the short header (DiagnosticEnvironment.Header), the log lines and the recent takes
/// (TroubleshootingLog.Report), shown selected in File Explorer. It replaces 0.1.28's "Save a diagnostic report".
internal static class TroubleshootingSave
{
    internal const string Title = "Troubleshooting log", SaveTitle = "Save the log", SaveDetail = "Saves it as a file you can send to whoever is helping you.", ButtonLabel = "Save log…";
    /// The line under the switch (the Mac's wording).
    internal static string Note(bool on) => on
        ? "pFlow notes each step it takes, never your words. Turning it off deletes the log."
        : "Off. If pFlow misbehaves, turn it on: it notes each step it takes, never your words.";
    /// Test hook: false keeps File Explorer closed after a save.
    internal static bool ShowInExplorer { get; set; } = true;

    /// Asks where (Downloads first), then writes. The line shown under the button, or null when the person canceled.
    internal static string? Ask(Window owner, TroubleshootingLog log, StateStore store, string activationKey)
    {
        var dialog = new SaveFileDialog { Title = "Save the troubleshooting log", FileName = TroubleshootingLog.SuggestedName(DateTime.Now), DefaultExt = ".txt", AddExtension = true,
            Filter = "Text file (*.txt)|*.txt", OverwritePrompt = true };
        if (DiagnosticEnvironment.Downloads() is string downloads && Directory.Exists(downloads)) dialog.InitialDirectory = downloads;
        return dialog.ShowDialog(owner) == true ? Write(dialog.FileName, log, store, activationKey) : null;
    }

    /// Writes the file where the person chose and shows it in File Explorer. The line shown under the button.
    internal static string Write(string path, TroubleshootingLog log, StateStore store, string activationKey)
    {
        try { File.WriteAllText(path, log.Report(DiagnosticEnvironment.Header(store, activationKey)), new System.Text.UTF8Encoding(false)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return "Could not save the log: " + PrivateLog.Scrub(error.Message); }
        if (ShowInExplorer)
            try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + path }, UseShellExecute = false }); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        return "Saved: " + Path.GetFileName(path);
    }
}
