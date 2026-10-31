namespace PFlow.Core;

/// W11c: pFlow listens from the key press. The microphone opens at the trigger, before the field lookup (150-300 ms in
/// LibreOffice Writer, W11b), so the first word is never cut off. Until the lookup lets the take go ahead, what the
/// microphone hears stays here, in memory only. `Keep` sends what was held, then every later block, to the take's file
/// and live words: each block once, in recorded order, also a block that arrives while the held ones are sent. `Drop`
/// forgets it all and keeps nothing more, so a refused or failed start writes nothing anywhere.
/// W11d: what is held has a bound, `LimitBytes` (10 s). A start still not over by then has hung: the held audio is
/// dropped, nothing more is held, `Add` answers false (the microphone stops listening), and `Keep` refuses the take
/// with `TooSlow`, so it fails visibly and writes nothing.
/// `Add` runs on the microphone's writer thread; `Keep` and `Drop` on any other.
public sealed class HeldAudio
{
    /// 10 s of the recorder's audio. The field lookup at a take's start takes well under 1 s (LibreOffice Writer's
    /// first look, the slowest measured, about 0.3 s).
    public const int LimitBytes = 10 * 1000 * TakeStart.BytesPerMs;
    public const string TooSlow = "The app took too long to answer, so pFlow stopped listening. Try again.";
    readonly object sync = new();
    List<byte[]>? held = [];
    int heldBytes;
    bool overflowed;
    Action<byte[]>? sink;

    /// Blocks waiting for the start's answer.
    public int Held { get { lock (sync) return held?.Count ?? 0; } }
    public bool Kept { get { lock (sync) return sink != null; } }
    /// The start outlasted `LimitBytes`: nothing is held and the take cannot go ahead.
    public bool Overflowed { get { lock (sync) return overflowed; } }

    /// One block from the microphone, in recorded order. False once the start has held more than `LimitBytes`: the
    /// microphone should stop listening.
    public bool Add(byte[] block)
    {
        lock (sync) {
            if (sink != null) { sink(block); return true; }
            if (held == null) return !overflowed;
            if (heldBytes + block.Length > LimitBytes) { held = null; heldBytes = 0; overflowed = true; return false; }
            held.Add(block); heldBytes += block.Length;
            return true;
        }
    }

    /// The take goes ahead. A block that arrives meanwhile waits for the lock, so it follows the held ones. When `to`
    /// fails, nothing more is kept and the error goes to the caller (the start then fails).
    public void Keep(Action<byte[]> to)
    {
        lock (sync) {
            if (overflowed) throw new TimeoutException(TooSlow);
            var blocks = held ?? throw new InvalidOperationException("This take's audio is no longer held.");
            held = null; heldBytes = 0;
            foreach (var block in blocks) to(block);
            sink = to;
        }
    }

    /// The take does not go ahead (refused, failed or canceled): the held audio is forgotten and nothing more is kept.
    public void Drop() { lock (sync) { held = null; heldBytes = 0; sink = null; } }
}

/// W11c: the activation key while a take starts. COM calls in the field lookup can pump messages, so the key's next
/// actions can run before the start is over. None of them starts a second take or shows a pFlow window then. What they
/// ask of this take is done once the start is over: a cancel cancels it, a stop ends it (the stop's own time counts for
/// the minimum), and a press after that stop keeps it going, as a press does once the take records (the 310 ms wait for
/// a double tap). A press with no stop before it is ignored.
/// W11d: a take keeps no audio from later than its stop's own time plus that wait (KeptBytes), however long the start
/// ran; a stop that came during the start finishes the take that long after the stop, or at the start's end when that
/// is later (FinishWaitMs).
public sealed class TakeStart
{
    /// A take shorter than this from the key press to the stop is not a take. Counted on the key's own times, so the
    /// field lookup (it can outlast a tap in LibreOffice) and the 310 ms wait after the release never count.
    public const int MinimumMs = 300;
    /// After a stop the take waits this long for a second press (a double tap into hands-free, or held again), which
    /// keeps it going (Trigger: a double tap's second press comes within 300 ms of the release).
    public const int StopWaitMs = 310;
    /// The recorder's audio: 16 kHz, 16-bit, mono.
    public const int BytesPerMs = 32;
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
        else if (action is TriggerAction.Start or TriggerAction.Continuous && after == TriggerAction.Stop) { after = action; stoppedAt = 0; }
    }

    /// The start is over: what the actions that arrived meanwhile ask of the take now, and when its stop came (0 unless
    /// the action is that stop: a press after a stop takes the stop's time away with it).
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

    /// W11d: how long a take whose stop came during the start still waits once the start is over (at `now`): until
    /// StopWaitMs after the stop's own time, and not at all when that is past. A stop with no time waits the whole
    /// StopWaitMs, as a stop after the start does.
    public static int FinishWaitMs(long stoppedAt, long now) =>
        stoppedAt <= 0 ? StopWaitMs : (int)Math.Clamp(stoppedAt + StopWaitMs - now, 0, StopWaitMs);

    /// W11d: how many bytes of the recording a take keeps: none from later than its stop's own time plus StopWaitMs,
    /// counted from when the microphone opened (both on Environment.TickCount64's clock). Words said before the stop
    /// are always kept; what the microphone heard while a long field lookup ran on after the release is not. A stop or
    /// an opening with no time keeps everything (long.MaxValue), as before.
    public static long KeptBytes(long openedAt, long stoppedAt) =>
        openedAt <= 0 || stoppedAt <= 0 ? long.MaxValue : Math.Max(0, stoppedAt + StopWaitMs - openedAt) * BytesPerMs;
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
