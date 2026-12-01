using System.Diagnostics;
using System.Text;
using System.Windows.Automation;
using Accessibility;

namespace PFlow.Windows;

/// The focused field of an app UI Automation cannot read (LibreOffice, Scintilla editors such as
/// Notepad++, older toolkits). Three kinds, best first:
/// - Accessible: the app answers IAccessible2 (LibreOffice's bridge). The caret paragraph's text and
///   caret come from IAccessibleText, and the result is read back from the paragraphs on screen.
/// - Scintilla: the editor control answers its own messages: whole text, selection.
/// - PasteOnly: an editable text or document the app names through MSAA or UI Automation, with no
///   way to read it. The words are pasted and the status says pFlow could not check them.
/// A password box (UI Automation IsPassword or MSAA protected) is reported as Protected and never
/// written to. Every call into the app goes behind a "still responding" check: COM calls into a hung
/// app would hang pFlow. Each run of calls (Find, State, Shown) has one deadline (CallDeadline): a window
/// message waits only for what is left of it (SendMessageTimeout), and the run stops once it is over. A COM
/// call into the app (IAccessible, IAccessible2) cannot be given a timeout of its own: the deadline is
/// checked between those calls, so one slow call can still overrun it by its own length.
internal sealed class WeakField
{
    internal enum Kinds { Accessible, Scintilla, PasteOnly }
    const int OBJID_CLIENT = unchecked((int)0xFFFFFFFC), WM_NULL = 0, WM_GETTEXT = 0x000D, WM_GETTEXTLENGTH = 0x000E;
    const int SCI_GETSELECTIONSTART = 2143, SCI_GETSELECTIONEND = 2145, SCI_GETCODEPAGE = 2137, SCI_GETREADONLY = 2140, SCI_GETSELECTIONS = 2570;
    const uint SMTO_BLOCK = 0x1, SMTO_ABORTIFHUNG = 0x2, SMTO_ERRORONEXIT = 0x20, WaitMs = 500;
    static readonly Guid IAccessibleId = new("618736E0-3C3D-11CF-810C-00AA00389B71"), IAccessibleTextId = new("24FD2FFB-3AAD-4a08-8335-A3AD89C0FB4B");

    internal Kinds Kind { get; }
    internal bool Protected { get; }
    readonly IntPtr control;
    readonly IAccessible? accessible;
    readonly IAccessibleText? text;
    readonly int role, state;

    WeakField(Kinds kind, IntPtr control, IAccessible? accessible, IAccessibleText? text, int role, int state, bool secret)
    {
        Kind = kind; this.control = control; this.accessible = accessible; this.text = text; this.role = role; this.state = state; Protected = secret;
    }

    /// Roles and states as numbers, for the log and the report. No text.
    internal string Describe() => Kind + " role=" + role + " state=0x" + state.ToString("x");

    /// The app still answers messages within half a second.
    internal static bool Responding(IntPtr window, uint wait = WaitMs) =>
        window != IntPtr.Zero && SendMessageTimeout(window, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, wait, out _) != IntPtr.Zero;
    internal bool Responding(uint wait) => Responding(control, wait);
    /// The app's control still exists (a closed app cannot read the clipboard any more).
    internal bool Exists => Native.IsWindow(control);

    /// The focused field behind `window`'s focused control, or null with the reason (one decision:
    /// WeakFieldRule.Decide). The calls into the app share one deadline (CallDeadline, 300 ms): when it runs
    /// out, nothing is known, and the field is refused rather than written to unchecked. In a LibreOffice window
    /// (`office`) whose accFocus gives nothing (its bridge on first contact), one breadth-first pass over the window
    /// finds the field (LibreOfficeField.Find); other apps keep the depth-first walk.
    internal static WeakField? Find(IntPtr window, AutomationElement focused, bool chromium, out string why, int budget = CallDeadline.Default) =>
        Find(window, focused, chromium, out why, out _, out _, budget);
    /// `unfinished`: in a LibreOffice window, its pass could not see the whole window (LibreOfficeField.Pass.Unfinished).
    internal static WeakField? Find(IntPtr window, AutomationElement focused, bool chromium, out string why, out bool office, out bool unfinished, int budget = CallDeadline.Default)
    {
        office = false; unfinished = false;
        if (chromium) { why = WeakFieldRule.Decide(default(WeakFacts) with { Chromium = true }).Why; return null; }
        IntPtr control = LiveTextField.FocusedControl(window);
        if (control == IntPtr.Zero) { why = "no focused control"; return null; }
        Native.GetWindowThreadProcessId(window, out uint process);
        office = LibreOfficeField.Applies(Path.GetFileName(InsertionTarget.ProgramFile(process)));
        var deadline = new CallDeadline(budget).Start();
        if (!Responding(control, deadline)) { why = "the app is not responding"; return null; }
        bool uiaPassword = false;
        try { uiaPassword = focused.Current.IsPassword; } catch (Exception error) when (error is ElementNotAvailableException or COMException) { }
        // MSAA's focused object: down from the control's client object through accFocus.
        IAccessible? acc = null, root = null; int child = 0, role = 0, state = 0; bool stopped = false, byCaret = false; string? passWhy = null;
        try {
            var iid = IAccessibleId;
            if (AccessibleObjectFromWindow(control, OBJID_CLIENT, ref iid, out object top) == 0) acc = root = top as IAccessible;
            for (int depth = 0; acc != null && depth < 12; depth++) {
                if (deadline.Over) { stopped = true; break; }
                object? next;
                try { next = acc.accFocus; } catch (COMException) { next = null; }
                if (next is IAccessible deeper && !ReferenceEquals(deeper, acc)) { acc = deeper; continue; }
                if (next is int id && id != 0) child = id;
                break;
            }
            // Some apps answer accFocus only after their focus events reached the bridge (LibreOffice's dialogs):
            // then the focused object is found by its FOCUSED state, a bounded walk down from the client.
            if (!stopped && acc != null && child == 0 && (StateOf(acc) & WeakFieldRule.StateFocused) == 0) {
                if (office && root != null) {
                    // W11: LibreOffice's bridge on first contact knows no focus: the first FOCUSED object breadth first, else
                    // the caret in its only document (on a thread of its own: PassApart). Its own reason when it finds neither.
                    var clock = Stopwatch.StartNew();
                    var (pass, foundRole) = PassApart(control, deadline);
                    stopped = pass.Stopped; byCaret = pass.ByCaret; acc = null; string outcome = pass.Why;
                    if (pass.Field is { } found) {
                        // The same object read again from this thread: still focused, or still holding the caret, same role.
                        // An object on the way that is gone meanwhile (E_FAIL) is the window changing too: unfinished, below.
                        try {
                            acc = Follow(root, found.Path, deadline);
                            if (acc != null && (RoleOf(acc) != foundRole || !(byCaret ? CaretOf(acc) is >= 0 : (StateOf(acc) & WeakFieldRule.StateFocused) != 0))) acc = null;
                        } catch (Exception error) when (error is COMException or InvalidCastException) { acc = null; }
                        if (acc == null) { stopped = deadline.Over; outcome = stopped ? WeakFieldRule.TooSlow : "the window changed during the look"; }
                    }
                    LastPass = new(clock.Elapsed.TotalMilliseconds, pass.Objects, outcome);
                    InsertionLog.Record("LibreOffice pass: " + outcome + ", " + pass.Objects + " objects, " + clock.ElapsedMilliseconds + " ms");
                    // A field found and then not confirmed from this thread is an unfinished look too.
                    if (acc == null && !stopped) { passWhy = "LibreOffice: " + outcome; unfinished = pass.Unfinished || pass.Field != null; }
                } else if (AccessibleWalk.FocusedBelow(acc, Children, a => (StateOf(a) & WeakFieldRule.StateFocused) != 0, deadline, out stopped) is { } below) acc = below;
            }
            if (acc != null && !stopped) {
                role = acc.get_accRole(child) is int r ? r : 0;
                state = acc.get_accState(child) is int s ? s : 0;
            }
        } catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException) {
            // In LibreOffice an object gone mid-look (the field dropped right after it was confirmed) leaves the look unfinished.
            acc = null; unfinished = office;
        }
        if (uiaPassword) { why = "password"; return new(Kinds.PasteOnly, control, acc, null, role, state, true); }
        if (stopped || deadline.Over) { why = WeakFieldRule.TooSlow; unfinished = office; return null; }
        if (passWhy != null) { why = passWhy; return null; }
        bool scintilla = LiveTextField.BaseClass(control).Equals("Scintilla", StringComparison.OrdinalIgnoreCase);
        IAccessibleText? readable = null; int selections = 0; bool readOnly = false, uiaEditable = false;
        try {
            if (scintilla) { readOnly = Message(control, SCI_GETREADONLY, deadline) is not 0; selections = Message(control, SCI_GETSELECTIONS, deadline) ?? 0; }
            else if (acc != null && child == 0 && TextOf(acc) is { } t) { readable = t; selections = t.get_nSelections(out int n) == 0 ? n : 0; }
        } catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException) { readable = null; }
        try {
            var c = focused.Current;
            uiaEditable = (c.ControlType == ControlType.Edit || c.ControlType == ControlType.Document) && c.IsEnabled && c.IsKeyboardFocusable && c.HasKeyboardFocus
                && !(focused.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && ((ValuePattern)value).Current.IsReadOnly);
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { }
        if (deadline.Over) { why = WeakFieldRule.TooSlow; unfinished = office; return null; }
        var (kind, secret, reason) = WeakFieldRule.Decide(new WeakFacts(false, uiaPassword, acc != null, child != 0, role, state, scintilla, readOnly, readable != null, uiaEditable, selections, byCaret));
        why = reason;
        if (secret) return new(Kinds.PasteOnly, control, acc, null, role, state, true);
        return kind switch {
            WeakKind.Accessible => new(Kinds.Accessible, control, acc, readable, role, state, false),
            WeakKind.Scintilla => new(Kinds.Scintilla, control, acc, null, role, state, false),
            WeakKind.PasteOnly => new(Kinds.PasteOnly, control, acc, null, role, state, false),
            _ => null
        };
    }

    static int StateOf(IAccessible a) => a.get_accState(0) is int s ? s : 0;

    sealed record Node(IAccessible Object, int[] Path);
    /// W11: the LibreOffice pass (LibreOfficeField.Find) on a thread of its own, in the multithreaded apartment. From pFlow's
    /// UI thread (a single-threaded apartment) each call into LibreOffice costs about twice as much (W11 probe, one fresh
    /// Writer window, 435 objects: 311-319 ms from a single-threaded apartment, 146-195 ms from the multithreaded one), and
    /// the pass over a fresh Writer window has to fit the 300 ms limit. The field comes back as its child positions down
    /// from the window's object, with its role, for Follow. Joined within the deadline: a pass still running then counts as
    /// stopped (it stops itself at its next look at the deadline, and its answer is dropped).
    static (LibreOfficeField.Pass<Node> Pass, int Role) PassApart(IntPtr control, CallDeadline deadline)
    {
        (LibreOfficeField.Pass<Node> Pass, int Role)? result = null; string failure = "no window object";
        var thread = new Thread(() => {
            try {
                var iid = IAccessibleId;
                int hr = AccessibleObjectFromWindow(control, OBJID_CLIENT, ref iid, out object top);
                if (hr != 0 || top is not IAccessible window) { failure = "no window object (0x" + hr.ToString("x") + ")"; return; }
                // An object LibreOffice dropped while the pass ran answers E_FAIL: that object is counted as gone.
                var pass = LibreOfficeField.Find(new Node(window, []), n => Children(n.Object)?.Select((child, i) => new Node(child, [.. n.Path, i])).ToList(),
                    n => RoleOf(n.Object), n => StateOf(n.Object), n => CaretOf(n.Object), deadline, gone: error => error is COMException or InvalidCastException);
                // The field gone before its role was read: role -1 (RoleOf never answers it) fails the check on the UI thread,
                // so the look is unfinished.
                int role = -1;
                if (pass.Field is { } found) try { role = RoleOf(found.Object); } catch (Exception error) when (error is COMException or InvalidCastException) { }
                result = (pass, role);
            } catch (Exception error) {
                // Any error: an error left unhandled on this thread would end pFlow.
                failure = error.GetType().Name + " 0x" + error.HResult.ToString("x");
            }
        }) { IsBackground = true, Name = "pFlow LibreOffice pass" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        if (!thread.Join((int)Math.Min(int.MaxValue, deadline.Remaining + 100L))) return (new(null, false, true, 0, WeakFieldRule.TooSlow), 0);
        return result ?? (new(null, false, false, 0, "the window could not be read: " + failure), 0);
    }
    /// The object at `path` (child positions, as Children lists them) down from `root`, read from this thread; null when it
    /// is gone or the deadline is over.
    static IAccessible? Follow(IAccessible root, int[] path, CallDeadline deadline)
    {
        var current = root;
        foreach (int i in path) {
            if (deadline.Over || Children(current) is not { } kids || i >= kids.Count) return null;
            current = kids[i];
        }
        return current;
    }
    static int RoleOf(IAccessible a) => a.get_accRole(0) is int r ? r : 0;
    /// The object's IAccessible2 caret offset, or null when it has no text or no caret answer.
    static int? CaretOf(IAccessible a) => TextOf(a) is { } t && t.get_caretOffset(out int caret) == 0 ? caret : null;
    /// The last LibreOffice pass (LibreOfficeField.Find): its time, the objects it looked at and its outcome, for the
    /// live checks' timing. Numbers and fixed reasons only.
    internal static (double Ms, int Objects, string Why) LastPass { get; set; }

    /// The object's children that are objects themselves (at most 500), or null.
    static IReadOnlyList<IAccessible>? Children(IAccessible parent)
    {
        int count = parent.accChildCount;
        if (count <= 0 || count > 500) return null;
        var children = new object[count];
        if (AccessibleChildren(parent, 0, count, children, out int got) != 0) return null;
        return children.Take(got).OfType<IAccessible>().ToList();
    }

    /// The text around the caret and the selection in it: the caret paragraph (Accessible) or the
    /// whole document (Scintilla). Null when it cannot be read.
    internal (string Text, int Start, int Length)? State()
    {
        var deadline = new CallDeadline(CallDeadline.Default).Start();
        if (!Responding(control, deadline)) return null;
        try {
            if (Kind == Kinds.Accessible && text != null) {
                string? value = Read(text); if (value == null || deadline.Over) return null;
                if (text.get_caretOffset(out int caret) != 0 || caret < 0 || caret > value.Length || deadline.Over) return null;
                int start = caret, length = 0;
                if (text.get_nSelections(out int count) == 0 && count > 0 && text.get_selection(0, out int a, out int b) == 0) {
                    start = Math.Clamp(Math.Min(a, b), 0, value.Length); length = Math.Clamp(Math.Max(a, b), 0, value.Length) - start;
                }
                return deadline.Over ? null : (value, start, length);
            }
            if (Kind == Kinds.Scintilla) {
                string? value = WindowText(control, deadline); if (value == null) return null;
                if (Message(control, SCI_GETSELECTIONSTART, deadline) is not int a || Message(control, SCI_GETSELECTIONEND, deadline) is not int b || Message(control, SCI_GETCODEPAGE, deadline) is not int page) return null;
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                // Scintilla counts bytes of its own encoding: UTF-8, or one byte per character for plain ASCII text.
                if (page != 65001 && bytes.Length != value.Length) return null;
                if (a < 0 || b < a || b > bytes.Length) return null;
                int start = Encoding.UTF8.GetCharCount(bytes, 0, a);
                return (value, start, Encoding.UTF8.GetCharCount(bytes, 0, b) - start);
            }
        } catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException) { }
        return null;
    }

    /// What the app shows now, to look for the inserted words in: the paragraphs on screen around the
    /// caret (Accessible; one per line) or the whole text (Scintilla). Null for a field pFlow cannot read.
    /// The calls share one deadline (CallDeadline, 300 ms); when it runs out the answer is null: pFlow could not check.
    internal string? Shown()
    {
        var deadline = new CallDeadline(CallDeadline.Default).Start();
        if (!Responding(control, deadline)) return null;
        try {
            if (Kind == Kinds.Scintilla) return WindowText(control, deadline);
            if (Kind != Kinds.Accessible || accessible == null || text == null) return null;
            if (accessible.accParent is IAccessible parent && parent.accChildCount is int count && count > 0 && count < 5000) {
                var children = new object[count];
                if (AccessibleChildren(parent, 0, count, children, out int got) == 0) {
                    var parts = new List<string>();
                    foreach (var item in children.Take(got)) {
                        if (deadline.Over) return null;
                        if (item is IAccessible paragraph && TextOf(paragraph) is { } t && Read(t) is { } s) parts.Add(s);
                    }
                    if (deadline.Over) return null;
                    if (parts.Count > 0) return string.Join("\n", parts);
                }
            }
            return Read(text);
        } catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException) { return null; }
    }

    static string? Read(IAccessibleText t) =>
        t.get_nCharacters(out int n) == 0 && n >= 0 && n < 4_000_000 ? n == 0 ? "" : t.get_text(0, n, out string value) == 0 ? value ?? "" : null : null;

    static IAccessibleText? TextOf(object accessible)
    {
        if (accessible is not IServiceProviderCom provider) return null;
        Guid service = IAccessibleId, interfaceId = IAccessibleTextId;
        if (provider.QueryService(ref service, ref interfaceId, out IntPtr pointer) != 0 || pointer == IntPtr.Zero) return null;
        try { return Marshal.GetObjectForIUnknown(pointer) as IAccessibleText; } finally { Marshal.Release(pointer); }
    }

    /// The control's whole text (WM_GETTEXT), each message waiting only for what is left of the deadline.
    internal static string? WindowText(IntPtr control, CallDeadline deadline)
    {
        if (deadline.Over || SendMessageTimeout(control, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_BLOCK, deadline.Remaining, out IntPtr length) == IntPtr.Zero) return null;
        long size = length.ToInt64(); if (size < 0 || size > 16_000_000) return null;
        var buffer = new StringBuilder((int)size + 2);
        if (deadline.Over || SendMessageTimeout(control, WM_GETTEXT, new IntPtr(buffer.Capacity), buffer, SMTO_ABORTIFHUNG | SMTO_BLOCK, deadline.Remaining, out _) == IntPtr.Zero) return null;
        return buffer.ToString();
    }

    /// One message to the control (Scintilla's own), waiting only for what is left of the deadline.
    internal static int? Message(IntPtr control, int message, CallDeadline deadline) =>
        deadline.Over || SendMessageTimeout(control, message, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_BLOCK, deadline.Remaining, out IntPtr result) == IntPtr.Zero ? null : (int)result.ToInt64();
    static bool Responding(IntPtr control, CallDeadline deadline) =>
        control != IntPtr.Zero && !deadline.Over && SendMessageTimeout(control, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_BLOCK, deadline.Remaining, out _) != IntPtr.Zero;

    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr window, int objectId, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object accessible);
    [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible container, int start, int count, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Struct, SizeParamIndex = 2)] object[] children, out int obtained);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr wParam, StringBuilder lParam, uint flags, uint timeout, out IntPtr result);

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProviderCom { [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr result); }

    /// IAccessible2's IAccessibleText, in vtable order up to get_nCharacters (the methods after it are never called).
    [ComImport, Guid("24FD2FFB-3AAD-4a08-8335-A3AD89C0FB4B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAccessibleText
    {
        [PreserveSig] int addSelection(int start, int end);
        [PreserveSig] int get_attributes(int offset, out int start, out int end, [MarshalAs(UnmanagedType.BStr)] out string attributes);
        [PreserveSig] int get_caretOffset(out int offset);
        [PreserveSig] int get_characterExtents(int offset, int coordinates, out int x, out int y, out int width, out int height);
        [PreserveSig] int get_nSelections(out int count);
        [PreserveSig] int get_offsetAtPoint(int x, int y, int coordinates, out int offset);
        [PreserveSig] int get_selection(int index, out int start, out int end);
        [PreserveSig] int get_text(int start, int end, [MarshalAs(UnmanagedType.BStr)] out string text);
        [PreserveSig] int get_textBeforeOffset(int offset, int boundary, out int start, out int end, [MarshalAs(UnmanagedType.BStr)] out string text);
        [PreserveSig] int get_textAfterOffset(int offset, int boundary, out int start, out int end, [MarshalAs(UnmanagedType.BStr)] out string text);
        [PreserveSig] int get_textAtOffset(int offset, int boundary, out int start, out int end, [MarshalAs(UnmanagedType.BStr)] out string text);
        [PreserveSig] int removeSelection(int index);
        [PreserveSig] int setCaretOffset(int offset);
        [PreserveSig] int setSelection(int index, int start, int end);
        [PreserveSig] int get_nCharacters(out int count);
    }
}
