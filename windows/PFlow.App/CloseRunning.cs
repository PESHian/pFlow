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

    internal static bool End(IEnumerable<Process> copies, bool setup)
    {
        var id = AppIdentity.Release;
        foreach (var process in copies) {
            using var window = new CloseWindow(setup);
            try {
                if (process.HasExited) continue;
                Version? version = null;
                if (PathOf(process) is string path && File.Exists(path)) {
                    var info = FileVersionInfo.GetVersionInfo(path);
                    version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
                }
                using var held = new Mutex(false, id.UninstallingLock);
                using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, id.UninstallQuitSignal);
                if (!Run(version, process.WaitForExit, () => signal.Set(), window.Poll, () => process.Kill(), () => Environment.TickCount64)) return false;
            } catch (InvalidOperationException) when (process.HasExited) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
                return false;
            }
        }
        return true;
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
        MaximizeBox = MinimizeBox = ControlBox = false;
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

    internal Choice Poll(Stage stage)
    {
        if (current != stage) {
            current = stage;
            message.Text = stage switch { Stage.Older => Older, Stage.Slow => Waiting + "\n\n" + Slow, _ => Waiting };
            bool ask = stage != Stage.Waiting;
            note.Visible = actions.Visible = ask;
            if (ask) {
                AcceptButton = stage == Stage.Older ? force : stop;
                CancelButton = stop;
            }
            if (!Visible) Show();
            else CenterToScreen();
            if (ask) ActiveControl = stage == Stage.Older ? force : stop;
        }
        F.Application.DoEvents();
        return choice;
    }
}
