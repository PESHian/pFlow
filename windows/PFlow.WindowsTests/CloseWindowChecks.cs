using PFlow.Windows;
using F = System.Windows.Forms;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal static partial class Program
{

    [DllImport("user32.dll")]
    static extern IntPtr SetActiveWindow(IntPtr window);

    static int CloseWindows(string output)
    {
        F.Application.SetHighDpiMode(F.HighDpiMode.PerMonitorV2);
        F.Application.EnableVisualStyles();
        Directory.CreateDirectory(output);
        static IEnumerable<System.Diagnostics.Process> BrokenList()
        {
            yield return Missing();
            static System.Diagnostics.Process Missing() => throw new IOException();
        }
        foreach (bool setup in new[] { true, false }) {
            string? shown = null;
            Check("close failure stops", !CloseRunning.End(BrokenList(), setup, out _, (text, title) => shown = title + " " + text));
            Check("close failure explains how to quit", shown?.StartsWith(setup ? "pFlow Setup pFlow Setup could not close" : "pFlow pFlow is already running") == true
                && shown.Contains("near the clock"));
        }
        using var editor = new F.Form();
        editor.Show(); SetActiveWindow(editor.Handle);
        foreach (bool setup in new[] { true, false }) {
            foreach (var stage in Enum.GetValues<ClosePolicy.Stage>()) {
                using var closing = new CloseWindow(setup);
                closing.Poll(stage);
                closing.Close();
                Check($"close cancels {setup} {stage}", closing.Poll(ClosePolicy.Stage.Slow) == ClosePolicy.Choice.Stop);
            }
            foreach (bool older in new[] { false, true }) {
                using var window = new CloseWindow(setup);
                var target = setup ? "setup" : "takeover";
                void Capture(ClosePolicy.Stage stage)
                {
                    SetActiveWindow(editor.Handle);
                    window.Poll(stage);
                    Check("wait leaves editor active", editor.ContainsFocus && !window.ContainsFocus);
                    window.Refresh();
                    F.Application.DoEvents();
                    using var shot = new Bitmap(window.Width, window.Height);
                    window.DrawToBitmap(shot, new Rectangle(Point.Empty, window.Size));
                    Check("window capture", Enumerable.Range(0, shot.Height).Any(y => Enumerable.Range(0, shot.Width)
                        .Any(x => shot.GetPixel(x, y) != shot.GetPixel(0, 0))));
                    int scale = window.DeviceDpi * 100 / 96;
                    var name = $"{target}-{stage}-{scale}";
                    shot.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
                    var body = window.Controls[0];
                    var buttons = body.Controls[2].Controls.Cast<F.Button>().ToArray();
                    bool ask = stage != ClosePolicy.Stage.Waiting;
                    Check(name + " title and actions", window.Text == (setup ? "pFlow Setup" : "pFlow")
                        && buttons.All(b => b.Visible == ask) && buttons[0].Text == "Close pFlow now"
                        && buttons[1].Text == (setup ? "Stop installing" : "Not now"));
                    Check(name + " fits", window.ClientRectangle.Contains(body.Bounds)
                        && body.Controls.Cast<F.Control>().Where(c => c.Visible).All(c => body.ClientRectangle.Contains(c.Bounds)));
                    if (!ask) return;
                    Check(name + " one line per button", buttons[0].Top == buttons[1].Top
                        && buttons.All(b => F.TextRenderer.MeasureText(b.Text, b.Font).Width <= b.ClientSize.Width));
                    Check(name + " safe default", window.AcceptButton == buttons[1]);
                    SetActiveWindow(window.Handle); F.Application.DoEvents();
                    Check(name + " safe keyboard focus", window.ActiveControl == buttons[1] && buttons[1].Focused);
                    buttons[setup ? 1 : 0].PerformClick();
                    Check(name + " action", window.Poll(stage) == (setup ? ClosePolicy.Choice.Stop : ClosePolicy.Choice.Force));
                }
                if (!older) Capture(ClosePolicy.Stage.Waiting);
                Capture(older ? ClosePolicy.Stage.Older : ClosePolicy.Stage.Slow);
            }
        }
        Console.WriteLine($"{passed} close-window checks passed");
        return 0;
    }
}
