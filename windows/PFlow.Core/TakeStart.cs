namespace PFlow.Core;

/// W11c: pFlow listens from the key press. The microphone opens at the trigger, before the field lookup (150-300 ms in
/// LibreOffice Writer, W11b), so the first word is never cut off. Until the lookup lets the take go ahead, what the
/// microphone hears stays here, in memory only. `Keep` sends what was held, then every later block, to the take's file
/// and live words: each block once, in recorded order, also a block that arrives while the held ones are sent. `Drop`
/// forgets it all and keeps nothing more, so a refused or failed start writes nothing anywhere.
/// `Add` runs on the microphone's writer thread; `Keep` and `Drop` on any other.
public sealed class HeldAudio
{
    readonly object sync = new();
    List<byte[]>? held = [];
    Action<byte[]>? sink;

    /// Blocks waiting for the start's answer.
    public int Held { get { lock (sync) return held?.Count ?? 0; } }
    public bool Kept { get { lock (sync) return sink != null; } }

    /// One block from the microphone, in recorded order.
    public void Add(byte[] block)
    {
        lock (sync) {
            if (sink != null) sink(block);
            else held?.Add(block);
        }
    }

    /// The take goes ahead. A block that arrives meanwhile waits for the lock, so it follows the held ones. When `to`
    /// fails, nothing more is kept and the error goes to the caller (the start then fails).
    public void Keep(Action<byte[]> to)
    {
        lock (sync) {
            var blocks = held ?? throw new InvalidOperationException("This take's audio is no longer held.");
            held = null;
            foreach (var block in blocks) to(block);
            sink = to;
        }
    }

    /// The take does not go ahead (refused, failed or canceled): the held audio is forgotten and nothing more is kept.
    public void Drop() { lock (sync) { held = null; sink = null; } }
}

/// W11c: the activation key while a take starts. COM calls in the field lookup can pump messages, so the key's next
/// actions can run before the start is over. None of them starts a second take or shows a pFlow window then. What they
/// ask of this take is done once the start is over: a cancel cancels it, a stop ends it (the stop's own time counts for
/// the minimum), and a press after that stop keeps it going, as a press does once the take records (the 310 ms wait for
/// a double tap). A press with no stop before it is ignored.
public sealed class TakeStart
{
    /// A take shorter than this from the key press to the stop is not a take. Counted on the key's own times, so the
    /// field lookup (it can outlast a tap in LibreOffice) and the 310 ms wait after the release never count.
    public const int MinimumMs = 300;
    public bool Starting { get; private set; }
    TriggerAction after;
    long stoppedAt;

    /// False while a start runs: never a second take.
    public bool Begin()
    {
        if (Starting) return false;
        Starting = true; after = TriggerAction.None; stoppedAt = 0;
        return true;
    }

    /// An action that arrived during the start, with when its key event happened. Nothing is done now.
    public void Arrived(TriggerAction action, long at)
    {
        if (!Starting || after == TriggerAction.Cancel) return;
        if (action == TriggerAction.Cancel) after = action;
        else if (action == TriggerAction.Stop) { after = action; stoppedAt = at; }
        else if (action is TriggerAction.Start or TriggerAction.Continuous && after == TriggerAction.Stop) after = action;
    }

    /// The start is over: what the actions that arrived meanwhile ask of the take now, and when its stop came.
    public (TriggerAction Action, long StoppedAt) End()
    {
        var result = Starting ? (after, stoppedAt) : (TriggerAction.None, 0L);
        Starting = false; after = TriggerAction.None; stoppedAt = 0;
        return result;
    }

    /// Not a take: under MinimumMs from the key press to the stop, or under MinimumMs of recorded audio (a microphone
    /// that gave almost nothing).
    public static bool TooShort(long pressedAt, long stoppedAt, double recordedSeconds) =>
        stoppedAt - pressedAt < MinimumMs || recordedSeconds * 1000 < MinimumMs;
}

/// pFlow's start and stop sounds: quiet generated tones, 70 ms at 16 kHz (660 Hz to start, 440 Hz to stop), no system
/// sound and no file. W11c: the start sound plays at the key press, while pFlow already listens.
public static class CueSound
{
    public const int Rate = 16000, Count = 1120;
    public static short[] Pcm(bool start)
    {
        var samples = new short[Count];
        for (int i = 0; i < Count; i++) samples[i] = (short)(Math.Sin(2 * Math.PI * (start ? 660 : 440) * i / Rate) * 1000 * Math.Sin(Math.PI * i / Count));
        return samples;
    }
}
