using Microsoft.Win32;
using PFlow.Core;
using PFlow.Windows;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

internal static partial class Program
{
    /// W6: a harness build is pFlow Dev (nothing sets PFlowRelease). Its names are its own, its styles and pictures load
    /// under its own assembly name, and its start-up steps and its uninstall leave everything the installed pFlow owns
    /// (Run value, Installed apps row, install and data folders) exactly as it was. Nothing is printed but same/changed.
    static void NativeIdentity()
    {
        _ = Application.Current ?? new PFlow.Windows.Program { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var identity = ThisCopy.Identity; string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Check("a harness build is pFlow Dev, built as pFlowDev", identity == AppIdentity.Dev && typeof(ThisCopy).Assembly.GetName().Name == "pFlowDev");
        Check("pFlow Dev keeps its data in %LOCALAPPDATA%\\pFlow Dev", ThisCopy.DataDirectory == Path.Combine(local, "pFlow Dev"));
        Check("pFlow Dev's styles and pictures load under its own assembly name",
            Application.LoadComponent(ThisCopy.Component("SettingsStyles.xaml")) is ResourceDictionary && Application.GetResourceStream(ThisCopy.Resource("Assets/PeshMark.png")) is { } mark && mark.Stream.Length > 0);
        string Installed()
        {
            var text = new StringBuilder();
            using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) text.Append(run?.GetValue(AppIdentity.Release.RunValue)).Append('|').Append(run?.GetValue(AppIdentity.Dev.RunValue) == null);
            using (var row = Registry.CurrentUser.OpenSubKey(AppIdentity.Release.UninstallKey!)) if (row != null) foreach (string name in row.GetValueNames().Order()) text.Append('|').Append(name).Append('=').Append(row.GetValue(name));
            using (var devRow = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppIdentity.Dev.DisplayName)) text.Append("|dev row ").Append(devRow == null);
            foreach (string folder in new[] { AppIdentity.Release.InstallRoot(local)!, AppIdentity.Release.DataDirectory(local) }) {
                text.Append('|').Append(Directory.Exists(folder));
                if (Directory.Exists(folder)) foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.TopDirectoryOnly).OrderBy(f => f.Name)) text.Append('|').Append(file.Name).Append(':').Append(file.Length).Append(':').Append(file.LastWriteTimeUtc.Ticks);
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }
        string before = Installed();
        // What a dev build does at start, then what its uninstall would do.
        StaleCopies.RepointRunKey(); Uninstaller.Register(); StaleCopies.ListenForNewerCopy(() => throw new InvalidOperationException("pFlow Dev must not listen for a newer copy"));
        using (var lockProbe = new Mutex(false, AppIdentity.Dev.InstanceLock + "-probe-fictional")) Check("pFlow Dev never takes over another copy", !StaleCopies.TakeOverFromOlderCopy(lockProbe));
        var error = Console.Error; var said = new StringWriter(); Console.SetError(said);
        int uninstalled; try { uninstalled = Uninstaller.Run(quiet: true); } finally { Console.SetError(error); }
        Check("pFlow Dev's uninstall removes nothing and says why", uninstalled == 1 && said.ToString().Trim() == AppIdentity.DevUninstall);
        Check("the installed pFlow's Run value, Installed apps row and folders are as they were, and pFlow Dev wrote no row or Run value of its own", Installed() == before);
    }
}
