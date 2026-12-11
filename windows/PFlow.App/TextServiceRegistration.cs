using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;

namespace PFlow.Windows;

/// Machine-wide registration for pFlow's speech-category TSF DLL.
/// Installs into a hash-versioned %ProgramData% folder so locked DLLs never block updates.
internal static class TextServiceRegistration
{
    public const string RegisterSwitch = "--register-text-service";
    public const string UnregisterSwitch = "--unregister-text-service";
    const string ShaValueName = "Sha256";
    const uint MoveFileDelayUntilReboot = 0x00000004;

    internal static string PayloadDllPath(string? baseDirectory = null) =>
        Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "text-service", "pFlowTextService.dll");

    internal static string MachineRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "pFlow", "TextService");

    internal static bool IsRegistered()
    {
        try {
            using var inproc = Registry.LocalMachine.OpenSubKey(TextServiceInstallPolicy.InprocSubKey);
            using var tip = Registry.LocalMachine.OpenSubKey(TextServiceInstallPolicy.CtfTipSubKey);
            string? path = inproc?.GetValue(null) as string;
            return tip != null && !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            return false;
        }
    }

    internal static bool NeedsRegistration(string? payloadDll = null)
    {
        string source = payloadDll ?? PayloadDllPath();
        if (!File.Exists(source)) return false;
        try {
            using var clsid = Registry.LocalMachine.OpenSubKey(TextServiceInstallPolicy.ClsidSubKey);
            using var inproc = Registry.LocalMachine.OpenSubKey(TextServiceInstallPolicy.InprocSubKey);
            using var tip = Registry.LocalMachine.OpenSubKey(TextServiceInstallPolicy.CtfTipSubKey);
            string? regPath = inproc?.GetValue(null) as string;
            string? regSha = clsid?.GetValue(ShaValueName) as string;
            string payloadSha = FileSha256(source);
            return TextServiceInstallPolicy.NeedsRegistration(
                tip != null && !string.IsNullOrWhiteSpace(regPath),
                regPath,
                !string.IsNullOrWhiteSpace(regPath) && File.Exists(regPath),
                regSha,
                payloadSha);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            return true;
        }
    }

    internal static bool RegisterElevated(string? payloadDll = null)
    {
        string source = payloadDll ?? PayloadDllPath();
        if (!File.Exists(source)) return false;
        if (!NeedsRegistration(source)) return true;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return false;
        return RunElevated(exe, $"{RegisterSwitch} \"{source}\"");
    }

    internal static bool UnregisterElevated()
    {
        if (!IsRegistered()) return true;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return false;
        return RunElevated(exe, UnregisterSwitch);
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

    /// Runs elevated: copies payload DLL to %ProgramData%\pFlow\TextService\<sha12>\, sets RX ACLs,
    /// invokes DllRegisterServer, stores SHA-256 stamp, and sweeps unlocked older folders.
    internal static int RunRegisterInProcess(string sourceDll)
    {
        try {
            if (!File.Exists(sourceDll)) return 2;
            string sha = FileSha256(sourceDll);
            string versionDir = Path.Combine(MachineRoot, TextServiceInstallPolicy.VersionedFolderName(sha));
            string targetDll = Path.Combine(versionDir, "pFlowTextService.dll");
            Directory.CreateDirectory(versionDir);
            GrantReadExecute(MachineRoot);
            GrantReadExecute(versionDir);
            if (!File.Exists(targetDll) || !string.Equals(FileSha256(targetDll), sha, StringComparison.OrdinalIgnoreCase))
                File.Copy(sourceDll, targetDll, overwrite: true);
            GrantReadExecuteFile(targetDll);

            int hr = InvokeDllEntry(targetDll, "DllRegisterServer");
            if (hr < 0) return hr;

            using (var key = Registry.LocalMachine.CreateSubKey(TextServiceInstallPolicy.ClsidSubKey))
                key?.SetValue(ShaValueName, sha, RegistryValueKind.String);

            SweepOtherVersions(versionDir);
            return 0;
        } catch (Exception) {
            return 1;
        }
    }

    /// Runs elevated: invokes DllUnregisterServer, removes HKLM CLSID/CTF keys, and deletes %ProgramData%\pFlow\TextService.
    internal static int RunUnregisterInProcess()
    {
        try {
            string? regPath = null;
            using (var inproc = Registry.LocalMachine.OpenSubKey(TextServiceInstallPolicy.InprocSubKey))
                regPath = inproc?.GetValue(null) as string;
            if (!string.IsNullOrWhiteSpace(regPath) && File.Exists(regPath))
                InvokeDllEntry(regPath, "DllUnregisterServer");

            Registry.LocalMachine.DeleteSubKeyTree(TextServiceInstallPolicy.ClsidSubKey, throwOnMissingSubKey: false);
            Registry.LocalMachine.DeleteSubKeyTree(TextServiceInstallPolicy.CtfTipSubKey, throwOnMissingSubKey: false);

            if (Directory.Exists(MachineRoot)) DeleteTreeOrScheduleReboot(MachineRoot);
            return 0;
        } catch (Exception) {
            return 1;
        }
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

    static void GrantReadExecute(string dir)
    {
        var info = new DirectoryInfo(dir);
        var acl = info.GetAccessControl();
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-15-2-1"),
            FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(acl);
    }

    static void GrantReadExecuteFile(string file)
    {
        var info = new FileInfo(file);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-15-2-1"),
            FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        info.SetAccessControl(acl);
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
