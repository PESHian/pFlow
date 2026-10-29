using System.Reflection;

namespace PFlow.Windows;

/// This build's identity (PFlow.Core AppIdentity, W6). PFlow.App.csproj writes "release" into this assembly's
/// PFlowIdentity metadata only when the package build sets PFlowRelease=true (scripts/build-windows.ps1 -Release);
/// every other build is pFlow Dev, named pFlowDev, and keeps away from the installed pFlow.
internal static class ThisCopy
{
    internal static readonly AppIdentity Identity = AppIdentity.FromMetadata(
        typeof(ThisCopy).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(entry => entry.Key == AppIdentity.MetadataKey)?.Value);

    /// %LOCALAPPDATA%\pFlow for the release, %LOCALAPPDATA%\pFlow Dev for a dev build.
    internal static string DataDirectory => Identity.DataDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// This assembly's name (pFlow, or pFlowDev for a dev build), so its own resources are found under either name.
    static readonly string assembly = typeof(ThisCopy).Assembly.GetName().Name!;
    /// A resource built into this assembly, such as "Assets/Pesh.ico".
    internal static Uri Resource(string path) => new("pack://application:,,,/" + assembly + ";component/" + path);
    /// A XAML component built into this assembly, such as "SettingsStyles.xaml", for Application.LoadComponent.
    internal static Uri Component(string path) => new("/" + assembly + ";component/" + path, UriKind.Relative);
}
