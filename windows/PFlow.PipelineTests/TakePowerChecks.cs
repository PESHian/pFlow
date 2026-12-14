using PFlow.Windows;

internal static class TakePowerChecks
{
    sealed class Request : IDisposable
    {
        public int Releases;
        public readonly TaskCompletionSource Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose() { Interlocked.Increment(ref Releases); Released.TrySetResult(); }
    }

    internal static async Task Run()
    {
        int checks = 0;
        void Check(bool ok, string path) { if (!ok) throw new Exception("take power: " + path); checks++; }
        var requests = new List<Request>();
        var power = new TakePower(() => { var r = new Request(); requests.Add(r); return r; });
        power.Set(Phase.Idle, default);
        Check(requests.Count == 0, "idle");
        foreach (var start in new[] { Phase.Recording, Phase.Continuous }) {
            foreach (var (name, path) in new (string, Phase[])[] {
                ("delivered", [Phase.Processing, Phase.Inserting, Phase.Inserted]),
                ("no words", [Phase.Processing, Phase.Inserted]),
                ("refused", [Phase.Processing, Phase.Inserting, Phase.Saved]),
                ("recording canceled or too short", [Phase.Canceled]),
                ("processing canceled", [Phase.Processing, Phase.Canceled]),
                ("recording failed", [Phase.Failed]),
                ("recognition failed", [Phase.Processing, Phase.Failed]),
                ("insertion failed", [Phase.Processing, Phase.Inserting, Phase.Failed])
            }) {
                using var session = new CancellationTokenSource();
                int before = requests.Count;
                power.Set(start, session.Token);
                var request = requests.Last();
                power.Set(Phase.Continuous, session.Token);
                foreach (var phase in path) {
                    Check(requests.Count == before + 1 && request.Releases == 0, $"{start} stays awake until {phase}");
                    power.Set(phase, session.Token);
                }
                Check(request.Releases == 1, $"{start} ends on {name}");
                power.End();
                session.Cancel();
                Check(request.Releases == 1, "cleanup cannot double release");
            }
        }
        using var first = new CancellationTokenSource();
        power.Set(Phase.Recording, first.Token);
        power.End();
        Check(requests.Last().Releases == 1, "exit while recording");
        using var next = new CancellationTokenSource();
        power.Set(Phase.Continuous, next.Token);
        power.Set(Phase.Processing, next.Token);
        first.Cancel();
        Check(requests.Last().Releases == 0, "old cancellation cannot release a new take");
        power.End();
        Check(requests.Last().Releases == 1, "exception or exit during processing");
        power.Set(Phase.Recording, next.Token);
        power.Set(Phase.Inserting, next.Token);
        next.Cancel();
        Check(requests.Last().Releases == 1, "immediate cancel before delivery returns");
        power.End();
        using var stuck = new CancellationTokenSource();
        power.Set(Phase.Continuous, stuck.Token);
        stuck.CancelAfter(10);
        await requests.Last().Released.Task.WaitAsync(TimeSpan.FromSeconds(2));
        power.Set(Phase.Recording, stuck.Token);
        Check(requests.Last().Releases == 1, "ceiling releases and cannot rearm");
        power.End();
        var denied = new TakePower(() => null);
        denied.Set(Phase.Recording, default);
        denied.End();
        Check(requests.All(r => r.Releases == 1), "every acquired request released once");
        Console.WriteLine($"take power: {checks} checks passed");
    }
}
