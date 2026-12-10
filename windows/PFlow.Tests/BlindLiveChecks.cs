using PFlow.Core;

internal static class BlindLiveChecks
{
    internal static void Run()
    {
        int count = 0;
        void Check(bool value) { if (!value) throw new Exception($"Blind live check {count + 1} failed"); count++; }
        Check(BlindLive.Offered(true, true));
        Check(!BlindLive.Offered(true, false));
        Check(!BlindLive.Offered(false, true));
        Check(!BlindLive.Offered(false, false));
        foreach (string s in new[] { "", "Plain letters", "123", " .,?!':;-", "café", new string('a', BlindLive.Cap) }) Check(BlindLive.Allowed(s));
        foreach (string s in new[] { "\n", "\r", "\t", "😀", "a\u0301", "@", "“", "_", new string('a', BlindLive.Cap + 1) }) Check(!BlindLive.Allowed(s));
        Check(BlindLive.Plan("otters wait", "otters wait") == new BlindLive.Replacement(11, "otters wait"));
        Check(BlindLive.Plan("otters wait", "otters wait here") == new BlindLive.Replacement(11, "otters wait here"));
        Check(BlindLive.Plan("otters wait", "otters dance") == new BlindLive.Replacement(4, "dance"));
        Check(BlindLive.Plan("otters wait", "Otters wait.") == new BlindLive.Replacement(11, "Otters wait."));
        Check(BlindLive.Plan("otters wait", "") == new BlindLive.Replacement(11, ""));
        Check(BlindLive.Plan("", "hello") == new BlindLive.Replacement(0, "hello"));
        Check(BlindLive.Plan("otters walking", "otters walked") == new BlindLive.Replacement(7, "walked"));
        Check(BlindLive.Matches("‘Otters’\u00a0wait", "'otters' wait"));
        Check(BlindLive.Matches("“Hello”", "\"hello\""));
        foreach (string s in new[] { "aotters", "otter", "otters!", "otters ", "otterz", " otters" }) Check(!BlindLive.Matches(s, "otters"));
        Console.WriteLine($"blind live: {count} checks PASS");
    }
}
