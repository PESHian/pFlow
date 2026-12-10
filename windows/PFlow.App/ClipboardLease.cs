using System.Text;
using Items = System.Collections.Generic.List<(uint Format, System.IntPtr Handle)>;

namespace PFlow.Windows;

// Every read/change/restore is under the Windows clipboard lock. Sequence comparison is atomic with restoration.
// Who holds the person's copy, and when it goes back, is PFlow.Core's ClipboardHold (fix round 2: one rule, checked on Linux).
internal sealed class ClipboardLease : ClipboardHold<Items>
{
    /// The returns still to make (a busy app's paste, a blocked restore); RestorePending asks them every 200 ms.
    internal static readonly Returns Pending = new();
    /// Quit, the uninstaller and an update wait only while a return is still to make (never for a moot one).
    internal static bool Waiting => Pending.Any(Native.GetClipboardSequenceNumber());
    readonly IntPtr owner;
    bool inherited;
    public ClipboardLease(IntPtr owner, bool preserve) : this(owner, preserve, Pending, false) { }
    ClipboardLease(IntPtr owner, bool preserve, Returns returns, bool skipRead) : base(returns, preserve, Native.GetClipboardSequenceNumber())
    {
        this.owner = owner;
        // Fix round 1: this take took over the copy of a return still waiting (ClipboardHold): nothing to save.
        if (Copy != null) { inherited = true; return; }
        if (skipRead) return;
        Items original = []; Copy = original;
        if (!preserve) return;
        Open();
        try {
            var listed = new List<uint>(); long total = 0;
            for (uint format = 0; (format = Native.EnumClipboardFormats(format)) != 0;) listed.Add(format);
            // A format Windows makes again from a saved one (a picture's CF_BITMAP) is never asked for (ClipboardFormats).
            foreach (uint format in ClipboardFormats.ToSave(listed)) {
                IntPtr value = ReadData(format), clone;
                if (value == IntPtr.Zero) {
                    int error = Marshal.GetLastWin32Error(); var name = new StringBuilder(256); Native.GetClipboardFormatName(format, name, name.Capacity);
                    throw new InvalidOperationException("The clipboard could not be saved. Your text is in History.") { Data = { ["ClipboardFormat"] = format, ["FormatName"] = (name.Length > 0 ? name.ToString() : format == 13 ? "CF_UNICODETEXT" : "standard-" + format), ["Win32Error"] = error } };
                }
                if (format == 2) clone = Native.CopyImage(value, 0, 0, 0, 0x2000);
                else if (format == 14) clone = Native.CopyEnhMetaFile(value, null);
                else {
                    if (format is 3 or 9 or 0x80 or 0x82 or 0x83 or 0x8E) throw new InvalidOperationException("This clipboard format cannot be restored safely. Your text is in History.");
                    long length = (long)Native.GlobalSize(value).ToUInt64(); total += length;
                    if (length <= 0 || total > 512L * 1024 * 1024) throw new InvalidOperationException("The clipboard is too large to save safely. Your text is in History.");
                    var bytes = new byte[length]; var pointer = Native.GlobalLock(value);
                    if (pointer == IntPtr.Zero) throw new InvalidOperationException("The clipboard is busy. Your text is in History.");
                    try { Marshal.Copy(pointer, bytes, 0, bytes.Length); } finally { Native.GlobalUnlock(value); }
                    clone = Allocate(bytes);
                }
                if (clone == IntPtr.Zero) throw new InvalidOperationException("The clipboard could not be saved. Your text is in History.");
                original.Add((format, clone));
            }
            SourceSequence = Native.GetClipboardSequenceNumber();
        } catch { Dispose(); throw; }
        finally { Native.CloseClipboard(); }
    }
    internal static Func<uint, IntPtr> ReadData { get; set; } = Native.GetClipboardData;
    internal uint CopySequence => Installed ? InstalledSequence : SourceSequence;
    /// Accept the target process copy transition only under the lock. Every later write/restore still
    /// requires this exact sequence; a second clipboard change makes the lease moot.
    uint externalProcess; IntPtr externalWindow;
    internal void BeginExternalCopy(uint process, IntPtr window) { externalProcess = process; externalWindow = window; BeginExternalCopy(Environment.TickCount64); }
    bool ObserveCopy(uint before) {
        Native.GetWindowThreadProcessId(GetClipboardOwner(), out uint pid);
        return ObserveExternalCopy(before, Native.GetClipboardSequenceNumber(), pid == externalProcess);
    }
    internal void FinishExternalCopy(bool sent = true) => ResolveCopy(sent, ReadBack.AnswerMs);
    bool ResolveCopy(bool sent, uint answerMs = ClipboardReturn.AskWaitMs) => FinishExternalCopy(Environment.TickCount64, sent,
        () => InsertionTarget.Answers(externalWindow, answerMs), () => {
            if (!Native.OpenClipboard(owner)) return false;
            try {
                Native.GetWindowThreadProcessId(GetClipboardOwner(), out uint pid);
                return InspectExternalCopy(Native.GetClipboardSequenceNumber(), pid == externalProcess);
            } finally { Native.CloseClipboard(); }
        });
    protected override bool ResolveExternalCopy() => ResolveCopy(true);
    internal string? AcceptExternalCopy(uint before)
    {
        Open();
        try {
            if (!ObserveCopy(before)) return null;
            IntPtr handle = Native.GetClipboardData(13);
            ulong bytes = Native.GlobalSize(handle).ToUInt64();
            if (handle == IntPtr.Zero || bytes < 2 || bytes > 2 * (BlindLive.Cap + 64)) return null;
            var pointer = Native.GlobalLock(handle);
            if (pointer == IntPtr.Zero) return null;
            try {
                string value = Marshal.PtrToStringUni(pointer, (int)(bytes / 2));
                int end = value.IndexOf('\0');
                return end >= 0 && end <= BlindLive.Cap ? value[..end] : null;
            } finally { Native.GlobalUnlock(handle); }
        } finally { Native.CloseClipboard(); }
    }
    internal static ClipboardCapture<ClipboardLease>? BeginCapture(bool keep)
    {
        if (keep || Pending.Any(Native.GetClipboardSequenceNumber())) return null;
        return new(() => {
            var clock = Stopwatch.StartNew();
            Native.GetWindowThreadProcessId(GetClipboardOwner(), out uint pid);
            try {
                var saved = new ClipboardLease(IntPtr.Zero, true, new Returns(), false);
                return (saved, saved.SourceSequence);
            } catch (Exception error) {
                string program = "unknown";
                try { program = PrivateLog.AppLabel(Process.GetProcessById((int)pid).ProcessName); } catch { }
                InsertionLog.Record($"clipboard save failed format={error.Data["ClipboardFormat"]} name={error.Data["FormatName"]} win32={error.Data["Win32Error"]} ms={clock.ElapsedMilliseconds} owner={program}");
                throw;
            }
        });
    }
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    internal static async Task<ClipboardLease?> Ready(IntPtr owner, bool keep, bool typeable, ClipboardCapture<ClipboardLease>? capture, CancellationToken cancel)
    {
        var lease = new ClipboardLease(owner, !keep, Pending, true);
        if (keep || lease.fromPending) return lease;
        int limit = typeable ? 300 : 3500;
        var clock = Stopwatch.StartNew();
        for (int attempt = 0; attempt < 2; attempt++) {
            using var pending = attempt == 0 ? capture ?? BeginCapture(false) : BeginCapture(false);
            var saved = pending == null ? null : await pending.Take(Math.Max(0, limit - (int)clock.ElapsedMilliseconds), Native.GetClipboardSequenceNumber, cancel);
            if (saved != null) {
                var copy = saved.Copy!; uint sequence = saved.SourceSequence; saved.Copy = null; saved.Dispose();
                if (lease.Adopt(copy, sequence, Native.GetClipboardSequenceNumber())) return lease;
            }
            else if (pending?.Changed != true) break;
            if (clock.ElapsedMilliseconds >= limit) break;
        }
        lease.Dispose(); return null;
    }
    bool fromPending => inherited;
    /// Clipboard history, sync tools and remote-desktop helpers open the clipboard for a moment after every
    /// change: a busy clipboard gets up to half a second before the take gives up.
    void Open()
    {
        for (int attempt = 0; !Native.OpenClipboard(owner); attempt++) {
            if (attempt >= 20) throw new InvalidOperationException("The clipboard is busy. Your text is in History.");
            Thread.Sleep(25);
        }
    }
    static IntPtr Allocate(byte[] bytes)
    {
        var handle = Native.GlobalAlloc(2, (UIntPtr)bytes.Length);
        if (handle == IntPtr.Zero) throw new OutOfMemoryException();
        var pointer = Native.GlobalLock(handle);
        if (pointer == IntPtr.Zero) { Native.GlobalFree(handle); throw new OutOfMemoryException(); }
        try { Marshal.Copy(bytes, 0, pointer, bytes.Length); } finally { Native.GlobalUnlock(handle); }
        return handle;
    }
    public void Put(string text, string? rtf = null)
    {
        var incoming = new List<(uint Format, IntPtr Handle)>();
        try {
            // The privacy marking first: if Windows refuses any of it, no text goes on (Restore puts the person's back).
            foreach (var (name, data) in Private) incoming.Add((Native.RegisterClipboardFormat(name), Allocate(data)));
            incoming.Add((13, Allocate(Encoding.Unicode.GetBytes(text + "\0"))));
            // Materialize Windows' synthesized text formats now, so reads/CloseClipboard cannot advance our ownership sequence.
            incoming.Add((1, Allocate(CodePageText(text, 0))));
            incoming.Add((7, Allocate(CodePageText(text, 1))));
            incoming.Add((16, Allocate(BitConverter.GetBytes(Native.GetSystemDefaultLCID()))));
            if (rtf != null) incoming.Add((Native.RegisterClipboardFormat("Rich Text Format"), Allocate(Encoding.ASCII.GetBytes(rtf + "\0"))));
            Open();
            bool wrote = false;
            try {
                if (Preserve && Native.GetClipboardSequenceNumber() != (Installed ? InstalledSequence : SourceSequence)) throw new InvalidOperationException("The clipboard changed. Your text is in History.");
                if (!Native.EmptyClipboard()) throw new InvalidOperationException("Windows blocked the clipboard.");
                Installed = true; wrote = true;
                for (int i = 0; i < incoming.Count; i++) {
                    var item = incoming[i];
                    if (SetData(item.Format, item.Handle) == IntPtr.Zero) throw new InvalidOperationException("Windows blocked the clipboard. Your text is in History.");
                    incoming[i] = (item.Format, IntPtr.Zero);
                }
            } finally { if (wrote) InstalledSequence = Native.GetClipboardSequenceNumber(); Native.CloseClipboard(); }
        } finally { foreach (var item in incoming) Free(item.Format, item.Handle); }
    }
    /// SetClipboardData; the native checks make one format fail.
    internal static Func<uint, IntPtr, IntPtr> SetData { get; set; } = Native.SetClipboardData;
    /// Every pFlow write (the words it pastes, the card's Copy, "Copy dictation to clipboard") is private:
    /// Windows' clipboard history (Win+V) and cloud clipboard leave it out. The person's own clipboard,
    /// put back by Restore, goes back exactly as it was, without these. Windows refuses an empty clipboard
    /// item, so the first (whose presence is what counts: "any data") carries a DWORD 0 like the others.
    internal static readonly (string Name, byte[] Data)[] Private = [
        ("ExcludeClipboardContentFromMonitorProcessing", BitConverter.GetBytes(0)),
        ("CanIncludeInClipboardHistory", BitConverter.GetBytes(0)),
        ("CanUploadToCloudClipboard", BitConverter.GetBytes(0)),
    ];
    static byte[] CodePageText(string text, uint codePage)
    {
        int count = Native.WideCharToMultiByte(codePage, 0, text, -1, null, 0, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0) throw new InvalidOperationException("Windows could not prepare the text clipboard.");
        var bytes = new byte[count];
        if (Native.WideCharToMultiByte(codePage, 0, text, -1, bytes, count, IntPtr.Zero, IntPtr.Zero) != count) throw new InvalidOperationException("Windows could not prepare the text clipboard.");
        return bytes;
    }
    /// ClipboardHold.Restore's clipboard work: under the lock, the saved items go back only while the clipboard is
    /// still pFlow's words (`ours`); null when a newer copy is there.
    protected override bool? PutBack(Items copy, uint ours, out uint clipboard)
    {
        clipboard = ours;
        if (!Native.OpenClipboard(owner)) return false;
        try {
            if (Native.GetClipboardSequenceNumber() != ours) return null;
            var copies = new List<(uint Format, IntPtr Handle)>();
            try { foreach (var item in copy) copies.Add((item.Format, Clone(item.Format, item.Handle))); }
            catch { foreach (var item in copies) Free(item.Format, item.Handle); return false; }
            if (!Native.EmptyClipboard()) { foreach (var item in copies) Free(item.Format, item.Handle); return false; }
            bool success = true;
            foreach (var item in copies) {
                if (Native.SetClipboardData(item.Format, item.Handle) == IntPtr.Zero) { Free(item.Format, item.Handle); success = false; }
            }
            clipboard = Native.GetClipboardSequenceNumber();
            return success;
        } finally { Native.CloseClipboard(); }
    }
    protected override void Free(Items copy) { foreach (var item in copy) Free(item.Format, item.Handle); copy.Clear(); }
    /// Fix round 1 (ClipboardReturn.Plan.WhenAppAnswers): the target app may still read the clipboard, so pFlow's
    /// words stay; this lease waits in Pending (Dispose puts it there) until its moment (DeferredRestore.Due: the
    /// app answered again for a second, or 30 s passed), then Restore gives the person's clipboard back, unless a
    /// newer copy took pFlow's words' place (the sequence check), which is never overwritten.
    public void Defer(Func<bool> appAnswers) => Defer(appAnswers, Environment.TickCount64);
    /// "Copy dictation to clipboard" after the text already went in another way:
    /// the copy stays, and nothing is restored over it.
    internal static void KeepCopy(IntPtr owner, string text)
    {
        using var lease = new ClipboardLease(owner, false);
        lease.Put(text); lease.Keep();
    }
    internal void KeepUnpadded(string text)
    {
        if (Installed && Native.GetClipboardSequenceNumber() == InstalledSequence) {
            try { Put(text); } catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { }
        }
        Keep();
    }
    /// Ctrl+V, right after the caller's last checks: nothing here waits. The clipboard is not opened (another
    /// program holding it, such as clipboard history right after Put, would make this wait after the focus
    /// checks); the sequence number, readable without the lock, says the clipboard still holds pFlow's words.
    public void DispatchPaste(Action? dispatched = null)
    {
        if (!Installed || Native.GetClipboardSequenceNumber() != InstalledSequence)
            throw new InvalidOperationException("The clipboard changed before insertion. Your text is in History.");
        dispatched?.Invoke();
        SendKeys([Native.Key(0x11), Native.Key(0x56), Native.Key(0x56, true), Native.Key(0x11, true)]);
    }
    /// SendInput; the native checks record the keys instead (their private desktop must not send Ctrl+V anywhere).
    internal static Action<Native.Input[]> SendKeys { get; set; } = inputs => Native.Send(inputs);
    static IntPtr Clone(uint format, IntPtr handle)
    {
        IntPtr result;
        if (format == 2) result = Native.CopyImage(handle, 0, 0, 0, 0x2000);
        else if (format == 14) result = Native.CopyEnhMetaFile(handle, null);
        else {
            int length = checked((int)Native.GlobalSize(handle).ToUInt64()); var bytes = new byte[length];
            var pointer = Native.GlobalLock(handle);
            if (pointer == IntPtr.Zero) throw new IOException("The saved clipboard could not be read.");
            try { Marshal.Copy(pointer, bytes, 0, length); } finally { Native.GlobalUnlock(handle); }
            result = Allocate(bytes);
        }
        return result != IntPtr.Zero ? result : throw new OutOfMemoryException();
    }
    static void Free(uint format, IntPtr handle)
    {
        if (handle == IntPtr.Zero) return;
        if (format == 2) Native.DeleteObject(handle);
        else if (format == 14) Native.DeleteEnhMetaFile(handle);
        else Native.GlobalFree(handle);
    }
    internal static void RestorePending() => Pending.Tick(Environment.TickCount64, Native.GetClipboardSequenceNumber());
}
