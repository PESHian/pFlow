using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PFlow.Windows;

/// Per-user session named-pipe server for pFlow's speech-category TSF DLL.
/// Admits only the current user SID and rejects wrong versions or oversize frames.
internal sealed class TextServiceHost : ILiveTextChannel, IDisposable
{
    sealed class Peer(NamedPipeServerStream pipe, uint pid) : IDisposable
    {
        public NamedPipeServerStream Pipe { get; } = pipe;
        public uint Pid { get; } = pid;
        public readonly object WriteLock = new();
        public void Dispose() { try { Pipe.Dispose(); } catch { } }
    }

    readonly string pipeName;
    readonly SecurityIdentifier ownSid;
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentDictionary<uint, Peer> peers = new();
    readonly ConcurrentDictionary<uint, TextServiceFocusReport> focusByPid = new();
    readonly ConcurrentDictionary<uint, ManualResetEventSlim> focusWaiters = new();
    Task? acceptLoop;

    public event Action<uint, TextServiceFocusReport>? FocusReceived;
    public event Action<uint, TextServiceAck>? AckReceived;
    public event Action<uint, TextServiceTerminated>? TerminatedReceived;
    public event Action<uint>? ClientDisconnected;

    public bool IsRegistered => TextServiceRegistration.IsRegistered();

    internal TextServiceHost()
    {
        using var id = WindowsIdentity.GetCurrent();
        ownSid = id.User ?? throw new InvalidOperationException("Current user SID unavailable.");
        uint sessionId = 0;
        ProcessIdToSessionId((uint)Environment.ProcessId, out sessionId);
        pipeName = TextServiceProtocol.PipeName(ownSid.Value, sessionId);
    }

    internal void Start()
    {
        if (acceptLoop != null) return;
        acceptLoop = Task.Run(AcceptLoop);
    }

    async Task AcceptLoop()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(ownSid, PipeAccessRights.FullControl, AccessControlType.Allow));
        while (!stop.IsCancellationRequested) {
            NamedPipeServerStream? pipe = null;
            try {
                pipe = NamedPipeServerStreamAcl.Create(
                    pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: TextServiceProtocol.MaxFrameBytes,
                    outBufferSize: TextServiceProtocol.MaxFrameBytes,
                    pipeSecurity: security);
                await pipe.WaitForConnectionAsync(stop.Token);
                if (!VerifyPeerUserAndPid(pipe, out uint pid)) {
                    pipe.Dispose();
                    continue;
                }
                var peer = new Peer(pipe, pid);
                pipe = null;
                peers[pid] = peer;
                _ = Task.Run(() => ReadPeerLoop(peer));
            } catch (OperationCanceledException) {
                pipe?.Dispose();
                break;
            } catch (Exception) {
                pipe?.Dispose();
                try { await Task.Delay(200, stop.Token); } catch (OperationCanceledException) { break; }
            }
        }
    }

    bool VerifyPeerUserAndPid(NamedPipeServerStream pipe, out uint pid)
    {
        pid = 0;
        IntPtr proc = IntPtr.Zero;
        IntPtr token = IntPtr.Zero;
        try {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out pid) || pid == 0)
                return false;
            proc = OpenProcess(0x1000, false, pid);
            if (proc == IntPtr.Zero) return false;
            if (!OpenProcessToken(proc, 0x0008, out token) || token == IntPtr.Zero) return false;
            using var id = new WindowsIdentity(token);
            return TextServiceProtocol.SameUserSid(ownSid.Value, id.User?.Value);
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
                        focusByPid[peer.Pid] = bound;
                        if (focusWaiters.TryGetValue(peer.Pid, out var waiter)) waiter.Set();
                        FocusReceived?.Invoke(peer.Pid, bound);
                        break;
                    case TextServiceMessageType.Ack when frame.Ack is { } ack:
                        AckReceived?.Invoke(peer.Pid, ack);
                        break;
                    case TextServiceMessageType.Terminated when frame.Terminated is { } term:
                        TerminatedReceived?.Invoke(peer.Pid, term);
                        break;
                }
            }
        } catch (Exception) {
        } finally {
            if (peers.TryGetValue(peer.Pid, out var current) && ReferenceEquals(current, peer)) {
                peers.TryRemove(peer.Pid, out _);
                focusByPid.TryRemove(peer.Pid, out _);
            }
            peer.Dispose();
            ClientDisconnected?.Invoke(peer.Pid);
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

    public TextServiceFocusReport? QueryFocus(uint pid, long hwnd, int waitMs = 100)
    {
        if (pid == 0 || !peers.TryGetValue(pid, out var peer)) return null;
        long before = Environment.TickCount64;
        using var waiter = new ManualResetEventSlim(false);
        focusWaiters[pid] = waiter;
        try {
            if (WriteFrame(peer, TextServiceProtocol.EncodeQueryFocus((ulong)before)))
                waiter.Wait(waitMs);
        } finally {
            focusWaiters.TryRemove(pid, out _);
        }
        return focusByPid.TryGetValue(pid, out var fresh) && fresh.ReceivedAtMs >= before ? fresh : null;
    }

    public bool SendMark(uint pid, ulong token, uint sequence, string text)
    {
        if (pid == 0 || !peers.TryGetValue(pid, out var peer)) return false;
        byte[]? frame = TextServiceProtocol.EncodeMark(token, sequence, text);
        return frame != null && WriteFrame(peer, frame);
    }

    public bool SendClear(uint pid, ulong token, uint sequence)
    {
        if (pid == 0 || !peers.TryGetValue(pid, out var peer)) return false;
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

    public void Dispose()
    {
        stop.Cancel();
        foreach (var peer in peers.Values) peer.Dispose();
        peers.Clear();
        focusByPid.Clear();
        stop.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ProcessIdToSessionId(uint pid, out uint sessionId);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientPid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr handle);
}
