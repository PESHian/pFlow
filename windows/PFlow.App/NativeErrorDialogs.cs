using System.Runtime.InteropServices;

namespace PFlow.Windows;

internal static class NativeErrorDialogs
{
    internal const uint FailCriticalErrors = 0x0001;
    [DllImport("kernel32.dll")] static extern uint GetErrorMode();
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    internal static void Suppress() => SetErrorMode(GetErrorMode() | FailCriticalErrors);
}
