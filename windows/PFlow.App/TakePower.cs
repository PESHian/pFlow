using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace PFlow.Windows;

// Phase changes run on the UI thread. The take's two-hour cancellation can fire on a worker.
internal sealed class TakePower(Func<IDisposable?> acquire)
{
    IDisposable? request;
    CancellationTokenRegistration expiry;

    internal void Set(Phase phase, CancellationToken token)
    {
        if (phase is Phase.Recording or Phase.Continuous) {
            if (request != null || token.IsCancellationRequested) return;
            request = acquire();
            if (request != null) expiry = token.Register(Release);
        } else if (phase is not (Phase.Processing or Phase.Inserting)) End();
    }

    void Release() => Interlocked.Exchange(ref request, null)?.Dispose();

    internal void End()
    {
        expiry.Dispose(); // Drain the old callback before another take can start.
        Release();
    }

    // One handle, both requirements. No away mode or changes to the user's power settings.
    sealed class PowerRequest : SafeHandleZeroOrMinusOneIsInvalid
    {
        enum Required { Display, System }

        // REASON_CONTEXT version 0, simple string. Reserve the full native union on x64/ARM64.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Size = 32)]
        struct Reason { public uint Version, Flags; public string Text; }

        [DllImport("kernel32.dll")] static extern PowerRequest PowerCreateRequest(ref Reason reason);
        [DllImport("kernel32.dll")] static extern bool PowerSetRequest(PowerRequest request, Required type);
        [DllImport("kernel32.dll")] static extern bool PowerClearRequest(IntPtr request, Required type);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        public PowerRequest() : base(true) { }
        bool system, display;
        internal static PowerRequest? Open()
        {
            var reason = new Reason { Flags = 1, Text = "pFlow dictation" };
            var request = PowerCreateRequest(ref reason);
            if (!request.IsInvalid) {
                request.system = PowerSetRequest(request, Required.System);
                if (request.system) request.display = PowerSetRequest(request, Required.Display);
                if (request.display) return request;
            }
            request.Dispose();
            return null;
        }

        protected override bool ReleaseHandle()
        {
            if (display) PowerClearRequest(handle, Required.Display);
            if (system) PowerClearRequest(handle, Required.System);
            return CloseHandle(handle);
        }
    }

    internal TakePower() : this(PowerRequest.Open) { }
}
