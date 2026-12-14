using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.Windows;
using Forms = System.Windows.Forms;

// Shared test-owned WinForms host window (runs in its own process so UIA and messages cross processes)
// plus the elevated-window refusal check.
internal static partial class Program
{
    static bool inlineElevatedOnly;
    static string hostDirectory = "";
    const int WM_SETTEXT = 0x000C, EM_SETSEL = 0x00B1, EM_REPLACESEL = 0x00C2;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string lParam);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    const string HostPlain = "Dear Sam,\r\nBefore  after.\r\n— cafe\u0301 中文 👋🏽 end";

    static int InlineHost(string directory)
    {
        Forms.Application.EnableVisualStyles();
        string name = Path.GetFileName(directory);
        var form = new Forms.Form { Text = name + " host", Width = 760, Height = 560, StartPosition = Forms.FormStartPosition.CenterScreen };
        var layout = new Forms.FlowLayoutPanel { Dock = Forms.DockStyle.Fill, FlowDirection = Forms.FlowDirection.TopDown, WrapContents = false };
        Forms.TextBox Box(string label, bool multiline) => new() { AccessibleName = label, Multiline = multiline, AcceptsReturn = multiline, Width = 700, Height = multiline ? 110 : 28 };
        var plain = Box("Fictional plain", true); plain.Text = HostPlain;
        var rich = new Forms.RichTextBox { AccessibleName = "Fictional rich", Width = 700, Height = 110 };
        rich.Rtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Segoe UI;}}{\colortbl;\red200\green0\blue0;}\f0\fs22\b Dear Sam,\b0\par Before  \cf1 after.\cf0\par " + RtfText("— cafe\u0301 中文 👋🏽 end") + "}";
        var secret = Box("Fictional password", false); secret.UseSystemPasswordChar = true;
        var readOnly = Box("Fictional readonly", false); readOnly.ReadOnly = true; readOnly.Text = "Read only fixture.";
        var button = new Forms.Button { AccessibleName = "Fictional button", Text = "Fictional OK", Width = 160, Height = 32 };
        foreach (var control in new Forms.Control[] { plain, rich, secret, readOnly, button }) { control.Name = control.AccessibleName!.Replace(" ", ""); layout.Controls.Add(control); }
        form.Controls.Add(layout);
        int handled = 0;
        var timer = new Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) => {
            string command = Path.Combine(directory, $"command-{handled + 1}.txt");
            if (!File.Exists(command)) return;
            string text = File.ReadAllText(command); handled++;
            if (text == "quit") { form.Close(); return; }
            int bold = rich.Text.IndexOf("Dear Sam,", StringComparison.Ordinal), red = rich.Text.IndexOf("after.", StringComparison.Ordinal);
            int keepStart = rich.SelectionStart, keepLength = rich.SelectionLength;
            bool Bold() { rich.Select(bold, 9); return bold >= 0 && rich.SelectionFont?.Bold == true; }
            bool Red() { rich.Select(red, 6); return red >= 0 && rich.SelectionColor.R == 200 && rich.SelectionColor.G == 0; }
            var reply = new { plain = plain.Text, rich = rich.Text, bold = Bold(), red = Red(), readOnly = readOnly.Text, secret = secret.Text.Length };
            rich.Select(keepStart, keepLength);
            File.WriteAllText(Path.Combine(directory, $"reply-{handled}.json"), JsonSerializer.Serialize(reply));
        };
        form.Shown += (_, _) => { timer.Start(); File.WriteAllText(Path.Combine(directory, "ready.txt"), Environment.ProcessId.ToString()); };
        Forms.Application.Run(form);
        return 0;
    }

    static string RtfText(string text) => string.Concat(text.Select(c => c < 128 ? c.ToString() : $"\\u{(short)c}?"));

    sealed record HostReport(string plain, string rich, bool bold, bool red, string readOnly, int secret);
    static int hostCommands;
    static async Task<HostReport> AskHost(string directory)
    {
        int id = ++hostCommands; File.WriteAllText(Path.Combine(directory, $"command-{id}.txt"), "report");
        string reply = Path.Combine(directory, $"reply-{id}.json");
        for (int i = 0; i < 100 && !File.Exists(reply); i++) await Task.Delay(50);
        await Task.Delay(50);
        return JsonSerializer.Deserialize<HostReport>(File.ReadAllText(reply))!;
    }
    static void QuitHost(string directory) => File.WriteAllText(Path.Combine(directory, $"command-{++hostCommands}.txt"), "quit");

    static async Task<int> StartHost(string directory)
    {
        Directory.CreateDirectory(directory);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        start.ArgumentList.Add(root); start.ArgumentList.Add("--inline-host"); start.ArgumentList.Add(directory);
        Process.Start(start);
        return await WaitHost(directory);
    }
    static async Task<int> WaitHost(string directory)
    {
        string ready = Path.Combine(directory, "ready.txt");
        for (int i = 0; i < 200 && !File.Exists(ready); i++) await Task.Delay(50);
        Check("test-owned host window is ready", File.Exists(ready));
        return int.Parse(File.ReadAllText(ready));
    }

    static AutomationElement Named(AutomationElement window, string name) =>
        window.FindFirst(TreeScope.Descendants, new OrCondition(new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.AutomationIdProperty, name.Replace(" ", ""))))
            ?? throw new Exception("No fixture field " + name);
    static IntPtr Handle(AutomationElement field) => new(field.Current.NativeWindowHandle);
    static void PersonSelects(AutomationElement field, int start, int end) => SendMessage(Handle(field), EM_SETSEL, new IntPtr(start), new IntPtr(end));
    static void PersonTypes(AutomationElement field, string text) => SendMessage(Handle(field), EM_REPLACESEL, new IntPtr(1), text);
    static TextSpan Selection(AutomationElement field)
    {
        var pattern = (TextPattern)field.GetCurrentPattern(TextPattern.Pattern); var selection = pattern.GetSelection()[0];
        var prefix = pattern.DocumentRange.Clone(); prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.Start);
        return new TextSpan(prefix.GetText(-1).Length, selection.GetText(-1).Length);
    }
    static async Task Place(AutomationElement window, AutomationElement field)
    {
        var id = field.GetRuntimeId();
        for (int attempt = 0; attempt < 3; attempt++) {
            await Activate(window, field);
            try { field.SetFocus(); } catch (InvalidOperationException) { }
            for (int i = 0; i < 20; i++) {
                await Task.Delay(50);
                try { if (AutomationElement.FocusedElement.GetRuntimeId().SequenceEqual(id)) return; } catch (ElementNotAvailableException) { }
            }
        }
        Check("fictional field focused", false);
    }
    static int Occurrences(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;

    static async Task InlineElevated()
    {
        string directory = harnessArgs.SkipWhile(a => a != "--elevated-dir").Skip(1).First();
        await WaitHost(directory);
        var host = await WindowWith(Path.GetFileName(directory) + " host");
        var plain = Named(host, "Fictional plain");
        await Place(host, plain);
        using var owner = new HwndSource(new HwndSourceParameters("pFlow elevated owner") { Width = 10, Height = 10 });
        var target = InsertionTarget.Capture();
        RequirePrivateClipboard();
        var delivered = await target.DeliverTake("Fictional elevated words.", owner.Handle, false, new CaretSpacing(), () => false, CancellationToken.None);
        Check("elevated window refused with paste card and text unchanged", !delivered.Sent && delivered.Card == DeliveryCard.ClipboardPaste && (await AskHost(directory)).plain == HostPlain);
        QuitHost(directory);
    }

    static async Task CloseOurNotepadTab(AutomationElement window, string name)
    {
        try {
            var tab = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem)).Cast<AutomationElement>().SingleOrDefault(x => x.Current.Name.Contains(name));
            if (tab == null) return;
            ((SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); await Task.Delay(300);
            bool popup = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "Popup")) != null;
            if (!window.Current.Name.Contains(name) || popup) return;
            await Activate(window);
            var file = window.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem), new PropertyCondition(AutomationElement.NameProperty, "File")));
            ((ExpandCollapsePattern)file.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand(); await Task.Delay(400);
            if (!window.Current.Name.Contains(name)) return;
            var close = AutomationElement.RootElement.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem), new PropertyCondition(AutomationElement.NameProperty, "Close tab"), new PropertyCondition(AutomationElement.ProcessIdProperty, window.Current.ProcessId)));
            ((InvokePattern)close.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            for (int i = 0; i < 30; i++) {
                await Task.Delay(150);
                var skip = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>().FirstOrDefault(x => x.Current.Name is "Don't save" or "Don’t save");
                if (skip != null) { ((InvokePattern)skip.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); break; }
            }
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { }
    }
}
