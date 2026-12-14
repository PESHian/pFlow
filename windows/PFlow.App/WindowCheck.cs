using System.Text;
using System.Windows.Automation;
using Accessibility;

namespace PFlow.Windows;

internal static class WindowCheck
{
    const int OBJID_CLIENT = unchecked((int)0xFFFFFFFC), WM_NULL = 0;
    const uint SMTO_BLOCK = 0x1, SMTO_ABORTIFHUNG = 0x2, SMTO_ERRORONEXIT = 0x20, DefaultWaitMs = 500;
    const long ES_PASSWORD = 0x0020;
    static readonly Guid IAccessibleId = new("618736E0-3C3D-11CF-810C-00AA00389B71");
    static readonly Guid IAccessibleTextId = new("24FD2FFB-3AAD-4a08-8335-A3AD89C0FB4B");

    internal static IntPtr FocusedControl(IntPtr window)
    {
        uint thread = Native.GetWindowThreadProcessId(window, out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : IntPtr.Zero;
    }

    internal static bool MenuOpen(IntPtr window)
    {
        uint thread = Native.GetWindowThreadProcessId(window, out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) && WindowRules.HasOpenMenu(info.Flags, info.MenuOwner.ToInt64());
    }

    internal static string ClassName(IntPtr control)
    {
        if (control == IntPtr.Zero) return "";
        var name = new StringBuilder(256);
        return Native.GetClassName(control, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    internal static string BaseClass(IntPtr control)
    {
        if (control == IntPtr.Zero) return "";
        var name = new StringBuilder(256);
        string kind = RealGetWindowClass(control, name, (uint)name.Capacity) > 0 ? name.ToString() : "";
        return WindowRules.NormalizeBaseClass(kind);
    }

    internal static bool TargetAboveUs(uint process) => WindowRules.IsElevated(Integrity(0), Integrity(process));

    internal static int? Integrity(uint process)
    {
        IntPtr handle = process == 0 ? GetCurrentProcess() : OpenProcess(0x1000, false, process);
        if (handle == IntPtr.Zero) return null;
        try {
            if (!OpenProcessToken(handle, 0x0008, out var token)) return null;
            try {
                GetTokenInformation(token, 25, IntPtr.Zero, 0, out int size);
                if (size <= 0) return null;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try {
                    if (!GetTokenInformation(token, 25, buffer, size, out _)) return null;
                    IntPtr sid = Marshal.ReadIntPtr(buffer);
                    int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                    return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                } finally { Marshal.FreeHGlobal(buffer); }
            } finally { CloseHandle(token); }
        } finally { if (process != 0) CloseHandle(handle); }
    }

    internal static bool Responding(IntPtr window, uint wait = DefaultWaitMs) =>
        window != IntPtr.Zero && SendMessageTimeout(window, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, wait, out _) != IntPtr.Zero;

    internal static bool IsPassword(IntPtr window, AutomationElement? focused, int budget = CallDeadline.Default)
    {
        if (focused != null && IsUiaPassword(focused)) return true;
        IntPtr control = FocusedControl(window);
        if (control == IntPtr.Zero) return false;
        if (IsStylePassword(control)) return true;
        return IsMsaaPassword(window, control, budget);
    }

    internal static bool IsStylePassword(IntPtr control) =>
        control != IntPtr.Zero && (Native.GetWindowLongPtr(control, -16).ToInt64() & ES_PASSWORD) != 0;

    internal static bool IsUiaPassword(AutomationElement focused)
    {
        try {
            for (AutomationElement? node = focused; node != null; node = TreeWalker.ControlViewWalker.GetParent(node))
                if (node.Current.IsPassword) return true;
        } catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { }
        return false;
    }

    internal static bool IsMsaaPassword(IntPtr window, IntPtr control, int budget = CallDeadline.Default)
    {
        Native.GetWindowThreadProcessId(window, out uint process);
        bool office = LibreOfficeField.Applies(Path.GetFileName(InsertionTarget.ProgramFile(process)));
        var deadline = new CallDeadline(budget).Start();
        if (!Responding(control, deadline)) return false;
        try {
            var iid = IAccessibleId;
            if (AccessibleObjectFromWindow(control, OBJID_CLIENT, ref iid, out object top) != 0 || top is not IAccessible root) return false;
            IAccessible? acc = root;
            int child = 0;
            bool stopped = false;
            for (int depth = 0; acc != null && depth < 12; depth++) {
                if (deadline.Over) { stopped = true; break; }
                object? next;
                try { next = acc.accFocus; } catch (COMException) { next = null; }
                if (next is IAccessible deeper && !ReferenceEquals(deeper, acc)) { acc = deeper; continue; }
                if (next is int id && id != 0) child = id;
                break;
            }
            if (!stopped && acc != null && child == 0 && (StateOf(acc) & WeakFieldRule.StateFocused) == 0) {
                if (office) {
                    var (pass, foundRole) = PassApart(control, deadline);
                    stopped = pass.Stopped;
                    acc = null;
                    if (pass.Field is { } found) {
                        try {
                            acc = Follow(root, found.Path, deadline);
                            if (acc != null && (RoleOf(acc) != foundRole || !(pass.ByCaret ? CaretOf(acc) is >= 0 : (StateOf(acc) & WeakFieldRule.StateFocused) != 0))) acc = null;
                        } catch (Exception error) when (error is COMException or InvalidCastException) { acc = null; }
                    }
                } else if (AccessibleWalk.FocusedBelow(acc, Children, a => (StateOf(a) & WeakFieldRule.StateFocused) != 0, deadline, out stopped) is { } below) {
                    acc = below;
                }
            }
            if (acc != null && !stopped && !deadline.Over) {
                int state = acc.get_accState(child) is int s ? s : 0;
                return WindowRules.IsMsaaProtected(state);
            }
        } catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException) { }
        return false;
    }

    sealed record Node(IAccessible Object, int[] Path);

    static (LibreOfficeField.Pass<Node> Pass, int Role) PassApart(IntPtr control, CallDeadline deadline)
    {
        (LibreOfficeField.Pass<Node> Pass, int Role)? result = null;
        var thread = new Thread(() => {
            try {
                var iid = IAccessibleId;
                if (AccessibleObjectFromWindow(control, OBJID_CLIENT, ref iid, out object top) != 0 || top is not IAccessible window) return;
                var pass = LibreOfficeField.Find(new Node(window, []),
                    n => Children(n.Object)?.Select((child, i) => new Node(child, [.. n.Path, i])).ToList(),
                    n => RoleOf(n.Object), n => StateOf(n.Object), n => CaretOf(n.Object), deadline,
                    gone: error => error is COMException or InvalidCastException);
                int role = -1;
                if (pass.Field is { } found) try { role = RoleOf(found.Object); } catch (Exception error) when (error is COMException or InvalidCastException) { }
                result = (pass, role);
            } catch { }
        }) { IsBackground = true, Name = "pFlow MSAA pass" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        if (!thread.Join((int)Math.Min(int.MaxValue, deadline.Remaining + 100L))) return (new(null, false, true, 0, WeakFieldRule.TooSlow), 0);
        return result ?? (new(null, false, false, 0, "unreadable"), 0);
    }

    static IAccessible? Follow(IAccessible root, int[] path, CallDeadline deadline)
    {
        var current = root;
        foreach (int i in path) {
            if (deadline.Over || Children(current) is not { } kids || i >= kids.Count) return null;
            current = kids[i];
        }
        return current;
    }

    static int StateOf(IAccessible a) => a.get_accState(0) is int s ? s : 0;
    static int RoleOf(IAccessible a) => a.get_accRole(0) is int r ? r : 0;

    static int? CaretOf(IAccessible a) =>
        TextOf(a) is { } t && t.get_caretOffset(out int caret) == 0 ? caret : null;

    static IReadOnlyList<IAccessible>? Children(IAccessible parent)
    {
        int count = parent.accChildCount;
        if (count <= 0 || count > 500) return null;
        var children = new object[count];
        if (AccessibleChildren(parent, 0, count, children, out int got) != 0) return null;
        return children.Take(got).OfType<IAccessible>().ToList();
    }

    static IAccessibleText? TextOf(object accessible)
    {
        if (accessible is not IServiceProviderCom provider) return null;
        Guid service = IAccessibleId, interfaceId = IAccessibleTextId;
        if (provider.QueryService(ref service, ref interfaceId, out IntPtr pointer) != 0 || pointer == IntPtr.Zero) return null;
        try { return Marshal.GetObjectForIUnknown(pointer) as IAccessibleText; } finally { Marshal.Release(pointer); }
    }

    static bool Responding(IntPtr control, CallDeadline deadline) =>
        control != IntPtr.Zero && !deadline.Over && SendMessageTimeout(control, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_BLOCK, deadline.Remaining, out _) != IntPtr.Zero;

    [StructLayout(LayoutKind.Sequential)] struct GuiThreadInfo { public int Size; public uint Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public Native.WindowBounds CaretBounds; }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RealGetWindowClass(IntPtr window, StringBuilder name, uint size);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr buffer, int length, out int needed);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr window, int objectId, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object accessible);
    [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible container, int start, int count, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Struct, SizeParamIndex = 2)] object[] children, out int obtained);

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProviderCom { [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr result); }

    [ComImport, Guid("24FD2FFB-3AAD-4a08-8335-A3AD89C0FB4B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAccessibleText
    {
        [PreserveSig] int addSelection(int start, int end);
        [PreserveSig] int get_attributes(int offset, out int start, out int end, [MarshalAs(UnmanagedType.BStr)] out string attributes);
        [PreserveSig] int get_caretOffset(out int offset);
    }
}
