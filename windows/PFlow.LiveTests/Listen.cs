using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using PFlow.Core;
using PFlow.Windows;
using TriggerAction = PFlow.Core.TriggerAction;

// W11c on the VM: pFlow listens from the key press. The real take code runs here: pFlow's own Program (its key hook,
// OnTrigger, recorder, field lookup, pipeline and insertion) hosted in this process in a fictional data folder, without
// its Start (no Run key, no uninstall entry, no tray icon). The activation key goes through SendInput with the person
// tag (KeyboardHook.PersonTag), so the real low-level hook and router see it. Fictional speech plays into VB-Cable from
// the key press. Microphone rule: before anything opens a microphone, VB-Cable's output must be the only recording
// device (and so the default); otherwise every check here is NOT RUN and no microphone is opened.
// --listen [writer] [notepad] [refusals] [tap] [takeend] [--runs N]   (all five when none is named; Writer N runs, default 1)
// W11f: takeend (TakeEnd.cs) runs last; --listen --hang-premise opens no microphone (Hang.cs).
internal static partial class Program
{
    static bool listenOnly;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WaveInCaps { public ushort Mid, Pid; public uint Driver; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Reserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WaveOutCaps { public ushort Mid, Pid; public uint Driver; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Reserved; public uint Support; }
    [StructLayout(LayoutKind.Sequential, Pack = 2)] struct OutFormat { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] struct OutHeader { public IntPtr Data; public uint Length, Recorded; public UIntPtr User; public uint Flags, Loops; public IntPtr Next; public UIntPtr Reserved; }
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint waveInGetDevCapsW(UIntPtr device, ref WaveInCaps caps, uint size);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint waveOutGetDevCapsW(UIntPtr device, ref WaveOutCaps caps, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr output, uint device, ref OutFormat format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr output, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr output, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr output, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr output);
    [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr output);
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, out IntPtr result); [PreserveSig] int OpenPropertyStore(int access, out IntPtr store); [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id); }
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    /// The audio endpoints Windows has for one direction: every value of its properties joined, and whether it is active.
    static List<(string Id, string Properties, bool Active)> Endpoints(string flow)
    {
        var found = new List<(string, string, bool)>();
        using var all = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\" + flow);
        foreach (string id in all?.GetSubKeyNames() ?? []) {
            using var key = all!.OpenSubKey(id); using var properties = key?.OpenSubKey("Properties");
            string text = string.Join(" | ", (properties?.GetValueNames() ?? []).Select(name => properties!.GetValue(name) as string).Where(value => !string.IsNullOrWhiteSpace(value)));
            found.Add((id, text, key?.GetValue("DeviceState") is int state && (state & 0xF) == 1));
        }
        return found;
    }
    /// The default endpoint's id for one direction (0 render, 1 capture), or "" when there is none.
    static string DefaultEndpoint(int flow)
    {
        try { return ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(flow, 0, out var device) == 0 && device.GetId(out string id) == 0 ? id : ""; }
        catch (COMException) { return ""; }
    }
    static string Short(string properties) => properties.Length > 120 ? properties[..120] + "…" : properties;

    /// The microphone rule. Null when VB-Cable's output is the only recording device Windows has active (and so the
    /// default, for WinMM and for Windows); otherwise why every microphone check is NOT RUN. Nothing is opened here.
    static string? MicrophoneRefusal(bool print = true)
    {
        var capture = Endpoints("Capture");
        if (print) foreach (var endpoint in capture) Console.WriteLine($"LISTEN recording device {(endpoint.Active ? "ACTIVE" : "inactive")}: {Short(endpoint.Properties)}");
        var active = capture.Where(endpoint => endpoint.Active).ToList();
        if (active.Count != 1 || !active[0].Properties.Contains("CABLE Output")) return active.Count + " active recording devices, " + active.Count(endpoint => endpoint.Properties.Contains("CABLE Output")) + " of them VB-Cable's";
        uint count = WaveRecorder.waveInGetNumDevs(); var caps = new WaveInCaps();
        if (count != 1 || waveInGetDevCapsW(UIntPtr.Zero, ref caps, (uint)Marshal.SizeOf<WaveInCaps>()) != 0 || !caps.Name.Contains("CABLE Output")) return count + " WinMM recording devices; the first is '" + caps.Name + "'";
        string defaultCapture = DefaultEndpoint(1);
        if (!defaultCapture.EndsWith(active[0].Id, StringComparison.OrdinalIgnoreCase)) return "the default recording device is not VB-Cable's output";
        return null;
    }
    /// Before every take (W11c review): pFlow opens Windows' default recording device, so the rule is read again each
    /// time; when it no longer holds, the run stops and nothing more is opened.
    static void MicrophoneRuleHolds()
    {
        RequirePrivateClipboard();
        if (MicrophoneRefusal(print: false) is string why) throw new Exception("STOPPED (microphone rule): " + why + ". Nothing more was opened; the checks left are NOT RUN.");
    }
    /// VB-Cable's input as a WinMM playback device, or -1.
    static int CableInput()
    {
        for (uint device = 0; device < waveOutGetNumDevs(); device++) {
            var caps = new WaveOutCaps();
            if (waveOutGetDevCapsW((UIntPtr)device, ref caps, (uint)Marshal.SizeOf<WaveOutCaps>()) == 0 && caps.Name.Contains("CABLE Input")) return (int)device;
        }
        return -1;
    }

    /// A fictional recording played into VB-Cable, from now (it plays on its own; Wait ends with it).
    sealed class CablePlay : IDisposable
    {
        IntPtr output, header, data;
        public double Seconds { get; }
        public CablePlay(int device, string wav)
        {
            byte[] bytes = File.ReadAllBytes(wav); int at = 12, size = 0, start = 0;
            while (at + 8 <= bytes.Length) { string id = System.Text.Encoding.ASCII.GetString(bytes, at, 4); int length = BitConverter.ToInt32(bytes, at + 4); if (id == "data") { start = at + 8; size = Math.Min(length, bytes.Length - start); break; } at += 8 + length + (length & 1); }
            if (BitConverter.ToInt32(bytes, 24) != 16000 || BitConverter.ToInt16(bytes, 22) != 1 || size == 0) throw new Exception("The fictional recording is not 16 kHz mono: " + Path.GetFileName(wav));
            Seconds = size / 32000.0;
            var format = new OutFormat { Tag = 1, Channels = 1, Rate = 16000, BytesPerSecond = 32000, Align = 2, Bits = 16 };
            if (waveOutOpen(out output, (uint)device, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0) throw new Exception("VB-Cable's input could not open for playback.");
            data = Marshal.AllocHGlobal(size); Marshal.Copy(bytes, start, data, size);
            header = Marshal.AllocHGlobal(Marshal.SizeOf<OutHeader>()); Marshal.StructureToPtr(new OutHeader { Data = data, Length = (uint)size }, header, false);
            waveOutPrepareHeader(output, header, (uint)Marshal.SizeOf<OutHeader>());
            if (waveOutWrite(output, header, (uint)Marshal.SizeOf<OutHeader>()) != 0) throw new Exception("The fictional recording could not play into VB-Cable.");
        }
        public bool Done => (Marshal.PtrToStructure<OutHeader>(header).Flags & 1) != 0;
        public async Task Wait() { for (int i = 0; i < 1200 && !Done; i++) await Task.Delay(50); }
        public void Dispose()
        {
            if (output == IntPtr.Zero) return;
            waveOutReset(output); waveOutUnprepareHeader(output, header, (uint)Marshal.SizeOf<OutHeader>()); waveOutClose(output); output = IntPtr.Zero;
            Marshal.FreeHGlobal(header); Marshal.FreeHGlobal(data);
        }
    }

    /// pFlow's own Program with its take fields set as Start sets them, in a fictional data folder, and its real key
    /// hook calling its real OnTrigger.
    sealed record Hosted(PFlow.Windows.Program App, StateStore Store, Whisper Whisper, Capsule Capsule, PromptCard Prompt, KeyboardHook Keys, TroubleshootingLog Log, string Directory)
    {
        const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        public object? Field(string name) => typeof(PFlow.Windows.Program).GetField(name, Fields)!.GetValue(App);
        public Phase Phase => (Phase)Field("phase")!;
        public bool Recording => Field("recorder") != null;
        public static Hosted Start(bool sounds)
        {
            var app = (PFlow.Windows.Program)Application.Current;
            string directory = Path.Combine(root, "listen-fictional-" + Guid.NewGuid().ToString("N")[..8]); System.IO.Directory.CreateDirectory(directory);
            var store = new StateStore(directory); store.Preferences.Language = "en"; store.Preferences.Sounds = sounds; store.SavePreferences();
            var recorder = new DiagnosticRecorder(); Diagnostics.Recorder = recorder;
            var log = TroubleshootingLog.Start(directory, true, recorder); InsertionLog.Log = log; recorder.Compact = InsertionLog.Append;
            var whisper = new Whisper(directory, PackageAssets); var capsule = new Capsule(store); var preview = new LivePreview(store) { KeepOpen = true }; var prompt = new PromptCard(store);
            foreach (Window window in new Window[] { capsule, preview, prompt }) InsertionTarget.RefusedWindows.Add(new WindowInteropHelper(window).EnsureHandle());
            var trigger = (Action<TriggerAction>)Delegate.CreateDelegate(typeof(Action<TriggerAction>), app, typeof(PFlow.Windows.Program).GetMethod("OnTrigger", Fields)!);
            var keys = new KeyboardHook(trigger, store.Preferences.ActivationKey) { Enabled = true };
            foreach (var (name, value) in new (string, object)[] { ("store", store), ("whisper", whisper), ("textModel", new LocalTextModel(directory, PackageAssets)), ("capsule", capsule), ("preview", preview), ("prompt", prompt), ("keyboard", keys) })
                typeof(PFlow.Windows.Program).GetField(name, Fields)!.SetValue(app, value);
            return new(app, store, whisper, capsule, prompt, keys, log, directory);
        }
        public string? HistoryText => Store.History.Count > 0 ? Store.History[0].Text : null;
        public string HistoryFile => File.Exists(Path.Combine(Directory, "history.json")) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(Directory, "history.json")))) : "none";
        /// What the last finished take wrote to its private timing record (no words): key press to microphone open, and the hold.
        public (double OpenMs, double CaptureMs, double HoldMs) Timing()
        {
            try {
                using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Directory, "last-processing-times.json")));
                double Read(string name) => json.RootElement.TryGetProperty(name, out var value) ? value.GetDouble() : -1;
                return (Read("microphoneOpenMs"), Read("captureMs"), Read("holdMs"));
            } catch (Exception error) when (error is IOException or JsonException) { return (-1, -1, -1); }
        }
        /// W11f: one number from that record, or -1 when the record or the number is missing.
        public double Timed(string name)
        {
            try {
                using var json = JsonDocument.Parse(File.ReadAllText(TimingFile));
                return json.RootElement.TryGetProperty(name, out var value) ? value.GetDouble() : -1;
            } catch (Exception error) when (error is IOException or JsonException) { return -1; }
        }
        public string TimingFile => Path.Combine(Directory, "last-processing-times.json");
        public bool LeftOnDisk => System.IO.Directory.EnumerateDirectories(Directory, "recording-*").Any() || System.IO.Directory.EnumerateFiles(Directory, "*.wav", SearchOption.AllDirectories).Any();
    }

    static ushort ListenKey => (ushort)ActivationKeys.Resolve(ActivationKeys.DefaultId).VirtualKey;
    static bool ListenExtended => ActivationKeys.Resolve(ActivationKeys.DefaultId).Extended;

    /// One take as a person makes it: the key goes down and the fictional speech starts with it; the key stays down until
    /// the speech is over (and 0.4 s more), then the take finishes. Null when no take reached History in 90 s.
    static async Task<string?> ListenTake(Hosted pflow, int cable, string audio)
    {
        int before = pflow.Store.History.Count;
        MicrophoneRuleHolds();
        Native.Send(Person(ListenKey, false, ListenExtended));
        using (var play = new CablePlay(cable, Path.Combine(root, audio))) {
            await play.Wait(); await Task.Delay(400);
        }
        RequirePrivateClipboard();
        Native.Send(Person(ListenKey, true, ListenExtended));
        for (int i = 0; i < 900 && (pflow.Store.History.Count == before || pflow.Field("recorder") != null || pflow.Phase is Phase.Processing or Phase.Inserting); i++) await Task.Delay(100);
        await Task.Delay(800);
        Part10Timing(pflow.TimingFile);
        return pflow.Store.History.Count > before ? pflow.HistoryText : null;
    }
    static string FirstWord(string text) => Regex.Match(text, @"[\p{L}\p{N}']+").Value.ToLowerInvariant();

    static async Task Listen()
    {
        // W11f: the fictional hang app's premise opens no microphone, so it runs without the microphone rule (Hang.cs).
        if (harnessArgs.Contains("--hang-premise")) { await HangPremise(); return; }
        string[] sets = ["writer", "notepad", "refusals", "tap", "takeend", "repress"];
        var chosen = sets.Where(harnessArgs.Contains).ToList(); if (chosen.Count == 0) chosen = [.. sets];
        if (chosen.Contains("tap") && !chosen.Contains("writer")) Console.WriteLine("LISTEN tap NOT RUN: the tap check runs in Writer; name writer as well.");
        int runs = Array.IndexOf(harnessArgs, "--runs") is int at and >= 0 ? int.Parse(harnessArgs[at + 1]) : 1;
        string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        if (MicrophoneRefusal() is string refusal) { Console.WriteLine("LISTEN NOT RUN (microphone rule): " + refusal + ". No microphone was opened."); return; }
        int cable = CableInput();
        if (cable < 0) { Console.WriteLine("LISTEN NOT RUN: VB-Cable's input is not a playback device, so no fictional speech can reach the cable."); return; }
        var render = Endpoints("Render"); string defaultRender = DefaultEndpoint(0);
        bool soundIntoCable = render.Any(endpoint => endpoint.Active && endpoint.Properties.Contains("CABLE Input") && defaultRender.EndsWith(endpoint.Id, StringComparison.OrdinalIgnoreCase));
        // The start sound goes into the recording only when Windows plays sounds into VB-Cable: then it is on (a laptop's
        // speakers into its own microphone, with no loss on the way); otherwise it would play into the VM's speakers, so off.
        Console.WriteLine($"LISTEN {arch}: VB-Cable is the only recording device; start sound {(soundIntoCable ? "on, played into VB-Cable" : "off (Windows plays sounds elsewhere)")}; sets {string.Join(",", chosen)}; Writer runs {runs}");
        KeyboardHook.PersonTag = PersonTag;
        var pflow = Hosted.Start(soundIntoCable);
        var opens = new Dictionary<string, List<double>> { ["writer"] = [], ["notepad"] = [] };
        try {
            await pflow.Whisper.Prewarm();
            Console.WriteLine($"LISTEN engine '{pflow.Whisper.EngineDescription}'");
            string[] takes = ["short-1.wav", "short-2.wav", "short-3.wav", "short-4.wav", "short-5.wav", "short-1.wav"];
            if (chosen.Contains("writer")) for (int run = 1; run <= runs; run++) {
                string profile = WriterProfile(), name = "pflow-fictional-listen-" + Guid.NewGuid().ToString("N")[..8], file = Path.Combine(pflow.Directory, name + ".txt");
                File.WriteAllText(file, "Fictional prefix.");
                var writer = await OpenWriter(profile, file, name);
                try {
                    await Front(writer.Window, "Writer"); Keys(0x11, 0x23); await Task.Delay(500);
                    int first = 0, once = 0;
                    for (int take = 1; take <= takes.Length; take++) {
                        await Front(writer.Window, "Writer take " + take);
                        string audio = takes[take - 1], expected = FirstWord(Reference(audio));
                        string? text = await ListenTake(pflow, cable, audio);
                        string saved = await SavedText(writer.Window, file, "Writer take " + take);
                        var timing = pflow.Timing(); opens["writer"].Add(timing.OpenMs);
                        bool hasFirst = text != null && FirstWord(text) == expected, inOnce = text != null && Occurrences(Flat(saved), Flat(text)) == 1;
                        first += hasFirst ? 1 : 0; once += inOnce ? 1 : 0;
                        Console.WriteLine($"LISTEN writer {arch} run {run} take {take}{(take == 1 ? " (first contact)" : "")}: first word '{expected}' {(hasFirst ? "in" : "MISSING from")} the result" +
                            $" ('{(text == null ? "no take" : FirstWord(text))}'); in the document once: {inOnce}; status {(pflow.Store.History.Count > 0 ? pflow.Store.History[0].InsertionStatus : "-")};" +
                            $" key press to microphone open {timing.OpenMs:F0} ms, to the field lookup's answer {timing.CaptureMs:F0} ms, hold {timing.HoldMs:F0} ms");
                    }
                    Check($"Writer {arch} run {run}: the first word is in the result in every take ({first}/{takes.Length}), and each take is in the document once ({once}/{takes.Length})", first == takes.Length && once == takes.Length);
                    if (chosen.Contains("tap") && run == runs) {
                        await Front(writer.Window, "Writer tap");
                        string before = await SavedText(writer.Window, file, "Writer before the tap"); int history = pflow.Store.History.Count;
                        MicrophoneRuleHolds();
                        Native.Send(Person(ListenKey, false, ListenExtended)); await Task.Delay(150); Native.Send(Person(ListenKey, true, ListenExtended));
                        for (int i = 0; i < 40 && (pflow.Field("recorder") != null || pflow.Phase is Phase.Recording or Phase.Processing); i++) await Task.Delay(100);
                        await Task.Delay(1500);
                        string after = await SavedText(writer.Window, file, "Writer after the tap"); var timing = pflow.Timing();
                        Console.WriteLine($"LISTEN tap {arch}: hold {timing.HoldMs:F0} ms, field lookup {timing.CaptureMs:F0} ms; History {history} -> {pflow.Store.History.Count}; document changed: {after != before}; left on disk: {pflow.LeftOnDisk}; microphones open: {WaveRecorder.OpenNow}");
                        Check($"Writer {arch}: a 0.15 s tap is not a take (nothing in History or the document, nothing left on disk, the microphone closed)", pflow.Store.History.Count == history && after == before && !pflow.LeftOnDisk && WaveRecorder.OpenNow == 0 && timing.HoldMs is >= 0 and < TakeStart.MinimumMs);
                    }
                } finally { Kill(writer.Process); await Task.Delay(1000); }
            }
            if (chosen.Contains("notepad")) {
                string name = "pflow-fictional-listen-" + Guid.NewGuid().ToString("N")[..8], file = Path.Combine(pflow.Directory, name + ".txt");
                File.WriteAllText(file, "Fictional prefix. ");
                var start = new ProcessStartInfo("notepad.exe") { UseShellExecute = true }; start.ArgumentList.Add(file); Process.Start(start);
                var notepad = await WindowWith(name); var edit = await Editor(notepad);
                try {
                    await Place(notepad, edit); End(edit);
                    int first = 0, once = 0; string[] notes = ["short-2.wav", "short-3.wav", "short-4.wav"];
                    for (int take = 1; take <= notes.Length; take++) {
                        await Place(notepad, edit); End(edit);
                        string expected = FirstWord(Reference(notes[take - 1]));
                        string? text = await ListenTake(pflow, cable, notes[take - 1]);
                        var timing = pflow.Timing(); opens["notepad"].Add(timing.OpenMs);
                        bool hasFirst = text != null && FirstWord(text) == expected, inOnce = text != null && Occurrences(Flat(Read(edit)), Flat(text)) == 1;
                        first += hasFirst ? 1 : 0; once += inOnce ? 1 : 0;
                        Console.WriteLine($"LISTEN notepad {arch} take {take}: first word '{expected}' {(hasFirst ? "in" : "MISSING from")} the result; in the text once: {inOnce}; key press to microphone open {timing.OpenMs:F0} ms, field lookup {timing.CaptureMs:F0} ms");
                    }
                    Check($"Notepad {arch}: the first word is in the result in every take ({first}/{notes.Length}), each once ({once}/{notes.Length})", first == notes.Length && once == notes.Length);
                } finally { await CloseOurNotepadTab(notepad, name); }
            }
            if (chosen.Contains("refusals")) {
                var box = new PasswordBox { Width = 300 };
                var secure = new Window { Title = "pFlow fictional password " + Guid.NewGuid().ToString("N")[..8], Width = 420, Height = 160, Content = box };
                secure.Show();
                try {
                    await Refused(pflow, cable, "a password field", async () => { Front(new WindowInteropHelper(secure).Handle); await Task.Delay(300); box.Focus(); System.Windows.Input.Keyboard.Focus(box); await Task.Delay(300); }, "password fields");
                } finally { secure.Close(); }
                await Refused(pflow, cable, "pFlow's own window in front", async () => { pflow.Capsule.Set(Phase.Recording); await Task.Delay(400); Front(new WindowInteropHelper(pflow.Capsule).Handle); await Task.Delay(400); }, "own window");
            }
            if (chosen.Contains("takeend")) await TakeEnd(pflow, cable, arch);
            foreach (var (app, values) in opens.Where(o => o.Value.Count > 0)) {
                var sorted = values.OrderBy(v => v).ToList();
                Console.WriteLine($"LISTEN key press to microphone open {arch} {app}: n={sorted.Count} min {sorted[0]:F0} median {sorted[sorted.Count / 2]:F0} max {sorted[^1]:F0} ms (aim under 30 ms: {(sorted[^1] < 30 ? "met" : "NOT met")})");
            }
        } finally {
            pflow.Keys.Dispose(); KeyboardHook.PersonTag = 0; InsertionLog.Log = null;
            pflow.Capsule.Close(); pflow.Prompt.Close(); await pflow.Whisper.DisposeAsync();
        }
    }

    /// A start the field lookup refuses: what the microphone heard is gone and nothing shows before the refusal. The
    /// program's phase is read every millisecond on another thread from the key press on: never a recording or later
    /// phase (the capsule shows for those), only the refusal's own. `reason`: words of the refusal the log line holds.
    static async Task Refused(Hosted pflow, int cable, string what, Func<Task> arrange, string reason)
    {
        await arrange();
        int history = pflow.Store.History.Count; string hash = pflow.HistoryFile; int lines = pflow.Log.Lines().Count;
        var phases = new List<Phase>(); bool watching = true;
        var watch = new Thread(() => { while (Volatile.Read(ref watching)) { var now = pflow.Phase; lock (phases) if (phases.Count == 0 || phases[^1] != now) phases.Add(now); Thread.Sleep(1); } }) { IsBackground = true };
        watch.Start();
        MicrophoneRuleHolds();
        Native.Send(Person(ListenKey, false, ListenExtended));
        using (var play = new CablePlay(cable, Path.Combine(root, "short-1.wav"))) { await Task.Delay(1200); }
        RequirePrivateClipboard();
        Native.Send(Person(ListenKey, true, ListenExtended));
        await Task.Delay(1500); Volatile.Write(ref watching, false); watch.Join();
        var said = pflow.Log.Lines().Skip(lines).ToList();
        bool shownEarly; lock (phases) shownEarly = phases.Any(p => p is Phase.Recording or Phase.Continuous or Phase.Processing or Phase.Inserting);
        Console.WriteLine($"LISTEN refused ({what}): phases {string.Join(">", phases)}; History {history} -> {pflow.Store.History.Count}, file same: {pflow.HistoryFile == hash}; left on disk: {pflow.LeftOnDisk}; recording: {pflow.Recording}; microphones open: {WaveRecorder.OpenNow}; log: {string.Join(" / ", said.Select(l => l.Length > 90 ? l[..90] : l))}");
        Check($"{what}: refused with its reason; History unchanged, no session folder or audio file, the microphone closed, no pFlow window before the refusal",
            pflow.Store.History.Count == history && pflow.HistoryFile == hash && !pflow.LeftOnDisk && !pflow.Recording && WaveRecorder.OpenNow == 0 && !shownEarly
            && said.Any(l => l.Contains("could not start") && l.Contains(reason)) && !said.Any(l => l.Contains("take: app=")) && pflow.Phase == Phase.Failed);
        pflow.Prompt.Dismiss(); await Task.Delay(300);
    }
}
