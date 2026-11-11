namespace PFlow.Core;

public sealed record FinishedPiece(long Start, float[] Samples)
{
    public long End => Start + Samples.Length;
}

/// Main-model work cut on sample boundaries. Pieces and the tail partition the recording;
/// there is no overlap to deduplicate. Quiet is measured in 100 ms blocks.
public sealed class FinishedPiecePlanner
{
    public const int Rate = 16000, Block = Rate / 10, Minimum = 8 * Rate, Maximum = 25 * Rate;
    readonly List<float> audio = [];
    readonly Queue<FinishedPiece> ready = new();
    long start;
    int analyzed, quiet;
    public long Total { get; private set; }
    public int Cuts { get; private set; }
    public bool Failed { get; private set; }
    public void Append(ReadOnlySpan<short> samples)
    {
        if (Failed) return;
        foreach (short sample in samples) { audio.Add(sample / 32768f); Total++; }
        while (analyzed + Block <= audio.Count) {
            double energy = Energy(analyzed); analyzed += Block;
            int pause = quiet;
            quiet = energy < 0.000004 ? quiet + Block : 0;
            int cut = quiet == 0 && analyzed - Block >= Minimum && pause >= Rate / 2 ? analyzed - Block : 0;
            if (analyzed >= Maximum && cut == 0 && quiet == 0) {
                cut = analyzed - 5 * Rate + Block; double lowest = double.MaxValue;
                for (int at = analyzed - 5 * Rate; at + Block <= analyzed; at += Block) {
                    double candidate = Energy(at);
                    if (candidate < lowest) { lowest = candidate; cut = at + Block; }
                }
            }
            if (cut == 0) continue;
            if (ready.Count >= 4) { Failed = true; ready.Clear(); audio.Clear(); return; }
            ready.Enqueue(new(start, audio.GetRange(0, cut).ToArray())); Cuts++;
            audio.RemoveRange(0, cut); start += cut; analyzed = quiet = 0;
        }
    }
    double Energy(int at)
    {
        double sum = 0; for (int i = at; i < at + Block; i++) sum += audio[i] * audio[i]; return sum / Block;
    }
    public FinishedPiece? Next() => ready.TryDequeue(out var piece) ? piece : null;
    public FinishedPiece? Tail(long keptSamples)
    {
        if (Failed || keptSamples < start || keptSamples > Total) return null;
        return new(start, audio.Take(checked((int)(keptSamples - start))).ToArray());
    }
}
