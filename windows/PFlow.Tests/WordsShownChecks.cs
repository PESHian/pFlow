using PFlow.Core;

internal static class WordsShownChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }

    public static Task<int> Run()
    {
        passed = 0;
        ClipboardBack();
        Placement();
        Console.WriteLine($"{passed} clipboard-return and placement checks passed.");
        return Task.FromResult(passed);
    }

    static void ClipboardBack()
    {
        Check("busy app defers clipboard restore",
            ClipboardReturn.After(keepCopy: false, appMayStillRead: true) == ClipboardReturn.Plan.WhenAppAnswers);
        Check("keepCopy keeps words; idle app restores now",
            ClipboardReturn.After(true, true) == ClipboardReturn.Plan.KeepWords
            && ClipboardReturn.After(true, false) == ClipboardReturn.Plan.KeepWords
            && ClipboardReturn.After(false, false) == ClipboardReturn.Plan.Now);
        bool answers = false; int asked = 0;
        var restore = new DeferredRestore(0);
        bool Due(long now) => restore.Due(now, () => { asked++; return answers; });
        bool early = Enumerable.Range(1, 59).Any(i => Due(i * 500 - 1));
        Check($"unresponsive app defers up to 30 s ({asked} asks)", !early && Due(ClipboardReturn.LimitMs) && asked <= 60);
        restore = new DeferredRestore(0); asked = 0; answers = false;
        Due(4000); answers = true;
        Check("answering once waits settle period", !Due(5000) && !Due(5500));
        Check("answering for 1 s completes deferred restore", Due(6000));
        restore = new DeferredRestore(0); answers = true;
        Due(1000); Due(1500); answers = false; Due(2000); answers = true;
        Check("a miss restarts settle period", !Due(2500) && !Due(3000) && Due(3500));
        restore = new DeferredRestore(0); answers = true; asked = 0;
        for (long t = 0; t < 400; t += 50) Due(t);
        Check("asks at most every 500 ms", asked == 1);
    }

    static void Placement()
    {
        var primary = new WorkArea(0, 0, 1920, 1040);
        var left = new WorkArea(-2560, -360, 2560, 1400, 1.5);
        var (x, y) = LivePreviewPlacement.Place([primary, left], new WorkArea(-1300, 900, 180, 48), 404, 150, 4);
        Check($"150% left display keeps card inside ({x}, {y})",
            x >= -2560 && x + 404 * 1.5 <= 0 && y == 900 - 4 * 1.5 - 150 * 1.5 && y >= -360);
        var right = new WorkArea(1920, 0, 3840, 2080, 2);
        (x, y) = LivePreviewPlacement.Place([primary, right], new WorkArea(1920 + 3700, 1950, 140, 40), 404, 150, 4);
        Check($"200% right display keeps card inside ({x}, {y})", x >= 1920 && x + 404 * 2 <= 1920 + 3840 && y >= 0 && y + 150 * 2 <= 2080);
        (x, y) = LivePreviewPlacement.Place([primary, right], new WorkArea(100, 980, 140, 40), 404, 150, 4);
        Check($"100% primary display keeps size ({x}, {y})", x == 0 && y == 980 - 4 - 150);
        (x, y) = LivePreviewPlacement.Place([primary, left], new WorkArea(-9000, 400, 140, 40), 404, 150, 4);
        Check($"off-screen control snaps to nearest display ({x}, {y})", x >= -2560 && x + 404 * 1.5 <= 0 && y >= -360 && y + 150 * 1.5 <= 1040);
        (x, y) = LivePreviewPlacement.Place([primary, left], new WorkArea(500, 5000, 140, 40), 404, 150, 4);
        Check($"below-screen control snaps to nearest display ({x}, {y})", x >= 0 && x + 404 <= 1920 && y >= 0 && y + 150 <= 1040);
        Check("room uses display scale", LivePreviewPlacement.Room(right, 4) == 1912 && LivePreviewPlacement.Room(primary, 4) == 1912);
        Check("unknown scale defaults to 100%", LivePreviewPlacement.Place([primary with { Scale = 0 }], new WorkArea(900, 980, 120, 32), 404, 150, 4) == LivePreviewPlacement.Place([primary], new WorkArea(900, 980, 120, 32), 404, 150, 4));
    }
}
