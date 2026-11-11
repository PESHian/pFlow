using PFlow.Core;

internal static class Fix030Checks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    public static void Run(string? only = null)
    {
        if (only == null || only == "pause") {
            var planner = new FinishedPiecePlanner();
            planner.Append(Enumerable.Repeat((short)10000, 10 * 16000).ToArray());
            planner.Append(Enumerable.Range(0, 11200).Select(i => (short)(i % 2 == 0 ? 49 : -49)).ToArray());
            Check("ten seconds speech plus 0.7 seconds room noise never cuts at release", planner.Cuts == 0 && planner.Next() == null);
            Check("trailing pause stays with last words", planner.Tail(171200) is { Start: 0, Samples.Length: 171200 });
            planner.Append(Enumerable.Repeat((short)10000, 1600).ToArray());
            Check("resumed speech closes prior pause", planner.Next() is { End: 171200 });
            Check("resumed words stay in tail", planner.Tail(172800) is { Start: 171200, Samples.Length: 1600 });
        }
    }
}
