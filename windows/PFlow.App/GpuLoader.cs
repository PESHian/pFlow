using System;
using System.IO;

namespace PFlow.Windows;

internal static class GpuLoader
{
    // The Vulkan runtime installs its loader in the Windows system directory. Do not launch
    // the statically linked optional worker at all when that runtime is absent.
    internal static void RequireAvailable(Func<string, bool>? exists = null)
    {
        if (!(exists ?? File.Exists)(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll")))
            throw new FileNotFoundException("Vulkan loader unavailable; using CPU.");
    }
}
