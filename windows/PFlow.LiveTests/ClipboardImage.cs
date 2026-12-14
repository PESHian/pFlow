using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PFlow.Core;
using PFlow.Windows;

// W029 IMG on the VM (S5a's open finding: a picture on the clipboard turned every paste into History and the Copy card).
// --clipboard-image  The clipboard as it is first, then fictional copies the harness makes: a screenshot tool's CF_DIBV5
//                    (2.7 MB, 33 MB and an 8K screen's 133 MB), a browser's image copy (CF_BITMAP, HTML Format, PNG)
//                    with text, an Office drawing (CF_ENHMETAFILE, RTF) with text, an 8-bit DIB, plain text, and a DIB
//                    with the app's own CF_PALETTE. Each: two-line takes pasted through DictationPipeline.Deliver into
//                    a RichEdit field, a Chrome textarea and an Edge contenteditable (CardTakes), then pFlow's save and
//                    restore timed on 5 fresh copies. Pass: every take lands once with no card (the app's own palette:
//                    every take refused before any write, History and the card, as before), and every format reads the
//                    same bytes after the takes and after the timed rounds as before. Only format ids, sizes and hashes
//                    are printed.
internal static partial class Program
{
    static bool clipboardImageOnly;
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] static extern int SetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, byte[] info, uint usage);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateEnhMetaFile(IntPtr reference, string? file, IntPtr bounds, string? description);
    [DllImport("gdi32.dll")] static extern IntPtr CloseEnhMetaFile(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool Rectangle(IntPtr dc, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] static extern bool Ellipse(IntPtr dc, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] static extern uint GetEnhMetaFileBits(IntPtr metafile, uint size, byte[]? bits);
    [DllImport("gdi32.dll")] static extern IntPtr CreatePalette(byte[] logicalPalette);

    static async Task ClipboardImage()
    {
        var rig = Rig("clipboard-image");
        string hostDir = Path.Combine(rig.Directory, "pflow-fictional-host-" + Guid.NewGuid().ToString("N")[..8]); hostDirectory = hostDir;
        var pipeline = new DictationPipeline(rig.Store, rig.Whisper, rig.Text);
        using var copier = new HwndSource(new HwndSourceParameters("pFlow fictional copier") { Width = 10, Height = 10 });
        int n = Takes(2), rounds = 5;
        uint html = Native.RegisterClipboardFormat("HTML Format"), png = Native.RegisterClipboardFormat("PNG"), rtf = Native.RegisterClipboardFormat("Rich Text Format");
        var fixtures = new (string Name, Action? Install, bool Refused)[] {
            ("current", null, false),
            ("dibv5-2.7MB", () => Install(copier.Handle, (ClipboardFormats.DibV5, Global(DibV5(1200, 576)))), false),
            ("dibv5-33MB", () => Install(copier.Handle, (ClipboardFormats.DibV5, Global(DibV5(3840, 2160)))), false),
            ("dibv5-133MB-8K", () => Install(copier.Handle, (ClipboardFormats.DibV5, Global(DibV5(7680, 4320)))), false),
            ("browser-image-text", () => Install(copier.Handle, (html, Global(HtmlFormat("<p>Fictional harbor lantern.</p><img src=\"https://example.invalid/fictional-lantern.png\">"))),
                (ClipboardFormats.Bitmap, Ddb(800, 450)), (png, Global(Png(800, 450))), (ClipboardFormats.UnicodeText, Global(Encoding.Unicode.GetBytes("Fictional harbor lantern.\0")))), false),
            ("office-drawing-text", () => Install(copier.Handle, (rtf, Global(Encoding.ASCII.GetBytes(@"{\rtf1\ansi Fictional harbor drawing.\par}" + "\0"))),
                (ClipboardFormats.UnicodeText, Global(Encoding.Unicode.GetBytes("Fictional harbor drawing.\0"))), (ClipboardFormats.EnhancedMetafile, Drawing())), false),
            ("dib8", () => Install(copier.Handle, (ClipboardFormats.Dib, Global(Dib8(640, 360)))), false),
            ("text", () => Install(copier.Handle, (ClipboardFormats.UnicodeText, Global(Encoding.Unicode.GetBytes("Fictional copied sentence.\0")))), false),
            ("dib8-app-palette", () => Install(copier.Handle, (ClipboardFormats.Dib, Global(Dib8(640, 360))), (ClipboardFormats.Palette, Palette())), true),
        };
        (System.Diagnostics.Process Process, IntPtr Window, string Name, string Html)? chrome = null, edge = null;
        var results = new List<string>();
        try {
            await StartHost(hostDir); var host = await WindowWith(Path.GetFileName(hostDir) + " host"); var rich = Named(host, "Fictional rich");
            chrome = await OpenPage("chrome", "textarea", "Fictional prefix.", accessible: true);
            edge = await OpenPage("edge", "body", "Fictional prefix.", accessible: true);
            Func<Task> Browser(IntPtr window) => async () => { for (int i = 0; i < 5 && Native.GetForegroundWindow() != window; i++) { Front(window); await Task.Delay(300); } };
            Func<Task<string>> Shown((System.Diagnostics.Process Process, IntPtr Window, string Name, string Html) page) => () => { string title = Title(page.Window); return Task.FromResult(title.Length > page.Name.Length + 3 ? title[(page.Name.Length + 3)..] : ""); };
            foreach (var (name, install, refused) in fixtures) {
                install?.Invoke();
                var before = Fingerprint(rig.Owner.Handle);
                Console.WriteLine($"CLIPIMG {name} before: {Describe(before)}");
                var tallies = new List<CardTally>();
                await CardTakes(name + "-richedit", n, async () => { await Place(host, rich); End(rich); }, async () => (await AskHost(hostDir)).rich, pipeline, rig, tallies, null, pasteOnly: true);
                await CardTakes(name + "-chrome", n, Browser(chrome.Value.Window), Shown(chrome.Value), pipeline, rig, tallies, "chrome", pasteOnly: true);
                await CardTakes(name + "-edge", n, Browser(edge.Value.Window), Shown(edge.Value), pipeline, rig, tallies, "msedge", pasteOnly: true);
                var afterTakes = Fingerprint(rig.Owner.Handle);
                var timing = refused ? new Timing([], [], 0, 0, -1, "-") : Time(install, rig.Owner.Handle, rounds);
                var afterRounds = Fingerprint(rig.Owner.Handle);
                int takes = tallies.Sum(t => t.Takes), cards = tallies.Sum(t => t.Cards), once = tallies.Sum(t => t.Takes - t.Cards - t.NoCardMissing), without = tallies.Sum(t => t.CardsWithout);
                int notAField = tallies.Sum(t => t.NotAField), clipboardCards = tallies.Sum(t => t.ClipboardCards);
                long[] deliver = [.. tallies.SelectMany(t => t.DeliverMs).Order()];
                string line = $"CLIPIMG total {name}: takes={takes} landedOnceNoCard={once} cards={cards} cardsWithoutWords={without} clipboardCards={clipboardCards} notAFieldCards={notAField} sameAfterTakes={Same(before, afterTakes)} sameAfterRounds={Same(before, afterRounds)} " +
                    $"saveMs=[{string.Join(" ", timing.Save.Select(x => x.ToString("F1")))}] restoreMs=[{string.Join(" ", timing.Restore.Select(x => x.ToString("F1")))}] restoreTries={timing.RestoreTries} " +
                    $"busySaves={timing.Busy} otherHoldMs={timing.HeldMs} holder={timing.Holders} deliverMs median={(deliver.Length > 0 ? deliver[deliver.Length / 2] : -1)} max={(deliver.Length > 0 ? deliver[^1] : -1)}" +
                    (cards > 0 ? $" statuses=[{string.Join(" | ", tallies.SelectMany(t => t.Statuses).Distinct())}]" : "");
                Console.WriteLine(line); results.Add(line);
                if (!Same(before, afterTakes)) Console.WriteLine($"CLIPIMG {name} after takes: {Describe(afterTakes)}");
                if (!Same(before, afterRounds)) Console.WriteLine($"CLIPIMG {name} after rounds: {Describe(afterRounds)}");
                // A card for a take whose focus was not in the field (the host's button: a harness focus race, seen in W9
                // too) is pFlow's right refusal and says nothing about the clipboard; it is counted and printed.
                if (refused) Check($"IMG {name}: a format pFlow cannot copy refuses every take before any write: History and the card ({clipboardCards} of {takes}, {3 * n} asked)", takes == 3 * n && cards == takes && without == takes && clipboardCards == takes);
                else {
                    Check($"IMG {name}: no take refused or carded because of the clipboard ({clipboardCards} of {takes})", clipboardCards == 0);
                    Check($"IMG {name}: every two-line take pasted once with no card, but for a focus off the field ({once} + {notAField} of {takes}, {3 * n} asked)", takes == 3 * n && once + notAField == takes && once >= 2 * n);
                }
                Check($"IMG {name}: every format reads the same bytes after the takes{(refused ? "" : $" and after {rounds} timed saves and restores")}", Same(before, afterTakes) && Same(before, afterRounds));
            }
        } finally {
            if (chrome is { } c) await ClosePage("chrome", c);
            if (edge is { } e) await ClosePage("edge", e);
            await CleanUp(hostDir, null, "", rig);
            foreach (string line in results) Console.WriteLine(line);
        }
    }

    sealed record Timing(double[] Save, double[] Restore, int RestoreTries, int Busy, long HeldMs, string Holders);
    /// pFlow's save (the lease) and restore, each round on a fresh copy (`install`; the clipboard as it is when null):
    /// what a take waits before its words go on, and after the paste is confirmed. Each round starts once no other
    /// program holds the clipboard (Quiet: on the VM the SPICE agent reads every new copy); a save refused as busy all
    /// the same starts the round again (`Busy`, at most 5). A restore another program blocks is tried again as
    /// InsertionTarget.Paste does (10 more times, 50 ms apart; `RestoreTries` counts them).
    static Timing Time(Action? install, IntPtr owner, int rounds)
    {
        var save = new double[rounds]; var restore = new double[rounds]; int tries = 0, busy = 0; long held = -1; var holders = new HashSet<string>();
        for (int round = 0; round < rounds; round++) {
            install?.Invoke();
            var (heldMs, holder) = Quiet(); held = Math.Max(held, heldMs); if (holder != "-") holders.Add(holder);
            var clock = Stopwatch.StartNew(); ClipboardLease lease;
            try { lease = new ClipboardLease(owner, true); }
            catch (InvalidOperationException error) when (error.Message.StartsWith("The clipboard is busy") && busy < 5) { busy++; round--; Thread.Sleep(500); continue; }
            using (lease) {
                save[round] = clock.Elapsed.TotalMilliseconds;
                RequirePrivateClipboard();
                lease.Put("Fictional timing words.\nA second fictional line.");
                clock.Restart();
                RequirePrivateClipboard();
                bool restored = lease.Restore();
                for (int i = 0; !restored && i < 10; i++) { Thread.Sleep(50); restored = lease.Restore(); tries++; }
                if (!restored) throw new Exception("FAIL: the timed restore stayed blocked");
                restore[round] = clock.Elapsed.TotalMilliseconds;
            }
        }
        return new(save, restore, tries, busy, held, holders.Count == 0 ? "-" : string.Join("+", holders));
    }
    /// Waits (at most 10 s) until no program has held the clipboard for half a second. Returns when the last hold seen
    /// ended (-1: none seen) and the holder's process name.
    static (long HeldMs, string Holder) Quiet()
    {
        var clock = Stopwatch.StartNew(); long last = -1; string holder = "-";
        while (clock.ElapsedMilliseconds < 10_000) {
            IntPtr open = GetOpenClipboardWindow();
            if (open != IntPtr.Zero) {
                last = clock.ElapsedMilliseconds;
                if (holder == "-") { Native.GetWindowThreadProcessId(open, out uint pid); try { holder = Process.GetProcessById((int)pid).ProcessName; } catch (ArgumentException) { holder = "exited"; } }
            } else if (clock.ElapsedMilliseconds - Math.Max(last, 0) >= 500) break;
            Thread.Sleep(10);
        }
        return (last, holder);
    }

    /// Every listed format with its size and the start of its SHA-256 (memory formats; CF_ENHMETAFILE by its records).
    /// GDI handles (CF_BITMAP, CF_PALETTE, CF_METAFILEPICT and the display formats) are listed only. Contents are never kept.
    static List<(uint Format, long Size, string Hash)> Fingerprint(IntPtr owner)
    {
        var list = new List<(uint, long, string)>();
        for (int attempt = 0; !Native.OpenClipboard(owner); attempt++) { if (attempt > 40) throw new Exception("The clipboard stayed busy."); Thread.Sleep(25); }
        try {
            for (uint format = 0; (format = Native.EnumClipboardFormats(format)) != 0;) {
                if (format is 2 or 3 or 9 or 0x80 or 0x82 or 0x83 or 0x8E) { list.Add((format, -1, "listed")); continue; }
                IntPtr handle = Native.GetClipboardData(format);
                if (handle == IntPtr.Zero) { list.Add((format, -2, "none")); continue; }
                byte[] bytes;
                if (format == 14) { bytes = new byte[GetEnhMetaFileBits(handle, 0, null)]; GetEnhMetaFileBits(handle, (uint)bytes.Length, bytes); }
                else {
                    bytes = new byte[checked((int)Native.GlobalSize(handle).ToUInt64())]; IntPtr pointer = Native.GlobalLock(handle);
                    if (pointer == IntPtr.Zero) { list.Add((format, -3, "locked")); continue; }
                    try { Marshal.Copy(pointer, bytes, 0, bytes.Length); } finally { Native.GlobalUnlock(handle); }
                }
                list.Add((format, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))[..16]));
            }
        } finally { Native.CloseClipboard(); }
        return list;
    }
    static bool Same(List<(uint Format, long Size, string Hash)> a, List<(uint Format, long Size, string Hash)> b) => a.OrderBy(x => x.Format).SequenceEqual(b.OrderBy(x => x.Format));
    static string Describe(List<(uint Format, long Size, string Hash)> list) => string.Join(", ", list.Select(x => $"{x.Format}:{x.Size}:{x.Hash}"));

    /// One copy, as an app makes it: the clipboard emptied for `owner` and every item put on.
    static void Install(IntPtr owner, params (uint Format, IntPtr Handle)[] items)
    {
        for (int attempt = 0; !Native.OpenClipboard(owner); attempt++) { if (attempt > 40) throw new Exception("The clipboard stayed busy."); Thread.Sleep(25); }
        try {
            RequirePrivateClipboard();
            if (!Native.EmptyClipboard()) throw new Exception("The fictional copy could not empty the clipboard.");
            foreach (var (format, handle) in items) if (Native.SetClipboardData(format, handle) == IntPtr.Zero) throw new Exception("The fictional copy's format " + format + " was refused.");
        } finally { Native.CloseClipboard(); }
    }
    static IntPtr Global(byte[] bytes)
    {
        IntPtr handle = Native.GlobalAlloc(2, (UIntPtr)bytes.Length), pointer = Native.GlobalLock(handle);
        Marshal.Copy(bytes, 0, pointer, bytes.Length); Native.GlobalUnlock(handle);
        return handle;
    }
    /// Fictional pixels: colour bands and diagonal stripes, 32-bit BGRA.
    static byte[] FictionalPixels(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) {
                int i = (y * width + x) * 4;
                pixels[i] = (byte)(x * 255 / width); pixels[i + 1] = (byte)(y * 255 / height); pixels[i + 2] = (byte)((x + y) % 64 < 8 ? 230 : 40); pixels[i + 3] = 255;
            }
        return pixels;
    }
    /// A screenshot tool's copy: BITMAPV5HEADER (bit fields with alpha, sRGB), then the pixels, bottom-up.
    static byte[] DibV5(int width, int height)
    {
        var pixels = FictionalPixels(width, height); var dib = new byte[124 + pixels.Length];
        using (var writer = new BinaryWriter(new MemoryStream(dib))) {
            writer.Write(124); writer.Write(width); writer.Write(height); writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(3); writer.Write(pixels.Length);
            writer.Write(3780); writer.Write(3780); writer.Write(0); writer.Write(0);
            writer.Write(0x00FF0000); writer.Write(0x0000FF00); writer.Write(0x000000FF); writer.Write(unchecked((int)0xFF000000));
            writer.Write(0x73524742); writer.Write(new byte[36]); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(4); writer.Write(0); writer.Write(0); writer.Write(0);
        }
        pixels.CopyTo(dib, 124);
        return dib;
    }
    /// An 8-bit DIB with a 256-colour table (Windows lists CF_PALETTE beside it).
    static byte[] Dib8(int width, int height)
    {
        int stride = (width + 3) & ~3; var dib = new byte[40 + 1024 + stride * height];
        using (var writer = new BinaryWriter(new MemoryStream(dib))) {
            writer.Write(40); writer.Write(width); writer.Write(height); writer.Write((ushort)1); writer.Write((ushort)8); writer.Write(0); writer.Write(stride * height); writer.Write(3780); writer.Write(3780); writer.Write(256); writer.Write(0);
            for (int c = 0; c < 256; c++) { writer.Write((byte)c); writer.Write((byte)(255 - c)); writer.Write((byte)(c / 2 + 64)); writer.Write((byte)0); }
        }
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) dib[1064 + y * stride + x] = (byte)((x / 8 + y / 8) % 256);
        return dib;
    }
    /// A browser's copied image: a device bitmap (CF_BITMAP), from which Windows renders the DIBs as the clipboard closes.
    static IntPtr Ddb(int width, int height)
    {
        var info = new byte[40];
        using (var writer = new BinaryWriter(new MemoryStream(info))) { writer.Write(40); writer.Write(width); writer.Write(height); writer.Write((ushort)1); writer.Write((ushort)32); }
        IntPtr screen = GetDC(IntPtr.Zero);
        try {
            IntPtr bitmap = CreateCompatibleBitmap(screen, width, height);
            if (bitmap == IntPtr.Zero || SetDIBits(screen, bitmap, 0, (uint)height, FictionalPixels(width, height), info, 0) != height) throw new Exception("The fictional bitmap could not be made.");
            return bitmap;
        } finally { ReleaseDC(IntPtr.Zero, screen); }
    }
    static byte[] Png(int width, int height)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, FictionalPixels(width, height), width * 4)));
        using var stream = new MemoryStream(); encoder.Save(stream);
        return stream.ToArray();
    }
    /// CF_HTML: the header's offsets count UTF-8 bytes from its start.
    static byte[] HtmlFormat(string fragment)
    {
        const string head = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string open = "<html><body><!--StartFragment-->", close = "<!--EndFragment--></body></html>";
        int start = string.Format(head, 0, 0, 0, 0).Length, fragmentStart = start + Encoding.UTF8.GetByteCount(open), fragmentEnd = fragmentStart + Encoding.UTF8.GetByteCount(fragment);
        return Encoding.UTF8.GetBytes(string.Format(head, start, fragmentEnd + Encoding.UTF8.GetByteCount(close), fragmentStart, fragmentEnd) + open + fragment + close + "\0");
    }
    /// An app's own logical palette (LOGPALETTE: version 0x300, 256 entries), as old paint programs put beside a DIB.
    static IntPtr Palette()
    {
        var logical = new byte[4 + 256 * 4]; logical[1] = 3; logical[2] = 0; logical[3] = 1;
        for (int c = 0; c < 256; c++) { logical[4 + c * 4] = (byte)c; logical[5 + c * 4] = (byte)(255 - c); logical[6 + c * 4] = (byte)(c / 2 + 64); }
        IntPtr palette = CreatePalette(logical);
        return palette != IntPtr.Zero ? palette : throw new Exception("The fictional palette could not be made.");
    }
    /// An Office-like drawing: an enhanced metafile with a rectangle and an ellipse.
    static IntPtr Drawing()
    {
        IntPtr dc = CreateEnhMetaFile(IntPtr.Zero, null, IntPtr.Zero, "pFlow fictional drawing\0\0");
        if (dc == IntPtr.Zero) throw new Exception("The fictional drawing could not be made.");
        Rectangle(dc, 10, 10, 300, 160); Ellipse(dc, 40, 30, 260, 140);
        return CloseEnhMetaFile(dc);
    }
}
