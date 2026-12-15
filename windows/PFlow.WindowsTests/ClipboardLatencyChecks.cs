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
                    var send = ClipboardLease.SendKeys;
                    try {
                        foreach (var (route, chord) in new (PasteKey, ushort[])[] {
                            (PasteKey.None, [17, 86]), (PasteKey.CtrlV, [17, 86]),
                            (PasteKey.CtrlShiftV, [17, 16, 86]), (PasteKey.ShiftInsert, [16, 45])
                        }) {
                            int calls = 0;
                            ClipboardLease.SendKeys = inputs => {
                                calls++;
                                var keys = inputs.Select(x => x.Data.Keyboard).ToArray();
                                Check("200 ms owner: exact paste chord " + route,
                                    keys.Select(k => k.Vk).SequenceEqual(chord.Concat(chord.Reverse())) &&
                                    keys.Select((k, i) => k.Flags == ((i < chord.Length ? 0u : 2u) | (k.Vk == 45 ? 1u : 0u))).All(ok => ok));
                            };
                            lease.DispatchPaste(route);
                            Check("one dispatch " + route, calls == 1);
                        }
                    } finally { ClipboardLease.SendKeys = send; }
                    Check("200 ms owner: final words placed", Clipboard.GetText() == "Fictional final words");
                    Check("200 ms owner: promised text restored", lease.Restore() && Clipboard.GetText() == "Fictional promised copy");
                }
            } finally { dispatcher!.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Normal); thread.Join(10000); }
        }
    }
}
