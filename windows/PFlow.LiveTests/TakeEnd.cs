using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using PFlow.Core;
using PFlow.Windows;

// W11f: --listen takeend, on the real take code (Listen.cs hosts it). A take keeps nothing said later than its release
// plus the double-tap wait (TakeStart.StopWaitMs), however long its start ran; a press as that wait runs out keeps the
// take going; a start that hangs past 10 s stops listening and keeps nothing. Fictional speech (short-2.wav, 7 s) plays
// from the key press and goes on long past each release: from its eighth word on (about 1.9 s in) no word may be in a
// take that was released at 0.5 s or earlier. The parts, in order:
//   1. a 0.35-0.5 s hold in a fresh Writer (its first-contact field lookup runs about 0.25-0.38 s);
//   2. a normal take in the last Writer, where nothing changes: every word, once, nothing cut;
//   3. a second press as the 310 ms wait after a release runs out, while pFlow's thread is in a call (InACall, as in a
//      call into the app): the press is run before the wait's end, so the take goes on to the second release;
//   4. a 0.4 s hold while the fictional app hangs 4 s (Hang.cs): the release comes long before the start is over;
//   5. a start while the fictional app hangs 15 s: past the 10 s bound pFlow stops listening (Windows no longer shows the
//      microphone in use), and the start fails visibly with nothing kept.
internal static partial class Program
{
    const string TakeEndAudio = "short-2.wav";

    /// What one take kept, from pFlow's private timing record (no words): from the key press, the hold, the microphone's
    /// opening and the field lookup's answer; the audio kept from the opening, and what was cut from its end.
    sealed record KeptFacts(double HoldMs, double OpenMs, double CaptureMs, double KeptMs, double CutMs)
    {
        /// Where the kept audio ends, from the key press.
        public double EndMs => OpenMs + KeptMs;
        public double ReleasePlusWaitMs => HoldMs + TakeStart.StopWaitMs;
        /// Nothing later than the release plus the wait, and nothing before it lost: a cut ends there exactly (60 ms for
        /// the opening's own time), a take with nothing cut ends when its wait ran out (150 ms for pFlow's thread); 120 ms
        /// less for the device's start.
        public bool ToReleasePlusWait => HoldMs >= TakeStart.MinimumMs && EndMs <= ReleasePlusWaitMs + (CutMs > 0 ? 60 : 150) && EndMs >= ReleasePlusWaitMs - 120;
        public override string ToString() => $"hold {HoldMs:F0} ms, microphone open {OpenMs:F0} ms, field lookup {CaptureMs:F0} ms; audio kept to {EndMs:F0} ms from the press (the release + 310 ms is {ReleasePlusWaitMs:F0}), cut {CutMs:F0} ms";
    }
    static KeptFacts Kept(Hosted pflow) => new(pflow.Timed("holdMs"), pflow.Timed("microphoneOpenMs"), pflow.Timed("captureMs"), pflow.Timed("recordingSeconds") * 1000, pflow.Timed("audioCutMs"));

    /// The activation key from its own thread, at these times from now (ms): pFlow's thread can be held by the take's
    /// start (a call into the app), and the person's key does not wait for it.
    static Thread KeyTimeline(params (int At, bool Up)[] steps)
    {
        var thread = new Thread(() => {
            var clock = Stopwatch.StartNew();
            foreach (var (at, up) in steps) {
                while (clock.ElapsedMilliseconds < at) { if (at - clock.ElapsedMilliseconds > 20) Thread.Sleep(5); else Thread.SpinWait(200); }
                Native.Send(Person(ListenKey, up, ListenExtended));
            }
        }) { IsBackground = true };
        thread.Start(); return thread;
    }
    /// Until the take is over: its timing record written, the recorder gone, pFlow at rest (or `seconds` pass).
    static async Task TakeOver(Hosted pflow, int seconds)
    {
        for (int i = 0; i < seconds * 10 && !(File.Exists(pflow.TimingFile) && !pflow.Recording && pflow.Phase is not (Phase.Recording or Phase.Continuous or Phase.Processing or Phase.Inserting)); i++)
            await Task.Delay(100);
        await Task.Delay(500);
    }
    static List<string> Heard(string text, List<string> late) => Words(text).Split(' ').Where(late.Contains).Distinct().ToList();

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2 { [PreserveSig] int GetAudioSessionControl(IntPtr session, int flags, out IntPtr control); [PreserveSig] int GetSimpleAudioVolume(IntPtr session, int flags, out IntPtr volume); [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator { [PreserveSig] int GetCount(out int count); [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session); }
    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state); [PreserveSig] int GetDisplayName(out IntPtr name); [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path); [PreserveSig] int SetIconPath(IntPtr path, IntPtr context); [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(IntPtr grouping, IntPtr context); [PreserveSig] int RegisterAudioSessionNotification(IntPtr client); [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id); [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id); [PreserveSig] int GetProcessId(out uint process);
    }
    /// Whether this process is using the microphone now, as Windows counts it: an active capture session of ours on the
    /// default recording device (VB-Cable's, by the microphone rule). Null when Windows cannot say.
    static bool? MicrophoneInUse()
    {
        IntPtr raw = IntPtr.Zero;
        try {
            if (((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(1, 0, out var device) != 0) return null;
            var iid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iid, 0x17, IntPtr.Zero, out raw) != 0) return null;
            var manager = (IAudioSessionManager2)Marshal.GetObjectForIUnknown(raw);
            if (manager.GetSessionEnumerator(out var sessions) != 0 || sessions.GetCount(out int count) != 0) return null;
            for (int i = 0; i < count; i++)
                if (sessions.GetSession(i, out object session) == 0 && session is IAudioSessionControl2 control
                    && control.GetProcessId(out uint process) == 0 && process == Environment.ProcessId && control.GetState(out int state) == 0 && state == 1) return true;
            return false;
        } catch (Exception error) when (error is COMException or InvalidCastException) { return null; }
        finally { if (raw != IntPtr.Zero) Marshal.Release(raw); }
    }

    static async Task TakeEnd(Hosted pflow, int cable, string arch)
    {
        string[] said = Words(Reference(TakeEndAudio)).Split(' ');
        // From the eighth word on (about 1.9 s into the recording): its longer words. A 0.5 s hold keeps at most 0.81 s.
        var late = said.Skip(7).Where(word => word.Length >= 4 && !said.Take(7).Contains(word)).Distinct().ToList();
        Console.WriteLine($"LISTEN take end {arch}: words said later than any release here plus 310 ms: {string.Join(",", late)}");

        bool rest = harnessArgs.Contains("--part10-takeend-rest");
        if(rest) {
            string profile=WriterProfile(), name="pflow-fictional-overlap-rest-"+Guid.NewGuid().ToString("N")[..8], file=Path.Combine(pflow.Directory,name+".txt");
            File.WriteAllText(file,"Fictional prefix. "+Reference(TakeEndAudio));
            var writer=await OpenWriter(profile,file,name);
            try{await PressedAsTheWaitEnds(pflow,cable,arch,writer,file,said);}finally{Kill(writer.Process);await Task.Delay(1000);}
        }
        // 1. The long hold in a fresh Writer; 2 and 3 in the last one.
        foreach (int hold in rest ? Array.Empty<int>() : new[] { 350, 400, 450, 500 }) {
            string profile = WriterProfile(), name = "pflow-fictional-listen-" + Guid.NewGuid().ToString("N")[..8], file = Path.Combine(pflow.Directory, name + ".txt");
            File.WriteAllText(file, "Fictional prefix.");
            var writer = await OpenWriter(profile, file, name);
            try {
                await Front(writer.Window, "Writer"); Keys(0x11, 0x23); await Task.Delay(500);
                await Front(writer.Window, $"Writer, hold {hold} ms");
                int history = pflow.Store.History.Count, lines = pflow.Log.Lines().Count; File.Delete(pflow.TimingFile);
                MicrophoneRuleHolds();
                using (var play = new CablePlay(cable, Path.Combine(root, TakeEndAudio))) {
                    var keys = KeyTimeline((0, false), (hold, true));
                    await TakeOver(pflow, 60); keys.Join();
                    // The speech goes on to its end, the take long over.
                    await play.Wait();
                }
                await Task.Delay(800);
                string saved = await SavedText(writer.Window, file, $"Writer after the {hold} ms hold");
                var kept = Kept(pflow); string? text = pflow.Store.History.Count > history ? pflow.HistoryText : null;
                bool during = pflow.Log.Lines().Skip(lines).Any(line => line.Contains("the key's stop during the start"));
                var heard = Heard((text ?? "") + " " + saved, late);
                Console.WriteLine($"LISTEN take end {arch} hold {hold} ms (fresh Writer): {kept}; the release ran {(during ? "during" : "after")} the start; result '{text ?? "no take"}'; later words: {(heard.Count == 0 ? "none" : string.Join(",", heard))}; microphones open: {WaveRecorder.OpenNow}");
                Check($"take end {arch}, {hold} ms hold in a fresh Writer: audio kept only to the release + 310 ms, no word said later in History or the document, the microphone closed",
                    kept.ToReleasePlusWait && heard.Count == 0 && WaveRecorder.OpenNow == 0);
                if (hold != 500) continue;

                // 2. A normal take, held through the speech: nothing changes.
                File.Delete(pflow.TimingFile);
                string? full = await ListenTake(pflow, cable, TakeEndAudio);
                string after = await SavedText(writer.Window, file, "Writer after the normal take");
                var normal = Kept(pflow); string[] got = full == null ? [] : Words(full).Split(' ');
                bool whole = got.Length > 0 && got[0] == said[0] && got[^1] == said[^1], once = full != null && Occurrences(Flat(after), Flat(full)) == 1;
                Console.WriteLine($"LISTEN take end {arch} normal take: {normal}; first and last words '{(got.Length > 0 ? got[0] + "' ... '" + got[^1] : "")}' (said '{said[0]}' ... '{said[^1]}'); in the document once: {once}");
                Check($"take end {arch}, normal take: nothing changes (first and last words in, once, nothing cut, audio to the release + 310 ms)", whole && once && normal.CutMs == 0 && normal.ToReleasePlusWait);

                // 3. Pressed again as the wait after the release runs out, while pFlow's thread is in a call.
                await PressedAsTheWaitEnds(pflow, cable, arch, writer, file, said);
            } finally { Kill(writer.Process); await Task.Delay(1000); }
        }

        // 4 and 5: the fictional app that hangs.
        using var app = await HangApp.Open();
        {
            await Front(app.Window, "the fictional hang app"); await Task.Delay(300);
            int history = pflow.Store.History.Count, lines = pflow.Log.Lines().Count; File.Delete(pflow.TimingFile);
            await app.Hang(4000);
            MicrophoneRuleHolds();
            using (var play = new CablePlay(cable, Path.Combine(root, TakeEndAudio))) {
                var keys = KeyTimeline((0, false), (400, true));
                await TakeOver(pflow, 60); keys.Join();
                await play.Wait();
            }
            string? field = await app.Text();
            var kept = Kept(pflow); string? text = pflow.Store.History.Count > history ? pflow.HistoryText : null;
            var heard = Heard((text ?? "") + " " + field, late);
            Console.WriteLine($"LISTEN take end {arch} slow start (the app hangs 4 s): {kept}; result '{text ?? "no take"}'; in the app's field: {(field == null ? "unread" : (Flat(field).Length - "Fictional prefix.".Length) + " characters after the prefix")}; later words: {(heard.Count == 0 ? "none" : string.Join(",", heard))}; microphones open: {WaveRecorder.OpenNow}");
            Check($"take end {arch}, 0.4 s hold during a 4 s start: the take kept audio only to the release + 310 ms (the rest cut), no word said later in History or the app, the microphone closed",
                kept.CaptureMs >= 3000 && kept.CutMs >= 2000 && kept.ToReleasePlusWait && heard.Count == 0 && field != null && WaveRecorder.OpenNow == 0);
        }
        {
            await Front(app.Window, "the fictional hang app, before the 15 s hang"); await Task.Delay(300);
            int history = pflow.Store.History.Count, lines = pflow.Log.Lines().Count; string hash = pflow.HistoryFile; string? before = await app.Text();
            await app.Hang(15_000);
            MicrophoneRuleHolds();
            var samples = new List<(long At, bool? InUse, int Open)>(); bool sampling = true, failed = false; long pressed = 0, over = 0;
            var sampler = new Thread(() => {
                while (Volatile.Read(ref sampling)) { long at = Environment.TickCount64; bool? use = MicrophoneInUse(); lock (samples) samples.Add((at, use, WaveRecorder.OpenNow)); Thread.Sleep(100); }
            }) { IsBackground = true };
            using (var play = new CablePlay(cable, Path.Combine(root, TakeEndAudio))) {
                pressed = Environment.TickCount64; sampler.Start();
                var keys = KeyTimeline((0, false), (400, true));
                // pFlow's thread is held by the field lookup until the app answers again; this runs again after that.
                for (int i = 0; i < 300 && !(failed = pflow.Phase == Phase.Failed && !pflow.Recording); i++) await Task.Delay(100);
                over = Environment.TickCount64; keys.Join();
            }
            await Task.Delay(1000); Volatile.Write(ref sampling, false); sampler.Join();
            var said15 = pflow.Log.Lines().Skip(lines).ToList(); string? after = await app.Text();
            List<(long At, bool? InUse, int Open)> all; lock (samples) all = [.. samples];
            var listening = all.Where(s => s.At - pressed is >= 1000 and <= 9000).ToList();
            var stopped = all.Where(s => s.At - pressed >= 11_000 && s.At < over - 300).ToList();
            bool told = failed && said15.Any(line => line.Contains("could not start") && line.Contains("too long to answer"));
            Console.WriteLine($"LISTEN take end {arch} 10 s bound (the app hangs 15 s): the start ended {over - pressed} ms after the press; microphone in use 1-9 s: {listening.Count(s => s.InUse == true)}/{listening.Count} samples, " +
                $"from 11 s to the app's answer: {stopped.Count(s => s.InUse == true)}/{stopped.Count} in use, {stopped.Count(s => s.InUse == null)} unknown, open {string.Join(",", stopped.Select(s => s.Open).Distinct())}; " +
                $"failed visibly: {failed}; told why: {told}; History {history} -> {pflow.Store.History.Count}, file same: {pflow.HistoryFile == hash}; left on disk: {pflow.LeftOnDisk}; the app's field unchanged: {before != null && after == before}; microphones open: {WaveRecorder.OpenNow}; " +
                $"log: {string.Join(" / ", said15.Select(l => l.Length > 90 ? l[..90] : l))}");
            Check($"take end {arch}, a start that hangs 15 s: past the 10 s bound pFlow stops listening (Windows shows the microphone in use until then, and not after), keeps nothing, says why, and closes the microphone",
                over - pressed >= 12_000 && listening.Count >= 50 && listening.All(s => s.InUse == true) && stopped.Count >= 10 && stopped.All(s => s.InUse == false)
                && told && pflow.Store.History.Count == history && pflow.HistoryFile == hash && !pflow.LeftOnDisk && before != null && after == before && WaveRecorder.OpenNow == 0);
            pflow.Prompt.Dismiss(); await Task.Delay(300);
        }
    }

    /// 3: the key released 2.5 s into a take; 150 ms into the 310 ms wait that follows, pFlow's thread goes into a call
    /// for 300 ms (InACall), and 30 ms into it the key goes down again. The key hook runs inside the call and posts the
    /// press before the wait's timer fires, but the press runs only after the call, just before the wait's end would:
    /// it must keep the take going (held again) until the second release, every word kept.
    static async Task PressedAsTheWaitEnds(Hosted pflow, int cable, string arch, Fixture writer, string file, string[] said)
    {
        await Front(writer.Window, "Writer, pressed again as the wait ends");
        string savedBefore = await SavedText(writer.Window,file,"Writer before the overlapping press");
        int history = pflow.Store.History.Count; File.Delete(pflow.TimingFile);
        long released = 0, waitFrom = 0, callFrom = 0, callTo = 0;
        MicrophoneRuleHolds();
        using (var play = new CablePlay(cable, Path.Combine(root, TakeEndAudio))) {
            Native.Send(Person(ListenKey, false, ListenExtended));
            await Task.Delay(2500);
            var waiting = pflow.Field("stopDelay");
            Native.Send(Person(ListenKey, true, ListenExtended)); released = Environment.TickCount64;
            // pFlow runs the release within a few ms: its wait begins (a new stopDelay).
            while (Environment.TickCount64 - released < 100 && ReferenceEquals(pflow.Field("stopDelay"), waiting)) await Dispatcher.Yield(DispatcherPriority.Background);
            waitFrom = Environment.TickCount64;
            await Task.Delay(Math.Max(0, (int)(released + 150 - Environment.TickCount64)));
            var press = new Thread(() => { Thread.Sleep(30); Native.Send(Person(ListenKey, false, ListenExtended)); }) { IsBackground = true };
            callFrom = Environment.TickCount64; press.Start(); InACall(300); callTo = Environment.TickCount64; press.Join();
            await play.Wait(); await Task.Delay(400);
            Native.Send(Person(ListenKey, true, ListenExtended));
        }
        await TakeOver(pflow, 90);
        string saved = await SavedText(writer.Window, file, "Writer after the press as the wait ended");
        Part10Timing(pflow.TimingFile);
        var kept = Kept(pflow); string? text = pflow.Store.History.Count > history ? pflow.HistoryText : null;
        string[] got = text == null ? [] : Words(text).Split(' ');
        bool reached = waitFrom - released < 100 && callFrom + 30 < released + 300 && callTo > waitFrom + TakeStart.StopWaitMs + 10;
        bool whole = got.Length > 0 && got[0] == said[0] && got[^1] == said[^1], once = text != null && Occurrences(Flat(saved), Flat(text)) - Occurrences(Flat(savedBefore), Flat(text)) == 1;
        Console.WriteLine($"LISTEN take end {arch} pressed again as the wait ends: the wait began {waitFrom - released} ms after the release, the call ran {callFrom - released}-{callTo - released} ms (the press at {callFrom + 30 - released}, the wait's end at about 310); " +
            $"{kept}; words '{(got.Length > 0 ? got[0] + "' ... '" + got[^1] : "")}' of '{said[0]}' ... '{said[^1]}'; in the document once: {once}");
        Check($"take end {arch}: the scenario was reached (the press posted inside the call, before the wait's end; the call past it)", reached);
        Check($"take end {arch}: a press as the wait runs out keeps the take going to the second release (every word, once, held {kept.HoldMs:F0} ms)", whole && once && kept.HoldMs > 5000 && kept.CutMs == 0);
    }

    static void Part10Timing(string file)
    {
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        var numbers = new HashSet<string>(("releaseDelayMs microphoneOpenMs captureMs holdMs microphoneStopMs audioCutMs liveStopMs liveWindows recognitionMs reportMs historySaveMs insertionMs firstLiveUpdateMs releaseToTextMs liveSlowWindows finalThreads liveThreads totalAfterReleaseMs recordingSeconds warmModelReused modelInitializationMs workerCpuMs nativeRecognitionMs audioContextFrames encoderMs decoderMs").Split(' '));
        bool good = json.RootElement.EnumerateObject().All(p => p.Value.ValueKind == System.Text.Json.JsonValueKind.Number
            ? numbers.Contains(p.Name) && p.Value.TryGetDouble(out double n) && double.IsFinite(n)
            : p.Value.ValueKind == System.Text.Json.JsonValueKind.String && (p.Name switch {
                "engine" => new[] { "pflow-whisper.exe", "pflow-whisper-avx.exe", "pflow-whisper-avx2.exe" }.Contains(p.Value.GetString()),
                "liveStopCode" => new[] { "none", "failed" }.Contains(p.Value.GetString()),
                _ => false
            }));
        Check("timing record contains only allowlisted numbers, engine filename and stop code", good);
        Check("timing record has thread, CPU, first-live and release metrics", new[] { "engine", "liveStopCode", "finalThreads", "liveThreads", "firstLiveUpdateMs", "releaseToTextMs" }.All(k => json.RootElement.TryGetProperty(k, out _)));
    }
}
