namespace PFlow.Windows;

internal static class LoginChoice
{
    internal static bool Disabled(object? value) => value is byte[] { Length: > 0 } state && state[0] is 3 or 7;

    // Keep only the choice on uninstall. Setup supplies the executable path itself.
    internal static void Remember(string data, string installRoot, string? command)
    {
        Directory.CreateDirectory(data);
        string marker = Path.Combine(data, "login-on");
        if ((File.GetAttributes(data) & FileAttributes.ReparsePoint) != 0) return;
        File.Delete(marker);
        if (InstalledCopies.SamePath(InstalledCopies.CommandPath(command), Path.Combine(installRoot, "pFlow.exe")))
            File.Open(marker, FileMode.CreateNew, FileAccess.Write).Dispose();
    }
}
