using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using PFlow.Windows;
using Forms = System.Windows.Forms;

// W11f: a fixture app in its own process whose UI thread stops answering on command, for the take-end checks: a field
// lookup that runs long (the key is released during the take's start) or past the 10 s bound (pFlow stops listening).
// --listen --hang-premise opens no microphone: it times pFlow's own field lookup (InsertionTarget.Capture) against the
// app while it hangs, and records what pFlow's thread does meanwhile: whether work posted to it runs (then the key's
// actions reach the start), and when a low-level key hook on it is called for a key pressed during the lookup.
internal static partial class Program
{
    /// The fixture app: one text field with a fictional prefix, focused. Commands are files command-<n>.txt in its folder:
    /// "hang <ms>" (writes hanging-<n>.txt, then its UI thread sleeps that long, then answered-<n>.txt), "text" (the
    /// field's text in reply-<n>.txt), "quit".
    static int HangHost(string directory)
    {
        Forms.Application.EnableVisualStyles();
        var form = new Forms.Form { Text = Path.GetFileName(directory) + " host", Width = 640, Height = 260, StartPosition = Forms.FormStartPosition.CenterScreen };
        var field = new Forms.TextBox { AccessibleName = "Fictional hang field", Multiline = true, Dock = Forms.DockStyle.Fill, Text = "Fictional prefix. " };
        form.Controls.Add(field);
        int handled = 0;
        void Write(string name, string text) { string file = Path.Combine(directory, name); File.WriteAllText(file + ".part", text); File.Move(file + ".part", file, true); }
        var timer = new Forms.Timer { Interval = 20 };
        timer.Tick += (_, _) => {
            string command = Path.Combine(directory, $"command-{handled + 1}.txt");
            if (!File.Exists(command)) return;
            string[] parts = File.ReadAllText(command).Trim().Split(' '); handled++;
            if (parts[0] == "quit") { timer.Stop(); form.Close(); }
            else if (parts[0] == "text") Write($"reply-{handled}.txt", field.Text);
            else if (parts[0] == "hang") {
                Write($"hanging-{handled}.txt", Environment.TickCount64.ToString());
                Thread.Sleep(int.Parse(parts[1]));
                Write($"answered-{handled}.txt", Environment.TickCount64.ToString());
            }
        };
        form.Shown += (_, _) => {
            field.Focus(); field.SelectionStart = field.TextLength; timer.Start();
            Write("ready.txt", Environment.ProcessId.ToString());
        };
        Forms.Application.Run(form);
        return 0;
    }

    /// The harness's side of the fixture app.
    sealed class HangApp : IDisposable
    {
        readonly string directory;
        int commands;
        public Process Process { get; }
        public IntPtr Window { get; }
        public string Name { get; }
        HangApp(string directory, Process process, IntPtr window) { this.directory = directory; Process = process; Window = window; Name = Path.GetFileName(directory); }
        public static async Task<HangApp> Open()
        {
            string directory = Path.Combine(root, "pflow-fictional-hang-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add(root); start.ArgumentList.Add("--hang-host"); start.ArgumentList.Add(directory);
            var process = Process.Start(start)!;
            for (int i = 0; i < 200 && !File.Exists(Path.Combine(directory, "ready.txt")); i++) await Task.Delay(50);
            Check("the fictional hang app is ready", File.Exists(Path.Combine(directory, "ready.txt")));
            IntPtr window = IntPtr.Zero;
            for (int i = 0; i < 50 && window == IntPtr.Zero; i++) { process.Refresh(); window = process.MainWindowHandle; if (window == IntPtr.Zero) await Task.Delay(100); }
            Check("the fictional hang app has its window", window != IntPtr.Zero);
            return new(directory, process, window);
        }
        string Send(string command) { commands++; File.WriteAllText(Path.Combine(directory, $"command-{commands}.txt"), command); return commands.ToString(); }
        /// Its UI thread stops answering for `ms`, from about now (when it says so).
        public async Task Hang(int ms)
        {
            string n = Send("hang " + ms);
            for (int i = 0; i < 400 && !File.Exists(Path.Combine(directory, $"hanging-{n}.txt")); i++) await Task.Delay(5);
            Check($"the fictional app stopped answering ({ms} ms)", File.Exists(Path.Combine(directory, $"hanging-{n}.txt")));
        }
        /// Its field's text, read by the app itself once it answers again; null if it does not within `seconds`.
        public async Task<string?> Text(int seconds = 30)
        {
            string n = Send("text"), reply = Path.Combine(directory, $"reply-{n}.txt");
            for (int i = 0; i < seconds * 20 && !File.Exists(reply); i++) await Task.Delay(50);
            return File.Exists(reply) ? File.ReadAllText(reply) : null;
        }
        public void Dispose()
        {
            try { Send("quit"); if (!Process.WaitForExit(5000)) Kill(Process); } catch (Exception error) when (error is IOException or InvalidOperationException) { Kill(Process); }
            try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct NativeMessage { public IntPtr Window; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[]? handles, uint milliseconds, uint wakeMask, uint flags);
    [DllImport("user32.dll")] static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);
    const uint QS_SENDMESSAGE = 0x0040, PM_QS_SENDMESSAGE = QS_SENDMESSAGE << 16;

    /// Holds this thread (pFlow's, in the take-end checks) for `ms`, answering only messages sent to it, as a call into
    /// another app does (the hang premise measures one): a key hook call still runs and posts its action, but nothing
    /// posted to the thread runs until the end.
    static void InACall(int ms)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < ms) {
            MsgWaitForMultipleObjectsEx(0, null, (uint)Math.Max(1, ms - clock.ElapsedMilliseconds), QS_SENDMESSAGE, 0);
            PeekMessage(out _, IntPtr.Zero, 0, 0, PM_QS_SENDMESSAGE);
        }
    }

    /// W11f, no microphone: pFlow's field lookup against the fictional app while it hangs 3 s and 15 s (the take-end
    /// checks' slow start and their 10 s bound need it to run that long), and what pFlow's thread does meanwhile. Then
    /// InACall: a key hook call runs inside it, and work posted to the thread waits for its end.
    static async Task HangPremise()
    {
        Console.WriteLine("HANG premise: no microphone is opened here.");
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var app = await HangApp.Open();
        var results = new List<(int Hang, long LookupMs, bool HookAlive)>();
        try {
            foreach (int hang in new[] { 3000, 15000 }) {
                await Front(app.Window, "the fictional hang app"); await Task.Delay(300);
                // A low-level key hook on this thread, as pFlow's is: when it is called for F24 (a key nothing uses).
                var called = new List<long>(); Native.HookProc probe = (code, wp, lp) => {
                    if (code >= 0 && System.Runtime.InteropServices.Marshal.PtrToStructure<Native.HookKey>(lp).Vk == 0x87) lock (called) called.Add(Environment.TickCount64);
                    return Native.CallNextHookEx(IntPtr.Zero, code, wp, lp);
                };
                IntPtr hook = Native.SetWindowsHookEx(13, probe, Native.GetModuleHandle(null), 0);
                var posted = new List<(long Posted, long Ran)>(); long t0 = 0; bool sampling = true;
                var poster = new Thread(() => {
                    while (Volatile.Read(ref sampling)) {
                        long at = Environment.TickCount64;
                        dispatcher.BeginInvoke(() => { lock (posted) posted.Add((at, Environment.TickCount64)); });
                        Thread.Sleep(100);
                    }
                }) { IsBackground = true };
                long keySent = 0;
                var key = new Thread(() => {
                    while (Volatile.Read(ref t0) == 0) Thread.Sleep(1);
                    Thread.Sleep(500); Volatile.Write(ref keySent, Environment.TickCount64);
                    Native.Send(Native.Key(0x87), Native.Key(0x87, true));
                }) { IsBackground = true };
                await app.Hang(hang);
                poster.Start(); key.Start();
                string outcome; Volatile.Write(ref t0, Environment.TickCount64);
                try { var target = InsertionTarget.Capture(); outcome = target.CanInsert ? "insertable" : "not insertable: " + target.Refusal; }
                catch (Exception error) { outcome = error.GetType().Name + ": " + PFlow.Core.PrivateLog.Scrub(error.Message); }
                long t1 = Environment.TickCount64;
                await Task.Delay(600);
                // After the lookup: is the hook still called for a key, promptly?
                long after = Environment.TickCount64; int before; lock (called) before = called.Count;
                Native.Send(Native.Key(0x87), Native.Key(0x87, true)); await Task.Delay(300);
                bool alive; long promptMs; lock (called) { alive = called.Count > before; promptMs = alive ? called[before] - after : -1; }
                Volatile.Write(ref sampling, false); poster.Join();
                Native.UnhookWindowsHookEx(hook); GC.KeepAlive(probe);
                List<(long Posted, long Ran)> during; lock (posted) during = posted.Where(p => p.Posted >= t0 && p.Posted < t1).ToList();
                int ranDuring = during.Count(p => p.Ran < t1);
                long hookAt; lock (called) hookAt = called.Count > 0 ? called[0] : 0;
                Console.WriteLine($"HANG premise {hang} ms: pFlow's field lookup took {t1 - t0} ms ({outcome}); work posted to its thread during the lookup: {during.Count}, run during it: {ranDuring}" +
                    $"{(during.Count > 0 ? $" (first ran {during[0].Ran - during[0].Posted} ms after it was posted)" : "")}; a key pressed {Volatile.Read(ref keySent) - t0} ms into the lookup reached the key hook " +
                    $"{(hookAt > 0 ? $"{hookAt - Volatile.Read(ref keySent)} ms later ({(hookAt < t1 ? "during" : "after")} the lookup)" : "never")}; the hook {(alive ? $"still answers after it ({promptMs} ms)" : "NO LONGER ANSWERS after it")}");
                results.Add((hang, t1 - t0, alive));
                // The next round starts once the app answers again.
                Console.WriteLine($"HANG premise {hang} ms: the app answers again: {await app.Text() != null}");
            }
        } finally { app.Dispose(); }
        {
            var called = new List<long>(); Native.HookProc probe = (code, wp, lp) => {
                if (code >= 0 && Marshal.PtrToStructure<Native.HookKey>(lp).Vk == 0x87) lock (called) called.Add(Environment.TickCount64);
                return Native.CallNextHookEx(IntPtr.Zero, code, wp, lp);
            };
            IntPtr hook = Native.SetWindowsHookEx(13, probe, Native.GetModuleHandle(null), 0);
            long ran = 0, posted = 0, from = Environment.TickCount64;
            var key = new Thread(() => {
                Thread.Sleep(100); Native.Send(Native.Key(0x87), Native.Key(0x87, true));
                Thread.Sleep(50); Volatile.Write(ref posted, Environment.TickCount64); dispatcher.BeginInvoke(() => Volatile.Write(ref ran, Environment.TickCount64));
            }) { IsBackground = true };
            key.Start(); InACall(400); long end = Environment.TickCount64;
            await Task.Delay(200); Native.UnhookWindowsHookEx(hook); GC.KeepAlive(probe);
            long hookAt; lock (called) hookAt = called.Count > 0 ? called[0] : 0;
            Console.WriteLine($"HANG premise InACall(400): the key hook ran {(hookAt > 0 ? hookAt - from + " ms in" : "never")}, work posted {Volatile.Read(ref posted) - from} ms in ran {Volatile.Read(ref ran) - from} ms in, the call ended {end - from} ms in");
            Check("premise: a key hook call runs inside InACall, and work posted during it waits for its end", hookAt > 0 && hookAt < end && Volatile.Read(ref ran) >= end);
        }
        foreach (var (hang, lookup, alive) in results) {
            Check($"premise, {hang} ms hang: pFlow's field lookup outlasts {(hang > 10_000 ? "the 10 s bound" : "a 2 s start")} (took {lookup} ms)", lookup > (hang > 10_000 ? 10_500 : 2_000));
            Check($"premise, {hang} ms hang: the key hook on pFlow's thread still answers afterwards", alive);
        }
    }
}
