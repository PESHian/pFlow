using System.Reflection.PortableExecutable;

namespace PFlow.Windows;

// Only a layout verified at packaging may authorize a deletion.
// Each new version stores its differences from the fixed legacy layout.
internal static class PreviousFiles
{
    internal static HashSet<string>? For(string exe, bool removing)
    {
        var info = FileVersionInfo.GetVersionInfo(exe);
        if (info.ProductName != "pFlow" || info.FilePrivatePart != 0) return null;
        using var pe = new PEReader(File.OpenRead(exe));
        var paths = For(new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart),
            pe.PEHeaders.CoffHeader.Machine.ToString().ToLowerInvariant());
        if (paths == null || removing) return paths;
        // Two .48 test layouts shipped, before and after sound selection.
        string root = Path.GetDirectoryName(exe)!;
        if (info.FileMajorPart == 2026 && info.FileMinorPart == 1 && info.FileBuildPart == 48 && !Directory.Exists(Path.Combine(root, "sounds")))
            paths.RemoveWhere(p => p.StartsWith("sounds/", StringComparison.Ordinal));
        if (!File.Exists(Path.Combine(root, "previous-install.txt"))) paths.Remove("previous-install.txt");
        if (!File.Exists(Path.Combine(root, "package-hashes.json"))) {
            paths.Remove("update-install.ps1");
            paths.Remove("package-hashes.json");
        }
        return paths;
    }

    internal static HashSet<string>? For(Version version, string machine)
    {
        string? arch = machine switch { "arm64" => "arm64", "amd64" => "x64", "i386" => "x86", _ => null };
        if (arch == null) return null;
        var basis = new Version(2026, 1, 53);
        if (version > basis) {
            using var changes = Open();
            while (changes.ReadLine() is string marker) {
                if (marker != "@" + version) continue;
                var result = For(basis, machine)!;
                while (changes.ReadLine() is string line && !line.StartsWith('@')) {
                    if (line.StartsWith(arch + "+", StringComparison.Ordinal)) result.Add(line[(arch.Length + 1)..]);
                    if (line.StartsWith(arch + "-", StringComparison.Ordinal)) result.Remove(line[(arch.Length + 1)..]);
                }
                return result;
            }
            return null;
        }
        if (version is not ({ Major: 0, Minor: 1, Build: >= 42 and <= 46 }
            or { Major: 2026, Minor: 1, Build: >= 47 and <= 53 })) return null;
        using var reader = Open();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        bool include = false;
        while (reader.ReadLine() is string line && !line.StartsWith('@')) {
            if (line.StartsWith('[')) {
                include = line == "[0.1.42-arm64-x64]" ? version.Build == 42 && arch != "x86" : line[1..^1].Split(',').Contains(arch);
            } else if (include && (version.Build >= 48 || !line.StartsWith("sounds/", StringComparison.Ordinal))) paths.Add(line);
        }
        if (version.Build <= 47) paths.Add("BUILD.txt");
        if (version.Build >= 53) paths.Add("previous-install.txt");
        // In-app update packages also include the updater and its manifest.
        paths.Add("update-install.ps1");
        paths.Add("package-hashes.json");
        return paths;
    }

    static StreamReader Open() => new(typeof(PreviousFiles).Assembly.GetManifestResourceStream("PreviousFiles.txt")!);
}
