using static PFlow.Windows.ClosePolicy;

static class CloseChecks
{
    internal static async Task RunChecks()
    {
        int count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new Exception("Requested close: " + name);
            count++;
        }
        var current = new Version(2026, 1, 55);
        foreach (var version in new[] { current, new Version(0, 1, 42) }) {
            foreach (int finish in new[] { 50, 5100, 30000 }) {
                long time = 0;
                int requests = 0; long? firstWindow = null;
                bool closed = Run(version, ms => (time += ms) >= finish, () => requests++, stage => {
                    if (stage != Stage.Waiting) throw new Exception("unexpected force choice");
                    firstWindow ??= time;
                    return Choice.Wait;
                }, () => throw new Exception("forced normal exit"), () => time);
                Check(closed && time >= finish && requests == 1 && (firstWindow == (finish < 1000 ? null : 1000)), "automatic completion");
            }
        }
        foreach (var version in new[] { current, new Version(0, 1, 42), new Version(0, 1, 15) }) {
            foreach (var choice in new[] { Choice.Stop, Choice.Force, Choice.Wait }) {
                bool older = version.Build == 15, ended = false;
                long time = 0;
                int requests = 0, forces = 0;
                bool swapped = Run(version, ms => { time += ms; return ended; }, () => requests++, stage => {
                    if (stage == Stage.Waiting) return Choice.Wait;
                    Check(stage == (older ? Stage.Older : Stage.Slow) && time == (older ? 0 : 90000), "choice timing");
                    if (choice == Choice.Wait) ended = true; // tray quit with the question open
                    return choice;
                }, () => { forces++; ended = true; }, () => time);
                Check(swapped == (choice != Choice.Stop) && ended == swapped && forces == (choice == Choice.Force ? 1 : 0), "cancel or explicit force");
                Check(requests == (older ? 0 : version == current ? 2 : 1), "only listeners, renew capable copies");
            }
        }
        foreach (Version? version in new Version?[] { current, null }) {
            long time = 0;
            int requests = 0, questions = 0;
            bool finished = Run(version, ms => (time += ms) >= 310000, () => requests++, stage => {
                if (stage == Stage.Slow) questions++;
                if (stage == Stage.Older) throw new Exception("unreadable is not older");
                return Choice.Wait;
            }, () => throw new Exception("forced without a choice"), () => time);
            Check(finished && time >= 310000 && questions > 2000 && requests == 4, "wait indefinitely without forcing");
        }
        foreach (Version? version in new Version?[] { new(0, 1, 42), new(2026, 1, 52), null, current, new(0, 1, 15) }) {
            bool delayed = version == null || version.Build is 42 or 52;
            foreach (bool setup in new[] { false, true }) {
                int time = 0, starts = 0;
                bool Exits(int ms) => (time += Math.Min(ms, 3000)) >= 3000;
                var watch = Watch(version, Exits);
                if (setup) Restore(watch, false, () => starts++, () => new MemoryStream());
                else if (watch?.Invoke() == true) starts++;
                Check(starts == (delayed ? 1 : 0) && time == (delayed ? 3000 : 0), $"delayed quit or withdrawal {version} setup={setup}");
            }
        }
        int timeout = 0;
        Check(!Watch(null, ms => { timeout = ms; return false; })!() && timeout == 95000, "stop watching after 95 seconds");
        int reopened = 0;
        Restore(() => true, false, () => reopened++, () => null);
        Check(reopened == 0, "another installer will open pFlow");
        Restore(null, true, () => reopened++, () => new MemoryStream());
        Check(reopened == 1, "stop after partial close reopens pFlow");
        bool reported = false;
        try { Run(new Version(0, 1, 15), _ => false, () => { }, _ => Choice.Force, () => { }, () => 0); }
        catch (IOException) { reported = true; }
        Check(reported, "failed force must reach error reporting");
        int waited = 0;
        Check(!await Ready(() => true, () => true, ms => { waited += ms; return Task.CompletedTask; }) && waited == 85000, "permanent busy");
        bool present = true;
        Check(!await Ready(() => present, () => present, _ => { present = false; return Task.CompletedTask; }), "withdrawn request");
        Console.WriteLine($"requested close: {count} checks PASS");
    }

    // A separate process simulates a user finishing a take. Its clipboard is
    // an in-memory string, never the Windows clipboard.
    internal static async Task Fixture(string phase)
    {
        if (Console.ReadLine() != "request") throw new Exception("no request");
        if (phase is "legacy" or "withdraw") {
            if (Console.ReadLine() != "stop") throw new Exception("not cancelled");
            if (phase == "legacy") await Task.Delay(1500);
            else if (Console.ReadLine() != "cleanup") throw new Exception("no cleanup");
            return;
        }
        var clock = Stopwatch.StartNew();
        int deliveries = phase == "put-back" ? 1 : 0;
        string clipboard = phase == "recognition" ? "original" : "words";
        bool recognition = phase == "recognition", pasting = phase == "paste", waiting = phase == "put-back";
        bool ready = await Ready(() => recognition || pasting || waiting, () => true, async ms => {
            await Task.Delay(ms);
            if (clock.ElapsedMilliseconds < 4200) return;
            if (recognition) { recognition = false; pasting = true; clipboard = "words"; }
            else if (pasting) { pasting = false; deliveries++; waiting = true; }
            else { clipboard = "original"; waiting = false; }
        });
        if (!ready || deliveries != 1 || clipboard != "original") throw new Exception("interrupted " + phase);
    }

    internal static async Task Processes()
    {
        foreach (bool setup in new[] { true, false })
        foreach (bool legacy in new[] { true, false }) {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardInput = true };
            start.ArgumentList.Add("--closing-fixture");
            start.ArgumentList.Add(legacy ? "legacy" : "withdraw");
            using var child = Process.Start(start)!;
            var version = legacy ? new Version(0, 1, 42) : new Version(2026, 1, 55);
            long elapsed = 0;
            if (Run(version, ms => { elapsed += ms; return child.HasExited; }, () => child.StandardInput.WriteLine("request"),
                _ => Choice.Stop, () => throw new Exception("forced"), () => elapsed)) throw new Exception("cancel ignored");
            child.StandardInput.WriteLine("stop");
            var watch = Watch(version, ms => child.WaitForExit(Math.Min(ms, 6000)));
            int starts = 0;
            if (setup) Restore(watch, false, () => starts++, () => new MemoryStream());
            else if (watch?.Invoke() == true) starts++;
            if (starts != (legacy ? 1 : 0) || child.HasExited != legacy || (!legacy && watch != null))
                throw new Exception("wrong application left after cancellation");
            if (!legacy) child.StandardInput.WriteLine("cleanup");
            if (!child.WaitForExit(5000) || child.ExitCode != 0) throw new Exception("child cleanup");
            Console.WriteLine($"cancel setup={setup} legacy={legacy} starts={starts} PASS");
        }
        await Task.WhenAll(new[] { "recognition", "paste", "put-back" }.Select(phase => Task.Run(() => {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardInput = true };
            start.ArgumentList.Add("--closing-fixture");
            start.ArgumentList.Add(phase);
            using var child = Process.Start(start)!;
            var clock = Stopwatch.StartNew();
            bool closed = Run(new Version(2026, 1, 55), child.WaitForExit, () => child.StandardInput.WriteLine("request"),
                stage => stage == Stage.Waiting ? Choice.Wait : Choice.Stop,
                () => throw new Exception("unexpected force"), () => clock.ElapsedMilliseconds);
            if (!closed || child.ExitCode != 0 || clock.ElapsedMilliseconds <= 4000) throw new Exception("early exit " + phase);
            Console.WriteLine($"{phase} exact delivery and restore before exit at {clock.ElapsedMilliseconds} ms");
        })));
    }
}
