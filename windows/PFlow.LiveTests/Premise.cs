using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Accessibility;
using PFlow.Core;
using PFlow.Windows;

// W11b on the VM.
// --writer-premise  The premise of W11 decision 3 (remember the caret field a pass found while accFocus gives nothing), after
//                   a real take: n fresh LibreOffice windows (a fictional profile and file each), each given one real Off take
//                   into the document (its first-contact pass, the words pasted and checked: Inserted), then Ctrl+F, Escape,
//                   the taskbar and back, Ctrl+F11, Escape, a real click into the font name box, a click into the sidebar
//                   when it shows, and a click back into the document. After each move, from this process (where pFlow's
//                   code runs, as its next take would ask): accFocus down from the window's object, as WeakField reads it,
//                   every 50 ms for 1.5 s (when it first named a focused object, and what: roles and states only), then
//                   where the FOCUSED states are (breadth first, roles and states only, no caret reads). Pass: after every
//                   move away from the document accFocus names an object outside it; it gives nothing only while the focus
//                   is in the document. The w11-probe's premise mode, run after a real take instead of a bare first look.
internal static partial class Program
{
    /// MSAA and IAccessible2 reads for the premise check: roles, states and places. Box names are matched to find the
    /// font name box, never printed.
    static class PremiseAcc
    {
        const int ObjidClient = unchecked((int)0xFFFFFFFC);
        public const int Focused = 0x4, Document = 0xF, Combo = 0x2E, Text = 0x2A, MenuBar = 0x2, Menu = 0xB, MenuItem = 0xC;
        static readonly Guid IAccessibleId = new("618736E0-3C3D-11CF-810C-00AA00389B71"), TextId = new("24FD2FFB-3AAD-4a08-8335-A3AD89C0FB4B");
        static bool Gone(Exception e) => e is COMException or InvalidCastException or ArgumentException;

        public static IAccessible? Root(IntPtr control) { var iid = IAccessibleId; return AccessibleObjectFromWindow(control, ObjidClient, ref iid, out object o) == 0 ? o as IAccessible : null; }
        public static int Role(IAccessible a) { try { return a.get_accRole(0) is int r ? r : 0; } catch (Exception e) when (Gone(e)) { return 0; } }
        public static int State(IAccessible a) { try { return a.get_accState(0) is int s ? s : 0; } catch (Exception e) when (Gone(e)) { return 0; } }
        public static string Name(IAccessible a) { try { return a.get_accName(0) ?? ""; } catch (Exception e) when (Gone(e)) { return ""; } }
        public static Rect? Place(IAccessible a)
        {
            try { a.accLocation(out int l, out int t, out int w, out int h, 0); return w > 0 && h > 0 ? new Rect(l, t, w, h) : null; }
            catch (Exception e) when (Gone(e)) { return null; }
        }
        static IAccessible? Parent(IAccessible a) { try { return a.accParent as IAccessible; } catch (Exception e) when (Gone(e)) { return null; } }
        public static List<IAccessible> Kids(IAccessible parent)
        {
            int count; try { count = parent.accChildCount; } catch (Exception e) when (Gone(e)) { return []; }
            if (count <= 0 || count > 500) return [];
            var children = new object[count];
            try { if (AccessibleChildren(parent, 0, count, children, out int got) != 0) return []; return children.Take(got).OfType<IAccessible>().ToList(); }
            catch (Exception e) when (Gone(e)) { return []; }
        }
        public static int? Caret(IAccessible a)
        {
            if (a is not IServiceProviderCom provider) return null;
            Guid service = IAccessibleId, iid = TextId;
            try {
                if (provider.QueryService(ref service, ref iid, out IntPtr pointer) != 0 || pointer == IntPtr.Zero) return null;
                try { return Marshal.GetObjectForIUnknown(pointer) is IAccessibleCaret t && t.get_caretOffset(out int c) == 0 ? c : null; } finally { Marshal.Release(pointer); }
            } catch (Exception e) when (Gone(e)) { return null; }
        }
        /// The object or one of its parents is a document.
        public static bool InDocument(IAccessible a)
        {
            var x = a;
            for (int depth = 0; x != null && depth < 40; depth++, x = Parent(x)) if (Role(x) == Document) return true;
            return false;
        }

        /// accFocus down from the window's object, as WeakField.Find reads it. "Gives nothing" is WeakField's own case for
        /// its LibreOffice pass (and decision 3's recall): the chain ends at an object that is not FOCUSED and names no child.
        public static (bool Nothing, IAccessible? End, int Child) Chain(IntPtr control)
        {
            var acc = Root(control); int child = 0;
            if (acc == null) return (true, null, 0);
            for (int depth = 0; depth < 12; depth++) {
                object? next; try { next = acc.accFocus; } catch (Exception e) when (Gone(e)) { next = null; }
                if (next is IAccessible deeper && !ReferenceEquals(deeper, acc)) { acc = deeper; continue; }
                if (next is int id && id != 0) child = id;
                break;
            }
            return (child == 0 && (State(acc) & Focused) == 0, acc, child);
        }

        public sealed record Box(IAccessible Object, int Role, string Name, Rect Place);
        public sealed record Look(int Objects, double Ms, List<(int Role, int State, bool InDocument)> FocusedObjects, Rect? DocumentPlace, Rect? CaretPlace, List<Box> Boxes);
        /// Breadth first over the window (menus never opened, at most 1500 objects): every FOCUSED object and whether it is in
        /// the document, the document's place, the boxes outside it (combo boxes and editable text, with their places) and,
        /// with `carets`, the place of the one object in the document holding the caret.
        public static Look Bfs(IntPtr control, bool carets)
        {
            var clock = Stopwatch.StartNew(); var focused = new List<(int, int, bool)>(); var boxes = new List<Box>();
            Rect? document = null, caret = null; int objects = 0;
            var root = Root(control);
            var queue = new Queue<(IAccessible Node, bool InDocument)>();
            if (root != null) queue.Enqueue((root, false));
            while (queue.Count > 0 && objects < 1500) {
                var (node, inDocument) = queue.Dequeue(); objects++;
                int role = Role(node), state = State(node);
                bool isDocument = role == Document;
                if ((state & Focused) != 0) focused.Add((role, state, inDocument || isDocument));
                if (isDocument && document == null) document = Place(node);
                if (!inDocument && !isDocument && role is Combo or Text && Place(node) is { } place) boxes.Add(new(node, role, Name(node), place));
                if (carets && inDocument && caret == null && Caret(node) is >= 0) caret = Place(node);
                if (role is MenuBar or Menu or MenuItem) continue;
                foreach (var kid in Kids(node)) queue.Enqueue((kid, inDocument || isDocument));
            }
            return new(objects, clock.Elapsed.TotalMilliseconds, focused, document, caret, boxes);
        }

        [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr window, int objectId, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object accessible);
        [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible container, int start, int count, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Struct, SizeParamIndex = 2)] object[] children, out int obtained);
        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IServiceProviderCom { [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr result); }
        /// IAccessible2's IAccessibleText in vtable order up to get_caretOffset (the methods after it are never called).
        [ComImport, Guid("24FD2FFB-3AAD-4a08-8335-A3AD89C0FB4B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAccessibleCaret
        {
            [PreserveSig] int addSelection(int start, int end);
            [PreserveSig] int get_attributes(int offset, out int start, out int end, [MarshalAs(UnmanagedType.BStr)] out string attributes);
            [PreserveSig] int get_caretOffset(out int offset);
        }
    }

    static string Hex(int value) => "0x" + value.ToString("x");
    static string FocusedSummary(PremiseAcc.Look look)
    {
        int outside = look.FocusedObjects.Count(f => !f.InDocument), inside = look.FocusedObjects.Count - outside;
        string first = look.FocusedObjects.Count == 0 ? "" : "; first " + string.Join(", ", look.FocusedObjects.Take(4).Select(f => $"role {Hex(f.Role)} state {Hex(f.State)}{(f.InDocument ? " in the document" : "")}"));
        return $"FOCUSED {outside} outside the document, {inside} inside{first} ({look.Objects} objects, {look.Ms:F0} ms)";
    }

    static async Task WriterPremise()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var rig = Rig("writer-premise");
        const string marker = "pflow fictional clipboard marker", prefix = "Fictional prefix.";
        int n = harnessArgs.FirstOrDefault(a => a.StartsWith("--n=", StringComparison.Ordinal)) is { } count ? int.Parse(count[4..]) : 3;
        string arch = RuntimeInformation.ProcessArchitecture.ToString();
        int valid = 0, attempts = 0, awayMoves = 0, awayAnswered = 0, homeMoves = 0, homeRight = 0, unclear = 0;
        var failures = new List<string>(); var answerMs = new List<double>();
        try {
            await rig.Whisper.Prewarm();
            Console.WriteLine($"PREMISE engine '{rig.Whisper.EngineDescription}', {arch}");
            while (valid < n && attempts < n + 3) {
                int run = ++attempts;
                var since = DateTime.Now.AddSeconds(-1); string profile = WriterProfile();
                string name = "pflow-fictional-premise-" + Guid.NewGuid().ToString("N")[..8], file = Path.Combine(rig.Directory, name + ".txt");
                File.WriteAllText(file, prefix);
                try {
                    var writer = await OpenWriter(profile, file, name);
                    await Front(writer.Window, $"premise run {run}"); Keys(0x11, 0x23); await Task.Delay(500);
                    // As WeakField.Find at each take: accFocus from the window's focused control (LibreOffice's frame here).
                    IntPtr Control() => WindowCheck.FocusedControl(writer.Window);

                    // The real take: the first accessibility request in this LibreOffice, pFlow's pass, the words pasted and checked.
                    SetClipboard(marker);
                    var r = await TypeTake($"premise-{run}", "short-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, "soffice.bin", LiveTextModes.Off);
                    await Task.Delay(300);
                    bool inserted = r.Status == "Inserted";
                    Console.WriteLine($"PREMISE run {run}: take status=[{r.Status}] capture {r.CaptureMs:F0} ms, clipboard restored={ClipboardText() == marker}");
                    foreach (string line in r.Section.Split('\n').Where(l => l.Contains("LibreOffice") || l.Contains("take end"))) Console.WriteLine("PREMISE diag> " + line.TrimEnd());

                    var after = PremiseAcc.Chain(Control());
                    var look = PremiseAcc.Bfs(writer.Window, carets: true);
                    var fontBoxes = look.DocumentPlace is { } doc ? look.Boxes.Where(b => b.Role == PremiseAcc.Combo && b.Place.Bottom <= doc.Top + 2).OrderBy(b => b.Place.Top).ThenBy(b => b.Place.Left).ToList() : [];
                    var font = fontBoxes.FirstOrDefault(b => b.Name.Equals("Font Name", StringComparison.OrdinalIgnoreCase));
                    string fontHow = font != null ? "by its name" : fontBoxes.Count >= 2 ? "by its place (the second box of the top row)" : "not found";
                    font ??= fontBoxes.Count >= 2 ? fontBoxes.Where(b => Math.Abs(b.Place.Top - fontBoxes[0].Place.Top) < 6).OrderBy(b => b.Place.Left).ElementAtOrDefault(1) : null;
                    var side = look.DocumentPlace is { } d2 ? look.Boxes.Where(b => b.Place.Left >= d2.Right - 2).OrderBy(b => b.Role == PremiseAcc.Combo ? 0 : 1).ThenBy(b => b.Name.Equals("Font Name", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(b => b.Place.Top).FirstOrDefault() : null;
                    Console.WriteLine($"PREMISE run {run} after the take: accFocus {(after.Nothing ? "gives nothing" : $"names role {Hex(PremiseAcc.Role(after.End!))} state {Hex(PremiseAcc.State(after.End!))}")}; {FocusedSummary(look)}; "
                        + $"document {(look.DocumentPlace is { } p ? $"{p.Width}x{p.Height}" : "none")}, caret object {(look.CaretPlace != null ? "found" : "none")}; font name box {fontHow}; sidebar {(side != null ? "box role " + Hex(side.Role) : "no box (not shown)")}");
                    if (!inserted) Console.WriteLine($"PREMISE run {run}: the take was not inserted, so this run does not count");

                    // A box's click point: its editable text when it has one inside, else the left part of the box.
                    Point ClickPoint(PremiseAcc.Box box)
                    {
                        var inner = look.Boxes.FirstOrDefault(b => b.Role == PremiseAcc.Text && box.Place.Contains(b.Place));
                        var place = inner?.Place ?? box.Place;
                        return inner != null ? new(place.Left + place.Width / 2, place.Top + place.Height / 2) : new(place.Left + place.Width * 0.35, place.Top + place.Height / 2);
                    }
                    void Click(Point at) { PointerTo(at); LeftButton(true); LeftButton(false); }

                    var moves = new List<(string Name, bool Away, Func<Task<bool>> Do)> {
                        ("Ctrl+F (the find box)", true, () => { Keys(0x11, 0x46); return Task.FromResult(true); }),
                        ("Escape (back to the document)", false, () => { Keys(0x1B); return Task.FromResult(true); }),
                        ("the taskbar and back", false, async () => {
                            Front(FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null)); await Task.Delay(900);
                            bool left = Native.GetForegroundWindow() != writer.Window;
                            await Front(writer.Window, $"premise run {run} back from the taskbar");
                            return left; }),
                        ("Ctrl+F11 (the paragraph style box)", true, () => { Keys(0x11, 0x7A); return Task.FromResult(true); }),
                        ("Escape again (back to the document)", false, () => { Keys(0x1B); return Task.FromResult(true); }),
                        ("a click into the font name box", true, () => { if (font == null) return Task.FromResult(false); Click(ClickPoint(font)); return Task.FromResult(true); }),
                        ("a click into the sidebar", true, () => { if (side == null) return Task.FromResult(false); Click(ClickPoint(side)); return Task.FromResult(true); }),
                        ("a click back into the document", false, () => {
                            // At the end of the caret paragraph's first line (the take's words are there), inside the document.
                            if (look.CaretPlace is not { } c || look.DocumentPlace is not { } dp) return Task.FromResult(false);
                            Click(new Point(Math.Min(c.Right - 12, dp.Right - 30), c.Top + Math.Min(9, c.Height / 2))); return Task.FromResult(true); }),
                    };
                    foreach (var (move, away, act) in moves) {
                        if (!await act()) { Console.WriteLine($"PREMISE run {run} {move}: NOT RUN (nothing to click, or the move did not happen)"); continue; }
                        // accFocus as pFlow's next take would read it, every 50 ms for 1.5 s.
                        var clock = Stopwatch.StartNew(); double first = -1; int reads = 0, answers = 0; (bool Nothing, IAccessible? End, int Child) last;
                        while (true) {
                            last = PremiseAcc.Chain(Control()); reads++;
                            if (!last.Nothing) { answers++; if (first < 0) first = clock.Elapsed.TotalMilliseconds; }
                            if (clock.ElapsedMilliseconds >= 1500) break;
                            await Task.Delay(50);
                        }
                        bool endInDocument = last.End != null && PremiseAcc.InDocument(last.End);
                        string where = Control() == writer.Window ? "" : " (focused control: another window, class " + WindowCheck.BaseClass(Control()) + ")";
                        string said = last.Nothing ? $"gave nothing at 1.5 s (answered in {answers} of {reads} reads)"
                            : $"names role {Hex(PremiseAcc.Role(last.End!))} state {Hex(PremiseAcc.State(last.End!))}{(last.Child != 0 ? " child " + last.Child : "")} {(endInDocument ? "in" : "outside")} the document, first after {first:F0} ms ({answers} of {reads} reads)";
                        var truth = PremiseAcc.Bfs(writer.Window, carets: false);
                        bool focusOutside = truth.FocusedObjects.Any(f => !f.InDocument);
                        bool right = away ? !last.Nothing && !endInDocument : last.Nothing || endInDocument;
                        bool agrees = away == focusOutside;
                        Console.WriteLine($"PREMISE run {run} {move} ({(away ? "away from" : "into")} the document): accFocus {said}; {FocusedSummary(truth)}; {(right ? "as the premise says" : "AGAINST THE PREMISE")}{where}{(agrees ? "" : "; the FOCUSED states do not match the move")}");
                        if (!inserted) continue;
                        if (!agrees) unclear++;
                        if (away) { awayMoves++; if (right) { awayAnswered++; answerMs.Add(first); } else failures.Add(move); }
                        else { homeMoves++; if (right) homeRight++; else failures.Add(move); }
                    }

                    // The words are in the document once, read back from the file Writer saves (after every move: nothing else went in).
                    string saved = await SavedText(writer.Window, file, $"premise run {run}");
                    bool exact = inserted && Flat(saved) == Flat(prefix + " " + r.Final);
                    Console.WriteLine($"PREMISE run {run}: the document holds the prefix and the take's words exactly: {exact}");
                    if (inserted) valid++;
                } finally { await EndOffice(since, profile); }
            }
            string ms = answerMs.Count == 0 ? "" : $"; accFocus answered after a move away within {answerMs.Max():F0} ms at most (median {answerMs.Order().ElementAt(answerMs.Count / 2):F0} ms)";
            Console.WriteLine($"PREMISE ({arch}, {valid} runs after a real take, {attempts} tried): moves away where accFocus named an object outside the document {awayAnswered}/{awayMoves}; "
                + $"moves into the document where accFocus gave nothing or named the document {homeRight}/{homeMoves}; FOCUSED states not matching the move {unclear}{ms}; "
                + (failures.Count == 0 ? "premise holds" : "premise does NOT hold: " + string.Join(", ", failures.GroupBy(f => f).Select(g => g.Key + " x" + g.Count()))));
            Check($"premise: {n} runs after a real take were measured", valid >= n);
            Check("premise: after every move away from the document accFocus names an object outside it, and it gives nothing only while the focus is in the document", failures.Count == 0 && awayMoves > 0);
        } finally {
            rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); await rig.Whisper.DisposeAsync();
            RequirePrivateClipboard();
            try { System.Windows.Forms.Clipboard.Clear(); } catch (ExternalException) { }
        }
    }
}
