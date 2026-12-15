using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PFlow.Core;
using F = System.Windows.Forms;
using static PFlow.Windows.ClosePolicy;

namespace PFlow.Windows;

internal static class CloseRunning
{
    // Setup is x86 even on ARM64 and x64. MainModule cannot inspect those processes.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);

    internal static string? PathOf(Process process)
    {
        try {
            var path = new StringBuilder(32768);
            int size = path.Capacity;
            return QueryFullProcessImageName(process.Handle, 0, path, ref size) ? path.ToString() : null;
        } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    internal static Version? VersionOf(string? path)
    {
        try {
            if (!File.Exists(path)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            return Version.TryParse(info.ProductVersion?.Split('+', '-')[0], out var product) ? product
                : string.IsNullOrEmpty(info.FileVersion) ? null : new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        } catch { return null; }
    }

    internal static Process[] Copies(string name)
    {
        using var self = Process.GetCurrentProcess();
        return Process.GetProcessesByName(name).Where(p => p.Id != self.Id && p.SessionId == self.SessionId).ToArray();
    }

    // An elevated process may deny a wait handle. Its presence in the session is still visible.
    internal static bool Exited(Process process, int ms)
    {
        try { return process.WaitForExit(ms); }
        catch (System.ComponentModel.Win32Exception) {
            if (ms > 0) Thread.Sleep(ms);
            return !Copies(AppIdentity.Release.ProcessName).Any(p => p.Id == process.Id);
        }
    }

    internal static bool Failed(bool setup, Action<string, string>? show = null)
    {
        show ??= (message, title) => F.MessageBox.Show(message, title, F.MessageBoxButtons.OK);
        show(setup
            ? "pFlow Setup could not close pFlow. Quit pFlow from its icon in the tray, near the clock, then run pFlow Setup again."
            : "pFlow is already running and could not be closed. Quit it from its icon in the tray, near the clock, then open pFlow again.",
            setup ? "pFlow Setup" : "pFlow");
        return false;
    }

    static EventWaitHandle? QuitSignal()
    {
        // Windows can deny a normal installer access to an elevated copy's event.
        try { return new EventWaitHandle(false, EventResetMode.AutoReset, AppIdentity.Release.UninstallQuitSignal); }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static bool End(IEnumerable<Process> copies, bool setup, out Func<bool>? watch, Action<string, string>? showError = null)
    {
        watch = null;
        try {
            F.Application.EnableVisualStyles();
            using var held = new Mutex(false, AppIdentity.Release.UninstallingLock);
            foreach (var process in copies) {
                using var window = new CloseWindow(setup);
                using var signal = QuitSignal(); // Keep an early request until startup attaches its listener.
                var version = VersionOf(PathOf(process));
                bool sent = false;
                if (!Run(version, ms => Exited(process, ms), () => sent = signal?.Set() == true,
                    window.Poll, () => process.Kill(), () => Environment.TickCount64)) {
                    if (sent) watch = Watch(version, ms => Exited(process, ms));
                    return false;
                }
            }
            return true;
        } catch (Exception) { return Failed(setup, showError); }
    }
}

internal sealed class CloseWindow : F.Form
{
    const string Waiting = "Waiting for pFlow to finish your dictation and put your clipboard back.";
    const string Slow = "pFlow has not closed yet. If you dictated in the last minute, closing it now can lose those words, or what you had copied before.";
    const string Older = "This older pFlow cannot be asked to close. If you dictated in the last minute, wait a moment. Closing it too soon can lose those words, or what you had copied before.";
    const string Continue = "This continues by itself when pFlow closes.";

    readonly F.Label message = new() { AutoSize = true };
    readonly F.Label note = new() { AutoSize = true, Text = Continue };
    readonly F.FlowLayoutPanel actions = new() { AutoSize = true, WrapContents = false };
    readonly F.Button force = new() { Text = "Close pFlow now", AutoSize = true };
    readonly F.Button stop = new() { AutoSize = true };
    Stage? current;
    Choice choice;

    internal CloseWindow(bool setup)
    {
        Text = setup ? "pFlow Setup" : "pFlow";
        StartPosition = F.FormStartPosition.CenterScreen;
        FormBorderStyle = F.FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true; AutoSizeMode = F.AutoSizeMode.GrowAndShrink;
        AutoScaleMode = F.AutoScaleMode.Dpi; AutoScaleDimensions = new System.Drawing.SizeF(96, 96);
        Padding = new F.Padding(18);
        var body = new F.FlowLayoutPanel { Location = new System.Drawing.Point(18, 18), AutoSize = true, FlowDirection = F.FlowDirection.TopDown, WrapContents = false };
        message.MaximumSize = new System.Drawing.Size(410, 0);
        note.Margin = new F.Padding(3, 12, 3, 10);
        stop.Text = setup ? "Stop installing" : "Not now";
        force.Click += (_, _) => choice = Choice.Force;
        stop.Click += (_, _) => choice = Choice.Stop;
        force.Padding = stop.Padding = new F.Padding(8, 3, 8, 3);
        actions.Controls.AddRange([force, stop]);
        body.Controls.AddRange([message, note, actions]);
        Controls.Add(body);
    }

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    protected override bool ShowWithoutActivation => true;

    protected override void OnFormClosing(F.FormClosingEventArgs e)
    {
        choice = Choice.Stop;
        base.OnFormClosing(e);
    }

    internal Choice Poll(Stage stage)
    {
        if (IsDisposed || choice == Choice.Stop) return Choice.Stop;
        if (current != stage) {
            current = stage;
            message.Text = stage switch { Stage.Older => Older, Stage.Slow => Waiting + "\n\n" + Slow, _ => Waiting };
            bool ask = stage != Stage.Waiting;
            note.Visible = actions.Visible = ask;
            if (ask) {
                AcceptButton = stop;
                CancelButton = stop;
            }
            if (!Visible) {
                Show();
                // WinForms TopMost activates the window even with ShowWithoutActivation.
                const uint noSize = 1, noMove = 2, noActivate = 16;
                SetWindowPos(Handle, -1, 0, 0, 0, 0, noSize | noMove | noActivate);
            } else CenterToScreen();
            if (ask) ActiveControl = stop;
        }
        F.Application.DoEvents();
        return choice;
    }
}
