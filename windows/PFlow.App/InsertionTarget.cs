using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace PFlow.Windows;

internal interface IInsertionTarget
{
    bool CanInsert { get; }
    string ApplicationName { get; }
    string ApplicationId { get; }
    Task<DeliveryResult> DeliverTake(string text, IntPtr clipboardOwner, bool keepClipboard, CaretSpacing spacing, Func<bool> triggerKeyDown, CancellationToken cancel, string? rtf = null, Func<CancellationToken, Task<LiveReleaseClear>>? liveClear = null);
}

internal sealed partial class InsertionTarget : IInsertionTarget
{
    internal ClipboardLease? PreparedClipboard;
    internal bool ClipboardPrepared;
    readonly IntPtr foreground;
    readonly uint processId;

    public const string OwnWindow = "Click in the app where the words should go, then dictate. The cursor was in pFlow's own window.";
    internal static readonly HashSet<IntPtr> RefusedWindows = [];
    internal static bool Refused(IntPtr window) => window != IntPtr.Zero && RefusedWindows.Contains(window);
    internal static Action<bool>? Landing { get; set; }
    internal static Action<string, uint>? ClipboardStep { get; set; }

    public bool CanInsert => true;
    public string ApplicationName { get; }
    public string ApplicationId { get; }
    internal IntPtr Foreground => foreground;
    internal uint ProcessId => processId;
    internal string TypingNote { get; }
    internal string Kind { get; }
    internal string LogName => PrivateLog.AppLabel(ApplicationName);

    internal (bool StartChecksPassed, bool ImeComposing) CheckLiveCursorStart()
    {
        IntPtr ctrl = SafeRead(() => WindowCheck.FocusedControl(foreground), IntPtr.Zero);
        bool elevated = SafeRead(() => WindowCheck.TargetAboveUs(processId), false);
        bool imeComposing = SafeRead(() => InputComposition.InProgress(ctrl, includeTextEdit: false) != null, false);
        return (!Remote && !elevated, imeComposing);
    }

    InsertionTarget(IntPtr front, uint pid, AutomationElement? focused)
    {
        foreground = front;
        processId = pid;
        string appName = ProcessName(pid);
        ApplicationName = appName;
        ApplicationId = appName;
        TypingNote = TypingNoteFor(pid, appName);
        string window = SafeRead(() => WindowCheck.ClassName(front), "");
        string control = SafeRead(() => WindowCheck.ClassName(WindowCheck.FocusedControl(front)), "");
        string? element = SafeRead(() => focused?.Current.ClassName, null);
        StartedAt = TerminalPaste.Identify(window, control, appName, element);
        Remote = NoTypePlaces.Refusal(window, control, appName, element) == NoTypePlaces.Remote;
        Kind = focused != null ? Describe(focused) : "unreadable";
    }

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

    internal DiagField[] Diagnose()
    {
        IntPtr control = SafeRead(() => WindowCheck.FocusedControl(foreground), IntPtr.Zero);
        return [
            new("app", LogName),
            new("appIntegrity", DiagnosticEnvironment.IntegrityName(WindowCheck.Integrity(processId))),
            new("pflowIntegrity", DiagnosticEnvironment.IntegrityName(WindowCheck.Integrity(0))),
            new("field", Kind),
            new("focusedControl", control == IntPtr.Zero ? "none" : PrivateLog.ClassLabel(WindowCheck.BaseClass(control))),
            new("keyboardLayout", DiagnosticEnvironment.ForegroundLayout(foreground))
        ];
    }

    internal static bool Answers(IntPtr window, uint wait) => !Native.IsWindow(window) || WindowCheck.Responding(window, wait);

    internal static string? ProgramFile(uint process)
    {
        IntPtr handle = OpenProcess(0x1000, false, process);
        if (handle == IntPtr.Zero) return null;
        try {
            var path = new StringBuilder(1024);
            int size = path.Capacity;
            return QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString(0, size) : null;
        } finally { CloseHandle(handle); }
    }

    internal static string TypingNoteFor(uint process, string program)
    {
        FileVersionInfo? info = null;
        try { if (ProgramFile(process) is { } path) info = FileVersionInfo.GetVersionInfo(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        string name = FirstNonEmpty(info?.FileDescription, info?.ProductName, program);
        return string.IsNullOrWhiteSpace(name) ? "Listening" : "Listening for " + name;
    }

    static string FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values) if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "";
    }

    static string ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return "Unknown"; }
    }

    static string Describe(AutomationElement e)
    {
        try {
            var c = e.Current;
            string framework = c.FrameworkId is "Win32" or "WPF" or "XAML" or "WinForm" or "Chrome" or "DirectUI" ? c.FrameworkId : "other";
            return c.ControlType.ProgrammaticName.Replace("ControlType.", "") + "/" + (framework == "Chrome" ? "-" : PrivateLog.ClassLabel(c.ClassName)) + "/" + framework;
        } catch (Exception error) when (error is ElementNotAvailableException or COMException) { return "unavailable"; }
    }

    void Log(string line) => InsertionLog.Record("insert " + LogName + " " + Kind + ": " + line);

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

    static readonly PasteProbes LiveProbes = new(
        GetForegroundWindow: Native.GetForegroundWindow,
        GetWindowProcessId: window => { Native.GetWindowThreadProcessId(window, out uint pid); return pid; },
        FocusedControl: WindowCheck.FocusedControl,
        FocusedElement: () => AutomationElement.FocusedElement,
        IsUiaPassword: focused => focused is AutomationElement element && WindowCheck.IsUiaPassword(element),
        IsStylePassword: WindowCheck.IsStylePassword,
        IsMsaaPassword: (front, ctrl) => ctrl != IntPtr.Zero && WindowCheck.IsMsaaPassword(front, ctrl),
        ClassName: WindowCheck.ClassName,
        ProcessName: ProcessName,
        FocusedClassName: focused => focused is AutomationElement element ? element.Current.ClassName : null,
        TargetAboveUs: WindowCheck.TargetAboveUs,
        IsComposing: ctrl => InputComposition.InProgress(ctrl) != null,
        MenuOpen: WindowCheck.MenuOpen,
        ReadEditable: (ctrl, focused) => ReadEditable(ctrl, focused as AutomationElement),
        IsEditor: field => field is AutomationElement e && e.Current.ControlType == ControlType.Edit,
        IsNonTextEditComposing: ctrl => InputComposition.InProgress(ctrl, includeTextEdit: false) != null);

    PasteProbes Probes => LiveProbes;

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

    Task<Snapshot?> ReadSnapshot() => Task.Run(() => {
        var (field, placeholder) = ReadCaretForSpacing(snapshot: true);
        return SnapshotOf(field, placeholder);
    });

    (FieldState? State, EditorPlaceholder.Start? EmptyEditor) ReadCaretForSpacing(bool snapshot = false)
    {
        var deadline = new CallDeadline(Delivery.CaretReadLimitMs).Start();
        try {
            IntPtr front = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(front, out uint frontPid);
            var focused = AutomationElement.FocusedElement;
            if (focused == null || deadline.Over) return (null, null);
            if (snapshot && (PasswordSeen || front != foreground || frontPid != processId || WindowCheck.IsPassword(front, focused))) return (null, null);
            if (!focused.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || deadline.Over) return (null, null);
            var tp = (TextPattern)pattern;
            var selections = tp.GetSelection();
            if (selections.Length != 1 || deadline.Over) return (null, null);
            var document = tp.DocumentRange;
            string text;
            int caretStart, caretLength;
            string id = snapshot || ClearedDraft != null ? SafeRead(() => string.Join(".", focused.GetRuntimeId()), "") : "";
            if (snapshot) {
                var caret = selections[0];
                bool selected = caret.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End) != 0;
                if (SnapshotText(selected, document.GetText) is not { } sample || deadline.Over) return (null, null);
                text = sample;
                caretLength = 0;
                caretStart = caret.CompareEndpoints(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.End) == 0
                    ? text.Length : -caret.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -SnapshotLimit);
            } else {
                text = DocumentText(focused, document);
                if (deadline.Over) return (null, null);
                var prefix = document.Clone();
                prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.Start);
                caretStart = DocumentText(focused, prefix).Length;
                caretLength = selections[0].GetText(-1).Length;
            }
            if (deadline.Over || caretStart < 0 || caretLength < 0 || caretStart + caretLength > text.Length) return (null, null);
            var emptyEditor = EmptyEditorAt(focused, text);
            if (snapshot && text == "\uFFFC" && focused.TryGetCurrentPattern(ValuePattern.Pattern, out var value)
                && ((ValuePattern)value).Current.Value.Length == 0) emptyEditor = new(text);
            return (new FieldState(front.ToInt64(), frontPid, id, text, caretStart, caretLength), emptyEditor);
        } catch (Exception error) when (error is not OperationCanceledException) {
            return (null, null);
        }
    }

    static EditorPlaceholder.Start? EmptyEditorAt(AutomationElement e, string text)
    {
        try {
            var current = e.Current;
            bool web = current.FrameworkId == "Chrome";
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

    static string DocumentText(AutomationElement e, TextPatternRange range)
    {
        string text = range.GetText(-1);
        return text.Length > 0 && ShowsLabelOnly(e, () => text) ? "" : text;
    }

    static bool ShowsLabelOnly(AutomationElement e, Func<string> text)
    {
        try {
            if (!e.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)) return false;
            string value = ((ValuePattern)pattern).Current.Value;
            return value.Length == 0 && EditorPlaceholder.LabelOnly(text(), e.Current.Name, value);
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { return false; }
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
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
}
