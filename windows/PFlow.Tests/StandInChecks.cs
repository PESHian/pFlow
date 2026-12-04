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
        Console.WriteLine($"stand-in: {cases.Length} rules PASS");
    }
}
