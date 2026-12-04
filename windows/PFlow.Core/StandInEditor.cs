namespace PFlow.Core;

/// The Mac's list: only a blank child page directly inside a Google Docs document.
public static class StandInEditor
{
    static readonly (string Host, string Path)[] Editors = [("docs.google.com", "/document/")];
    public static bool Matches(IReadOnlyList<string?> pages) => pages.Count >= 2 && pages[0] == "about:blank"
        && Uri.TryCreate(pages[1], UriKind.Absolute, out var outer)
        && Editors.Any(editor => outer.Host == editor.Host && outer.AbsolutePath.StartsWith(editor.Path, StringComparison.Ordinal));
}
