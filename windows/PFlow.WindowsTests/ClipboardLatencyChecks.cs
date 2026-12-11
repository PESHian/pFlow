using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using PFlow.Windows;

internal static partial class Program
{
    static void NativeClipboardLatency()
    {
        // This method is reached only by the private-window-station worker.
        foreach (int delay in new[] { 3000, 200 }) {
            using var started = new ManualResetEventSlim();
            System.Windows.Threading.Dispatcher? dispatcher = null;
            Exception? failure = null;
            var thread = new Thread(() => {
                try {
                    dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    using var source = new HwndSource(new HwndSourceParameters("Fictional delayed clipboard owner") { Width = 10, Height = 10 });
                    source.AddHook((IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled) => {
                        if (message == 0x305) {
                            Thread.Sleep(delay);
                            if (delay == 200) {
                                byte[] bytes = Encoding.Unicode.GetBytes("Fictional promised copy\0");
                                IntPtr data = Native.GlobalAlloc(2, (UIntPtr)bytes.Length), pointer = Native.GlobalLock(data);
                                Marshal.Copy(bytes, 0, pointer, bytes.Length); Native.GlobalUnlock(data);
                                if (Native.SetClipboardData(13, data) == IntPtr.Zero) Native.GlobalFree(data);
                            }
                            handled = true;
                        }
                        return IntPtr.Zero;
                    });
                    if (!Native.OpenClipboard(source.Handle)) throw new Exception("Private clipboard busy");
                    try { Native.EmptyClipboard(); Native.SetClipboardData(13, IntPtr.Zero); } finally { Native.CloseClipboard(); }
                    started.Set(); System.Windows.Threading.Dispatcher.Run();
                } catch (Exception error) { failure = error; started.Set(); }
            });
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); started.Wait();
            if (failure != null) throw failure;
            try {
                uint sequence = Native.GetClipboardSequenceNumber();
                using var capture = ClipboardLease.BeginCapture(false);
                var clock = Stopwatch.StartNew();
                using var lease = ClipboardLease.Ready(IntPtr.Zero, false, true, capture, default).GetAwaiter().GetResult();
                if (delay == 3000) {
                    Check("slow owner: no copy within 400 ms before selection", lease == null && clock.ElapsedMilliseconds < 400);
                    Check("slow owner: clipboard number unchanged", Native.GetClipboardSequenceNumber() == sequence);
                    Thread.Sleep(3300); // Let the private owner's delayed response end before closing its window.
                } else {
                    Check("200 ms owner: copy ready", lease != null);
                    lease!.Put("Fictional final words");
                    var send = ClipboardLease.SendKeys; bool pasted = false;
                    try { ClipboardLease.SendKeys = _ => pasted = true; lease.DispatchPaste(); }
                    finally { ClipboardLease.SendKeys = send; }
                    Check("200 ms owner: paste dispatched", pasted);
                    Check("200 ms owner: final words placed", Clipboard.GetText() == "Fictional final words");
                    Check("200 ms owner: promised text restored", lease.Restore() && Clipboard.GetText() == "Fictional promised copy");
                }
            } finally { dispatcher!.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Normal); thread.Join(10000); }
        }
        NativeDelayedOffer();
    }

    static void NativeDelayedOffer()
    {
        // Step B native delayed rendering on the private desktop (no vdagent):
        // private + session markers up front; text formats rendered lazily via WM_RENDERFORMAT;
        // owner + sequence stay valid through render; target read hastens put-back; newer copy wins.
        const string prior = "Fictional prior clipboard text";
        const string offered = "Fictional lazy offered words";
        const string rtf = @"{\rtf1\ansi Fictional lazy offered words}";

        using var ownerWin = new HwndSource(new HwndSourceParameters("Fictional lazy test owner") { Width = 10, Height = 10 });
        Clipboard.SetText(prior);

        static string ReadUnicodeWithOwner(IntPtr readerHwnd)
        {
            if (!Native.OpenClipboard(readerHwnd)) throw new Exception("Private clipboard busy");
            try {
                IntPtr h = Native.GetClipboardData(13);
                if (h == IntPtr.Zero) return "";
                IntPtr p = Native.GlobalLock(h);
                try { return Marshal.PtrToStringUni(p) ?? ""; }
                finally { Native.GlobalUnlock(h); }
            } finally { Native.CloseClipboard(); }
        }

        // 1. PutDelayed puts private + session markers up front, renders text & RTF on demand, and restores prior copy.
        int shown = 0, closed = 0;
        using (var lease = new ClipboardLease(ownerWin.Handle, preserve: true)) {
            lease.PutDelayed(offered, rtf, Environment.ProcessId, () => shown++, () => closed++);
            lease.MarkKeySent(Environment.TickCount64);

            // Check session + private formats are present without rendering text yet.
            uint sessionFmt = ClipboardLease.SessionFormat;
            Check("lazy offer: session marker and private markers exist up front",
                Clipboard.ContainsData("pFlowClipboardSession")
                && Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing")
                && Clipboard.ContainsData("CanIncludeInClipboardHistory")
                && Clipboard.ContainsData("CanUploadToCloudClipboard")
                && sessionFmt != 0);

            // Reading text with target app HWND triggers WM_RENDERFORMAT on ClipboardOfferHost's thread (no deadlock).
            uint seqBeforeRead = Native.GetClipboardSequenceNumber();
            string gotText = ReadUnicodeWithOwner(ownerWin.Handle);
            string gotRtf = Clipboard.GetText(TextDataFormat.Rtf);
            uint seqAfterRead = Native.GetClipboardSequenceNumber();
            Check("lazy offer: WM_RENDERFORMAT delivers exact text and RTF", gotText == offered && gotRtf == rtf);
            Check("lazy offer: InstalledSequence stays matched and owner remains pFlow host after WM_RENDERFORMAT",
                lease.InstalledSequence == seqAfterRead && seqAfterRead >= seqBeforeRead && Native.GetClipboardOwner() == ClipboardOfferHost.Instance.Handle);

            // Wait 250 ms after read so TargetAppRead grace elapses, then StepLazy says RestoreNow.
            Thread.Sleep(250);
            var step = lease.StepLazy(Environment.TickCount64);
            Check("lazy offer: named target app read hastens put-back with TargetAppRead and no card",
                step.RestoreNow && step.Rule == PFlow.Core.PutBackRule.TargetAppRead && shown == 0);
            Check("lazy offer: prior clipboard restored cleanly", lease.RestoreWithRule(step.Rule) && Clipboard.GetText() == prior);
        }

        // 2. Unnamed reader (OpenClipboard(NULL), like Chrome): never hastens before Step A timer, puts back after.
        Clipboard.SetText(prior);
        using (var lease = new ClipboardLease(ownerWin.Handle, preserve: true)) {
            lease.PutDelayed(offered, null, Environment.ProcessId);
            lease.MarkKeySent(Environment.TickCount64);
            Check("lazy unnamed read: delivers exact text", ReadUnicodeWithOwner(IntPtr.Zero) == offered);
            Thread.Sleep(250);
            Check("lazy unnamed read: does not hasten before Step A timer", !lease.StepLazy(Environment.TickCount64).RestoreNow);
            lease.MarkStepAReady();
            var step = lease.StepLazy(Environment.TickCount64);
            Check("lazy unnamed read: puts back after Step A timer with OtherReadAfterTimer",
                step.RestoreNow && step.Rule == PFlow.Core.PutBackRule.OtherReadAfterTimer && lease.RestoreWithRule(step.Rule) && Clipboard.GetText() == prior);
        }

        // 3. Unread delayed offer -> 5 s card callback fires -> later read closes card -> prior restored.
        Clipboard.SetText(prior);
        shown = 0; closed = 0;
        using (var lease = new ClipboardLease(ownerWin.Handle, preserve: true)) {
            lease.PutDelayed(offered, null, Environment.ProcessId, () => shown++, () => closed++);
            long start = Environment.TickCount64 - 5100; // simulate 5.1 s elapsed with no read
            lease.MarkKeySent(start);
            lease.MarkStepAReady();
            var step5s = lease.StepLazy(Environment.TickCount64);
            Check("lazy unread: 5 s card fires when no read arrived", !step5s.RestoreNow && step5s.ShowNotTakenCard && shown == 1 && closed == 0);

            // Now read the clipboard -> WM_RENDERFORMAT records read -> next StepLazy closes card.
            Check("lazy unread: later read gets offered words", ReadUnicodeWithOwner(ownerWin.Handle) == offered);
            var stepRead = lease.StepLazy(Environment.TickCount64);
            Check("lazy unread: later read closes 5 s card", stepRead.CloseNotTakenCard && closed == 1);
            Thread.Sleep(250);
            var stepRestore = lease.StepLazy(Environment.TickCount64);
            Check("lazy unread: restores prior clipboard after grace",
                stepRestore.RestoreNow && lease.RestoreWithRule(stepRestore.Rule) && Clipboard.GetText() == prior);
        }

        // 4. Newer user copy while lazy offer is pending -> moot, never overwrites newer copy.
        Clipboard.SetText(prior);
        const string newerCopy = "Fictional newer user copy";
        using (var lease = new ClipboardLease(ownerWin.Handle, preserve: true)) {
            lease.PutDelayed(offered, null, Environment.ProcessId);
            lease.MarkKeySent(Environment.TickCount64);
            Clipboard.SetText(newerCopy);
            Check("lazy newer copy: RestoreWithRule does not overwrite newer copy",
                lease.RestoreWithRule(PFlow.Core.PutBackRule.Timeout30s) && Clipboard.GetText() == newerCopy);
        }
        ClipboardLease.ShutdownHost();
    }
}
