using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PFlow.Windows;

/// Per-user session named-pipe server for pFlow's speech-category TSF DLL.
/// Claims FirstPipeInstance, enforces exact user SID/session/integrity match, and tracks peers per connection.
internal sealed class TextServiceHost : ICursorChannel, IDisposable
{
    sealed class Peer(long connId, NamedPipeServerStream pipe, uint pid) : IDisposable
    {
        public long ConnectionId { get; } = connId;
        public NamedPipeServerStream Pipe { get; } = pipe;
        public uint Pid { get; } = pid;
        public readonly object WriteLock = new();
        public void Dispose() { try { Pipe.Dispose(); } catch { } }
    }

    const int TokenIntegrityLevelClass = 25;
    readonly string pipeName;
    readonly string wakeEventName;
    readonly SecurityIdentifier ownSid;
    readonly uint ownSessionId;
    readonly uint ownIntegrityRid;
    readonly PipeSecurity pipeSecurity;
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentDictionary<long, Peer> peers = new();
    EventWaitHandle? wakeEvent;
    NamedPipeServerStream? listeningPipe;
    Task? acceptLoop;
    long nextConnId;
    volatile bool pipeAvailable;
    bool disposed;

    public event Action<long, TextServiceFocusReport>? FocusReceived;
    public event Action<long, TextServiceAck>? AckReceived;
    public event Action<long, TextServiceTerminated>? TerminatedReceived;
    public event Action<long>? ClientDisconnected;

    public bool PipeAvailable => pipeAvailable;
    public bool IsRegistered => pipeAvailable && TextServiceRegistration.IsRegistered();

    public DeliveryFocus FocusState { get; }
    public IEnumerable<long> Connections(uint pid) => peers.Values.Where(p => p.Pid == pid).Select(p => p.ConnectionId);
    public uint ControlThread(IntPtr control) => Native.GetWindowThreadProcessId(control, out _);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string? title);

    public IEnumerable<uint> ServiceThreads(uint pid)
    {
        IntPtr window = 0;
        while ((window = FindWindowEx(-3, window, "PFlowTextServiceMsgWnd", null)) != 0) {
            uint thread = Native.GetWindowThreadProcessId(window, out uint owner);
            if (owner == pid) yield return thread;
        }
    }

    internal TextServiceHost()
    {
        FocusState = new(this);
        using var id = WindowsIdentity.GetCurrent();
        ownSid = id.User ?? throw new InvalidOperationException("Current user SID unavailable.");
        ProcessIdToSessionId((uint)Environment.ProcessId, out ownSessionId);
        ownIntegrityRid = ReadOwnIntegrityRid();
        pipeName = TextServiceProtocol.PipeName(ownSid.Value, ownSessionId);
        wakeEventName = TextServiceProtocol.WakeEventName(ownSid.Value, ownSessionId, ownIntegrityRid);
        pipeSecurity = new PipeSecurity();
        pipeSecurity.AddAccessRule(new PipeAccessRule(ownSid, PipeAccessRights.FullControl, AccessControlType.Allow));
    }

    internal void Start()
    {
        if (acceptLoop != null) return;
        NamedPipeServerStream? firstPipe;
        try {
            firstPipe = NamedPipeServerStreamAcl.Create(
                pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
                inBufferSize: TextServiceProtocol.MaxFrameBytes,
                outBufferSize: TextServiceProtocol.MaxFrameBytes,
                pipeSecurity: pipeSecurity);
        } catch (Exception error) when (error is UnauthorizedAccessException or IOException) {
            pipeAvailable = false;
            InsertionLog.Record("live: pipe unavailable, using preview");
            return;
        }
        pipeAvailable = true;
        SignalWakeEvent();
        acceptLoop = Task.Run(() => AcceptLoop(firstPipe));
    }

    void SignalWakeEvent()
    {
        try {
            var sec = new EventWaitHandleSecurity();
            sec.AddAccessRule(new EventWaitHandleAccessRule(ownSid, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier("S-1-15-2-1"), EventWaitHandleRights.Synchronize, AccessControlType.Allow));
            wakeEvent = EventWaitHandleAcl.Create(initialState: true, mode: EventResetMode.ManualReset, name: wakeEventName, createdNew: out _, eventSecurity: sec);
            wakeEvent.Set();
        } catch (Exception) {
            try {
                wakeEvent = new EventWaitHandle(true, EventResetMode.ManualReset, wakeEventName);
                wakeEvent.Set();
            } catch (Exception) {
                InsertionLog.Record("live: wake event unavailable");
            }
        }
    }

    async Task AcceptLoop(NamedPipeServerStream? firstPipe)
    {
        while (!stop.IsCancellationRequested) {
            NamedPipeServerStream? pipe = firstPipe;
            firstPipe = null;
            try {
                pipe ??= NamedPipeServerStreamAcl.Create(
                    pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: TextServiceProtocol.MaxFrameBytes,
                    outBufferSize: TextServiceProtocol.MaxFrameBytes,
                    pipeSecurity: pipeSecurity);
                Volatile.Write(ref listeningPipe, pipe);
                await pipe.WaitForConnectionAsync(stop.Token);
                Interlocked.CompareExchange(ref listeningPipe, null, pipe);
                if (!VerifyPeer(pipe, out uint pid)) {
                    pipe.Dispose();
                    continue;
                }
                long connId = Interlocked.Increment(ref nextConnId);
                var peer = new Peer(connId, pipe, pid);
                pipe = null;
                peers[connId] = peer;
                _ = Task.Run(() => ReadPeerLoop(peer));
            } catch (OperationCanceledException) {
                Interlocked.CompareExchange(ref listeningPipe, null, pipe);
                pipe?.Dispose();
                break;
            } catch (Exception) {
                Interlocked.CompareExchange(ref listeningPipe, null, pipe);
                pipe?.Dispose();
                try { await Task.Delay(200, stop.Token); } catch (OperationCanceledException) { break; }
            }
        }
        firstPipe?.Dispose();
    }

    bool VerifyPeer(NamedPipeServerStream pipe, out uint pid)
    {
        pid = 0;
        IntPtr proc = IntPtr.Zero;
        IntPtr token = IntPtr.Zero;
        try {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out pid) || pid == 0)
                return false;
            if (!ProcessIdToSessionId(pid, out uint peerSession) || peerSession != ownSessionId)
                return false;
            proc = OpenProcess(0x1000, false, pid);
            if (proc == IntPtr.Zero) return false;
            if (!OpenProcessToken(proc, 0x0008, out token) || token == IntPtr.Zero) return false;
            using var id = new WindowsIdentity(token);
            if (!TextServiceProtocol.SameUserSid(ownSid.Value, id.User?.Value)) return false;
            if (ownIntegrityRid == 0) return false;
            uint peerRid = ReadTokenIntegrityRid(token);
            if (peerRid == 0 || peerRid != ownIntegrityRid) return false;
            return true;
        } catch (Exception) {
            return false;
        } finally {
            if (token != IntPtr.Zero) CloseHandle(token);
            if (proc != IntPtr.Zero) CloseHandle(proc);
        }
    }

    async Task ReadPeerLoop(Peer peer)
    {
        byte[] lenBuf = new byte[4];
        byte[] bodyBuf = new byte[TextServiceProtocol.MaxFrameBytes];
        try {
            while (!stop.IsCancellationRequested && peer.Pipe.IsConnected) {
                if (!await ReadExactAsync(peer.Pipe, lenBuf, 4, stop.Token)) break;
                uint bodyLen = BinaryPrimitives.ReadUInt32LittleEndian(lenBuf);
                if (!TextServiceProtocol.ValidFrameLength(bodyLen)) break;
                if (!await ReadExactAsync(peer.Pipe, bodyBuf, (int)bodyLen, stop.Token)) break;
                if (!TextServiceProtocol.TryDecodeBody(bodyBuf.AsSpan(0, (int)bodyLen), Environment.TickCount64, out var frame))
                    continue;
                switch (frame.Type) {
                    case TextServiceMessageType.Focus when frame.Focus is { } f:
                        // Bind reported PID to verified pipe client PID so a client cannot spoof another PID.
                        var bound = f with { ProcessId = peer.Pid };
                        FocusReceived?.Invoke(peer.ConnectionId, bound);
                        break;
                    case TextServiceMessageType.Ack when frame.Ack is { } ack:
                        AckReceived?.Invoke(peer.ConnectionId, ack);
                        break;
                    case TextServiceMessageType.Terminated when frame.Terminated is { } term:
                        TerminatedReceived?.Invoke(peer.ConnectionId, term);
                        break;
                }
            }
        } catch (Exception) {
        } finally {
            peers.TryRemove(peer.ConnectionId, out _);
            peer.Dispose();
            ClientDisconnected?.Invoke(peer.ConnectionId);
        }
    }

    static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int count, CancellationToken cancel)
    {
        int offset = 0;
        while (offset < count) {
            int n = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), cancel);
            if (n <= 0) return false;
            offset += n;
        }
        return true;
    }

    public TextServiceFocusHit? QueryFocus(uint pid, long hwnd, int waitMs = 100)
    {
        if (pid == 0 || !pipeAvailable) return null;
        var candidates = peers.Values.Where(p => p.Pid == pid).ToArray();
        if (candidates.Length == 0) return null;

        long before = Environment.TickCount64;
        var waiters = candidates.Select(p => (Peer: p, Reply: FocusState.Ask(p.ConnectionId))).ToArray();
        try {
            byte[] query = TextServiceProtocol.EncodeQueryFocus((ulong)before);
            foreach (var peer in candidates) WriteFrame(peer, query);
            long deadline = Environment.TickCount64 + Math.Max(1, waitMs);
            while (true) {
                var pending = waiters.Where(w => !w.Reply.Task.IsCompleted).Select(w => w.Reply.Task).ToArray();
                if (TryPickBestFocus(waiters, hwnd, before, out var best, requireAllOrExact: true))
                    return best;
                int remaining = (int)(deadline - Environment.TickCount64);
                if (remaining <= 0 || pending.Length == 0) break;
                Task.WaitAny(pending, remaining);
            }
            return TryPickBestFocus(waiters, hwnd, before, out var finalBest, requireAllOrExact: false) ? finalBest : null;
        } finally {
            foreach (var (peer, reply) in waiters)
                FocusState.Finish(peer.ConnectionId, reply);
        }
    }

    static bool TryPickBestFocus((Peer Peer, TaskCompletionSource<TextServiceFocusReport> Reply)[] candidates,
        long hwnd, long before, out TextServiceFocusHit hit, bool requireAllOrExact)
    {
        hit = default;
        TextServiceFocusHit? fallback = null;
        int freshCount = 0;
        foreach (var (peer, reply) in candidates) {
            if (!reply.Task.IsCompletedSuccessfully) continue;
            var report = reply.Task.Result;
            if (report.ReceivedAtMs < before)
                continue;
            freshCount++;
            if (!report.HasFocus) continue;
            bool windowMatches = hwnd != 0 && report.WindowHandle == hwnd;
            if (windowMatches && report.CanCompose) {
                hit = new TextServiceFocusHit(peer.ConnectionId, report);
                return true;
            }
            if (windowMatches && fallback == null)
                fallback = new TextServiceFocusHit(peer.ConnectionId, report);
            else if (fallback == null && (hwnd == 0 || report.WindowHandle == 0))
                fallback = new TextServiceFocusHit(peer.ConnectionId, report);
        }
        if (requireAllOrExact && freshCount < candidates.Length) return false;
        if (fallback is { } found) { hit = found; return true; }
        return false;
    }

    public bool SendMark(long connectionId, ulong token, uint sequence, string text)
    {
        if (connectionId == 0 || !peers.TryGetValue(connectionId, out var peer)) return false;
        byte[]? frame = TextServiceProtocol.EncodeMark(token, sequence, text);
        return frame != null && WriteFrame(peer, frame);
    }

    public bool SendClear(long connectionId, ulong token, uint sequence)
    {
        if (connectionId == 0 || !peers.TryGetValue(connectionId, out var peer)) return false;
        return WriteFrame(peer, TextServiceProtocol.EncodeClear(token, sequence));
    }

    static bool WriteFrame(Peer peer, byte[] frame)
    {
        lock (peer.WriteLock) {
            try {
                if (!peer.Pipe.IsConnected) return false;
                peer.Pipe.Write(frame, 0, frame.Length);
                peer.Pipe.Flush();
                return true;
            } catch (Exception) {
                return false;
            }
        }
    }

    static uint ReadOwnIntegrityRid()
    {
        IntPtr token = IntPtr.Zero;
        try {
            if (!OpenProcessToken(GetCurrentProcess(), 0x0008, out token) || token == IntPtr.Zero) return 0;
            return ReadTokenIntegrityRid(token);
        } finally {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    static uint ReadTokenIntegrityRid(IntPtr token)
    {
        GetTokenInformation(token, TokenIntegrityLevelClass, IntPtr.Zero, 0, out uint needed);
        if (needed == 0 || needed > 4096) return 0;
        IntPtr buf = Marshal.AllocHGlobal((int)needed);
        try {
            if (!GetTokenInformation(token, TokenIntegrityLevelClass, buf, needed, out _)) return 0;
            IntPtr sid = Marshal.ReadIntPtr(buf);
            if (sid == IntPtr.Zero) return 0;
            IntPtr countPtr = GetSidSubAuthorityCount(sid);
            if (countPtr == IntPtr.Zero) return 0;
            byte count = Marshal.ReadByte(countPtr);
            if (count == 0) return 0;
            IntPtr ridPtr = GetSidSubAuthority(sid, (uint)(count - 1));
            return ridPtr == IntPtr.Zero ? 0u : unchecked((uint)Marshal.ReadInt32(ridPtr));
        } finally {
            Marshal.FreeHGlobal(buf);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, true)) return;
        pipeAvailable = false;
        try { wakeEvent?.Reset(); } catch { }
        try { wakeEvent?.Dispose(); } catch { }
        wakeEvent = null;
        stop.Cancel();
        try { Interlocked.Exchange(ref listeningPipe, null)?.Dispose(); } catch { }
        foreach (var peer in peers.Values) peer.Dispose();
        peers.Clear();
        try { acceptLoop?.Wait(1000); } catch { }
        stop.Dispose();
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ProcessIdToSessionId(uint pid, out uint sessionId);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientPid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, uint length, out uint returned);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint subAuthority);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr handle);
}
