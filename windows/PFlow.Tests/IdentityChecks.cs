using PFlow.Core;

// W6: pFlow (the release) and pFlow Dev. The release names are the strings every release has used, so an installed
// copy keeps its data, sign-in launch and Installed apps row; no dev name can reach them.
internal static class IdentityChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }

    public static void Run()
    {
        var release = AppIdentity.Release; var dev = AppIdentity.Dev;
        Check("release names are exactly the ones every release has used",
            release.Kind == "release" && release.IsRelease && release.DataFolder == "pFlow" && release.ProcessName == "pFlow" && release.Executable == "pFlow.exe"
            && release.InstanceLock == @"Local\pFlow-by-Pesh-Windows" && release.QuitSignal == @"Local\pFlow-by-Pesh-Windows-quit"
            && release.OpenSettingsSignal == @"Local\pFlow-by-Pesh-Windows-settings" && release.UninstallQuitSignal == @"Local\pFlow-by-Pesh-Windows-uninstall-quit"
            && release.UninstallingLock == @"Local\pFlow-by-Pesh-Windows-uninstalling" && release.RunValue == "pFlow by Pesh" && release.Shortcut == "pFlow by Pesh.lnk"
            && release.DisplayName == "pFlow by Pesh" && release.InstallFolder == "pFlow" && release.UninstallKey == @"Software\Microsoft\Windows\CurrentVersion\Uninstall\pFlow by Pesh");
        string local = Path.Combine(Path.GetTempPath(), "pflow-identity-fictional", "Local");
        Check("the release keeps %LOCALAPPDATA%\\pFlow and installs into Programs\\pFlow",
            release.DataDirectory(local) == Path.Combine(local, "pFlow") && release.InstallRoot(local) == Path.Combine(local, "Programs", "pFlow"));
        Check("the release registers its Installed apps row, repoints the Run key, takes over older copies and installs updates",
            release.RegistersUninstallEntry && release.RepointsRunKey && release.TakesOverOtherCopies && release.InstallsUpdates);
        Check("the Installed apps row is still the release's", UninstallEntry.KeyPath == release.UninstallKey && UninstallEntry.DisplayName == "pFlow by Pesh"
            && UninstallEntry.OwnsFolder("pFlow") && UninstallEntry.OwnsFolder("pFlow.previous-0123456789abcdef0123456789abcdef") && !UninstallEntry.OwnsFolder("pFlow Dev") && !UninstallEntry.OwnsFolder("pFlowDev"));
        Check("pFlow Dev has its own data folder, program, lock and signals, Run value and shortcut",
            dev.Kind == "dev" && !dev.IsRelease && dev.DataFolder == "pFlow Dev" && dev.ProcessName == "pFlowDev" && dev.Executable == "pFlowDev.exe"
            && dev.InstanceLock == @"Local\pFlow-by-Pesh-Windows-Dev" && dev.QuitSignal == @"Local\pFlow-by-Pesh-Windows-Dev-quit"
            && dev.RunValue == "pFlow by Pesh (Dev)" && dev.Shortcut == "pFlow by Pesh (Dev).lnk" && dev.DataDirectory(local) == Path.Combine(local, "pFlow Dev"));
        Check("pFlow Dev is never installed: no install folder and no Installed apps row", dev.InstallFolder == null && dev.InstallRoot(local) == null && dev.UninstallKey == null);
        Check("pFlow Dev never registers, repoints the Run key, takes over another pFlow or installs an update",
            !dev.RegistersUninstallEntry && !dev.RepointsRunKey && !dev.TakesOverOtherCopies && !dev.InstallsUpdates);
        string[] Names(AppIdentity identity) => [identity.DataFolder, identity.ProcessName, identity.Executable, identity.InstanceLock, identity.QuitSignal, identity.OpenSettingsSignal,
            identity.UninstallQuitSignal, identity.UninstallingLock, identity.RunValue, identity.Shortcut, identity.DisplayName];
        Check("no pFlow Dev name equals any release name, in any case", !Names(dev).Any(name => Names(release).Contains(name, StringComparer.OrdinalIgnoreCase)));
        Check("only the exact release mark makes a release build; anything else is pFlow Dev",
            AppIdentity.FromMetadata("release") == release && AppIdentity.FromMetadata("dev") == dev && AppIdentity.FromMetadata(null) == dev
            && AppIdentity.FromMetadata("") == dev && AppIdentity.FromMetadata("Release") == dev && AppIdentity.FromMetadata("release ") == dev && AppIdentity.MetadataKey == "PFlowIdentity");
        Check("a log may name pFlow Dev's own program like pFlow's", PrivateLog.AppLabel("pFlowDev") == "pFlowDev" && PrivateLog.AppLabel("pflow") == "pflow" && PrivateLog.AppLabel("pFlowDevX") == "other");
        Console.WriteLine($"{passed} identity checks passed.");
    }
}
