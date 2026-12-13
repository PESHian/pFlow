using System.Security.Cryptography;
using System.Text.Json;

namespace PFlow.Windows;

/// A native crash can only end this child. The caller then sends the same audio to Whisper.
internal sealed class ParakeetWorker : IDisposable
{
    readonly Process process;
    readonly List<FileStream> leases;
    readonly Stream input;
    readonly StreamReader output;
    internal double LoadMs { get; private set; }
    internal bool Exited => process.HasExited;
    internal long PeakBytes { get { process.Refresh(); return process.PeakWorkingSet64; } }
    internal void Background(bool background)
    {
        process.PriorityClass = background ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
    }
    static readonly VerifiedModelStamp verified = new();
    ParakeetWorker(Process process, List<FileStream> leases) { this.process = process; this.leases = leases; input = process.StandardInput.BaseStream; output = process.StandardOutput; _ = Drain(process.StandardError.BaseStream); }
    static async Task Drain(Stream stream) { try { await stream.CopyToAsync(Stream.Null); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } }
    internal static async Task<ParakeetWorker> Start(string assets, CancellationToken cancel, string? modelDirectory = null)
    {
        var leases = new List<FileStream>(); ParakeetWorker? worker = null;
        try {
            string model = modelDirectory ?? Path.Combine(assets, "models", ParakeetModel.Folder);
            foreach (var file in ParakeetModel.Files) await Verify(Path.Combine(model, file.FileName), file.Bytes, file.Sha, leases, cancel);
            string engine = Path.Combine(assets, "parakeet-engine");
            // Generated from the pinned NuGet runtime packages; never trust a package-local hash list.
            foreach (var file in ParakeetRuntime.Files(RuntimeInformation.ProcessArchitecture.ToString()))
                await Verify(Path.Combine(engine, file.FileName), file.Bytes, file.Sha, leases, cancel);
            var info = new ProcessStartInfo(Path.Combine(engine, "pflow-parakeet.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            EngineEnvironment.Offline(info.Environment);
            info.ArgumentList.Add(model); info.ArgumentList.Add(SpeechThreads.Final(SpeechWorker.LogicalProcessors).ToString(System.Globalization.CultureInfo.InvariantCulture));
            worker = new(Process.Start(info) ?? throw new IOException("The faster speech engine could not start."), leases);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel); timeout.CancelAfter(TimeSpan.FromMinutes(2));
            using var kill = timeout.Token.Register(worker.Abort);
            var response = await worker.Response(timeout.Token);
            if (response.GetProperty("status").GetString() != "ready") throw new IOException("The faster speech engine could not load.");
            worker.LoadMs = response.GetProperty("loadMs").GetDouble(); return worker;
        } catch { if (worker != null) worker.Dispose(); else foreach (var lease in leases) lease.Dispose(); throw; }
    }
    static async Task Verify(string path, long bytes, string sha, List<FileStream> leases, CancellationToken cancel)
    {
        var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan); leases.Add(lease);
        DateTime written = File.GetLastWriteTimeUtc(path);
        if (lease.Length != bytes) throw new InvalidDataException("The faster speech engine failed its size check.");
        if (verified.Matches(path, bytes, written, sha)) return;
        string actual = Convert.ToHexString(await SHA256.HashDataAsync(lease, cancel));
        if (!actual.Equals(sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The faster speech engine failed its checksum.");
        verified.Remember(path, bytes, written, sha);
    }
    async Task<JsonElement> Response(CancellationToken cancel)
    {
        while (true) {
            string? line = await output.ReadLineAsync(cancel);
            if (line == null) throw new IOException("The faster speech engine stopped.");
            using var json = JsonDocument.Parse(line);
            if (json.RootElement.GetProperty("status").GetString() == "progress") continue;
            return json.RootElement.Clone();
        }
    }
    internal async Task<(string Text, double Ms)> Transcribe(float[] samples, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel); timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var kill = timeout.Token.Register(Abort);
        byte[] bytes = new byte[checked(4 + samples.Length * 4)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes, samples.Length);
        Buffer.BlockCopy(samples, 0, bytes, 4, bytes.Length - 4);
        await input.WriteAsync(bytes, timeout.Token); await input.FlushAsync(timeout.Token);
        var response = await Response(timeout.Token);
        if (response.GetProperty("status").GetString() != "result") throw new IOException("The faster speech engine could not finish.");
        string text = response.GetProperty("text").GetString()?.Trim() ?? "";
        return (TextProcessing.JoinRecognitionLines(text), response.GetProperty("recognitionMs").GetDouble());
    }
    internal static float[] ReadWave(string path)
    {
        using var file = new BinaryReader(File.OpenRead(path));
        if (new string(file.ReadChars(4)) != "RIFF") throw new InvalidDataException("Invalid recording.");
        file.ReadUInt32(); if (new string(file.ReadChars(4)) != "WAVE") throw new InvalidDataException("Invalid recording.");
        bool format = false;
        while (file.BaseStream.Position + 8 <= file.BaseStream.Length) {
            string kind = new(file.ReadChars(4)); uint size = file.ReadUInt32(); long next = file.BaseStream.Position + size + (size & 1);
            if (next > file.BaseStream.Length) throw new InvalidDataException("Incomplete recording.");
            if (kind == "fmt ") { format = size >= 16 && file.ReadUInt16() == 1 && file.ReadUInt16() == 1 && file.ReadUInt32() == 16000; file.ReadUInt32(); file.ReadUInt16(); format &= file.ReadUInt16() == 16; }
            if (kind == "data") {
                if (!format || size % 2 != 0) throw new InvalidDataException("Unsupported recording.");
                var samples = new float[size / 2]; for (int i = 0; i < samples.Length; i++) samples[i] = file.ReadInt16() / 32768f;
                return samples;
            }
            file.BaseStream.Position = next;
        }
        throw new InvalidDataException("The recording has no audio.");
    }
    internal void Abort() { try { if (!process.HasExited) process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
    public void Dispose() { Abort(); process.Dispose(); foreach (var lease in leases) lease.Dispose(); }
}
