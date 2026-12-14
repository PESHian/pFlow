namespace PFlow.Windows;

internal sealed class WaveRecorder : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] struct Header { public IntPtr Data; public uint Length, Recorded; public UIntPtr User; public uint Flags, Loops; public IntPtr Next; public UIntPtr Reserved; }
    delegate void WaveCallback(IntPtr input, uint message, UIntPtr instance, IntPtr param1, IntPtr param2);
    [DllImport("winmm.dll")] static extern uint waveInOpen(out IntPtr input, uint device, ref Format format, WaveCallback callback, UIntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(IntPtr input, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(IntPtr input, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInAddBuffer(IntPtr input, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInStart(IntPtr input);
    [DllImport("winmm.dll")] static extern uint waveInReset(IntPtr input);
    [DllImport("winmm.dll")] static extern uint waveInClose(IntPtr input);
    [DllImport("winmm.dll")] internal static extern uint waveInGetNumDevs();
    readonly WaveCallback callback;
    readonly List<(IntPtr Header, IntPtr Buffer)> buffers = [];
    readonly object sync = new();
    readonly System.Collections.Concurrent.ConcurrentQueue<IntPtr> completed = new();
    readonly AutoResetEvent dataReady = new(false);
    Thread? worker;
    int outstanding;
    // W11c: what the microphone hears waits here, in memory only, until `Keep` (HeldAudio).
    readonly HeldAudio audio = new();
    FileStream? file;
    long kept;
    IntPtr input;
    volatile bool stopping;
    bool disposed;
    Exception? failure;
    public double Level { get; private set; }
    public double DurationSeconds => Math.Max(0, Interlocked.Read(ref kept) / (double)RecordingFormat.BytesPerSecond);
    public string? Path { get; private set; }
    /// W11d: when the microphone started listening (Environment.TickCount64), read just before it starts, so nothing it
    /// hears is from earlier. TakeStart.KeptBytes counts the take's audio from here.
    public long OpenedAt { get; private set; }
    /// What `Stop` cut from the end, in bytes (TakeStart.KeptBytes), for the timing record.
    public long Cut { get; private set; }
    // Live text gets a copy of each block on the writer thread (the held ones where `Keep` runs), never on the audio callback.
    Action<byte[]>? live;
    /// W11c: opens the microphone and listens at once (at the key press, before the field lookup). What it hears stays in
    /// memory until `Keep` names the take's file; `Dispose` without `Keep` stops the microphone and drops it, so nothing
    /// reaches disk.
    /// Microphones open in this process now, for the live checks: a refused start must leave none open (W11c review).
    internal static int OpenNow => Volatile.Read(ref openNow);
    internal static Func<byte[]>? TestAudioPcm { get; set; }
    internal static volatile bool TestAudioFinished;
    static int openNow;
    bool counted;
    public WaveRecorder()
    {
        callback = Receive;
        if (TestAudioPcm is { } feed) {
            byte[] pcm = feed();
            TestAudioFinished = false;
            OpenedAt = Environment.TickCount64;
            worker = new Thread(() => FeedTestPcm(pcm)) { IsBackground = true, Name = "pFlow test audio" };
            worker.Start();
            return;
        }
        var format = new Format { Tag = 1, Channels = RecordingFormat.Channels, Rate = RecordingFormat.SampleRate, BytesPerSecond = RecordingFormat.BytesPerSecond,
            Align = RecordingFormat.BlockAlign, Bits = RecordingFormat.Bits };
        try {
            Check(waveInOpen(out input, uint.MaxValue, ref format, callback, UIntPtr.Zero, 0x30000));
            Interlocked.Increment(ref openNow); counted = true;
            for (int i = 0; i < 4; i++) {
                var data = Marshal.AllocHGlobal(3200); var header = Marshal.AllocHGlobal(Marshal.SizeOf<Header>());
                Marshal.StructureToPtr(new Header { Data = data, Length = 3200 }, header, false);
                buffers.Add((header, data)); Check(waveInPrepareHeader(input, header, (uint)Marshal.SizeOf<Header>()));
                Interlocked.Increment(ref outstanding);
                uint result = waveInAddBuffer(input, header, (uint)Marshal.SizeOf<Header>());
                if (result != 0) Interlocked.Decrement(ref outstanding);
                Check(result);
            }
            worker = new Thread(Consume) { IsBackground = true, Name = "pFlow microphone writer" }; worker.Start();
            OpenedAt = Environment.TickCount64; Check(waveInStart(input));
        } catch { Dispose(); throw; }
    }
    void FeedTestPcm(byte[] pcm)
    {
        var clock = Stopwatch.StartNew();
        int at = 0;
        byte[] silence = new byte[3200];
        while (!stopping) {
            byte[] chunk;
            if (at < pcm.Length) {
                int count = Math.Min(3200, pcm.Length - at);
                chunk = pcm[at..(at + count)];
                at += count;
                if (at >= pcm.Length) TestAudioFinished = true;
            } else {
                TestAudioFinished = true;
                chunk = silence;
            }
            if (!audio.Add(chunk)) break;
            double due = (at / 32.0);
            int wait = at < pcm.Length ? Math.Max(1, (int)(due - clock.Elapsed.TotalMilliseconds)) : 100;
            if (wait > 0 && dataReady.WaitOne(wait)) { if (stopping) break; }
        }
    }
    /// The take goes ahead: its file is made, and the audio heard since the microphone opened goes into it and to the live
    /// words first, each block once and in order (HeldAudio.Keep); every later block follows.
    public void Keep(string path, Action<byte[]>? live = null)
    {
        if (disposed || file != null) throw new InvalidOperationException("The microphone is not listening for a take.");
        file = new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None); file.Write(new byte[44]);
        Path = path; this.live = live;
        audio.Keep(Write);
    }
    void Write(byte[] bytes)
    {
        file!.Write(bytes); Interlocked.Add(ref kept, bytes.Length);
        // Live words are display only; a problem there must never stop the recording.
        try { live?.Invoke(bytes); } catch (Exception) { }
    }
    static void Check(uint code) { if (code != 0) throw new InvalidOperationException($"Microphone could not start (Windows audio error {code}). Check Windows microphone access."); }
    void Receive(IntPtr handle, uint message, UIntPtr instance, IntPtr p1, IntPtr p2)
    {
        if (message != 0x3C0) return;
        // Wave callbacks only signal work: no audio or file call runs here.
        completed.Enqueue(p1); dataReady.Set();
    }
    void Consume()
    {
        while (!stopping || Volatile.Read(ref outstanding) > 0) {
            if (!completed.TryDequeue(out var pointer)) { dataReady.WaitOne(100); continue; }
            try {
                var header = Marshal.PtrToStructure<Header>(pointer);
                if (header.Recorded > 0) {
                    var bytes = new byte[header.Recorded]; Marshal.Copy(header.Data, bytes, 0, bytes.Length);
                    // W11d: a start that has held 10 s has hung (HeldAudio.LimitBytes): the microphone stops listening.
                    // W11f: the device stops as well and gives back every buffer, so Windows no longer shows the
                    // microphone in use while the lookup hangs on; it closes when the start ends (Dispose).
                    if (!audio.Add(bytes)) lock (sync) { if (!stopping) { stopping = true; waveInReset(input); } }
                    double sum = 0; for (int i = 0; i + 1 < bytes.Length; i += 2) { double v = BitConverter.ToInt16(bytes, i) / 32768.0; sum += v * v; }
                    double rms = Math.Sqrt(sum / Math.Max(1, bytes.Length / 2));
                    Level = AudioLevels.FromRms(rms);
                }
                lock (sync) {
                    if (!stopping) {
                        Interlocked.Increment(ref outstanding);
                        uint result = waveInAddBuffer(input, pointer, (uint)Marshal.SizeOf<Header>());
                        if (result != 0) Interlocked.Decrement(ref outstanding);
                        Check(result);
                    }
                }
            } catch (Exception error) { failure = error; stopping = true; }
            finally { Interlocked.Decrement(ref outstanding); }
        }
    }
    void Drain()
    {
        lock (sync) stopping = true;
        if (input != IntPtr.Zero) waveInReset(input);
        dataReady.Set();
        if (worker != null && !worker.Join(5000)) throw new IOException("The microphone is still stopping. Keep pFlow open.");
    }
    /// Stops the microphone and finishes the file. `keepBytes` (TakeStart.KeptBytes): what the take keeps from the
    /// microphone's opening on; anything heard later is cut from the file, so it is never transcribed.
    public double Stop(long keepBytes = long.MaxValue)
    {
        if (disposed) return 0;
        Drain();
        if (file == null) { Dispose(); return 0; }
        lock (sync) {
            if (Interlocked.Read(ref kept) > keepBytes) {
                long keep = Math.Max(0, keepBytes) & ~1L; Cut = Interlocked.Read(ref kept) - keep;
                file.SetLength(44 + keep); Interlocked.Exchange(ref kept, keep);
            }
            double seconds = DurationSeconds; long length = file.Length - 44;
            file.Position = 0;
            using (var writer = new BinaryWriter(file, System.Text.Encoding.ASCII, true)) {
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write((uint)(length + 36)); writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16u); writer.Write((ushort)1); writer.Write((ushort)RecordingFormat.Channels); writer.Write((uint)RecordingFormat.SampleRate);
            writer.Write((uint)RecordingFormat.BytesPerSecond); writer.Write((ushort)RecordingFormat.BlockAlign); writer.Write((ushort)RecordingFormat.Bits);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data")); writer.Write((uint)length); writer.Flush();
            }
            file.Flush(true);
            Dispose(); if (failure != null) throw new IOException("Microphone capture stopped. Please try again.", failure);
            return seconds;
        }
    }
    public void Dispose()
    {
        if (disposed) return;
        // Nothing more is kept from here; a take that never went ahead loses what was held.
        audio.Drop(); Drain();
        if (input != IntPtr.Zero) {
            foreach (var b in buffers) waveInUnprepareHeader(input, b.Header, (uint)Marshal.SizeOf<Header>());
            waveInClose(input); input = IntPtr.Zero;
        }
        if (counted) { counted = false; Interlocked.Decrement(ref openNow); }
        foreach (var b in buffers) { Marshal.FreeHGlobal(b.Header); Marshal.FreeHGlobal(b.Buffer); }
        buffers.Clear(); file?.Dispose(); dataReady.Dispose(); disposed = true;
    }
}
