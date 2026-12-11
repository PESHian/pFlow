using System.Text;
using Items = System.Collections.Generic.List<(uint Format, System.IntPtr Handle)>;

namespace PFlow.Windows;

// Every read/change/restore is under the Windows clipboard lock. Sequence + owner comparison is atomic with restoration.
// Who holds the person's copy, and when it goes back, is PFlow.Core's ClipboardHold (one rule, checked on Linux).
internal sealed class ClipboardLease : ClipboardHold<Items>
{
    /// The returns still to make (a lazy offer awaiting read, a busy app's paste, or a blocked restore).
    internal static readonly Returns Pending = new();
    /// Quit, the uninstaller and an update wait only while a return is still to make (never for a moot one).
    internal static bool Waiting => Pending.Any(Native.GetClipboardSequenceNumber());
    internal static readonly uint SessionFormat = Native.RegisterClipboardFormat("pFlowClipboardSession");

    readonly IntPtr owner;
    IntPtr activeOwner;
    long offerId;
    bool inherited;

    public ClipboardLease(IntPtr owner, bool preserve) : this(owner, preserve, Pending, false) { }
    ClipboardLease(IntPtr owner, bool preserve, Returns returns, bool skipRead) : base(returns, preserve, Native.GetClipboardSequenceNumber())
    {
        this.owner = owner;
        activeOwner = owner;
        // This take took over the copy of a return still waiting (ClipboardHold): nothing to save.
        if (Copy != null) { inherited = true; return; }
        if (skipRead) return;
        Items original = []; Copy = original;
        if (!preserve) return;
        Open(owner);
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

    internal static ClipboardCapture<ClipboardLease>? BeginCapture(bool keep)
    {
        if (keep || Pending.Any(Native.GetClipboardSequenceNumber())) return null;
        return new(() => {
            var clock = Stopwatch.StartNew();
            Native.GetWindowThreadProcessId(Native.GetClipboardOwner(), out uint pid);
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
    /// Never runs on ClipboardOfferHost's thread (which must stay free to serve WM_RENDERFORMAT).
    static void Open(IntPtr hwnd)
    {
        for (int attempt = 0; !Native.OpenClipboard(hwnd); attempt++) {
            if (attempt >= 20) throw new InvalidOperationException("The clipboard is busy. Your text is in History.");
            Thread.Sleep(25);
        }
    }

    internal static IntPtr Allocate(byte[] bytes)
    {
        var handle = Native.GlobalAlloc(2, (UIntPtr)bytes.Length);
        if (handle == IntPtr.Zero) throw new OutOfMemoryException();
        var pointer = Native.GlobalLock(handle);
        if (pointer == IntPtr.Zero) { Native.GlobalFree(handle); throw new OutOfMemoryException(); }
        try { Marshal.Copy(bytes, 0, pointer, bytes.Length); } finally { Native.GlobalUnlock(handle); }
        return handle;
    }

    /// Eager clipboard write (used for kept copies, refusals, and direct tests; never delayed).
    public void Put(string text, string? rtf = null)
    {
        ClearOffer();
        activeOwner = owner;
        var incoming = new List<(uint Format, IntPtr Handle)>();
        try {
            // The privacy marking first: if Windows refuses any of it, no text goes on (Restore puts the person's back).
            foreach (var (name, data) in Private) incoming.Add((Native.RegisterClipboardFormat(name), Allocate(data)));
            incoming.Add((13, Allocate(Encoding.Unicode.GetBytes(text + "\0"))));
            // Materialize Windows' synthesized text formats now, so reads/CloseClipboard cannot advance our ownership sequence.
            incoming.Add((1, Allocate(CodePageText(text, 0))));
            incoming.Add((7, Allocate(CodePageText(text, 1))));
            incoming.Add((16, Allocate(BitConverter.GetBytes(Native.GetSystemDefaultLCID()))));
            if (rtf != null) incoming.Add((ClipboardOfferHost.RtfFormat, Allocate(Encoding.ASCII.GetBytes(rtf + "\0"))));
            Open(owner);
            bool wrote = false;
            try {
                if (Preserve && Native.GetClipboardSequenceNumber() != (Installed ? InstalledSequence : SourceSequence))
                    throw new InvalidOperationException("The clipboard changed. Your text is in History.");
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

    /// Step B lazy clipboard offer: private markers and session marker go up front; every text format is delayed
    /// via ClipboardOfferHost so Windows notifies pFlow on WM_RENDERFORMAT when an app reads the words.
    internal void PutDelayed(string text, string? rtf, long targetAppPid, Action? showNotTakenCard = null, Action? closeNotTakenCard = null)
    {
        var host = ClipboardOfferHost.Instance;
        if (host.OnHostThread) throw new InvalidOperationException("ClipboardLease.Open cannot run on the render host thread.");
        ClearOffer();
        BeginLazy(targetAppPid);
        OnShowNotTakenCard = showNotTakenCard;
        OnCloseNotTakenCard = closeNotTakenCard;
        OnPutBack = rule => InsertionLog.Record("clipboard put-back: rule=" + LazyClipboardState.LogName(rule));

        long installedOfferId = host.InstallOffer(
            text, rtf,
            seq => RecordRenderedSequence(seq),
            readerPid => RecordRead(Environment.TickCount64, readerPid));
        offerId = installedOfferId;
        activeOwner = host.Handle;

        var upfront = new List<(uint Format, IntPtr Handle)>();
        bool committed = false;
        try {
            foreach (var (name, data) in Private) upfront.Add((Native.RegisterClipboardFormat(name), Allocate(data)));
            upfront.Add((SessionFormat, Allocate(BitConverter.GetBytes(installedOfferId))));
            Open(host.Handle);
            bool wrote = false;
            try {
                if (Preserve && Native.GetClipboardSequenceNumber() != (Installed ? InstalledSequence : SourceSequence))
                    throw new InvalidOperationException("The clipboard changed. Your text is in History.");
                if (!Native.EmptyClipboard()) throw new InvalidOperationException("Windows blocked the clipboard.");
                Installed = true; wrote = true;
                for (int i = 0; i < upfront.Count; i++) {
                    var item = upfront[i];
                    if (SetData(item.Format, item.Handle) == IntPtr.Zero) throw new InvalidOperationException("Windows blocked the clipboard. Your text is in History.");
                    upfront[i] = (item.Format, IntPtr.Zero);
                }
                foreach (uint fmt in ClipboardOfferHost.DelayedFormats(rtf != null)) {
                    // Delayed rendering: SetClipboardData(fmt, IntPtr.Zero) returns IntPtr.Zero even on success;
                    // a real failure leaves GetLastPInvokeError() non-zero.
                    Marshal.SetLastPInvokeError(0);
                    SetData(fmt, IntPtr.Zero);
                    if (Marshal.GetLastPInvokeError() != 0)
                        throw new InvalidOperationException("Windows blocked the clipboard. Your text is in History.");
                }
                committed = true;
            } finally {
                if (wrote) InstalledSequence = Native.GetClipboardSequenceNumber();
                Native.CloseClipboard();
            }
        } finally {
            foreach (var item in upfront) Free(item.Format, item.Handle);
            if (!committed) ClearOffer();
        }
    }

    /// SetClipboardData; the native checks make one format fail.
    internal static Func<uint, IntPtr, IntPtr> SetData { get; set; } = Native.SetClipboardData;

    /// Every pFlow write (the words it pastes, the card's Copy, "Copy dictation to clipboard") is private:
    /// Windows' clipboard history (Win+V) and cloud clipboard leave it out. The person's own clipboard,
    /// put back by Restore, goes back exactly as it was, without these.
    internal static readonly (string Name, byte[] Data)[] Private = [
        ("ExcludeClipboardContentFromMonitorProcessing", BitConverter.GetBytes(0)),
        ("CanIncludeInClipboardHistory", BitConverter.GetBytes(0)),
        ("CanUploadToCloudClipboard", BitConverter.GetBytes(0)),
    ];

    internal static byte[] CodePageText(string text, uint codePage)
    {
        int count = Native.WideCharToMultiByte(codePage, 0, text, -1, null, 0, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0) throw new InvalidOperationException("Windows could not prepare the text clipboard.");
        var bytes = new byte[count];
        if (Native.WideCharToMultiByte(codePage, 0, text, -1, bytes, count, IntPtr.Zero, IntPtr.Zero) != count) throw new InvalidOperationException("Windows could not prepare the text clipboard.");
        return bytes;
    }

    /// "Ours" = clipboard owner is still pFlow's window (when non-zero) and sequence matches the last one recorded.
    protected override bool OwnsClipboard(uint clipboard) =>
        clipboard == InstalledSequence && (activeOwner == IntPtr.Zero || Native.GetClipboardOwner() == activeOwner);

    /// ClipboardHold.Restore's clipboard work: under the lock, the saved items go back only while the clipboard is
    /// still pFlow's words (`ours` + owner); null when a newer copy is there.
    protected override bool? PutBack(Items copy, uint ours, out uint clipboard)
    {
        clipboard = ours;
        if (!Native.OpenClipboard(owner)) return false;
        try {
            if (!OwnsClipboard(Native.GetClipboardSequenceNumber())) return null;
            var copies = new List<(uint Format, IntPtr Handle)>();
            try { foreach (var item in copy) copies.Add((item.Format, Clone(item.Format, item.Handle))); }
            catch { foreach (var item in copies) Free(item.Format, item.Handle); return false; }
            if (!Native.EmptyClipboard()) { foreach (var item in copies) Free(item.Format, item.Handle); return false; }
            bool success = true;
            foreach (var item in copies) {
                if (Native.SetClipboardData(item.Format, item.Handle) == IntPtr.Zero) { Free(item.Format, item.Handle); success = false; }
            }
            clipboard = Native.GetClipboardSequenceNumber();
            activeOwner = owner;
            ClearOffer();
            return success;
        } finally { Native.CloseClipboard(); }
    }

    protected override void Free(Items copy) { foreach (var item in copy) Free(item.Format, item.Handle); copy.Clear(); }
    protected override void OnReleased() => ClearOffer();

    void ClearOffer()
    {
        long id = Interlocked.Exchange(ref offerId, 0);
        if (id != 0) ClipboardOfferHost.Instance.ClearOffer(id);
    }

    public void Defer(Func<bool> appAnswers) => Defer(appAnswers, Environment.TickCount64);

    /// "Copy dictation to clipboard" or refusal copy: always written up front, whole and unpadded, never lazily.
    internal static void KeepCopy(IntPtr owner, string text)
    {
        using var lease = new ClipboardLease(owner, false);
        lease.Put(text); lease.Keep();
    }

    internal void KeepUnpadded(string text)
    {
        if (Installed && OwnsClipboard(Native.GetClipboardSequenceNumber())) {
            try { Put(text); } catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { }
        }
        Keep();
    }

    /// Ctrl+V, right after the caller's last checks: nothing here waits. The clipboard is not opened;
    /// owner + sequence number, readable without the lock, say the clipboard still holds pFlow's words.
    public void DispatchPaste(Action? dispatched = null)
    {
        if (!Installed || !OwnsClipboard(Native.GetClipboardSequenceNumber()))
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
    internal static void ShutdownHost() => ClipboardOfferHost.Shutdown();
}
