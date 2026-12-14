using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace PFlow.Windows;

/// Read-only status checks and uninstall trigger for the machine-wide TSF helper under <ProgramFilesDir>\pFlow\.
/// Never elevates pFlow.exe, never touches %ProgramData%, and reads ProgramFilesDir strictly from 64-bit HKLM.
internal static class TextServiceRegistration
{
    const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    internal static string? ReadProgramFilesDir()
    {
        try {
            using var hklm = OpenNativeHklm();
            using var cv = hklm.OpenSubKey(CurrentVersionKey);
            string? value = cv?.GetValue("ProgramFilesDir") as string;
            if (!TextServiceInstallPolicy.IsValidProgramFilesPath(value)) return null;
            string clean = value!.Trim().TrimEnd('\\');
            return VerifyDirectoryChain(clean, allowTrustedInstaller: true) ? clean : null;
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            return null;
        }
    }

    internal static bool IsRegistered()
    {
        try {
            string? pf = ReadProgramFilesDir();
            if (pf == null) return false;
            string machineRoot = TextServiceInstallPolicy.MachineRoot(pf);
            using var hklm = OpenNativeHklm();
            using var clsid = hklm.OpenSubKey(TextServiceInstallPolicy.ClsidSubKey);
            using var inproc = hklm.OpenSubKey(TextServiceInstallPolicy.InprocSubKey);
            using var tip = hklm.OpenSubKey(TextServiceInstallPolicy.CtfTipSubKey);
            string? path = inproc?.GetValue(null) as string;
            uint proto = ReadDword(clsid, TextServiceInstallPolicy.ProtocolVersionValueName);
            bool exists = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
            if (!TextServiceInstallPolicy.IsUsableRegistration(tip != null, path, exists, machineRoot, proto))
                return false;
            return IsTrustedFile(path!);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            return false;
        }
    }

    /// Runs the admin-owned helper in Program Files with --unregister (zero path arguments).
    /// Returns true if nothing was registered or if the helper succeeded.
    internal static bool UnregisterElevated()
    {
        string? pf = ReadProgramFilesDir();
        if (pf == null) return !HasRegistryKeys();
        string appRoot = TextServiceInstallPolicy.AppRoot(pf);
        string machineRoot = TextServiceInstallPolicy.MachineRoot(pf);
        string helper = TextServiceInstallPolicy.HelperPath(pf);
        if (!HasRegistryKeys() && !Directory.Exists(machineRoot) && !File.Exists(helper))
            return true;
        if (!VerifyDirectoryChain(appRoot, allowTrustedInstaller: false) || !IsTrustedFile(helper))
            return false;
        try {
            var info = new ProcessStartInfo(helper, TextServiceInstallPolicy.HelperUnregisterArg) {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(info);
            if (process == null) return false;
            process.WaitForExit(120000);
            return process.HasExited && process.ExitCode == 0 && !HasRegistryKeys();
        } catch (System.ComponentModel.Win32Exception) {
            return false;
        } catch (Exception error) when (error is IOException or InvalidOperationException) {
            return false;
        }
    }

    static bool HasRegistryKeys()
    {
        try {
            using var hklm = OpenNativeHklm();
            using var clsid = hklm.OpenSubKey(TextServiceInstallPolicy.ClsidSubKey);
            using var tip = hklm.OpenSubKey(TextServiceInstallPolicy.CtfTipSubKey);
            return clsid != null || tip != null;
        } catch (Exception) {
            return true;
        }
    }

    static RegistryKey OpenNativeHklm() =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
            Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);

    static uint ReadDword(RegistryKey? key, string name) =>
        key?.GetValue(name) is int i && i >= 0 ? (uint)i : 0u;

    static bool IsTrustedOwner(IdentityReference? owner, bool allowTrustedInstaller)
    {
        if (owner is not SecurityIdentifier sid) return false;
        if (sid.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null))) return true;
        if (sid.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))) return true;
        return allowTrustedInstaller && sid.Equals(new SecurityIdentifier(TrustedInstallerSid));
    }

    static bool IsTrustedFile(string path)
    {
        try {
            if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
            var acl = new FileInfo(path).GetAccessControl(AccessControlSections.Owner);
            return IsTrustedOwner(acl.GetOwner(typeof(SecurityIdentifier)), allowTrustedInstaller: false);
        } catch (Exception) {
            return false;
        }
    }

    static bool VerifyDirectoryChain(string dir, bool allowTrustedInstaller)
    {
        try {
            if (!TextServiceInstallPolicy.IsValidProgramFilesPath(dir) || !Directory.Exists(dir)) return false;
            int pos = 3;
            while (pos <= dir.Length) {
                int next = dir.IndexOf('\\', pos);
                string part = next < 0 ? dir : dir[..next];
                if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) return false;
                var acl = new DirectoryInfo(part).GetAccessControl(AccessControlSections.Owner);
                bool allowTi = allowTrustedInstaller || next > 0;
                if (!IsTrustedOwner(acl.GetOwner(typeof(SecurityIdentifier)), allowTi)) return false;
                if (next < 0) break;
                pos = next + 1;
            }
            return true;
        } catch (Exception) {
            return false;
        }
    }
}
