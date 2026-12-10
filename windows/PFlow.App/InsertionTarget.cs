using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace PFlow.Windows;

/// Where a finished take goes. The real one is the field captured at the start of the take.
internal interface IInsertionTarget
{
    bool CanInsert { get; }
    string ApplicationName { get; }
    string ApplicationId { get; }
    Task<DeliveryResult> DeliverTake(string text, IntPtr clipboardOwner, bool keepClipboard, CaretSpacing spacing, Func<bool> triggerKeyDown, CancellationToken cancel, string? rtf = null);
    Task<string> Insert(string text, IntPtr clipboardOwner, bool keepClipboard, CancellationToken cancel, string? rtf = null);
    Task<string> InsertOverSelection(string text, OwnedWords own, IntPtr clipboardOwner, bool keepClipboard, CancellationToken cancel, string? rtf = null, SelectionWrite? write = null) =>
        Task.FromResult("The field changed. Your text is in History.");
}

internal sealed partial class InsertionTarget : IInsertionTarget
{
    internal ClipboardLease? PreparedClipboard;
    internal bool ClipboardPrepared;
    internal Func<string, IntPtr, bool, CancellationToken, Task<string>>? BlindFinish;
    internal bool CanType(string text) => !standIn && TypingSafe(Win32, text);
    readonly AutomationElement element;
    readonly int[] runtimeId;
    readonly string before;
    readonly int start, length;
    readonly bool readable;
    /// W029 FINAL: the field showed UI Automation only its label before the write (ReadBack.LabelOnly), so no read
    /// will show the words and the read-back waits the 0.1.28 wait (ReadBack.Limit).
    readonly bool hidden;
    readonly bool standIn;
    readonly InputWatch? standInWatch = LiveKeyField.TakeWatch;
    /// A Chromium host (Chrome, Edge, Electron apps) builds its accessibility
    /// tree only when asked; until then the focus is its placeholder pane, which
    /// says nothing about the field under the caret. Such a take is knocked for
    /// the tree and captured again during the take and once more at insert
    /// time. If the pane is all there is even then, the words go in the way a
    /// person's typing would, without a check, and the status says so (the
    /// 0.1.19 behaviour the owner's PC relies on). A built tree that shows a
    /// non-editable element is a refusal, never typing. What stays unseen
    /// behind a pane that never gives way: a password box takes the words as
    /// dots, a page with no box focused gets keystrokes, and line breaks go in
    /// as spaces (Enter could send or submit).
    readonly bool placeholder;
    readonly IntPtr foreground, control;
    readonly uint processId;
    /// A place pFlow never types into (NoTypePlaces, or an app above pFlow): the status the take ends with.
    readonly string? blocked;
    /// The end-of-take replace: pFlow's own live words, which the field's selection must still be (Validate).
    OwnedWords? own;
    /// W031: the field's text and its selection did not fit together even on a second read (FieldRead.Settle), so the
    /// selection here is cut to the text. Nothing goes over pFlow's own words on such a read.
    bool cut;
    /// An app UI Automation cannot read (WeakField): read and checked its own way, or pasted unchecked.
    readonly WeakField? weak;
    /// W11: the window is LibreOffice's, and its look for the field could not finish (AtTakeEnd looks once more).
    readonly bool office, unfinished;
    /// W3: the field held only an empty editor's placeholder when it was captured (EditorPlaceholder): it counts as
    /// empty, so pFlow's words must then be all of it, exactly once. Decided once, the first time it is needed (it may
    /// ask the page for its classes), from the text captured; an end-of-take capture carries the take's decision.
    EditorPlaceholder.Start? emptyEditor;
    bool emptyEditorRead;
    internal EditorPlaceholder.Start? EmptyEditor
    {
        get {
            if (!emptyEditorRead) { emptyEditor = readable && weak == null && blocked == null ? EmptyEditorAt(element, before) : null; emptyEditorRead = true; }
            return emptyEditor;
        }
    }
    FieldState State => new(foreground.ToInt64(), processId, string.Join(".", runtimeId), before, start, length);
    public const string SavedToHistory = "Saved to History. Open History to copy your dictation.";
    public const string Unreachable = "Couldn't reach that box. Your words are in History.";
    public const string Unchecked = "Typed into the app; it did not let pFlow check the result. Look at the field before copying from History.";
    /// Words pasted into an editable field pFlow cannot read (WeakField.Kinds.PasteOnly).
    public const string Pasted = "Pasted into the app; pFlow could not check it.";
    /// Said after Pasted when the app stopped answering: pFlow's words stay on the clipboard, so a late paste is still the words.
    public const string BusyNote = " The app was busy, so your words stay on the clipboard until it answers again; then your own clipboard comes back.";
    /// The one rule: these outcomes went into the app without a check. A done take, no card, no balloon.
    internal static Action<bool>? Landing { get; set; }
    internal static bool WentInUnchecked(string status) => status.StartsWith(Unchecked, StringComparison.Ordinal) || status.StartsWith(Pasted, StringComparison.Ordinal);
    /// Chromium's top-level window class (Chrome, Edge, Electron) and its legacy content window.
    static readonly string[] ChromiumHosts = ["Chrome_WidgetWin_1", "Chrome_RenderWidgetHostHWND"];
    public const string PlainOnly = "Inserted as plain text; bold headings could not be applied safely.";
    public bool CanInsert => true;
    /// Chromium's placeholder pane: worth capturing again shortly (see `placeholder`).
    internal bool Placeholder => placeholder;
    public string ApplicationName { get; }
    public string ApplicationId { get; }
    /// The preview's "Typing in …" note for this app.
    internal string TypingNote { get; }
    /// Control kind, window class and UI framework of the field, for the insertion log. No text.
    internal string Kind { get; }
    internal bool StandIn => standIn;
    /// Why the field cannot take text, for the log; null when it can.
    internal string? Refusal { get; }
    InsertionTarget(IntPtr front, uint pid, AutomationElement? focused)
    {
        element = focused!; runtimeId = []; before = ""; start = 0; length = 0; readable = false;
        foreground = front; processId = pid; control = WindowCheck.FocusedControl(front);
        string appName = ProcessName(pid);
        ApplicationName = appName; ApplicationId = appName;
        TypingNote = TypingNoteFor(pid, appName);
        Kind = focused != null ? Describe(focused) : "unreadable";
    }
    static string ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return "Unknown"; }
    }
    InsertionTarget(AutomationElement e, string text, int start, int length, bool readable, string? refusal, WeakField? weak = null, string? blocked = null, bool hidden = false,
        bool office = false, bool unfinished = false, bool standIn = false)
    {
        element = e; runtimeId = e.GetRuntimeId(); before = text; this.start = start; this.length = length; this.readable = readable; Refusal = refusal; this.weak = weak; this.blocked = blocked; this.hidden = hidden;
        this.office = office; this.unfinished = unfinished; this.standIn = standIn;
        foreground = Native.GetForegroundWindow(); Native.GetWindowThreadProcessId(foreground, out processId); control = LiveTextField.FocusedControl(foreground);
        placeholder = blocked == null && !readable && refusal != null && ChromiumFocused();
        if (placeholder) { Refusal = refusal + "; Chromium placeholder pane"; Knock(); }
        using var process = Process.GetProcessById((int)processId); ApplicationName = process.ProcessName; ApplicationId = process.ProcessName;
        TypingNote = TypingNoteFor(processId, ApplicationName); Kind = Describe(e) + (weak == null ? "" : " via " + weak.Kind);
    }
    /// The classic screen-reader knock on the focused Chromium window: WM_GETOBJECT
    /// with OBJID_CLIENT, which is what makes Chromium start building its tree.
    void Knock()
    {
        IntPtr control = LiveTextField.FocusedControl(foreground);
        if (control == IntPtr.Zero) return;
        var iid = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71");
        if (AccessibleObjectFromWindow(control, 0xFFFFFFFC, ref iid, out IntPtr accessible) == 0 && accessible != IntPtr.Zero) Marshal.Release(accessible);
    }
    [System.Runtime.InteropServices.DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr window, uint objectId, ref Guid iid, out IntPtr accessible);
    /// The same window and process as this capture: a later capture may stand in for it.
    internal bool SameWindow(InsertionTarget other) => other.foreground == foreground && other.processId == processId;
    /// W4b: a later look at the same spot: the same window, process and focused control (any control when
    /// this capture found none yet, focus still settling) and, when this capture could read the field, the
    /// same text and selection (the person has not typed or moved the caret since).
    internal bool SameSpot(InsertionTarget other) => SameWindow(other) && LiveStartRetry.SameElement(runtimeId, other.runtimeId)
        && (!readable || other.readable && other.before == before && other.start == start && other.length == length);
    /// The focused element's UI Automation runtime id at capture (W4b holds its looks to it).
    internal int[] RuntimeId => runtimeId;
    /// Whether the target app answers within `wait` (a window that is gone cannot read the clipboard any more: true).
    internal static bool Answers(IntPtr window, uint wait) => !Native.IsWindow(window) || WeakField.Responding(window, wait);
    /// The keyboard focus sits in a Chromium window whose tree is not built: the
    /// focused element is Chromium's placeholder pane, not a field and not a page.
    bool ChromiumFocused()
    {
        if (!ChromiumHosts.Contains(LiveTextField.ClassName(LiveTextField.FocusedControl(foreground)))) return false;
        try { return element.Current.FrameworkId == "Chrome" && element.Current.ControlType == ControlType.Pane; }
        catch (Exception error) when (error is ElementNotAvailableException or COMException) { return false; }
    }
    /// "ControlType/class/framework". Only known classes are named (PrivateLog.ClassLabel); a web page's
    /// class names are the site's own text, so for Chromium (browsers, Electron apps) none is recorded.
    static string Describe(AutomationElement e)
    {
        try {
            var c = e.Current; string framework = c.FrameworkId is "Win32" or "WPF" or "XAML" or "WinForm" or "Chrome" or "DirectUI" ? c.FrameworkId : "other";
            return c.ControlType.ProgrammaticName.Replace("ControlType.", "") + "/" + (framework == "Chrome" ? "-" : PrivateLog.ClassLabel(c.ClassName)) + "/" + framework;
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException) { return "unavailable"; }
    }
    /// Only the classic Win32 providers set a field's whole value in place
    /// reliably (an Edit control's WM_SETTEXT). Browsers, UWP and Electron
    /// fields take typed input instead, like a person typing.
    bool Win32 { get { try { return element.Current.FrameworkId == "Win32"; } catch (Exception error) when (error is ElementNotAvailableException or COMException) { return false; } } }
    /// The app as logs and reports name it (one rule: PrivateLog.AppLabel).
    internal string LogName => PrivateLog.AppLabel(ApplicationName);
    void Log(string line) => InsertionLog.Record("insert " + LogName + " " + Kind + " standIn=" + (standIn ? "yes" : "no") + ": " + line);
    internal static string TypingNoteFor(uint process, string program)
    {
        var version = VersionInfo(process);
        return LiveInlineText.TypingNote(version?.FileDescription, version?.ProductName, program);
    }
    /// The program file's version resource, read by path with limited query
    /// rights so it works for apps of another architecture; null if unreadable.
    static FileVersionInfo? VersionInfo(uint process)
    {
        try { return ProgramFile(process) is { } path ? FileVersionInfo.GetVersionInfo(path) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
    /// The program file's path, read with limited query rights (an app of another architecture too); null if unreadable.
    internal static string? ProgramFile(uint process)
    {
        IntPtr handle = OpenProcess(0x1000, false, process);
        if (handle == IntPtr.Zero) return null;
        try { var path = new System.Text.StringBuilder(1024); int size = path.Capacity; return QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString(0, size) : null; }
        finally { CloseHandle(handle); }
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint process);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder name, ref int size);
    /// The captured field for live typing, made before any pFlow window shows.
    /// Null when the field cannot take verified range writes: the take uses Preview.
    internal ILiveTextField? LiveField() => LiveField(out _);
    /// What the troubleshooting log says for a browser field.
    internal const string BrowserNote = "live typing: not available in this app (browser)";
    /// The field live words can be typed into: a Win32 edit or rich edit control (range writes), else a
    /// readable Chrome or Edge web field (typed characters); null with the reason otherwise.
    internal ILiveTextField? LiveField(out string why)
    {
        if (standIn) {
            why = "standIn=yes";
            if (!BlindLive.Offered(standIn, LiveKeyField.BlindEnabled)) return null;
            var blind = new LiveBlindKeyField(element, foreground, processId);
            if (!blind.CanWriteRanges()) return null;
            BlindFinish = (final, owner, keep, cancel) => DeliverStandInOverLive(final, blind, owner, keep, cancel);
            return blind;
        }
        if (!readable) {
            why = placeholder ? "Chromium placeholder pane (field not readable yet)"
                : Refusal == "selections=0" ? LiveStartRetry.CaretUnreadable + " (no selection)" : "field not readable: " + Refusal;
            return null;
        }
        if (LiveTextField.Create(element, foreground, processId, out why) is { } win32) return win32;
        string win32Why = why;
        // Chrome and Edge: live words as typed keys, replaced by the finished text at the end (LiveKeyField).
        // With LiveKeyField off, browsers get no live typing (0.1.27: the finished text goes in at the end).
        if (!LiveKeyField.Enabled) {
            bool browser;
            try { browser = element.Current.FrameworkId == "Chrome"; } catch (Exception error) when (error is ElementNotAvailableException or COMException) { browser = false; }
            why = browser ? BrowserNote : win32Why;
            return null;
        }
        try { if (LiveKeyField.Create(element, foreground, processId, ApplicationName, EmptyEditor, out why) is { } web) return web; }
        catch (Exception error) { why = LiveStartRetry.WentAway + " (web field check: " + error.GetType().Name + ")"; }
        why = win32Why + "; " + why;
        return null;
    }
    internal string DescribeLiveField() => LiveTextField.Describe(element, foreground);
    /// What the capture saw, for the diagnostic report: kinds, classes, patterns and yes/no only; never
    /// the field's text, its name or label, or a window title.
    internal DiagField[] Diagnose()
    {
        string patterns = "unreadable"; bool? password = null, focusable = null;
        try {
            patterns = string.Join(",", element.GetSupportedPatterns().Select(p => p.ProgrammaticName.Replace("PatternIdentifiers.Pattern", "")).Order(StringComparer.Ordinal));
            password = element.Current.IsPassword; focusable = element.Current.IsKeyboardFocusable;
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { }
        IntPtr control = LiveTextField.FocusedControl(foreground);
        return [new("app", LogName), new("appIntegrity", DiagnosticEnvironment.IntegrityName(LiveTextField.Integrity(processId))),
            new("pflowIntegrity", DiagnosticEnvironment.IntegrityName(LiveTextField.Integrity(0))), new("field", Kind), new("standIn", standIn ? "yes" : "no"),
            new("focusedControl", control == IntPtr.Zero ? "none" : PrivateLog.ClassLabel(LiveTextField.BaseClass(control))), new("patterns", patterns), new("password", password),
            new("keyboardFocusable", focusable), new("readable", readable), new("placeholder", placeholder), new("emptyEditor", emptyEditorRead ? emptyEditor != null : null), new("weakField", weak?.Describe() ?? "none"), new("refusal", Refusal),
            new("keyboardLayout", DiagnosticEnvironment.ForegroundLayout(foreground))];
    }
    static void CheckSecure(AutomationElement e)
    {
        for (AutomationElement? node = e; node != null; node = TreeWalker.ControlViewWalker.GetParent(node))
            if (node.Current.IsPassword) throw new InvalidOperationException("Dictation is off in password fields.");
    }
    public const string OwnWindow = "Click in the app where the words should go, then dictate. The cursor was in pFlow's own window.";
    /// pFlow's floating windows (the words card, the recording control, the live text card): never a
    /// target, because one that hides at take start would hand the take to whatever Windows activates
    /// next. Settings' own editable fields (templates, dictionary) are not listed and work as before.
    internal static readonly HashSet<IntPtr> RefusedWindows = [];
    internal static bool Refused(IntPtr window) => window != IntPtr.Zero && RefusedWindows.Contains(window);
    /// `foreground` stands in for the real foreground window in a test (a test process started by a
    /// scheduled task is never allowed to bring its own window to the front).
    public static InsertionTarget Capture(Func<IntPtr>? foreground = null)
    {
        IntPtr front = foreground != null ? foreground() : Native.GetForegroundWindow();
        if (Refused(front)) throw new InvalidOperationException(OwnWindow);
        Native.GetWindowThreadProcessId(front, out uint pid);
        // Reading FocusedElement at key-down wakes a cold Chrome tab's accessibility tree.
        AutomationElement? focused = SafeRead<AutomationElement?>(() => AutomationElement.FocusedElement, null);
        if (focused != null && SafeRead(() => focused.Current.ProcessId == Environment.ProcessId && Refused((IntPtr)focused.Current.NativeWindowHandle), false))
            throw new InvalidOperationException(OwnWindow);
        if (WindowCheck.IsPassword(front, focused))
            throw new InvalidOperationException("Dictation is off in password fields.");
        return new InsertionTarget(front, pid, focused);
    }

    static T SafeRead<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception error) when (error is not OperationCanceledException) { return fallback; }
    }

    static async Task<bool> WaitForKeysUp(Func<bool> triggerKeyDown, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        while (AnyKeyDown(triggerKeyDown)) {
            if (clock.ElapsedMilliseconds >= Delivery.KeyWaitLimitMs) return true;
            await Task.Delay(20, cancel);
        }
        return false;
    }

    static bool AnyKeyDown(Func<bool> triggerKeyDown) =>
        triggerKeyDown() || new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(k => Native.GetAsyncKeyState(k) < 0);

    DeliveryFacts ReadPasteFacts(bool keysStillHeld, bool clipboardUnavailable)
    {
        IntPtr front = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(front, out uint frontPid);
        IntPtr ctrl = SafeRead(() => WindowCheck.FocusedControl(front), IntPtr.Zero);
        AutomationElement? focused = SafeRead<AutomationElement?>(() => AutomationElement.FocusedElement, null);
        bool password = SafeRead(() => WindowCheck.IsPassword(front, focused), false);
        string? noType = SafeRead(() => NoTypePlaces.Refusal(
            WindowCheck.ClassName(front),
            WindowCheck.ClassName(ctrl),
            ProcessName(frontPid),
            SafeRead<string?>(() => focused?.Current.ClassName, null)), null);
        bool elevated = WindowCheck.TargetAboveUs(frontPid);
        bool composing = SafeRead(() => InputComposition.InProgress(ctrl) != null, false);
        bool menuOpen = SafeRead(() => WindowCheck.MenuOpen(front), false);
        bool? editable = ReadEditable(ctrl, focused);
        return new DeliveryFacts(
            KeyDownApp: processId,
            KeyDownWindow: foreground != IntPtr.Zero ? foreground.ToInt64() : null,
            FrontApp: frontPid,
            FrontWindow: front != IntPtr.Zero ? front.ToInt64() : null,
            Password: password,
            TerminalOrRemoteReason: noType,
            Elevated: elevated,
            AccessibilityOff: false,
            KeysStillHeld: keysStillHeld,
            ClipboardUnavailable: clipboardUnavailable,
            Composing: composing,
            FieldEditable: editable,
            MenuOpen: menuOpen);
    }

    static bool? ReadEditable(IntPtr ctrl, AutomationElement? focused)
    {
        if (ctrl != IntPtr.Zero) {
            if (!SafeRead(() => IsWindowEnabled(ctrl), true)) return false;
            string baseClass = SafeRead(() => WindowCheck.BaseClass(ctrl), "");
            bool editClass = baseClass.Equals("Edit", StringComparison.OrdinalIgnoreCase)
                || baseClass.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
            if (editClass && (SafeRead(() => Native.GetWindowLongPtr(ctrl, -16).ToInt64(), 0L) & 0x0800L) != 0)
                return false;
        }
        if (focused != null) {
            if (SafeRead(() => !focused.Current.IsEnabled, false)) return false;
            bool readOnlyText = SafeRead(() => focused.TryGetCurrentPattern(TextPattern.Pattern, out var tp)
                && ((TextPattern)tp).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true, false);
            if (readOnlyText) return false;
            bool readOnlyValue = SafeRead(() => focused.TryGetCurrentPattern(ValuePattern.Pattern, out var vp)
                && ((ValuePattern)vp).Current.IsReadOnly, false);
            if (readOnlyValue) return false;
        }
        return null;
    }

    (FieldState? State, EditorPlaceholder.Start? EmptyEditor) ReadCaretForSpacing()
    {
        var deadline = new CallDeadline(Delivery.CaretReadLimitMs).Start();
        try {
            IntPtr front = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(front, out uint frontPid);
            var focused = AutomationElement.FocusedElement;
            if (focused == null || deadline.Over) return (null, null);
            if (!focused.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || deadline.Over) return (null, null);
            var tp = (TextPattern)pattern;
            var selections = tp.GetSelection();
            if (selections.Length != 1 || deadline.Over) return (null, null);
            var document = tp.DocumentRange;
            string text = DocumentText(focused, document);
            if (deadline.Over) return (null, null);
            var prefix = document.Clone();
            prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.Start);
            int caretStart = DocumentText(focused, prefix).Length;
            int caretLength = selections[0].GetText(-1).Length;
            if (deadline.Over || caretStart < 0 || caretLength < 0 || caretStart + caretLength > text.Length) return (null, null);
            var emptyEditor = EmptyEditorAt(focused, text);
            return (new FieldState(front.ToInt64(), frontPid, "", text, caretStart, caretLength), emptyEditor);
        } catch (Exception error) when (error is not OperationCanceledException) {
            return (null, null);
        }
    }

    IntPtr PasteTargetWindow()
    {
        IntPtr front = Native.GetForegroundWindow();
        IntPtr ctrl = SafeRead(() => WindowCheck.FocusedControl(front), IntPtr.Zero);
        return ctrl != IntPtr.Zero ? ctrl : front != IntPtr.Zero ? front : foreground;
    }

    async Task WaitAfterPaste(IntPtr app, Action<bool> setBusy)
    {
        await Task.Delay(300);
        bool busy = !Answers(app, ClipboardReturn.AnswerMs);
        setBusy(busy);
        if (!busy) await Task.Delay(500);
    }

    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);

    public static InsertionTarget CaptureLegacy(Func<IntPtr>? foreground = null)
    {
        IntPtr front = foreground != null ? foreground() : Native.GetForegroundWindow();
        if (Refused(front)) throw new InvalidOperationException(OwnWindow);
        var e = AutomationElement.FocusedElement ?? throw new InvalidOperationException("Place the cursor in a text field first.");
        if (e.Current.ProcessId == Environment.ProcessId && Refused((IntPtr)e.Current.NativeWindowHandle)) throw new InvalidOperationException(OwnWindow);
        CheckSecure(e);
        if (Blocked(front, e) is string block) return new(e, "", 0, 0, false, block, null, block);
        if (StandInField.Is(e, front)) return new(e, "", 0, 0, false, null, standIn: true);
        bool focusable = e.Current.IsEnabled && e.Current.IsKeyboardFocusable;
        if (focusable && e.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) {
            var tp = (TextPattern)pattern; var selections = tp.GetSelection();
            if (selections.Length != 1) return new(e, "", 0, 0, false, "selections=" + selections.Length);
            var document = tp.DocumentRange;
            if (document.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is true) return new(e, "", 0, 0, false, "read-only");
            string text = DocumentText(e, document);
            var prefix = document.Clone(); prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.Start);
            var selected = selections[0].GetText(-1);
            // W031: `document` was asked an attribute, and Chromium can cut such a range short (below). A selection
            // that does not fit in the text read from it is never cut to fit: the field is read once more from ranges
            // nothing was asked of (one rule: FieldRead.Settle). A read that fits stays exactly as it was.
            var first = new FieldRead(text, DocumentText(e, prefix).Length, selected.Length);
            var (read, again, short_) = FieldRead.Settle(first, () => {
                try {
                    var whole = tp.DocumentRange; string all = DocumentText(e, whole);
                    var head = tp.DocumentRange; head.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.Start);
                    return new FieldRead(all, DocumentText(e, head).Length, selected.Length);
                } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or ArgumentException) { return null; }
            });
            if (again || short_) InsertionLog.Record("capture: the field read " + first.Text.Length + " chars with its selection at " + first.Before + "+" + first.Selected
                + (again ? "; read again: " + read.Text.Length + " chars, selection at " + read.Start + "+" + read.Length : "; the second read did not fit either, selection cut to " + read.Start + "+" + read.Length));
            // Read on a fresh range: Chromium shrinks a range it was asked an attribute of to its first character in
            // VS Code's editor, so `document` may now read one letter of the label (W029 FINAL, measured on the VM).
            bool hidden = ShowsLabelOnly(e, () => tp.DocumentRange.GetText(-1));
            return new(e, read.Text, read.Start, read.Length, true, null, hidden: hidden) { cut = short_ };
        }
        string refusal = focusable ? "no text pattern" : "disabled or not keyboard-focusable";
        // An app UI Automation cannot read (LibreOffice, Notepad++): its own accessibility or messages, else a
        // checked paste. Never in a Chromium window (browsers, Electron apps), which keep their own path.
        var weak = WeakField.Find(front, e, ChromiumWindow(front), out string why, out bool office, out bool unfinished);
        if (weak is { Protected: true }) throw new InvalidOperationException("Dictation is off in password fields.");
        if (weak != null) {
            var state = weak.State();
            return new(e, state?.Text ?? "", state?.Start ?? 0, state?.Length ?? 0, state != null, null, weak);
        }
        if (why != WeakFieldRule.InChromium) refusal += "; " + why;
        // Unsupported fields still permit dictation, but can never receive input or clipboard data.
        return new(e, "", 0, 0, false, refusal, office: office, unfinished: unfinished);
    }
    /// W11: LibreOffice's first contact. When this capture's look could not finish in a LibreOffice window, one more look
    /// when the take ends, before delivery: at the same window, process and focused control (LibreOfficeField.LooksAgain)
    /// its answer is the take's target, and delivery checks it as it checks every target (Validate). Otherwise this
    /// capture stays (History and the card). Program.Finish asks, and the live checks' take, which mirrors it.
    internal InsertionTarget AtTakeEnd()
    {
        // The spot is checked before any read, and any error in the look keeps this start (LibreOfficeField.AtTakeEnd).
        var chosen = LibreOfficeField.AtTakeEnd(office, unfinished, Spot, this, SpotNow, () => Capture(), t => t.Spot, line => InsertionLog.Record("take end: LibreOffice " + line));
        if (!ReferenceEquals(chosen, this)) InsertionLog.Record("take end: LibreOffice looked again: " + (chosen.CanInsert ? "field " + chosen.Kind : "not insertable: " + chosen.Refusal));
        return chosen;
    }
    LibreOfficeField.Spot Spot => new(foreground.ToInt64(), processId, control.ToInt64());
    /// The spot now, read as the constructor reads it, from cheap calls only.
    static LibreOfficeField.Spot SpotNow()
    {
        IntPtr front = Native.GetForegroundWindow(); Native.GetWindowThreadProcessId(front, out uint process);
        return new(front.ToInt64(), process, LiveTextField.FocusedControl(front).ToInt64());
    }
    /// A terminal, a remote or virtual machine window (one list: NoTypePlaces), or an app running above pFlow
    /// (Windows drops pFlow's keys into it without a word): the status the take ends with, or null.
    static string? Blocked(IntPtr front, AutomationElement e)
    {
        Native.GetWindowThreadProcessId(front, out uint process);
        string program = "", elementClass = "";
        try { using var p = Process.GetProcessById((int)process); program = p.ProcessName; } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
        try { elementClass = e.Current.ClassName; } catch (Exception error) when (error is ElementNotAvailableException or COMException) { }
        return NoTypePlaces.Refusal(LiveTextField.ClassName(front), LiveTextField.ClassName(LiveTextField.FocusedControl(front)), program, elementClass)
            ?? (LiveTextField.TargetAboveUs(process) ? NoTypePlaces.Elevated : null);
    }
    /// The window or its focused control is Chromium's (Chrome, Edge, Electron apps).
    static bool ChromiumWindow(IntPtr window) =>
        ChromiumHosts.Contains(LiveTextField.ClassName(window)) || ChromiumHosts.Contains(LiveTextField.ClassName(LiveTextField.FocusedControl(window)));
    /// W3: whether a field that reads `text` holds only an empty editor's placeholder (EditorPlaceholder.AtStart): only in
    /// web content (UI Automation framework "Chrome": Chrome, Edge, Electron apps); the placeholder text Chromium reports
    /// as HelpText; the editor's own empty mark in a web class attribute (Chromium's ClassName), looked for only when it
    /// matters, on the field and a few of its first descendants (the Mac's bound: 12 elements, 3 levels, 4 children each).
    /// A class is never logged: it is the page's own text.
    static EditorPlaceholder.Start? EmptyEditorAt(AutomationElement e, string text)
    {
        try {
            var current = e.Current; bool web = current.FrameworkId == "Chrome";
            return EditorPlaceholder.AtStart(text, web ? current.HelpText : null, () => MarkedEmpty(e), web);
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { return null; }
    }
    static bool MarkedEmpty(AutomationElement field)
    {
        var queue = new Queue<(AutomationElement Element, int Depth)>(); queue.Enqueue((field, 0)); int seen = 0;
        var walker = TreeWalker.RawViewWalker;
        try {
            while (queue.Count > 0 && seen < 12) {
                var (element, depth) = queue.Dequeue(); seen++;
                if (EditorPlaceholder.MarksEmpty(element.Current.ClassName)) return true;
                if (depth >= 3) continue;
                var child = walker.GetFirstChild(element);
                for (int i = 0; child != null && i < 4; i++, child = walker.GetNextSibling(child)) queue.Enqueue((child, depth + 1));
            }
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { }
        return false;
    }
    /// A field that reports only its label as its text (ReadBack.LabelOnly: an
    /// empty Chromium field, VS Code's editor) has no text. Every other field
    /// reads as it is.
    internal static string DocumentText(AutomationElement e, TextPatternRange range)
    {
        string text = range.GetText(-1);
        return text.Length > 0 && ShowsLabelOnly(e, () => text) ? "" : text;
    }
    /// The text is read only for a field whose value is empty (a full read is not free in a long document).
    static bool ShowsLabelOnly(AutomationElement e, Func<string> text)
    {
        try {
            if (!e.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)) return false;
            string value = ((ValuePattern)pattern).Current.Value;
            return value.Length == 0 && ReadBack.LabelOnly(text(), e.Current.Name, value);
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { return false; }
    }
    void Validate()
    {
        if (standIn && (standInWatch?.ActedSoFar() ?? true)) throw new InvalidOperationException("The field changed. Your text is in History.");
        ValidateFocus();
        var now = Capture();
        if (!now.CanInsert) throw new InvalidOperationException("This field is no longer editable. Your text is in History.");
        if (standIn != now.standIn) throw new InvalidOperationException("The field changed. Your text is in History.");
        FieldState.RequireUnchanged(State, now.State);
        // The end-of-take replace: the selection is still exactly pFlow's own words, read back now (as pFlow saw the
        // field while it typed, when it began as an empty editor's placeholder).
        if (own != null && now.cut) { Log("replace refused: " + FieldRead.CutReason); throw new InvalidOperationException("The field changed. Your text is in History."); }
        if (own?.Mismatch(now.before, now.start, now.length, EmptyEditor) is string mismatch) { Log("replace refused: " + mismatch); throw new InvalidOperationException("The field changed. Your text is in History."); }
    }
    /// The checks last before a key goes out (after the slow reads in Validate), with nothing between them and
    /// SendInput: no input method in the way, the same window in front, the same process and focused control, no
    /// shortcut key held, and over pFlow's own selected words, no key or click of the person's since the selection.
    /// Typed keys (`keys`) go through the input method, so any composing language or open input method refuses them
    /// (LiveKeyField.Composing, as in 0.1.27). A paste does not: only a composition in progress, or an input method
    /// list or input panel on screen, refuses it (InputComposition); the keyboard language alone never does.
    /// Test hook: runs as Ready begins, after the last read of the field (the worst moment for a person's click).
    internal static Action? BeforeReady { get; set; }
    void Ready(bool keys)
    {
        BeforeReady?.Invoke();
        if (keys && LiveKeyField.Composing(foreground, control)) throw new InvalidOperationException(InputMethodOn);
        if (!keys && InputComposition.InProgress(control) is string composing) { Log("refused: " + composing); throw new InvalidOperationException(StillComposing); }
        if (Native.GetForegroundWindow() != foreground) throw new InvalidOperationException("Focus changed. Your text is in History.");
        Native.GetWindowThreadProcessId(foreground, out var current);
        if (current != processId || LiveTextField.FocusedControl(foreground) != control) throw new InvalidOperationException("Focus changed. Your text is in History.");
        RequireNoShortcutKeys();
        if (own != null && own.Interrupted()) { Log("replace refused: the person pressed a key or a mouse button after pFlow selected its words"); throw new InvalidOperationException("The field changed. Your text is in History."); }
        if (standIn && (standInWatch?.ActedSoFar() ?? true)) throw new InvalidOperationException("The field changed. Your text is in History.");
    }
    public const string StillComposing = "You were still writing with an input method, so pFlow did not paste. Your text is in History.";
    public const string InputMethodOn = "An input method was on, so pFlow did not type. Your text is in History.";
    void ValidateFocus()
    {
        if (Native.GetForegroundWindow() != foreground) throw new InvalidOperationException("Focus changed. Your text is in History.");
        Native.GetWindowThreadProcessId(foreground, out var current);
        var focused = AutomationElement.FocusedElement;
        if (current != processId || focused == null || !focused.GetRuntimeId().SequenceEqual(runtimeId)) throw new InvalidOperationException("Focus changed. Your text is in History.");
        CheckSecure(focused);
    }
    FieldState ValidatePaste()
    {
        ValidateFocus();
        var now = Capture();
        if (!now.CanInsert) throw new InvalidOperationException("This field is no longer editable. Your text is in History.");
        if (own != null) { Validate(); return now.State; }
        FieldState.RequirePaste(State, now.State);
        return now.State;
    }
    public async Task<string> Insert(string text, IntPtr clipboardOwner, bool keepClipboard, CancellationToken cancel, string? rtf = null)
    {
        cancel.ThrowIfCancellationRequested();
        try {
            if (blocked != null) { Log("refused: " + blocked); return blocked; }
            if (standIn) return await DeliverStandIn(text, clipboardOwner, keepClipboard, cancel, rtf);
            if (placeholder) return await InsertBehindPlaceholder(text, clipboardOwner, keepClipboard, cancel, rtf);
            if (weak != null) return await DeliverWeak(weak, text, clipboardOwner, keepClipboard, cancel, rtf);
            if (!readable) { Log("saved to History: " + Refusal); return SavedToHistory; }
            return await Deliver(text, clipboardOwner, keepClipboard, cancel, rtf);
        } catch (Exception error) when (error is not OperationCanceledException) { Log("refused: " + error.Message); throw; }
    }
    /// The tree had the whole take to arrive, and gets a little longer now: a
    /// readable field takes the checked path (and a password field is refused);
    /// a built tree with nothing editable under the caret is a refusal; a pane
    /// that never gives way is typed into without a check.
    async Task<string> InsertBehindPlaceholder(string text, IntPtr clipboardOwner, bool keepClipboard, CancellationToken cancel, string? rtf)
    {
        var again = Capture();
        for (int look = 0; look < 3 && again.placeholder && SameWindow(again); look++) {
            await Task.Delay(250); cancel.ThrowIfCancellationRequested();
            again = Capture();
        }
        if (!SameWindow(again)) throw new InvalidOperationException("Focus changed. Your text is in History.");
        if (again.standIn) {
            again.ClipboardPrepared = ClipboardPrepared; again.PreparedClipboard = PreparedClipboard; PreparedClipboard = null;
            return await again.DeliverStandIn(text, clipboardOwner, keepClipboard, cancel, rtf);
        }
        if (again.readable) { Log("placeholder: field readable at insert time: " + again.Kind); return await again.Deliver(text, clipboardOwner, keepClipboard, cancel, rtf); }
        if (!again.placeholder) { Log("placeholder: tree built, nothing editable at insert time: " + again.Refusal); return SavedToHistory; }
        Log("placeholder pane at insert time: " + Refusal + "; typed without a check");
        return await TypeUnchecked(text, clipboardOwner, keepClipboard, cancel, rtf);
    }
    /// The same app, window and focused Chromium control as when the take began; the field itself cannot be read.
    void ValidateHost()
    {
        if (Native.GetForegroundWindow() != foreground) throw new InvalidOperationException("Focus changed. Your text is in History.");
        Native.GetWindowThreadProcessId(foreground, out var current);
        if (current != processId || !ChromiumHosts.Contains(LiveTextField.ClassName(LiveTextField.FocusedControl(foreground)))) throw new InvalidOperationException("Focus changed. Your text is in History.");
    }
    /// Keystrokes into the field pFlow cannot read back: Chromium's pane,
    /// knocked and captured again, still hid the field under the caret. The
    /// words go in the way a person's typing would, on one line: a box pFlow
    /// cannot see may be a chat box that sends on Enter or a form box that
    /// submits on Enter or Shift+Enter, so line breaks become spaces here. The
    /// clipboard is not used, so a busy page can never paste something else
    /// late. The result is not checked, and the status says so; History keeps
    /// the text with its line breaks.
    async Task<string> TypeUnchecked(string text, IntPtr clipboardOwner, bool keepClipboard, CancellationToken cancel, string? rtf)
    {
        ValidateHost(); cancel.ThrowIfCancellationRequested();
        RequireNoShortcutKeys();
        string line = OneLine(text); bool flattened = text.IndexOfAny(['\n', '\r']) >= 0;
        Log("path=unchecked typing " + InsertionLog.Length(line) + (flattened ? " line breaks as spaces" : ""));
        Native.Send(Native.UnicodeText(line));
        await Task.Delay(100);
        string status = Unchecked;
        if (flattened) status += " Line breaks arrived as spaces.";
        if (rtf != null) status += " Template styles arrived as plain text.";
        if (keepClipboard) {
            // "Copy dictation to clipboard": the words, once, after they went in.
            try { ClipboardLease.KeepCopy(clipboardOwner, text); }
            catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { Log("copy to clipboard failed: " + error.Message); status += " It could not be copied to the clipboard."; }
        }
        return status;
    }
    /// Shift, Ctrl, Alt or Windows still held would turn the words into shortcuts.
    static void RequireNoShortcutKeys()
    {
        if (new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(x => Native.GetAsyncKeyState(x) < 0)) throw new InvalidOperationException("Release the shortcut keys first. Your text is in History.");
    }
    /// The one paste: checks before and after the clipboard is set, Ctrl+V, the result's own check, then the
    /// person's clipboard back (one rule: ClipboardReturn): kept words when they asked for them; when `keepOurs`
    /// says the app may still read the clipboard, back once the app answers again (`answers`), never dropped.
    /// W11 test seam: called at each clipboard step of a paste ("put", "checked", "pasted", "restore", "restored"), with the
    /// sequence number the clipboard had when pFlow's words went on (after "restored": when the person's copy went back).
    /// The live checks log there who changed and who held the clipboard. Never set by the app.
    internal static Action<string, uint>? ClipboardStep { get; set; }
    async Task<string> Paste(ClipboardLease lease, string text, string? rtf, bool keepClipboard, string log, Func<Task<string>> confirm, Func<bool> keepOurs, Func<bool> answers, CancellationToken cancel, Func<Payload>? refresh = null, Func<string, Task<string>>? typeFallback = null, Action? dispatched = null)
    {
        using var clipboardLifetime = lease;
        if (refresh == null) Validate(); cancel.ThrowIfCancellationRequested();
        try {
            Log(log);
            // Build once before the clipboard wait, then validate again without another write.
            if (refresh != null) { var prepared = refresh(); text = prepared.Text; rtf = prepared.Rtf; }
            try { lease.Put(text, rtf); }
            catch (InvalidOperationException) when (!keepClipboard && lease.InstalledSequence == 0 && typeFallback != null) {
                Log("clipboard changed; typing instead"); Validate();
                return await typeFallback(text);
            }
            ClipboardStep?.Invoke("put", lease.InstalledSequence);
            if (refresh != null) {
                var latest = refresh();
                if (latest.Text != text || latest.Rtf != rtf) throw new InvalidOperationException("The field changed. Your text is in History.");
            } else Validate();
            cancel.ThrowIfCancellationRequested();
            ClipboardStep?.Invoke("checked", lease.InstalledSequence);
            Ready(keys: false);
            lease.DispatchPaste(dispatched); if (selectionWrite != null) selectionWrite.Written = true; Landing?.Invoke(false);
            ClipboardStep?.Invoke("pasted", lease.InstalledSequence);
            // Do not retry an uncertain paste. Restoration does not shorten when cancellation arrives.
            return await confirm();
        } finally {
            ClipboardStep?.Invoke("restore", lease.InstalledSequence);
            switch (ClipboardReturn.After(keepClipboard, keepOurs())) {
                case ClipboardReturn.Plan.KeepWords: lease.Keep(); break;
                case ClipboardReturn.Plan.WhenAppAnswers:
                    lease.Defer(answers);
                    Log("the app did not answer: pFlow's words stay on the clipboard until it answers again (at most " + ClipboardReturn.LimitMs / 1000 + " s), then the person's clipboard comes back");
                    break;
                default:
                    bool restored = lease.Restore();
                    for (int i = 0; !restored && i < 10; i++) { await Task.Delay(50); restored = lease.Restore(); }
                    ClipboardStep?.Invoke("restored", lease.InstalledSequence);
                    if (!restored) throw new InvalidOperationException("Clipboard restore was blocked. Keep pFlow open and check your clipboard.");
                    break;
            }
        }
    }
    /// An app UI Automation cannot read: always pasted (typed keys would meet the app's autocorrect), then
    /// checked in what the app shows where it can be read; otherwise the status says it was not checked.
    async Task<string> DeliverWeak(WeakField field, string text, IntPtr clipboardOwner, bool keepClipboard, CancellationToken cancel, string? rtf)
    {
        Validate();
        string expected;
        if (readable) {
            if (start > before.Length || start + length > before.Length) throw new InvalidOperationException("The text selection could not be checked. Your text is in History.");
            var payload = Prepare(State, text, rtf); text = payload.Text; rtf = payload.Rtf; expected = payload.Expected;
        } else expected = text;
        string? shownBefore = field.Shown();
        var lease = Lease(clipboardOwner, keepClipboard);
        bool busy = false;
        string path = "path=" + field.Kind + " paste keep=" + keepClipboard + " rich=" + (rtf != null) + " field " + InsertionLog.Length(before) + " -> expected " + InsertionLog.Length(expected) + (shownBefore == null ? " unreadable" : "");
        return await Paste(lease, text, rtf, keepClipboard, path, async () => {
            if (shownBefore != null) {
                var clock = Stopwatch.StartNew(); string? now = null;
                // Each look is bounded (WeakField's deadline); so is the whole wait.
                while (clock.ElapsedMilliseconds < ReadBack.PasteMs) {
                    await Task.Delay(50); now = field.Shown();
                    if (now != null && ShownText.Landed(shownBefore, now, expected)) { Landing?.Invoke(true); Log("confirmed in what the app shows after " + clock.ElapsedMilliseconds + " ms"); return "Inserted"; }
                }
                Log("not confirmed after " + clock.ElapsedMilliseconds + " ms: app shows " + InsertionLog.Length(now ?? "") + ", before " + InsertionLog.Length(shownBefore));
                return now != null && shownBefore.Length > 0 && ShownText.Plain(now) == ShownText.Plain(shownBefore) ? NothingLanded : Unconfirmed;
            }
            // Nothing to read: give the app time to take the paste before the clipboard goes back. An app that
            // stops answering keeps pFlow's words on the clipboard until it answers again (ClipboardReturn), so a
            // late paste is still the words and the person's clipboard still comes back.
            await Task.Delay(300);
            busy = !field.Responding(ReadBack.AnswerMs);
            if (!busy) await Task.Delay(500);
            Log("pasted, not checked" + (busy ? "; the app did not answer" : ""));
            return busy ? Pasted + BusyNote : Pasted;
        }, () => busy, () => !field.Exists || field.Responding(ClipboardReturn.AskWaitMs), cancel);
    }
    internal static bool ApplyPlainValue(AutomationElement field, ValuePattern value, string expected, int caret, Action validateFocus)
    {
        if (caret < 0 || caret > expected.Length) throw new ArgumentOutOfRangeException(nameof(caret));
        value.SetValue(expected);
        if (!TextProcessing.SameText(ReadText(field), expected)) { InsertionLog.Record("value: field does not read back as set"); return false; }
        // W9: from here the words are in the field; a failure placing the caret (focus moved, the app busy) is
        // never the take's outcome, so no card offers words the field already holds.
        try { return PlaceCaret(field, expected, caret, validateFocus); }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or TimeoutException or ArgumentException) {
            InsertionLog.Record("value: caret not placed: " + InsertionLog.Reason(error)); return false;
        }
    }
    static bool PlaceCaret(AutomationElement field, string expected, int caret, Action validateFocus)
    {
        var pattern = (TextPattern)field.GetCurrentPattern(TextPattern.Pattern);
        var originalSelection = pattern.GetSelection();
        if (originalSelection.Length != 1) { InsertionLog.Record("value: selections=" + originalSelection.Length); return false; }
        var document = pattern.DocumentRange;
        System.Windows.Automation.Text.TextPatternRange? position = null;
        string prefix = expected[..caret];
        if (prefix.Length == 0) {
            position = document.Clone();
            position.MoveEndpointByRange(TextPatternRangeEndpoint.End, position, TextPatternRangeEndpoint.Start);
        } else {
            // Text providers can normalize line endings and use different character units.
            // Locate the actual prefix instead of counting UTF-16 units as UIA characters.
            string lines = prefix.Replace("\r\n", "\n").Replace('\r', '\n');
            foreach (string candidate in new[] { prefix, lines, lines.Replace("\n", "\r\n"), lines.Replace('\n', '\r') }.Distinct()) {
                var found = document.FindText(candidate, false, false);
                if (found == null || found.CompareEndpoints(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.Start) != 0 || !TextProcessing.SameText(found.GetText(-1), prefix)) continue;
                position = found;
                position.MoveEndpointByRange(TextPatternRangeEndpoint.Start, position, TextPatternRangeEndpoint.End);
                break;
            }
        }
        if (position == null) { InsertionLog.Record("value: caret position not found"); return false; }
        validateFocus();
        if (!TextProcessing.SameText(ReadText(field), expected)) { InsertionLog.Record("value: field changed while placing the caret"); return false; }
        var currentSelection = pattern.GetSelection();
        if (currentSelection.Length != 1
            || currentSelection[0].CompareEndpoints(TextPatternRangeEndpoint.Start, originalSelection[0], TextPatternRangeEndpoint.Start) != 0
            || currentSelection[0].CompareEndpoints(TextPatternRangeEndpoint.End, originalSelection[0], TextPatternRangeEndpoint.End) != 0) { InsertionLog.Record("value: selection moved while placing the caret"); return false; }
        position.Select();
        var selection = pattern.GetSelection();
        bool placed = selection.Length == 1 && selection[0].CompareEndpoints(TextPatternRangeEndpoint.Start, position, TextPatternRangeEndpoint.Start) == 0
            && selection[0].CompareEndpoints(TextPatternRangeEndpoint.End, position, TextPatternRangeEndpoint.End) == 0
            && TextProcessing.SameText(ReadText(field), expected);
        if (!placed) InsertionLog.Record("value: caret did not land after the text");
        return placed;
    }
    public const string Unconfirmed = "Insertion could not be confirmed; check the field before copying from History.";
    /// The write went out and the field still reads exactly as before: nothing landed, so the take is not quiet.
    public const string NothingLanded = "The app did not take the text. Your words are in History.";
    /// A failed check means one of two things: the field changed in a way pFlow could not match
    /// (the words are most likely there, late or restyled) or it did not change at all. A field
    /// that was empty before, or reads back empty now, cannot be told apart from one that reads
    /// back late, so only a non-empty field that still holds its old text counts as nothing landed.
    internal static string Unmatched(string before, string read) => ReadBack.Decide(before, read, () => true) == ReadBack.Outcome.NothingLanded ? NothingLanded : Unconfirmed;
    /// One rule: keystrokes are safe for a Win32 control, or for text with no line break anywhere else.
    string Read() => ReadText(element);
    static string ReadText(AutomationElement field) => TryReadText(field) ?? "";
    /// The field's text now, or null when it cannot be read this time (no text pattern, the app busy, the
    /// element rebuilt): after a write went out, a read that fails is a look that saw nothing (W9), never
    /// the take's outcome (0.1.28 let a COM error there become the status, and the Copy card showed).
    static string? TryReadText(AutomationElement field)
    {
        try { return field.TryGetCurrentPattern(TextPattern.Pattern, out var p) ? DocumentText(field, ((TextPattern)p).DocumentRange) : null; }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or TimeoutException) { return null; }
    }
    /// Success only once the field shows the finished text (the one read-back rule, ReadBack: a look every
    /// 50 ms for up to `limitMs`). A field that reads exactly as before in an app that still answers took
    /// nothing; one whose app stopped answering may still take it: a paste then keeps pFlow's words on the
    /// clipboard (`Busy`), so a late paste is still the words, and no card offers them again.
    async Task<(string Status, bool Busy)> Confirm(string expected, int limitMs, bool pasted, string? beforeText = null)
    {
        var check = await ReadBack.Wait(() => TryReadText(element), beforeText ?? before, expected, limitMs, () => WeakField.Responding(control != IntPtr.Zero ? control : foreground, ReadBack.AnswerMs),
            emptyEditor: EmptyEditor != null, hidden: hidden);
        switch (check.Outcome) {
            case ReadBack.Outcome.Landed:
                Landing?.Invoke(true);
                Log("confirmed (" + check.How + ") after " + check.Ms + " ms"); return ("Inserted", false);
            case ReadBack.Outcome.Busy:
                Log("not shown after " + check.Ms + " ms and the app did not answer" + (pasted ? "; pFlow's words stay on the clipboard" : "; the keys may still arrive"));
                return (pasted ? Pasted + BusyNote : Unconfirmed, pasted);
            default:
                bool nothing = check.Outcome == ReadBack.Outcome.NothingLanded;
                Log("not confirmed after " + check.Ms + " ms: field reads " + InsertionLog.Length(check.Read) + ", expected " + InsertionLog.Length(expected) + (nothing ? "; it reads exactly as before" : "")
                    + (hidden ? "; it showed only its label before the write" : ""));
                return (nothing ? NothingLanded : Unconfirmed, false);
        }
    }
    internal static Action? UnicodeStep { get; set; }
    async Task<string> TypeUnicode(string text, string expected, CancellationToken cancel)
    {
        Log("path=type field " + InsertionLog.Length(before) + " -> expected " + InsertionLog.Length(expected) + (own != null ? " over pFlow's words" : ""));
        var inputs = Native.UnicodeText(text);
        Validate(); cancel.ThrowIfCancellationRequested();
        RequireNoShortcutKeys();
        // Over pFlow's own selected words, the fast checks come last, as for every live key batch.
        if (own != null) Ready(keys: true);
        // One SendInput batch cannot interleave another input event. Never retry a partially delivered batch.
        UnicodeStep?.Invoke();
        Native.Send(inputs);
        if (selectionWrite != null) selectionWrite.Written = true;
        // The app takes the typed characters at its own pace: longer text gets longer to arrive.
        return (await Confirm(expected, ReadBack.TypedMs(text.Length), pasted: false)).Status;
    }
}
