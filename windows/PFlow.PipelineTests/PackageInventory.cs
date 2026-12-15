using PFlow.Core;
using PFlow.Windows;

internal static class PackageInventory
{
    internal static void Check(string stage, Version version, string? append)
    {
        var lines = new List<string> { "@" + version };
        foreach (var (arch, machine) in new[] { ("arm64", "arm64"), ("x64", "amd64"), ("x86", "i386") }) {
            var payload = Path.Combine(stage, "payloads", "win-" + arch);
            var shared = Path.Combine(stage, "shared");
            var actual = Files(payload, payload).Concat(Files(shared, Path.Combine(shared, "models"))).ToHashSet();
            if (!actual.Where(p => p.StartsWith("models/")).SequenceEqual(["models/" + LiveSpeechModel.FileName]))
                throw new InvalidDataException("Only Whisper Base belongs in Setup");
            actual.UnionWith(["previous-install.txt", "package-hashes.json", "update-install.ps1"]);
            var known = PreviousFiles.For(version, machine);
            if (append != null) {
                if (known != null) throw new InvalidOperationException("Version already catalogued");
                var basis = PreviousFiles.For(new Version(2026, 1, 53), machine)!;
                lines.AddRange(actual.Except(basis).Order(StringComparer.Ordinal).Select(p => arch + "+" + p));
                lines.AddRange(basis.Except(actual).Order(StringComparer.Ordinal).Select(p => arch + "-" + p));
            } else if (known == null || !known.SetEquals(actual))
                throw new InvalidDataException($"Rollback inventory missing or different for {version} {arch}");
        }
        if (append != null) File.AppendAllLines(append, lines);
    }

    static IEnumerable<string> Files(string root, string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));
}
