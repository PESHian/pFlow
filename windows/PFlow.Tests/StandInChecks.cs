using PFlow.Core;
internal static class StandInChecks
{
    internal static void Run()
    {
        (string?[] Pages, bool Expected)[] cases = [
            (["about:blank", "https://docs.google.com/document/d/fictional/edit"], true),
            (["about:blank", "https://docs.google.com/spreadsheets/d/fictional"], false),
            (["about:blank", "https://mail.google.com/mail/u/0/"], false),
            (["about:blank"], false), ([], false),
            (["https://docs.google.com/document/d/fictional"], false),
            (["about:blank", "about:blank", "https://docs.google.com/document/d/fictional"], false),
            (["about:blank", "https://docs.google.com.evil.test/document/d/fictional"], false),
            (["about:blank", "https://docs.google.com/documentary/fictional"], false),
            (["about:blank#fragment", "https://docs.google.com/document/d/fictional"], false),
            (["about:blank", null], false)];
        foreach (var c in cases) if (StandInEditor.Matches(c.Pages) != c.Expected) throw new Exception("Stand-in rule failed");
        var root = new Node(null, null);
        var outer = new Node("https://docs.google.com/document/d/fictional", root);
        Node chain = outer;
        for (int i = 0; i < 80; i++) chain = new Node(i % 2 == 0 ? "" : null, chain);
        chain = new Node("about:blank", chain);
        var field = new Node(null, chain);
        if (!StandInEditor.MatchesAncestors(field, n => n.Parent, n => n == root, n => n.Page))
            throw new Exception("Stand-in rule failed: deep unnamed Document ancestors");
        if (StandInEditor.CountsMouse(true, true, false) || !StandInEditor.CountsMouse(true, true, true)
            || !StandInEditor.CountsMouse(true, false, false) || StandInEditor.CountsMouse(false, false, false)
            || StandInEditor.CountsMouse(false, true, true)) throw new Exception("Stand-in rule failed: own window click");
        Console.WriteLine($"stand-in: {cases.Length} rules PASS");
    }
    sealed record Node(string? Page, Node? Parent);
}
