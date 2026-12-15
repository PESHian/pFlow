using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using PFlow.Core;
using PFlow.Windows;

namespace PFlow.Setup;

/// The one thing to double-click: unpacks the universal package carried at the
/// end of this file, ends a running pFlow if the person agrees, runs the same
/// install script the ZIP used (install-universal.ps1: architecture choice,
/// hash check, Start menu shortcut), optionally adds a desktop shortcut, and
/// opens pFlow. `--no-launch` and `--no-desktop` keep the test run quiet.
internal static class Program
{
    const string Title = "pFlow Setup";
    const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles(); Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        bool launch = !args.Contains("--no-launch"), askDesktop = !args.Contains("--no-desktop"), quiet = args.Contains("--quiet");
        string local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string temp = Path.Combine(local, "pFlow.setup-" + Guid.NewGuid().ToString("N"));
        using var installer = InstallLock.Enter(InstallLock.Installer);
        if (installer == null) {
            if (!quiet) MessageBox.Show(InstallLock.Busy, Title, MessageBoxButtons.OK);
            return 1;
        }
        string app = Path.Combine(AppIdentity.Release.InstallRoot(local)!, AppIdentity.Release.Executable);
        bool replacing = File.Exists(app);
        using var window = new Progress();
        string? previous = null;
        try {
            string me = Environment.ProcessPath ?? throw new InvalidOperationException("Setup could not find its own file.");
            long zipStart = ZipStart(me) ?? throw new InvalidOperationException("This copy of pFlow Setup carries no package. Download it again.");
            var running = CloseRunning.Copies(AppIdentity.Release.ProcessName);
            if (running.Length > 0) {
                if (quiet) throw new InvalidOperationException("Quit pFlow before installing. Your settings and History will be kept.");
                var path = replacing ? app : CloseRunning.PathOf(running[0]);
                if (!CloseRunning.End(running, setup: true, out var watch)) {
                    installer.Dispose();
                    ClosePolicy.Restore(watch, running.Any(p => CloseRunning.Exited(p, 0)),
                        () => { if (path != null) Reopen(path); },
                        () => InstallLock.Enter(InstallLock.Installer));
                    return 1;
                }
                previous = path;
            }
            bool desktop = askDesktop && !quiet && MessageBox.Show("Add a pFlow shortcut on the desktop too?", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            window.Show(); window.Say("Unpacking pFlow…");
            Extract(me, zipStart, temp, window);
            window.Say("Installing pFlow for your account…");
            bool loginFailed = RunInstall(temp, desktop);
            string installed = Path.Combine(AppIdentity.Release.InstallRoot(local)!, AppIdentity.Release.Executable);
            if (!File.Exists(installed)) throw new InvalidOperationException("The install finished without pFlow.exe in place.");
            window.Say("Setting up live words at the cursor…");
            TrySetupTextService(temp);
            // The first start after Setup opens Settings, so the person sees pFlow is there and how it works.
            if (launch) Process.Start(new ProcessStartInfo(installed, "--settings") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installed) });
            window.Hide();
            string done = launch ? "pFlow is installed and open. Look for its icon in the tray, near the clock." : "pFlow is installed.";
            if (loginFailed) done = LoginFailure;
            if (!quiet) MessageBox.Show(done, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (loginFailed) Console.Error.WriteLine(done);
            return 0;
        } catch (Exception error) {
            window.Hide();
            // The copy that was closed for the install is opened again, so nothing is lost by trying.
            bool reopened = previous != null && File.Exists(previous) && Reopen(previous);
            string message = error.Message + (reopened ? " Your previous pFlow was opened again." : previous != null ? " Open your previous pFlow from the Start menu." : "");
            if (replacing && !File.Exists(app))
                message = "pFlow Setup did not finish. Run pFlow Setup again. Your settings and History are still on this PC.";
            if (!quiet) MessageBox.Show(message, "pFlow was not installed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Console.Error.WriteLine(message);
            return 1;
        } finally {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    static long? ZipStart(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length <= SetupPackage.TrailerLength) return null;
        var tail = new byte[SetupPackage.TrailerLength];
        file.Position = file.Length - tail.Length; file.ReadExactly(tail);
        return SetupPackage.ZipStart(tail, file.Length);
    }

    static bool Reopen(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) }); return true; }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
    }

    static void Extract(string me, long zipStart, string temp, Progress window)
    {
        Directory.CreateDirectory(temp);
        using var file = File.OpenRead(me);
        using var zip = new ZipArchive(new SubStream(file, zipStart, file.Length - zipStart - SetupPackage.TrailerLength), ZipArchiveMode.Read);
        long total = zip.Entries.Sum(e => e.Length), done = 0;
        foreach (var entry in zip.Entries) {
            if (!SetupPackage.SafeEntry(entry.FullName)) throw new InvalidOperationException("The package holds an unsafe path and was not installed.");
            string target = Path.GetFullPath(Path.Combine(temp, entry.FullName));
            if (!target.StartsWith(temp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The package holds an unsafe path and was not installed.");
            if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, true);
            done += entry.Length; window.Fraction(total == 0 ? 1 : (double)done / total);
        }
    }

    static string? TargetRid() => RuntimeInformation.OSArchitecture switch {
        Architecture.Arm64 => "win-arm64",
        Architecture.X64 => "win-x64",
        Architecture.X86 => "win-x86",
        _ => null
    };

    static RegistryKey OpenNativeHklm() =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
            Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32);

    static bool IsTrustedOwner(IdentityReference? owner, bool allowTrustedInstaller)
    {
        if (owner is not SecurityIdentifier sid) return false;
        if (sid.Equals(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null))) return true;
        if (sid.Equals(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null))) return true;
        return allowTrustedInstaller && sid.Equals(new SecurityIdentifier(TrustedInstallerSid));
    }

    static bool VerifyDirectoryChain(string dir)
    {
        if (!TextServiceInstallPolicy.IsValidProgramFilesPath(dir) || !Directory.Exists(dir)) return false;
        int pos = 3;
        while (pos <= dir.Length) {
            int next = dir.IndexOf('\\', pos);
            string part = next < 0 ? dir : dir[..next];
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) return false;
            var acl = new DirectoryInfo(part).GetAccessControl(AccessControlSections.Owner);
            if (!IsTrustedOwner(acl.GetOwner(typeof(SecurityIdentifier)), allowTrustedInstaller: true)) return false;
            if (next < 0) break;
            pos = next + 1;
        }
        return true;
    }

    static string? ReadTrustedProgramFilesDir()
    {
        try {
            using var hklm = OpenNativeHklm();
            using var cv = hklm.OpenSubKey(CurrentVersionKey);
            string? value = cv?.GetValue("ProgramFilesDir") as string;
            if (!TextServiceInstallPolicy.IsValidProgramFilesPath(value)) return null;
            string clean = value!.Trim().TrimEnd('\\');
            return VerifyDirectoryChain(clean) ? clean : null;
        } catch {
            return null;
        }
    }

    static bool IsTrustedFile(string path)
    {
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
        var acl = new FileInfo(path).GetAccessControl(AccessControlSections.Owner);
        return IsTrustedOwner(acl.GetOwner(typeof(SecurityIdentifier)), allowTrustedInstaller: false);
    }

    /// Starts the self-contained native install stub elevated only when Program Files registration is missing or outdated.
    static void TrySetupTextService(string temp)
    {
        try {
            string? rid = TargetRid();
            string? pf = ReadTrustedProgramFilesDir();
            if (rid == null || pf == null) return;
            string tsDir = Path.Combine(temp, "shared", "text-service", rid);
            string shaFile = Path.Combine(tsDir, "sha256.txt");
            string stub = Path.Combine(tsDir, TextServiceInstallPolicy.SetupStubFileName);
            if (!File.Exists(shaFile) || !File.Exists(stub)) return;
            string expectedDllSha = File.ReadAllText(shaFile).Trim();

            string machineRoot = TextServiceInstallPolicy.MachineRoot(pf);
            string helperPath = TextServiceInstallPolicy.HelperPath(pf);
            bool needs = true;
            try {
                using var hklm = OpenNativeHklm();
                using var clsid = hklm.OpenSubKey(TextServiceInstallPolicy.ClsidSubKey);
                using var inproc = hklm.OpenSubKey(TextServiceInstallPolicy.InprocSubKey);
                using var tip = hklm.OpenSubKey(TextServiceInstallPolicy.CtfTipSubKey);
                string? regPath = inproc?.GetValue(null) as string;
                string? regSha = clsid?.GetValue(TextServiceInstallPolicy.ShaValueName) as string;
                uint regProto = clsid?.GetValue(TextServiceInstallPolicy.ProtocolVersionValueName) is int i && i >= 0 ? (uint)i : 0u;
                using var removal = hklm.OpenSubKey(TextServiceInstallPolicy.RemovalKey);
                needs = removal?.GetValue("UninstallString") as string != TextServiceInstallPolicy.RemovalCommand(helperPath) ||
                    removal.GetValue("Publisher") as string != UninstallEntry.Publisher ||
                    TextServiceInstallPolicy.NeedsRegistration(
                    tip != null && !string.IsNullOrWhiteSpace(regPath),
                    regPath,
                    !string.IsNullOrWhiteSpace(regPath) && IsTrustedFile(regPath),
                    regSha,
                    expectedDllSha,
                    machineRoot,
                    regProto,
                    IsTrustedFile(helperPath));
            } catch { needs = true; }
            if (!needs) return;

            using var proc = Process.Start(new ProcessStartInfo(stub) {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            proc?.WaitForExit(120000);
        } catch {
            // UAC declined or failed: pFlow still runs with backup preview and Settings explains how to enable live words.
        }
    }

    const string LoginFailure = "pFlow is installed. It could not set itself to open when you log in. You can turn that on in pFlow's Settings.";
    static bool RunInstall(string root, bool desktop)
    {
        string shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(shell)) throw new InvalidOperationException("Windows PowerShell is missing, so pFlow could not be installed.");
        var start = new ProcessStartInfo(shell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        foreach (string arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(root, "install-universal.ps1"), "-Root", root }) start.ArgumentList.Add(arg);
        if (desktop) start.ArgumentList.Add("-DesktopShortcut");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The install script could not start.");
        // Both streams drained at once (one full pipe would otherwise stall the script) while the window keeps painting.
        var outputTask = process.StandardOutput.ReadToEndAsync(); var errorTask = process.StandardError.ReadToEndAsync();
        while (!process.WaitForExit(100)) Application.DoEvents();
        string output = outputTask.GetAwaiter().GetResult(), errors = errorTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0) {
            // The script's own plain sentence, when it threw one; otherwise its last lines.
            var lines = (errors + "\n" + output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string reason = lines.FirstOrDefault(l => l.EndsWith('.') && !l.StartsWith('+') && !l.StartsWith("At ")) ?? string.Join("\n", lines.TakeLast(5));
            throw new InvalidOperationException(reason.Length > 0 ? reason : "The install script failed.");
        }
        return output.Split('\n').Any(line => line.Trim() == LoginFailure);
    }

    /// A read-only view of one part of a file, so ZipArchive sees the package as a whole ZIP.
    sealed class SubStream(Stream inner, long start, long length) : Stream
    {
        long position;
        public override bool CanRead => true; public override bool CanSeek => true; public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => position = Math.Clamp(value, 0, length); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int allowed = (int)Math.Min(count, length - position); if (allowed <= 0) return 0;
            inner.Position = start + position; int read = inner.Read(buffer, offset, allowed); position += read; return read;
        }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => position + offset, _ => length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// A small window with one line and a bar; the person sees that something is happening.
    sealed class Progress : Form
    {
        readonly Label label = new() { Dock = DockStyle.Top, Height = 40, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 12, 0) };
        readonly ProgressBar bar = new() { Dock = DockStyle.Top, Height = 22, Minimum = 0, Maximum = 1000, Margin = new Padding(12) };
        public Progress()
        {
            Text = Title; Width = 420; Height = 130; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; ControlBox = false; Padding = new Padding(12);
            Controls.Add(bar); Controls.Add(label);
        }
        public void Say(string text) { label.Text = text; Application.DoEvents(); }
        public void Fraction(double value) { bar.Value = (int)Math.Clamp(value * 1000, 0, 1000); Application.DoEvents(); }
    }
}
