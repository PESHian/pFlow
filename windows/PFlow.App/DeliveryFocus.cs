using System.Collections.Concurrent;

namespace PFlow.Windows;

internal interface ICursorChannel : ILiveTextChannel
{
    DeliveryFocus FocusState { get; }
    IEnumerable<long> Connections(uint pid);
    IEnumerable<uint> ServiceThreads(uint pid);
    uint ControlThread(IntPtr control);
}

// The add-on has one message window per UI thread, but the pipe reports no thread id.
// Only a unique pairing can overrule an accessibility range.
internal sealed class DeliveryFocus
{
    readonly ConcurrentDictionary<(long Peer, uint Context), (ulong Token, uint Sequence)> marks = new();

    readonly ConcurrentDictionary<TaskCompletionSource<TextServiceFocusReport>, long> waiters = new();

    // A cached focus event can have the same clock tick as the next request.
    internal TaskCompletionSource<TextServiceFocusReport> Ask(long peer)
    {
        var reply = new TaskCompletionSource<TextServiceFocusReport>();
        waiters[reply] = peer;
        return reply;
    }

    internal void Finish(TaskCompletionSource<TextServiceFocusReport> reply) => waiters.TryRemove(reply, out _);

    internal DeliveryFocus(ILiveTextChannel channel)
    {
        channel.FocusReceived += (peer, report) => {
            foreach (var (reply, connection) in waiters)
                if (connection == peer) reply.TrySetResult(report);
        };
        channel.AckReceived += (peer, ack) => {
            if (!ack.Ok || !ack.Cleared || ack.Leftover) return;
            foreach (var mark in marks)
                if (mark.Key.Peer == peer && mark.Value.Token == ack.TakeToken && mark.Value.Sequence < ack.Sequence)
                    marks.TryRemove(mark);
        };
        channel.ClientDisconnected += peer => {
            foreach (var key in marks.Keys)
                if (key.Peer == peer) marks.TryRemove(key, out _);
        };
    }

    internal void Mark(long peer, uint context, ulong token, uint sequence) =>
        marks[(peer, context)] = (token, sequence);

    internal bool Unambiguous(ICursorChannel channel, uint pid, IntPtr control, long reportingPeer, uint context)
    {
        if (channel.Connections(pid).Take(2).ToArray() is not [var peer] ||
            reportingPeer != peer) return false;
        if (channel.ServiceThreads(pid).Take(2).ToArray() is not [var thread] ||
            thread == 0 || thread != channel.ControlThread(control)) return false;
        return !marks.Keys.Any(k => k.Peer == peer && (k.Context == 0 || k.Context == context));
    }
}
