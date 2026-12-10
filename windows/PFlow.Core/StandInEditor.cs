namespace PFlow.Core;

/// The Mac's list: only a blank child page directly inside a Google Docs document.
public static class StandInEditor
{
    // Walk parents, ignoring Document wrappers that expose no page address.
    public static bool MatchesAncestors<T>(T field, Func<T, T?> parent, Func<T, bool> isRoot,
        Func<T, string?> page) where T : class
    {
        var pages = new List<string?>();
        int seen = 0;
        for (T? node = parent(field); node != null && !isRoot(node) && seen++ < 256; node = parent(node)) {
            if (page(node) is { Length: > 0 } address) pages.Add(address);
            if (pages.Count == 2) break;
        }
        return Matches(pages);
    }

    public static bool CountsMouse(bool buttonPress, bool ownWindow, bool clickThrough) => buttonPress && (!ownWindow || clickThrough);

    static readonly (string Host, string Path)[] Editors = [("docs.google.com", "/document/")];
    public static bool Matches(IReadOnlyList<string?> pages) => pages.Count >= 2 && pages[0] == "about:blank"
        && Uri.TryCreate(pages[1], UriKind.Absolute, out var outer)
        && Editors.Any(editor => outer.Host == editor.Host && outer.AbsolutePath.StartsWith(editor.Path, StringComparison.Ordinal));
}
