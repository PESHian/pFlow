using System.Diagnostics;
using System.Runtime.InteropServices;

internal static partial class Program
{
    // Fail closed, including before cleanup writes. No service is started or stopped by the harness.
    static void RequirePrivateClipboard(bool simulateSharing = false)
    {
        if (!simulateSharing && !SharingActive()) return;
        Console.Error.WriteLine("Live tests stopped because VM clipboard sharing is on or could not be ruled out.");
        Environment.Exit(2);
    }

    static bool SharingActive()
    {
        var agents = Process.GetProcessesByName("vdagent");
        foreach (var agent in agents) agent.Dispose();
        if (agents.Length != 0) return true;
        var manager = OpenSCManagerW(null, null, 1); // SC_MANAGER_CONNECT
        if (manager == 0) return true;
        try {
            var service = OpenServiceW(manager, "vdservice", 4); // SERVICE_QUERY_STATUS
            if (service == 0) return Marshal.GetLastWin32Error() != 1060; // service absent
            try {
                var status = new uint[7]; // SERVICE_STATUS
                return !QueryServiceStatus(service, status) || status[1] != 1; // SERVICE_STOPPED
            } finally { CloseServiceHandle(service); }
        } finally { CloseServiceHandle(manager); }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] static extern IntPtr OpenServiceW(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll")] static extern bool QueryServiceStatus(IntPtr service, [Out] uint[] status);
    [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr handle);
}
