using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PFlow.Core;
using PFlow.Windows;

// W11 on the VM.
// --writer-first  Writer's first dictation, each case with a fresh LibreOffice (its own fictional profile), so the take's
//                 capture is the very first accessibility request. (1) n captures with the document focused and the caret
//                 after a fictional prefix: the whole capture and the LibreOffice pass (WeakField.LastPass), max and p95,
//                 and what was found. (2) Only the document takes words: the find box focused (Ctrl+F, a fictional search
//                 typed), the paragraph style box focused (Ctrl+F11) and Calc with a cell selected (not editing) are each
//                 refused in a real take: nothing changes (read back with keys and the app's own copy, never through
//                 pFlow's reader), and this process (where pFlow's code runs) never sets the clipboard during the take.
// --copy-button   The Copy card's Copy at rest, hovered, pressed, and showing "Copied" while hovered, with the real pointer,
//                 dark and light, the default accent and a dark custom accent (white ink), read from the screen: the fill
//                 (the button's most common colour), the text (the label pixel with the most contrast against it), their
//                 contrast, and the fill against AccentColors. PNG crops in <root>\shots-w11.
internal static partial class Program
{
    static string Stats(List<double> v) { var o = v.Order().ToList(); return $"max {o[^1]:F0} ms, p95 {o[(int)Math.Ceiling(0.95 * o.Count) - 1]:F0} ms, median {o[o.Count / 2]:F0} ms"; }

    /// Ends the LibreOffice processes started since `since` (this case's only) and removes its fictional profile.
    static async Task EndOffice(DateTime since, string profile)
    {
        foreach (var p in Process.GetProcessesByName("soffice.bin").Concat(Process.GetProcessesByName("soffice"))) {
            try { if (p.StartTime >= since) Kill(p); } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { } finally { p.Dispose(); }
        }
        for (int i = 0; i < 20 && Directory.Exists(profile); i++) { try { Directory.Delete(profile, true); } catch (IOException) { await Task.Delay(250); } catch (UnauthorizedAccessException) { await Task.Delay(250); } }
    }

    static async Task<Fixture> OpenCalc(string profile)
    {
        var start = new ProcessStartInfo(Soffice) { UseShellExecute = false };
        foreach (string arg in new[] { "-env:UserInstallation=" + new Uri(profile).AbsoluteUri, "--norestore", "--nologo", "--calc" }) start.ArgumentList.Add(arg);
        var process = Process.Start(start)!; var started = DateTime.Now.AddSeconds(-2);
        IntPtr window = IntPtr.Zero;
        for (int i = 0; i < 300 && window == IntPtr.Zero; i++) {
            await Task.Delay(200);
            foreach (var p in Process.GetProcessesByName("soffice.bin")) { try { if (p.StartTime >= started && p.MainWindowTitle.Contains("LibreOffice Calc")) window = p.MainWindowHandle; } catch { } finally { p.Dispose(); } }
        }
        Check("Calc: the window appeared", window != IntPtr.Zero);
        await Task.Delay(2500);
        return new(process, window, "Calc", "");
    }

    /// The clipboard's text after the app's own copy (Ctrl+C), waiting for the change.
    static async Task<string> AppCopy()
    {
        uint before = Native.GetClipboardSequenceNumber();
        Keys(0x11, 0x43);
        for (int i = 0; i < 30 && Native.GetClipboardSequenceNumber() == before; i++) await Task.Delay(100);
        await Task.Delay(200);
        return Native.GetClipboardSequenceNumber() == before ? "(nothing copied)" : ClipboardText();
    }

    static async Task QuietClipboard()
    {
        // The VM's clipboard agent echoes a change about a second later: wait until the clipboard has been quiet for a second.
        for (int i = 0; i < 20; i++) { uint quiet = Native.GetClipboardSequenceNumber(); await Task.Delay(1000); if (Native.GetClipboardSequenceNumber() == quiet) break; }
    }

    static async Task WriterFirstContact()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var rig = Rig("writer-first");
        const string marker = "pflow fictional clipboard marker", prefix = "Fictional prefix.";
        int n = harnessArgs.FirstOrDefault(a => a.StartsWith("--n=", StringComparison.Ordinal)) is { } count ? int.Parse(count[4..]) : 10;
        try {
            await rig.Whisper.Prewarm();
            Console.WriteLine($"FIRST engine '{rig.Whisper.EngineDescription}', {RuntimeInformation.ProcessArchitecture}");
            // Positive control for the clipboard check below: a change this process makes is seen as this process's.
            using (var control = new ClipboardChanges()) {
                SetClipboard("pflow fictional listener control"); await Task.Delay(400);
                Check("the clipboard listener names this process for a change this process makes", control.ByThisProcess);
            }

            // (1) First contact, document focused: the capture and the pass, a fresh LibreOffice each time.
            var whole = new List<double>(); var pass = new List<double>(); int caret = 0, slow = 0, wrong = 0;
            for (int i = 0; i < n; i++) {
                var since = DateTime.Now.AddSeconds(-1); string profile = WriterProfile();
                string name = "pflow-fictional-first-" + Guid.NewGuid().ToString("N")[..8], file = Path.Combine(rig.Directory, name + ".txt");
                File.WriteAllText(file, prefix);
                try {
                    var writer = await OpenWriter(profile, file, name);
                    await Front(writer.Window, "first contact " + (i + 1)); Keys(0x11, 0x23); await Task.Delay(500);
                    WeakField.LastPass = default;
                    var clock = Stopwatch.StartNew(); var t = InsertionTarget.Capture(); whole.Add(clock.Elapsed.TotalMilliseconds);
                    var p = WeakField.LastPass; pass.Add(p.Ms);
                    bool found = t.CanInsert && t.Kind.EndsWith("via Accessible", StringComparison.Ordinal) && p.Why == LibreOfficeField.CaretInDocument;
                    if (found) caret++; else if (p.Why == WeakFieldRule.TooSlow || (p.Why ?? "").Contains("could not be read", StringComparison.Ordinal)) slow++; else wrong++;
                    Console.WriteLine($"FIRST capture {i + 1}: whole {whole[^1]:F0} ms, pass {p.Ms:F0} ms, {p.Objects} objects, {(p.Why ?? "no pass")}; field {(t.CanInsert ? t.Kind : "none: " + t.Refusal)}");
                } finally { await EndOffice(since, profile); }
            }
            Console.WriteLine($"FIRST timing ({RuntimeInformation.ProcessArchitecture}, n={n}, fresh LibreOffice each): whole capture {Stats(whole)}; pass {Stats(pass)}; caret paragraph {caret}, unfinished (out of time or objects gone) {slow}, other {wrong}");
            Check("first contact, document focused: the caret paragraph is the field whenever the pass finishes (never another object)", wrong == 0 && caret + slow == n);

            // (2) Only the document takes words: each case refused in a real take, nothing changed, the clipboard untouched.
            async Task Refused(string label, bool calc, Func<Task<string>> prepare, Func<Task<string>> readBack)
            {
                var since = DateTime.Now.AddSeconds(-1); string profile = WriterProfile();
                string name = "pflow-fictional-" + label + "-" + Guid.NewGuid().ToString("N")[..8], file = Path.Combine(rig.Directory, name + ".txt");
                try {
                    Fixture fixture;
                    if (calc) fixture = await OpenCalc(profile);
                    else { File.WriteAllText(file, prefix); fixture = await OpenWriter(profile, file, name); }
                    await Front(fixture.Window, label); if (!calc) { Keys(0x11, 0x23); await Task.Delay(400); }
                    string before = await prepare();
                    SetClipboard(marker); await QuietClipboard();
                    uint sequence = Native.GetClipboardSequenceNumber();
                    TypeResult r; bool untouched;
                    using (var changes = new ClipboardChanges()) {
                        r = await TypeTake("first-" + label, "short-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, "soffice.bin", LiveTextModes.Off);
                        await Task.Delay(300);
                        // The VM's clipboard agent sets the clipboard on its own now and then: only a change this process made counts.
                        untouched = !changes.ByThisProcess;
                        if (Native.GetClipboardSequenceNumber() != sequence) Console.WriteLine($"FIRST {label}: clipboard changes during the take: {changes.Owners.Count} ({string.Join(", ", changes.Owners)})");
                    }
                    foreach (string line in r.Section.Split('\n').Where(l => l.Contains("LibreOffice") || l.Contains("take end") || l.Contains("saved to History"))) Console.WriteLine("FIRST diag> " + line.TrimEnd());
                    await Front(fixture.Window, label + " read back");
                    string after = await readBack();
                    string document = calc ? "" : Flat(await SavedText(fixture.Window, file, label));
                    bool same = after == before && (calc || document == Flat(prefix));
                    Console.WriteLine($"FIRST {label}: status=[{r.Status}] clipboard untouched={untouched} field unchanged={after == before} document unchanged={(calc ? "n/a" : (document == Flat(prefix)).ToString())}");
                    Check($"first contact, {label}: refused (History and the card), nothing changed, the clipboard untouched", r.Status == InsertionTarget.SavedToHistory && untouched && same);
                } finally { await EndOffice(since, profile); }
            }
            // The find box: a fictional search typed, the take, then the find box read back by Ctrl+F, Ctrl+A and its own copy.
            await Refused("find box (Ctrl+F)", false,
                async () => { Keys(0x11, 0x46); await Task.Delay(1200); Native.Send(Native.UnicodeText("fictional needle")); await Task.Delay(600); return "fictional needle"; },
                async () => { Keys(0x11, 0x46); await Task.Delay(600); Keys(0x11, 0x41); await Task.Delay(200); string box = await AppCopy(); Keys(0x1B); await Task.Delay(400); return box; });
            // The paragraph style box (Ctrl+F11): its own text copied before and after the take.
            await Refused("paragraph style box (Ctrl+F11)", false,
                async () => { Keys(0x11, 0x7A); await Task.Delay(1000); Keys(0x11, 0x41); await Task.Delay(200); return await AppCopy(); },
                async () => { Keys(0x11, 0x7A); await Task.Delay(800); Keys(0x11, 0x41); await Task.Delay(200); string box = await AppCopy(); Keys(0x1B); await Task.Delay(400); return box; });
            // Calc: a fictional cell typed in A1, then A1 selected (not editing); the cell copied after the take.
            await Refused("Calc cell selected", true,
                async () => { Native.Send(Native.UnicodeText("Fictional cell")); await Task.Delay(300); Keys(0x0D); await Task.Delay(300); Keys(0x11, 0x24); await Task.Delay(500); return "Fictional cell"; },
                async () => { Keys(0x11, 0x24); await Task.Delay(300); return (await AppCopy()).Trim(); });
        } finally {
            rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); await rig.Whisper.DisposeAsync();
            try { System.Windows.Forms.Clipboard.Clear(); } catch (ExternalException) { }
        }
    }

    /// Every clipboard change while it listens, with the program that made it (GetClipboardOwner as the change arrives).
    sealed class ClipboardChanges : IDisposable
    {
        const int WM_CLIPBOARDUPDATE = 0x031D;
        readonly HwndSource window = new(new HwndSourceParameters("pFlow fictional clipboard listener") { ParentWindow = new IntPtr(-3) });
        public readonly List<string> Owners = new();
        /// Each change as "sequence owner at hh:mm:ss.fff".
        public readonly List<string> Changes = new();
        public ClipboardChanges() { window.AddHook(Hook); AddClipboardFormatListener(window.Handle); }
        IntPtr Hook(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (message == WM_CLIPBOARDUPDATE) { string owner = ClipboardOwner(); Owners.Add(owner); Changes.Add(Native.GetClipboardSequenceNumber() + " " + owner + " at " + DateTime.Now.ToString("HH:mm:ss.fff")); }
            return IntPtr.Zero;
        }
        public bool ByThisProcess => Owners.Any(o => o.StartsWith("this process", StringComparison.Ordinal));
        public void Dispose() { RemoveClipboardFormatListener(window.Handle); window.Dispose(); }
        [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr window);
        [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr window);
    }

    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
    struct NativePoint { public int X, Y; }

    /// The real pointer: the cursor moved there, then a mouse event the system delivers to the window under it.
    static void PointerTo(System.Windows.Point p) { SetCursorPos((int)Math.Round(p.X), (int)Math.Round(p.Y)); Native.Send(new Native.Input { Type = 0, Data = new() { Mouse = new() { Flags = 0x0001 } } }); }
    static void LeftButton(bool down) => Native.Send(new Native.Input { Type = 0, Data = new() { Mouse = new() { Flags = down ? 0x0002u : 0x0004u } } });

    static Rect OnScreen(FrameworkElement e) => new(e.PointToScreen(new System.Windows.Point(0, 0)), e.PointToScreen(new System.Windows.Point(e.ActualWidth, e.ActualHeight)));
    static T? Below<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (Below<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    static async Task CopyButtonStates()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        string shots = Path.Combine(root, "shots-w11"); Directory.CreateDirectory(shots);
        GetCursorPos(out var home);
        foreach (string theme in new[] { "dark", "light" })
        foreach (var (accentName, accent) in new[] { ("default", "FF9DC4"), ("dark-custom", "5E35B1") }) {
            string directory = Path.Combine(root, "copy-fictional-" + Guid.NewGuid().ToString("N")[..8]);
            var store = new StateStore(directory); store.Preferences.Theme = theme;
            if (accentName == "default") { store.Preferences.Palette = "pesh"; store.Preferences.Accent = accent; }
            else { store.Preferences.Palette = "custom"; store.Preferences.CustomAccent = accent; store.Preferences.Accent = accent; }
            var anchor = new Window { Width = 120, Height = 40, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = 240, Top = 240 };
            var card = new PromptCard(store);
            try {
                anchor.Show(); await Task.Delay(300);
                card.ShowWords("Fictional words: seven blue kites over the quiet harbor.", "Focus changed. Your text is in History.", new WindowInteropHelper(anchor).Handle);
                await Task.Delay(600);
                var copy = card.Card is Border border && border.Child is StackPanel stack ? stack.Children.OfType<StackPanel>().Last().Children.OfType<Button>().First() : throw new Exception("no Copy button");
                var label = Below<ContentPresenter>(copy) ?? throw new Exception("no Copy label");
                Rect button = OnScreen(copy), text = OnScreen(label);
                int fill = AccentColors.Parse(accent), ink = AccentColors.Ink(fill);
                var expected = new Dictionary<string, int> { ["rest"] = fill, ["hover"] = AccentColors.Hover(fill).Fill, ["pressed"] = AccentColors.Pressed(fill).Fill, ["copied-hover"] = AccentColors.Hover(fill).Fill };
                var measured = new Dictionary<string, (int Fill, int Text, double Contrast)>();
                async Task Shoot(string state)
                {
                    await Task.Delay(350);
                    const int margin = 10;
                    int x = (int)Math.Floor(button.X) - margin, y = (int)Math.Floor(button.Y) - margin, w = (int)Math.Ceiling(button.Width) + 2 * margin, h = (int)Math.Ceiling(button.Height) + 2 * margin;
                    using var shot = new System.Drawing.Bitmap(w, h);
                    using (var g = System.Drawing.Graphics.FromImage(shot)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
                    int Pixel(int px, int py) { var c = shot.GetPixel(px - x, py - y); return c.R << 16 | c.G << 8 | c.B; }
                    // The fill: the most common colour inside the button (6 px in from its edge, past the corners and any edge).
                    var counts = new Dictionary<int, int>();
                    for (int py = (int)button.Y + 6; py < (int)button.Bottom - 6; py++) for (int px = (int)button.X + 6; px < (int)button.Right - 6; px++) { int c = Pixel(px, py); counts[c] = counts.GetValueOrDefault(c) + 1; }
                    int f = counts.MaxBy(pair => pair.Value).Key;
                    // The text: the pixel in the label with the most contrast against the fill.
                    int best = f; double most = 1;
                    for (int py = (int)text.Y; py < (int)text.Bottom; py++) for (int px = (int)text.X; px < (int)text.Right; px++) { int c = Pixel(px, py); double k = AccentColors.Contrast(c, f); if (k > most) { most = k; best = c; } }
                    measured[state] = (f, best, most);
                    shot.Save(Path.Combine(shots, $"copy-{theme}-{accentName}-{state}.png"), System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine($"COPY {theme} {accentName} {state}: fill #{AccentColors.Hex(f)} (expected #{AccentColors.Hex(expected[state])}) text #{AccentColors.Hex(best)} contrast {most:F2}");
                }
                PointerTo(new System.Windows.Point(button.Left - 60, button.Bottom + 60)); await Shoot("rest");
                PointerTo(new System.Windows.Point(button.Left + button.Width * .5, button.Top + button.Height * .5)); await Task.Delay(150);
                bool hovered = copy.IsMouseOver; await Shoot("hover");
                LeftButton(true); await Task.Delay(150); bool pressedNow = copy.IsPressed; await Shoot("pressed");
                LeftButton(false); await Task.Delay(250);
                bool copiedLabel = card.CopyLabel == InsertionPrompt.Copied, stillOver = copy.IsMouseOver; await Shoot("copied-hover");
                PointerTo(new System.Windows.Point(home.X, home.Y));
                bool Near(int a, int b) => Math.Abs((a >> 16 & 0xFF) - (b >> 16 & 0xFF)) <= 3 && Math.Abs((a >> 8 & 0xFF) - (b >> 8 & 0xFF)) <= 3 && Math.Abs((a & 0xFF) - (b & 0xFF)) <= 3;
                var rest = measured["rest"];
                string tag = $"Copy, {theme}, {accentName} accent #{accent}";
                Check($"{tag}: the real pointer hovered, pressed and clicked it (Copied shown while hovered)", hovered && pressedNow && copiedLabel && stillOver);
                Check($"{tag}: every state shows the fill AccentColors gives (within 3 per channel)", expected.All(e => Near(measured[e.Key].Fill, e.Value)));
                Check($"{tag}: the text reads at least 4.5:1 in every state, and hovered, pressed and Copied no worse than at rest",
                    measured.Values.All(m => m.Contrast >= 4.5) && new[] { "hover", "pressed", "copied-hover" }.All(s => measured[s].Contrast >= rest.Contrast - .05));
                Check($"{tag}: hovered and pressed are visibly different from rest (fill contrast with rest at least 1.2 and 1.4)",
                    AccentColors.Contrast(measured["hover"].Fill, rest.Fill) >= AccentColors.HoverStep - .02 && AccentColors.Contrast(measured["pressed"].Fill, rest.Fill) >= AccentColors.PressedStep - .02);
            } finally {
                LeftButton(false); card.Close(); anchor.Close();
                try { System.Windows.Forms.Clipboard.Clear(); } catch (ExternalException) { }
                try { Directory.Delete(directory, true); } catch (IOException) { }
            }
        }
    }
}
