using System.Text;
using System.Windows.Forms;

namespace PFlow.Windows;

/// Dedicated STA message-pump owner window for Step B delayed clipboard offers.
/// Lives on its own thread so ClipboardLease.Open() on the UI or worker thread never
/// deadlocks against an incoming WM_RENDERFORMAT sent to the clipboard owner.
internal sealed class ClipboardOfferHost
{
    const int WM_RENDERFORMAT = 0x0305;
    const int WM_RENDERALLFORMATS = 0x0306;
    const int WM_DESTROYCLIPBOARD = 0x0307;
    const int WM_SHUTDOWN_HOST = 0x8001;

    static readonly object singletonLock = new();
    static ClipboardOfferHost? instance;
    static long nextOfferId;

    internal static readonly uint RtfFormat = Native.RegisterClipboardFormat("Rich Text Format");

    internal sealed class Offer(long id, string text, string? rtf, Action<uint> onRenderedSequence, Action<long?> onRead)
    {
        readonly object renderedLock = new();
        readonly HashSet<uint> rendered = [];
        internal long Id { get; } = id;
        internal string Text { get; } = text;
        internal string? Rtf { get; } = rtf;
        internal Action<uint> OnRenderedSequence { get; } = onRenderedSequence;
        internal Action<long?> OnRead { get; } = onRead;
        internal void MarkRendered(uint format) { lock (renderedLock) rendered.Add(format); }
        internal bool IsRendered(uint format) { lock (renderedLock) return rendered.Contains(format); }
    }

    readonly Thread thread;
    readonly int threadId;
    volatile Offer? currentOffer;
    IntPtr handle;
    ApplicationContext? context;
    bool stopped;

    internal IntPtr Handle => handle;
    internal bool OnHostThread => Thread.CurrentThread.ManagedThreadId == threadId;

    internal static ClipboardOfferHost Instance
    {
        get {
            lock (singletonLock) {
                if (instance is { stopped: false }) return instance;
                instance = new ClipboardOfferHost();
                return instance;
            }
        }
    }

    internal static void Shutdown()
    {
        ClipboardOfferHost? host;
        lock (singletonLock) { host = instance; instance = null; }
        host?.Stop();
    }

    ClipboardOfferHost()
    {
        IntPtr callerDesktop = Native.GetThreadDesktop(Native.GetCurrentThreadId());
        using var ready = new ManualResetEventSlim();
        Exception? startError = null;
        int startedThreadId = 0;

        thread = new Thread(() => {
            try {
                if (callerDesktop != IntPtr.Zero) Native.SetThreadDesktop(callerDesktop);
                startedThreadId = Thread.CurrentThread.ManagedThreadId;
                var ctx = new ApplicationContext();
                var window = new HostWindow(this, ctx);
                handle = window.Handle;
                context = ctx;
                ready.Set();
                System.Windows.Forms.Application.Run(ctx);
                window.DestroyHandle();
            } catch (Exception error) {
                startError = error;
                ready.Set();
            }
        }) { IsBackground = true, Name = "pFlow Clipboard Offer" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        if (startError != null) throw new InvalidOperationException("Could not start clipboard offer host.", startError);
        threadId = startedThreadId;
    }

    internal long InstallOffer(string text, string? rtf, Action<uint> onRenderedSequence, Action<long?> onRead)
    {
        long id = Interlocked.Increment(ref nextOfferId);
        currentOffer = new Offer(id, text, rtf, onRenderedSequence, onRead);
        return id;
    }

    internal void ClearOffer(long offerId)
    {
        var existing = currentOffer;
        if (existing != null && existing.Id == offerId)
            Interlocked.CompareExchange(ref currentOffer, null, existing);
    }

    void Stop()
    {
        if (stopped) return;
        stopped = true;
        IntPtr hwnd = handle;
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, WM_SHUTDOWN_HOST, IntPtr.Zero, IntPtr.Zero);
        thread.Join(2000);
        currentOffer = null;
        handle = IntPtr.Zero;
    }

    void HandleRenderFormat(uint format)
    {
        var offer = currentOffer;
        if (offer == null) return;
        IntPtr readerWindow = Native.GetOpenClipboardWindow();
        long? readerPid = null;
        if (readerWindow != IntPtr.Zero) {
            Native.GetWindowThreadProcessId(readerWindow, out uint pid);
            if (pid != 0) readerPid = pid;
        }
        RenderSingle(offer, format);
        offer.OnRenderedSequence(Native.GetClipboardSequenceNumber());
        offer.OnRead(readerPid);
    }

    void HandleRenderAllFormats()
    {
        var offer = currentOffer;
        if (offer == null || handle == IntPtr.Zero) return;
        if (!Native.OpenClipboard(handle)) return;
        try {
            foreach (uint fmt in DelayedFormats(offer.Rtf != null)) {
                if (!offer.IsRendered(fmt)) RenderSingle(offer, fmt);
            }
        } finally {
            Native.CloseClipboard();
        }
    }

    internal static uint[] DelayedFormats(bool includeRtf) =>
        includeRtf ? [13u, 1u, 7u, 16u, RtfFormat] : [13u, 1u, 7u, 16u];

    static void RenderSingle(Offer offer, uint format)
    {
        byte[]? bytes = format switch {
            13u => Encoding.Unicode.GetBytes(offer.Text + "\0"),
            1u => ClipboardLease.CodePageText(offer.Text, 0),
            7u => ClipboardLease.CodePageText(offer.Text, 1),
            16u => BitConverter.GetBytes(Native.GetSystemDefaultLCID()),
            _ when format == RtfFormat && offer.Rtf != null => Encoding.ASCII.GetBytes(offer.Rtf + "\0"),
            _ => null
        };
        if (bytes == null) return;
        IntPtr h = ClipboardLease.Allocate(bytes);
        if (ClipboardLease.SetData(format, h) == IntPtr.Zero) {
            Native.GlobalFree(h);
            return;
        }
        offer.MarkRendered(format);
    }

    sealed class HostWindow : NativeWindow
    {
        readonly ClipboardOfferHost host;
        readonly ApplicationContext context;

        internal HostWindow(ClipboardOfferHost host, ApplicationContext context)
        {
            this.host = host;
            this.context = context;
            CreateHandle(new CreateParams { Caption = "pFlow Clipboard Offer" });
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg) {
                case WM_RENDERFORMAT:
                    host.HandleRenderFormat((uint)m.WParam.ToInt64());
                    return;
                case WM_RENDERALLFORMATS:
                    host.HandleRenderAllFormats();
                    return;
                case WM_DESTROYCLIPBOARD:
                    host.currentOffer = null;
                    return;
                case WM_SHUTDOWN_HOST:
                    DestroyHandle();
                    context.ExitThread();
                    return;
            }
            base.WndProc(ref m);
        }
    }

    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
