using Microsoft.Win32;
using PFlow.Windows;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;

internal static partial class Program
{
    sealed class LoginBox : CheckBox { internal void ClickOnce() => OnClick(); }

    static void NativeLogin()
    {
        string path = @"Software\pFlow-test-" + Guid.NewGuid();
        string name = ThisCopy.Identity.RunValue;
        const string current = @"Software\Microsoft\Windows\CurrentVersion\";
        var box = new LoginBox();
        var window = new Window { Content = box, Width = 180, Height = 90 };
        string? note = null;
        try {
            using var hive = Registry.CurrentUser.CreateSubKey(path);
            SettingsWindow.BindLogin(box, hive, text => note = text);
            window.Show(); window.UpdateLayout(); box.Focus(); Drain();
            string? Entry() { using var run = hive.OpenSubKey(current + "Run"); return run?.GetValue(name) as string; }
            box.ClickOnce();
            Check("login click writes quoted path", Entry() == $"\"{Environment.ProcessPath}\"");
            foreach (var input in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 1, Key.Space) { RoutedEvent = input });
            Check("login Space removes entry", box.IsChecked == false && Entry() == null);
            ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(box).GetPattern(PatternInterface.Toggle)).Toggle();
            Check("login automation writes quoted path", Entry() == $"\"{Environment.ProcessPath}\"" && string.IsNullOrEmpty(note));
            using var readOnly = Registry.CurrentUser.OpenSubKey(path)!;
            var denied = new CheckBox();
            SettingsWindow.BindLogin(denied, readOnly, text => note = text);
            denied.IsChecked = false;
            Check("failed write reads On back", denied.IsChecked == true && Entry() != null && note == "pFlow couldn't change this. Try again.");
            using var approval = hive.CreateSubKey(current + @"Explorer\StartupApproved\Run32");
            approval.SetValue(name, new byte[] { 7, 0, 0, 0 });
            var disabled = new CheckBox();
            SettingsWindow.BindLogin(disabled, hive, text => note = text);
            Check("Windows Off wins over Run", disabled.IsChecked == false && !disabled.IsEnabled && note == "Windows has turned this off. You can turn it on in Startup apps.");
            using var runKey = hive.OpenSubKey(current + "Run", writable: true)!;
            runKey.DeleteValue(name);
            var absent = new CheckBox();
            note = null;
            SettingsWindow.BindLogin(absent, hive, text => note = text);
            Check("orphaned Windows Off leaves login usable", absent.IsEnabled && absent.IsChecked == false && note == null);
            absent.IsChecked = true;
            Check("restoring Run makes Windows Off actionable", Entry() == $"\"{Environment.ProcessPath}\"" &&
                !absent.IsEnabled && absent.IsChecked == false && note == "Windows has turned this off. You can turn it on in Startup apps.");
        } finally { window.Close(); Registry.CurrentUser.DeleteSubKeyTree(path, false); }
    }
}
