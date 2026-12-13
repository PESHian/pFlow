global using PFlow.Core;
global using System.Diagnostics;
global using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PFlow.Windows;

static class Program
{
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    static byte[] Audio(int samples, short level = 10000) => MemoryMarshal.AsBytes(Enumerable.Repeat(level, samples).ToArray().AsSpan()).ToArray();
    static LiveRecognizer Make(Whisper worker, bool live = false, CancellationToken cancel = default) =>
        new(1, worker, "en", _ => { }, () => { }, tick: TimeSpan.FromMilliseconds(1), vocabulary: [], liveEnabled: live, takeCancel: cancel);
    static void ClosedPiece(LiveRecognizer live) {
        live.Append(Audio(10 * 16000)); live.Append(new byte[3 * 16000]); live.Append(Audio(3200));
    }
    static async Task Until(Func<bool> done) {
        var watch = Stopwatch.StartNew();
        while (!done()) { if (watch.ElapsedMilliseconds > 3000) throw new Exception("fixture timed out"); await Task.Delay(5); }
    }
    static async Task Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--replay") { await Replay(args); return; }
        if (args.Length == 2 && args[0] == "--gates") {
            byte[] audio = ReadWave(args[1]); var planner = new FinishedPiecePlanner(); int count = 0;
            for (int at = 0; at < audio.Length; at += 3200) {
                planner.Append(MemoryMarshal.Cast<byte, short>(audio.AsSpan(at, Math.Min(3200, audio.Length - at))));
                while (planner.Next() is { } piece) { Check("timed piece takes unchanged loud path " + ++count, LiveAudioGate.HasSpeech(piece.Samples)); }
            }
            var tail = planner.Tail(audio.Length / 2)!;
            Check("timed tail takes unchanged loud path", LiveAudioGate.HasSpeech(tail.Samples)); return;
        }
        Check("pieces disabled by default", !LiveRecognizer.RecognizePieces);
        using (var worker = new Whisper { Stuck = new() }) {
            var live = Make(worker, true); ClosedPiece(live); live.Start();
            await Until(() => worker.Calls.Contains("live"));
            await live.Stop(TimeSpan.Zero).WaitAsync(TimeSpan.FromSeconds(2));
            Check("live timeout stops only the live worker", worker.LiveStopped && !worker.AllStopped);
        }
        LiveRecognizer.RecognizePieces = true;
        {
            using var worker = new Whisper(); var live = Make(worker); live.Append(Audio(160000));
            await live.Stop(); Check("single piece uses unchanged whole pass", await live.FinishedText(160000, default) == null && worker.Calls.Count == 0);
        }
        {
            using var worker = new Whisper(); var live = Make(worker); ClosedPiece(live);
            Check("piece and tail once in order", await live.FinishedText(187200, default) == "Piece1. Piece2." && worker.Calls.SequenceEqual(new[] { "piece", "piece" }));
            Check("sample partition", worker.PieceSizes.SequenceEqual(new[] { 184000, 3200 }) && worker.MaximumConcurrent == 1);
        }
        foreach (bool quietFirst in new[] { true, false }) {
            using var worker = new Whisper(); var live = Make(worker);
            live.Append(Audio(10 * 16000, quietFirst ? (short)200 : (short)10000));
            live.Append(new byte[3 * 16000]);
            live.Append(Audio(3200, quietFirst ? (short)10000 : (short)200));
            Check("quiet speech never discarded " + quietFirst, await live.FinishedText(187200, default) == null && !live.UsedPieces);
        }
        {
            using var worker = new Whisper { FailPiece = true }; var live = Make(worker); ClosedPiece(live);
            Check("failed piece falls back to whole", await live.FinishedText(187200, default) == null && !live.UsedPieces);
        }
        {
            using var worker = new Whisper(); var live = Make(worker); ClosedPiece(live);
            Check("trim across a cut falls back", await live.FinishedText(100, default) == null && !live.UsedPieces);
        }
        {
            using var worker = new Whisper(); var live = Make(worker);
            live.Append(Audio(150 * 16000));
            Check("bounded backlog falls back", await live.FinishedText(150 * 16000, default) == null);
        }
        {
            using var worker = new Whisper { DelayMs = 20 }; var live = Make(worker, true); ClosedPiece(live);
            live.Start(); await Until(() => worker.PieceSizes.Count > 0); await live.Stop();
            Check("due live window before waiting piece", worker.Calls[0] == "live" && worker.Calls.Contains("piece"));
            Check("one recognition at a time", worker.MaximumConcurrent == 1);
        }
        {
            using var worker = new Whisper { DelayMs = 50 }; var live = Make(worker); ClosedPiece(live);
            live.Start(); await Until(() => worker.Calls.Count > 0); await live.Stop();
            Check("stop drains active piece before tail", await live.FinishedText(187200, default) == "Piece1. Piece2." && worker.MaximumConcurrent == 1);
        }
        {
            using var cancel = new CancellationTokenSource(); using var worker = new Whisper { DelayMs = 100 };
            var live = Make(worker, cancel: cancel.Token); ClosedPiece(live); live.Start();
            await Until(() => worker.Calls.Count > 0); cancel.Cancel(); await live.Stop();
            bool canceled = false;
            try { await live.FinishedText(187200, cancel.Token); } catch (OperationCanceledException) { canceled = true; }
            Check("canceled take never returns partial text", canceled && !live.UsedPieces);
        }
    }
    static byte[] ReadWave(string path) {
        using var file = new BinaryReader(File.OpenRead(path));
        if (Encoding.ASCII.GetString(file.ReadBytes(4)) != "RIFF") throw new Exception("not WAV");
        file.ReadUInt32(); if (Encoding.ASCII.GetString(file.ReadBytes(4)) != "WAVE") throw new Exception("not WAV");
        while (file.BaseStream.Position < file.BaseStream.Length) {
            string kind = Encoding.ASCII.GetString(file.ReadBytes(4)); int size = file.ReadInt32();
            if (kind == "fmt ") {
                Check("PCM mono 16k", file.ReadUInt16() == 1 && file.ReadUInt16() == 1 && file.ReadUInt32() == 16000);
                file.BaseStream.Position += size - 8;
            } else if (kind == "data") return file.ReadBytes(size);
            else file.BaseStream.Position += size;
            if ((size & 1) != 0) file.BaseStream.Position++;
        }
        throw new Exception("no audio");
    }
    static async Task Replay(string[] args) {
        // --replay worker main-model live-model wav seconds-limit output-json
        byte[] audio = ReadWave(args[4]);
        int limit = int.Parse(args[5]); if (limit > 0) audio = audio.Take(limit * 32000).ToArray();
        var rows = new List<object>();
        foreach (bool enabled in new[] { false, true }) {
            LiveRecognizer.RecognizePieces = enabled;
            using var worker = new Whisper(args[1], args[2], args[3]);
            List<long> updates = []; string lastText = ""; var clock = Stopwatch.StartNew();
            var live = new LiveRecognizer(1, worker, "en", update => {
                if (update.Text != lastText) { updates.Add(clock.ElapsedMilliseconds); lastText = update.Text; }
            }, () => { }, vocabulary: []);
            live.Start();
            for (int at = 0; at < audio.Length; at += 3200) {
                live.Append(audio.AsSpan(at, Math.Min(3200, audio.Length - at)).ToArray());
                int wait = (int)Math.Round(Math.Min(at + 3200, audio.Length) / 32.0 - clock.Elapsed.TotalMilliseconds);
                if (wait > 0) await Task.Delay(wait);
            }
            double released = clock.Elapsed.TotalMilliseconds;
            await live.Stop(); string? text = await live.FinishedText(audio.Length / 2, default);
            if (text == null) await worker.Whole(args[4], limit > 0 ? audio : null);
            double after = clock.Elapsed.TotalMilliseconds - released;
            var gaps = updates.Zip(updates.Skip(1), (x, y) => y - x).Order().ToArray();
            var row = new { pieces = enabled, seconds = audio.Length / 32000.0, afterReleaseMs = after, liveUpdates = updates.Count,
                p90GapMs = gaps.Length > 0 ? gaps[(int)Math.Ceiling(gaps.Length * .9) - 1] : -1,
                usedPieces = live.UsedPieces, worker.MaximumConcurrent };
            rows.Add(row); File.WriteAllText(args[6], JsonSerializer.Serialize(rows)); Console.WriteLine(JsonSerializer.Serialize(row));
        }
    }
}

namespace PFlow.Windows
{
    static class Diagnostics { internal static DiagnosticRecorder Recorder { get; } = new(); }
    // The scheduler is the actual app class. Only OS/model calls are replaced; replay uses the shipping native worker.
    sealed class Whisper : IDisposable
    {
        readonly Process? process; readonly BinaryReader? reader; readonly Stream? input;
        readonly object writes = new(); int active, pieceCount;
        public TaskCompletionSource? Stuck;
        public bool LiveStopped, AllStopped;
        public int MaximumConcurrent; public int DelayMs; public bool FailPiece;
        public List<string> Calls = []; public List<int> PieceSizes = [];
        public bool LiveModelReady => true; public int? WorkerId => null;
        public (double WorkerCpuMs, int Unused) LastMetrics => (0, 0);
        public Whisper() { }
        public Whisper(string exe, string model, string live) {
            process = Process.Start(new ProcessStartInfo(exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            process.ErrorDataReceived += (_, _) => { }; process.BeginErrorReadLine();
            input = process.StandardInput.BaseStream;
            reader = new(process.StandardOutput.BaseStream);
            Send(LiveWorkerProtocol.EncodeHello(8, 4, model, live));
            if (Kind() != 1) throw new Exception("not ready"); reader.ReadBytes(8);
            if (reader.ReadUInt32() != LiveWorkerProtocol.Version) throw new Exception("bad version");
        }
        uint Kind() { uint kind = reader!.ReadUInt32(); while (kind == 6) kind = reader.ReadUInt32(); return kind; }
        void Send(byte[] bytes) { lock (writes) { input!.Write(bytes); input.Flush(); } }
        void Enter(string name) { MaximumConcurrent = Math.Max(MaximumConcurrent, Interlocked.Increment(ref active)); Calls.Add(name); }
        public async Task<string> TranscribePiece(float[] samples, string language, IEnumerable<string> vocabulary, CancellationToken cancel) {
            Enter("piece"); PieceSizes.Add(samples.Length);
            try {
                cancel.ThrowIfCancellationRequested(); await Task.Delay(DelayMs, cancel);
                if (FailPiece) throw new IOException("fictional failed piece");
                if (process == null) return "Piece" + ++pieceCount + ".";
                return await Task.Run(() => { Send(LiveWorkerProtocol.EncodePiece(language, "", samples)); return FinishedResult(); }, cancel);
            } finally { Interlocked.Decrement(ref active); }
        }
        string FinishedResult() {
            uint kind = Kind(); string text = Encoding.UTF8.GetString(reader!.ReadBytes(reader.ReadInt32()));
            if (kind != 2) throw new Exception("finished worker failed"); reader.ReadBytes(28); return text.Trim();
        }
        public async Task Whole(string wav, byte[]? pcm) {
            string? scratch = null;
            try {
                if (pcm != null) {
                    scratch = Path.Combine(Path.GetTempPath(), "pflow-fictional-" + Guid.NewGuid() + ".wav");
                    using (var writer = new BinaryWriter(File.Create(scratch))) {
                        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(pcm.Length + 36); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000); writer.Write((short)2); writer.Write((short)16);
                        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(pcm.Length); writer.Write(pcm);
                    }
                    wav = scratch;
                }
                await Task.Run(() => {
                    using var data = new MemoryStream(); using var writer = new BinaryWriter(data);
                    writer.Write(0x31514650u);
                    foreach (string value in new[] { wav, "en", "" }) { byte[] bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); }
                    Send(data.ToArray()); FinishedResult();
                });
            } finally { if (scratch != null) File.Delete(scratch); }
        }
        public async Task<IReadOnlyList<WhisperWindowSegment>?> RecognizeLive(LiveWindowRequest request, string language, CancellationToken cancel, Action started) {
            Enter("live");
            try {
                started();
                if (Stuck != null) { await Stuck.Task; return []; }
                if (process == null) { await Task.Delay(DelayMs, cancel); return []; }
                Send(LiveWorkerProtocol.EncodeRequest(request.Session, request.Sequence, language, request.Samples));
                using var registration = cancel.Register(() => Send(LiveWorkerProtocol.EncodeCancel(request.Session, request.Sequence)));
                return (await LiveWorkerProtocol.ReadReply(process.StandardOutput.BaseStream, request.Session, request.Sequence, CancellationToken.None)).Response.Segments;
            } finally { Interlocked.Decrement(ref active); }
        }
        public void EndWorker() { AllStopped = true; EndLiveWorker(); }
        public void EndLiveWorker() { LiveStopped = true; Stuck?.TrySetResult(); if (process is { HasExited: false }) process.Kill(); }
        public void Dispose() { EndWorker(); process?.WaitForExit(); process?.Dispose(); }
    }
}
