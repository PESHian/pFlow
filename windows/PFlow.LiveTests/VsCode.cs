using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using PFlow.Windows;

// W029 ELECTRON: VS Code (an Electron app, as the owner uses) as a target of --cards (W9), --live-shown (W10; W4b with
// --no-looks) and --inline-only, driven the way the Chrome targets are: a fresh window with its own throwaway profile
// (no updates, telemetry, start page or trust prompt; autosave 100 ms after each change), a fictional file with the
// caret at its end, brought to the front before each take. Targets: vscode-editor (the file in the editor) and
// vscode-find (the editor's Find box, opened with Ctrl+F, given the same fictional prefix). What landed is read where
// pFlow does not read it: the editor from the file VS Code saved; the Find box (an HTML text box) from its value.
// --vscode-only (with --cards or --live-shown) runs only these targets.
internal static partial class Program
{
    static bool VsCodeOnly => harnessArgs.Contains("--vscode-only");

    sealed record VsCode(Process Process, IntPtr Window, string File, string Profile, string Version);

    /// A new VS Code window holding a fictional file that reads `text`, the caret at its end; null when none is installed.
    static async Task<VsCode?> OpenVsCode(string text)
    {
        string? path = new[] { @"%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe", @"%ProgramFiles%\Microsoft VS Code\Code.exe" }.Select(Environment.ExpandEnvironmentVariables).FirstOrDefault(File.Exists);
        if (path == null) { Console.WriteLine("ELECTRON NOT RUN: no VS Code is installed on this VM"); return null; }
        string profile = Path.Combine(root, "vscode-fictional-" + Guid.NewGuid().ToString("N")[..8]), name = "pflow-fictional-vscode-" + Guid.NewGuid().ToString("N")[..8], file = Path.Combine(profile, name + ".txt");
        Directory.CreateDirectory(Path.Combine(profile, "data", "User"));
        File.WriteAllText(Path.Combine(profile, "data", "User", "settings.json"), """
            { "update.mode": "none", "telemetry.telemetryLevel": "off", "workbench.startupEditor": "none", "workbench.tips.enabled": false,
              "security.workspace.trust.enabled": false, "extensions.autoCheckUpdates": false, "extensions.autoUpdate": false,
              "chat.disableAIFeatures": true, "window.restoreWindows": "none", "files.hotExit": "off", "files.autoSave": "afterDelay", "files.autoSaveDelay": 100 }
            """);
        File.WriteAllText(file, text);
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in new[] { "--user-data-dir", Path.Combine(profile, "data"), "--extensions-dir", Path.Combine(profile, "extensions"), "--new-window", "--disable-workspace-trust", "--goto", file + ":1:" + (text.Length + 1) })
            start.ArgumentList.Add(arg);
        var process = Process.Start(start)!;
        IntPtr window = IntPtr.Zero;
        for (int i = 0; i < 200 && window == IntPtr.Zero; i++) {
            await Task.Delay(100);
            foreach (var p in Process.GetProcessesByName("Code")) { try { if (p.MainWindowTitle.Contains(name)) window = p.MainWindowHandle; } catch (InvalidOperationException) { } }
        }
        var code = new VsCode(process, window, file, profile, FileVersionInfo.GetVersionInfo(path).ProductVersion ?? "?");
        try {
            Check("VS Code: the window appeared", window != IntPtr.Zero);
            await Task.Delay(2500);
            // Chromium builds its accessibility tree when first asked: until then UI Automation's focus is a pane.
            bool editor = false;
            for (int i = 0; i < 6 && !editor; i++) {
                await ToFront(window); await Task.Delay(300);
                for (int j = 0; j < 10 && !editor; j++) { editor = Native.GetForegroundWindow() == window && IsVsCodeEditor(AutomationElement.FocusedElement); if (!editor) await Task.Delay(250); }
            }
            Check("VS Code: the editor holds the focus", editor);
        } catch { await CloseVsCode(code); throw; }
        Console.WriteLine($"ELECTRON VS Code {code.Version}: throwaway profile, editor focused");
        return code;
    }

    static bool IsVsCodeEditor(AutomationElement? element)
    {
        try { return element != null && element.Current.ControlType == ControlType.Edit && element.Current.FrameworkId == "Chrome" && element.Current.ClassName is var c && (c.Contains("native-edit-context") || c.Contains("inputarea")); }
        catch (Exception error) when (error is ElementNotAvailableException or System.Runtime.InteropServices.COMException) { return false; }
    }

    static async Task ToFront(IntPtr window)
    {
        for (int i = 0; i < 5 && Native.GetForegroundWindow() != window; i++) { Front(window); await Task.Delay(300); }
    }

    /// The file as VS Code saved it (autosave after 100 ms), so not through UI Automation.
    static string VsCodeFile(VsCode code)
    {
        for (int i = 0; ; i++) {
            try { using var stream = new FileStream(code.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var reader = new StreamReader(stream); return reader.ReadToEnd(); }
            catch (IOException) when (i < 20) { Thread.Sleep(50); }
        }
    }

    /// The editor's Find box (Ctrl+F in our window), holding `prefix` typed as a person would, caret at its end.
    static async Task<AutomationElement> VsCodeFind(VsCode code, string prefix)
    {
        await ToFront(code.Window);
        Check("VS Code: the editor holds the focus before Ctrl+F", Native.GetForegroundWindow() == code.Window && IsVsCodeEditor(AutomationElement.FocusedElement));
        Keys(0x11, 0x46); await Task.Delay(800);
        var find = AutomationElement.FocusedElement;
        Check("VS Code: Ctrl+F focused the Find box", find.Current.ControlType == ControlType.Edit && find.Current.FrameworkId == "Chrome" && find.Current.Name == "Find");
        Native.Send(Native.UnicodeText(prefix)); await Task.Delay(500);
        Check("VS Code: the Find box holds the fictional prefix", Value(find) == prefix);
        return find;
    }

    static string Value(AutomationElement field) => ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    /// Ends our VS Code (its window, then its process tree if it stays) and removes its throwaway profile and file.
    static async Task CloseVsCode(VsCode code)
    {
        Native.GetWindowThreadProcessId(code.Window, out uint owner);
        var processes = new List<Process> { code.Process };
        if (owner != 0 && owner != code.Process.Id) { try { processes.Add(Process.GetProcessById((int)owner)); } catch (ArgumentException) { } }
        foreach (var p in processes) { try { if (!p.HasExited) p.CloseMainWindow(); } catch (InvalidOperationException) { } }
        for (int i = 0; i < 40 && processes.Any(p => !p.HasExited); i++) await Task.Delay(100);
        foreach (var p in processes) { try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        for (int i = 0; i < 20 && Directory.Exists(code.Profile); i++) { try { Directory.Delete(code.Profile, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { await Task.Delay(500); } }
    }

    /// --cards and --live-shown: `run` (label, focus before each take, read what the field holds) for the editor, then its Find box.
    static async Task VsCodeTargets(string prefix, SlowComputer? slow, Func<string, Func<Task>, Func<Task<string>>, Task> run)
    {
        var code = await OpenVsCode(prefix + " ");
        if (code == null) return;
        try {
            slow?.Pin();
            // Before each take: our window in front, the focus still in the field (a take never starts elsewhere in VS Code).
            async Task Bring(string what, Func<AutomationElement, bool> field)
            {
                await ToFront(code.Window);
                Check($"VS Code: the {what} holds the focus before the take", Native.GetForegroundWindow() == code.Window && field(AutomationElement.FocusedElement));
            }
            await run("vscode-editor", () => Bring("editor", IsVsCodeEditor), () => Task.FromResult(VsCodeFile(code)));
            var find = await VsCodeFind(code, prefix);
            int[] findId = find.GetRuntimeId();
            await run("vscode-find", () => Bring("Find box", e => e.GetRuntimeId().SequenceEqual(findId)), () => Task.FromResult(Value(find)));
        } finally { await CloseVsCode(code); }
    }

    /// --inline-only: live words never go into an Electron app as typed keys (LiveKeyField: Chrome and Edge only), so the
    /// file stays as it was and the take's words show in the card (W10, measured by --live-shown).
    static async Task VsCodeInline(List<string> matrix)
    {
        var code = await OpenVsCode("Dear Sam, ");
        if (code == null) { matrix.Add("Electron (VS Code): not installed, NOT RUN"); return; }
        try {
            string before = VsCodeFile(code);
            var (target, slot, refused) = Begin("vscode");
            target.LiveField(out string why);
            slot.Reconcile("vscode", "harbor lights"); slot.Reconcile("vscode", "harbor lights glow");
            await Task.Delay(600);
            bool untouched = VsCodeFile(code) == before;
            var cancel = slot.Cancel("vscode");
            Check($"VS Code editor: no live typing ({refused}: {why}), the file untouched ({cancel.Result})", refused != null && untouched && VsCodeFile(code) == before);
            matrix.Add($"Electron (VS Code {code.Version} editor): no live typing ({why}), file untouched; the words show in the card");
        } finally { await CloseVsCode(code); }
    }
}
