using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;

namespace PFlow.Windows;

/// Machine-wide registration for pFlow's speech-category TSF DLL under %ProgramFiles%\pFlow\TextService\<sha12>\.
/// Verifies compiled-in SHA-256, owner/protected ACLs, and writes HKLM HostExe so add-ons trust only this install.
internal static class TextServiceRegistration
{
    public const string RegisterSwitch = "--register-text-service";
    public const string UnregisterSwitch = "--unregister-text-service";
    const uint MoveFileDelayUntilReboot = 0x00000004;

    internal static string PayloadDllPath() =>
        Path.Combine(AppContext.BaseDirectory, "text-service", "pFlowTextService.dll");

    internal static string AppRoot {
        get {
            string? pf = Environment.GetEnvironmentVariable("ProgramW6432");
            if (string.IsNullOrWhiteSpace(pf)) pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return Path.Combine(pf, "pFlow");
        }
    }

    internal static string MachineRoot => Path.Combine(AppRoot, "TextService");

    internal static string LegacyProgramDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "pFlow", "TextService");

    internal static bool IsRegistered()
    {
        try {
            using var hklm = OpenNativeHklm(writable: false);
            using var inproc = hklm.OpenSubKey(TextServiceInstallPolicy.InprocSubKey);
            using var tip = hklm.OpenSubKey(TextServiceInstallPolicy.CtfTipSubKey);
            string? path = inproc?.GetValue(null) as string;
            return tip != null
                && !string.IsNullOrWhiteSpace(path)
                && TextServiceInstallPolicy.IsUnderTrustedRoot(path, MachineRoot)
                && File.Exists(path);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            return false;
        }
    }

    internal static bool NeedsRegistration()
    {
        string source = PayloadDllPath();
        string? expectedSha = TextServiceHashes.ExpectedForCurrentProcess();
        if (!File.Exists(source) || string.IsNullOrWhiteSpace(expectedSha)) return false;
        try {
            using var hklm = OpenNativeHklm(writable: false);
            using var clsid = hklm.OpenSubKey(TextServiceInstallPolicy.ClsidSubKey);
            using var inproc = hklm.OpenSubKey(TextServiceInstallPolicy.InprocSubKey);
            using var tip = hklm.OpenSubKey(TextServiceInstallPolicy.CtfTipSubKey);
            string? regPath = inproc?.GetValue(null) as string;
            string? regSha = clsid?.GetValue(TextServiceInstallPolicy.ShaValueName) as string;
            string? regHost = clsid?.GetValue(TextServiceInstallPolicy.HostExeValueName) as string;
            string? hostExe = Environment.ProcessPath;
            return TextServiceInstallPolicy.NeedsRegistration(
                tip != null && !string.IsNullOrWhiteSpace(regPath),
                regPath,
                !string.IsNullOrWhiteSpace(regPath) && File.Exists(regPath),
                regSha,
                expectedSha,
                MachineRoot,
                regHost,
                hostExe);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            return true;
        }
    }

    internal static bool RegisterElevated()
    {
        if (!File.Exists(PayloadDllPath())) return false;
        if (!NeedsRegistration()) return true;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return false;
        return RunElevated(exe, RegisterSwitch);
    }

    internal static bool UnregisterElevated()
    {
        if (!HasAnyMachineRegistrationOrFiles()) return true;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return false;
        return RunElevated(exe, UnregisterSwitch);
    }

    static bool HasAnyMachineRegistrationOrFiles()
    {
        try {
            using var hklm = OpenNativeHklm(writable: false);
            using var clsid = hklm.OpenSubKey(TextServiceInstallPolicy.ClsidSubKey);
            using var tip = hklm.OpenSubKey(TextServiceInstallPolicy.CtfTipSubKey);
            if (clsid != null || tip != null) return true;
        } catch (Exception) { return true; }
        return Directory.Exists(MachineRoot) || Directory.Exists(LegacyProgramDataRoot);
    }

    static bool RunElevated(string exe, string arguments)
    {
        try {
            var info = new ProcessStartInfo(exe, arguments) {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var process = Process.Start(info);
            if (process == null) return false;
            process.WaitForExit(30000);
            return process.HasExited && process.ExitCode == 0;
        } catch (System.ComponentModel.Win32Exception) {
            // User declined UAC (1223) or elevation unavailable.
            return false;
        } catch (Exception error) when (error is IOException or InvalidOperationException) {
            return false;
        }
    }

    /// Runs elevated with zero user-supplied arguments: checks adjacent DLL against compiled-in SHA-256,
    /// secures %ProgramFiles%\pFlow\TextService\<sha12>\, re-hashes after copy, registers, and writes HKLM HostExe.
    internal static int RunRegisterInProcess()
    {
        try {
            string? expectedSha = TextServiceHashes.ExpectedForCurrentProcess();
            string? hostExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(expectedSha) || string.IsNullOrWhiteSpace(hostExe)) return 2;

            string sourceDll = PayloadDllPath();
            if (!File.Exists(sourceDll) || File.GetAttributes(sourceDll).HasFlag(FileAttributes.ReparsePoint)) return 2;
            string sourceSha = FileSha256(sourceDll);
            if (!TextServiceInstallPolicy.MatchesCompiledHash(sourceSha, expectedSha)) return 3;

            EnsureTrustedDirectory(AppRoot);
            EnsureTrustedDirectory(MachineRoot);
            string versionDir = Path.Combine(MachineRoot, TextServiceInstallPolicy.VersionedFolderName(expectedSha));
            EnsureTrustedDirectory(versionDir);

            string targetDll = Path.Combine(versionDir, "pFlowTextService.dll");
            if (File.Exists(targetDll)) {
                if (File.GetAttributes(targetDll).HasFlag(FileAttributes.ReparsePoint) || !HasTrustedFileOwner(targetDll))
                    File.Delete(targetDll);
            }
            if (!File.Exists(targetDll) || !TextServiceInstallPolicy.MatchesCompiledHash(FileSha256(targetDll), expectedSha))
                File.Copy(sourceDll, targetDll, overwrite: true);
            LockFileAcl(targetDll);

            // Re-hash after writing and locking ACLs before loading the DLL elevated.
            if (!TextServiceInstallPolicy.MatchesCompiledHash(FileSha256(targetDll), expectedSha)) {
                try { File.Delete(targetDll); } catch { }
                return 4;
            }

            int hr = InvokeDllEntry(targetDll, "DllRegisterServer");
            if (hr < 0) return hr;

            using (var hklm = OpenNativeHklm(writable: true))
            using (var key = hklm.CreateSubKey(TextServiceInstallPolicy.ClsidSubKey)) {
                key?.SetValue(TextServiceInstallPolicy.ShaValueName, expectedSha, RegistryValueKind.String);
                key?.SetValue(TextServiceInstallPolicy.HostExeValueName, Path.GetFullPath(hostExe), RegistryValueKind.String);
            }

            SweepOtherVersions(versionDir);
            if (Directory.Exists(LegacyProgramDataRoot)) DeleteTreeOrScheduleReboot(LegacyProgramDataRoot);
            return 0;
        } catch (Exception) {
            return 1;
        }
    }

    /// Runs elevated: unregisters COM/CTF keys (if trusted DLL exists) and deletes %ProgramFiles% and legacy %ProgramData% trees.
    internal static int RunUnregisterInProcess()
    {
        try {
            using var hklm = OpenNativeHklm(writable: true);
            string? regPath = null;
            using (var inproc = hklm.OpenSubKey(TextServiceInstallPolicy.InprocSubKey))
                regPath = inproc?.GetValue(null) as string;
            // Never load a DLL from ProgramData or any user-writable path while elevated.
            if (!string.IsNullOrWhiteSpace(regPath)
                && TextServiceInstallPolicy.IsUnderTrustedRoot(regPath, MachineRoot)
                && File.Exists(regPath)
                && !File.GetAttributes(regPath).HasFlag(FileAttributes.ReparsePoint)
                && HasTrustedFileOwner(regPath)) {
                InvokeDllEntry(regPath, "DllUnregisterServer");
            }

            hklm.DeleteSubKeyTree(TextServiceInstallPolicy.ClsidSubKey, throwOnMissingSubKey: false);
            hklm.DeleteSubKeyTree(TextServiceInstallPolicy.CtfTipSubKey, throwOnMissingSubKey: false);

            if (Directory.Exists(MachineRoot)) DeleteTreeOrScheduleReboot(MachineRoot);
            if (Directory.Exists(LegacyProgramDataRoot)) DeleteTreeOrScheduleReboot(LegacyProgramDataRoot);
            return 0;
        } catch (Exception) {
            return 1;
        }
    }

    static RegistryKey OpenNativeHklm(bool writable) =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
            Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);

    static bool IsTrustedOwner(IdentityReference? owner)
    {
        if (owner is not SecurityIdentifier sid) return false;
        return sid.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null))
            || sid.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
    }

    static bool HasTrustedFileOwner(string file)
    {
        var info = new FileInfo(file);
        var acl = info.GetAccessControl(AccessControlSections.Owner);
        return IsTrustedOwner(acl.GetOwner(typeof(SecurityIdentifier)));
    }

    static void EnsureTrustedDirectory(string dir)
    {
        if (Directory.Exists(dir)) {
            if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) {
                Directory.Delete(dir, recursive: false);
            } else {
                var existing = new DirectoryInfo(dir);
                var existingAcl = existing.GetAccessControl(AccessControlSections.Owner);
                if (!IsTrustedOwner(existingAcl.GetOwner(typeof(SecurityIdentifier))))
                    Directory.Delete(dir, recursive: true);
            }
        }
        Directory.CreateDirectory(dir);
        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException("Refused reparse point in trusted directory.");

        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var appPackages = new SecurityIdentifier("S-1-15-2-1");
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        var acl = new DirectorySecurity();
        acl.SetOwner(admins);
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(appPackages, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(dir).SetAccessControl(acl);
    }

    static void LockFileAcl(string file)
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var appPackages = new SecurityIdentifier("S-1-15-2-1");

        var acl = new FileSecurity();
        acl.SetOwner(admins);
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(appPackages, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        new FileInfo(file).SetAccessControl(acl);
    }

    static int InvokeDllEntry(string dllPath, string entry)
    {
        IntPtr module = LoadLibraryW(dllPath);
        if (module == IntPtr.Zero) return unchecked((int)0x8007007E);
        try {
            IntPtr proc = GetProcAddress(module, entry);
            if (proc == IntPtr.Zero) return unchecked((int)0x8007007F);
            var fn = Marshal.GetDelegateForFunctionPointer<DllRegDelegate>(proc);
            return fn();
        } finally {
            FreeLibrary(module);
        }
    }

    static void SweepOtherVersions(string keepDir)
    {
        if (!Directory.Exists(MachineRoot)) return;
        foreach (string dir in Directory.EnumerateDirectories(MachineRoot)) {
            if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(keepDir), StringComparison.OrdinalIgnoreCase)) continue;
            DeleteTreeOrScheduleReboot(dir);
        }
    }

    static void DeleteTreeOrScheduleReboot(string dir)
    {
        try {
            Directory.Delete(dir, recursive: true);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MoveFileExW(file, null, MoveFileDelayUntilReboot); }
            }
            MoveFileExW(dir, null, MoveFileDelayUntilReboot);
        }
    }

    internal static string FileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DllRegDelegate();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)] static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFileExW(string existing, string? next, uint flags);
}
