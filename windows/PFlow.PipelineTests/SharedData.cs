internal static class SharedData
{
    internal static string PathOf(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent) {
            string path = Path.Combine(dir.FullName, "shared", name);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException(name);
    }
}
