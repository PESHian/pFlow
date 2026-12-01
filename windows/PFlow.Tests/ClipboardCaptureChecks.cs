using PFlow.Core;
using System.Diagnostics;
internal static class ClipboardCaptureChecks
{
    sealed class Copy : IDisposable { public int Freed; public void Dispose() => Freed++; }
    public static void Run()
    {
        void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
        foreach (bool keep in new[] { false, true }) foreach (bool ready in new[] { false, true }) foreach (bool type in new[] { false, true }) {
            var expected = keep || ready ? ClipboardCapture<Copy>.Landing.Paste : type ? ClipboardCapture<Copy>.Landing.Type : ClipboardCapture<Copy>.Landing.Refuse;
            Check($"clipboard landing table {keep}/{ready}/{type}", ClipboardCapture<Copy>.Choose(keep, ready, type) == expected);
        }
        var copy = new Copy(); using (var capture = new ClipboardCapture<Copy>(() => (copy, 41))) {
            var taken = capture.Take(1000, () => 41, default).GetAwaiter().GetResult();
            Check("ready copy is handed over once", taken == copy && capture.Take(0, () => 41, default).Result == null);
        }
        Check("handed over copy is not freed by capture", copy.Freed == 0); copy.Dispose();
        var old = new Copy(); using (var capture = new ClipboardCapture<Copy>(() => (old, 41))) Check("older clipboard copy is refused", capture.Take(1000, () => 42, default).Result == null);
        Check("older copy freed once", old.Freed == 1);
        var late = new Copy(); using var release = new ManualResetEventSlim();
        using (var capture = new ClipboardCapture<Copy>(() => { release.Wait(); return (late, 41); })) {
            var clock = Stopwatch.StartNew();
            Check("slow read does not hold caller", capture.Take(300, () => 41, default).Result == null && clock.ElapsedMilliseconds < 400);
        }
        release.Set(); Check("unused late copy freed", SpinWait.SpinUntil(() => late.Freed == 1, 1000));
    }
}
