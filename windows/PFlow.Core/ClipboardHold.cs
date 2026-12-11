namespace PFlow.Core;

public enum PutBackRule
{
    None,
    TargetAppRead,
    OtherReadAfterTimer,
    ReadBeforeKeyTimer,
    Timeout30s,
    StepATimer,
    Kept,
    NewerCopyMoot
}

public readonly record struct LazyHoldStep(
    bool RestoreNow,
    PutBackRule Rule,
    bool ShowNotTakenCard,
    bool CloseNotTakenCard);

/// Step B lazy clipboard offer state machine (identical on Windows, Mac and Linux).
/// A read before the key moves the take to Step A's timers. A read after the key by the target app
/// hastens put-back to TargetReadGraceMs (200 ms); an unnamed or other-app read only allows put-back
/// once Step A's timer has passed. With no read by NotTakenCardMs (5 s), the "not taken" card shows
/// and closes on a later read, on the next take, or on put-back at MaxHoldMs (30 s).
public sealed class LazyClipboardState(long targetAppId)
{
    public const long TargetReadGraceMs = 200;
    public const long NotTakenCardMs = 5_000;
    public const long MaxHoldMs = 30_000;

    readonly object gate = new();
    long? keySentAt;
    bool readBeforeKey;
    long? targetReadAt;
    bool otherReadSeen;
    bool stepAReady;
    bool cardShown;
    PutBackRule pendingRestore;

    public bool ReadBeforeKey { get { lock (gate) return readBeforeKey; } }
    public bool TargetReadSeen { get { lock (gate) return targetReadAt.HasValue; } }
    public bool CardShown { get { lock (gate) return cardShown; } }

    public void OnKeySent(long nowMs)
    {
        lock (gate) keySentAt ??= nowMs;
    }

    public void OnRead(long nowMs, long? readerAppId)
    {
        lock (gate) {
            if (keySentAt == null) {
                readBeforeKey = true;
                return;
            }
            if (readBeforeKey) return;
            if (readerAppId.HasValue && readerAppId.Value == targetAppId)
                targetReadAt ??= nowMs;
            else
                otherReadSeen = true;
        }
    }

    public void OnStepATimerReady()
    {
        lock (gate) stepAReady = true;
    }

    public LazyHoldStep Step(long nowMs)
    {
        lock (gate) {
            if (pendingRestore != PutBackRule.None) {
                bool close = cardShown;
                cardShown = false;
                return new(true, pendingRestore, false, close);
            }
            if (keySentAt == null) return new(false, PutBackRule.None, false, false);

            if (readBeforeKey) {
                if (!stepAReady) return new(false, PutBackRule.None, false, false);
                bool close = cardShown;
                cardShown = false;
                pendingRestore = PutBackRule.ReadBeforeKeyTimer;
                return new(true, pendingRestore, false, close);
            }

            if (targetReadAt.HasValue) {
                bool close = cardShown;
                cardShown = false;
                if (nowMs - targetReadAt.Value >= TargetReadGraceMs) {
                    pendingRestore = PutBackRule.TargetAppRead;
                    return new(true, pendingRestore, false, close);
                }
                return new(false, PutBackRule.None, false, close);
            }

            if (otherReadSeen) {
                bool close = cardShown;
                cardShown = false;
                if (stepAReady) {
                    pendingRestore = PutBackRule.OtherReadAfterTimer;
                    return new(true, pendingRestore, false, close);
                }
                return new(false, PutBackRule.None, false, close);
            }

            long elapsed = nowMs - keySentAt.Value;
            if (elapsed >= MaxHoldMs) {
                bool close = cardShown;
                cardShown = false;
                pendingRestore = PutBackRule.Timeout30s;
                return new(true, pendingRestore, false, close);
            }

            if (elapsed >= NotTakenCardMs && !cardShown) {
                cardShown = true;
                return new(false, PutBackRule.None, true, false);
            }

            return new(false, PutBackRule.None, false, false);
        }
    }

    public bool TakeCardClose()
    {
        lock (gate) {
            if (!cardShown) return false;
            cardShown = false;
            return true;
        }
    }

    public static string LogName(PutBackRule rule) => rule switch {
        PutBackRule.TargetAppRead => "target-app-read",
        PutBackRule.OtherReadAfterTimer => "other-read-step-a",
        PutBackRule.ReadBeforeKeyTimer => "read-before-key-step-a",
        PutBackRule.Timeout30s => "timeout-30s",
        PutBackRule.StepATimer => "step-a-timer",
        PutBackRule.Kept => "kept",
        PutBackRule.NewerCopyMoot => "newer-copy-moot",
        _ => "none"
    };
}

/// The person's copy (what pFlow saved from the clipboard before its words went on), from the save
/// until it is back on the clipboard or a newer copy made giving it back moot, however the take ends. The app's
/// ClipboardLease does the clipboard work under the clipboard lock (save, put, put back, free); this holds the copy and
/// decides who has it and when it goes back, so the checks run the same rule against a pretend clipboard. `T` is the
/// saved copy.
public abstract class ClipboardHold<T> : IDisposable where T : class
{
    /// The returns still to make: a lazy offer waiting for a read, a busy app's paste, or a blocked restore.
    /// The app has one (ClipboardLease.Pending); each check makes its own.
    public sealed class Returns
    {
        internal readonly List<ClipboardHold<T>> Waiting = [];
        public int Count => Waiting.Count;
        /// Every 200 ms, with the clipboard's sequence number: a return that can no longer happen ends at once (Moot);
        /// the others give the person's copy back when their moment comes and the lock allows.
        public void Tick(long now, uint clipboard)
        {
            foreach (var hold in Waiting.ToArray()) {
                if (hold.Moot(clipboard)) {
                    hold.CloseNotTakenIfShown();
                    hold.LogPutBack(PutBackRule.NewerCopyMoot);
                    Waiting.Remove(hold);
                    hold.Release();
                    continue;
                }
                if (hold.lazy != null) {
                    if (hold.deferred != null && hold.deferred.Due(now, hold.appAnswers!)) {
                        hold.lazy.OnStepATimerReady();
                        hold.deferred = null;
                    }
                    var step = hold.lazy.Step(now);
                    if (step.CloseNotTakenCard) hold.OnCloseNotTakenCard?.Invoke();
                    if (step.ShowNotTakenCard) hold.OnShowNotTakenCard?.Invoke();
                    if (step.RestoreNow && hold.RestoreWithRule(step.Rule)) {
                        Waiting.Remove(hold);
                        hold.Release();
                    }
                    continue;
                }
                if ((hold.deferred == null || hold.deferred.Due(now, hold.appAnswers!)) && hold.RestoreWithRule(PutBackRule.StepATimer)) {
                    Waiting.Remove(hold);
                    hold.Release();
                }
            }
        }
        /// Quit, the uninstaller and an update wait only while a return is still to make: a newer copy on the clipboard,
        /// or the person's copy already back, ends the wait at once instead of after up to 30 s.
        public bool Any(uint clipboard)
        {
            foreach (var hold in Waiting.ToArray()) if (hold.Moot(clipboard)) { hold.CloseNotTakenIfShown(); Waiting.Remove(hold); hold.Release(); }
            return Waiting.Count > 0;
        }
    }

    readonly Returns returns;
    /// "Copy dictation to clipboard" off: the person's copy is saved and comes back.
    protected bool Preserve { get; }
    /// The person's copy while this take holds it.
    protected T? Copy { get; set; }
    /// The clipboard the copy came from: pFlow's words go on only over it.
    protected uint SourceSequence { get; set; }
    /// pFlow's words went on (the clipboard was emptied for them).
    protected bool Installed { get; set; }
    /// The clipboard pFlow's words made (then the person's copy, once back).
    public uint InstalledSequence { get; protected set; }
    bool restored;
    bool loggedRule;
    DeferredRestore? deferred;
    Func<bool>? appAnswers;
    LazyClipboardState? lazy;
    /// The waiting return whose copy this take took over: it gets it back if this take's words never go on.
    ClipboardHold<T>? from;

    public Action? OnShowNotTakenCard { get; set; }
    public Action? OnCloseNotTakenCard { get; set; }
    public Action<PutBackRule>? OnPutBack { get; set; }
    public PutBackRule CompletedRule { get; private set; }
    public bool IsLazy => lazy != null;

    /// `now` is the clipboard's sequence number as the take starts. A return still waiting with pFlow's
    /// words on the clipboard holds the person's copy, and this take takes it over, so pFlow never saves its own words
    /// in the person's place. Otherwise the caller saves the clipboard into Copy.
    protected ClipboardHold(Returns returns, bool preserve, uint now)
    {
        this.returns = returns; Preserve = preserve;
        if (preserve && returns.Waiting.FirstOrDefault(waiting => waiting.Preserve && waiting.Installed && !waiting.restored && waiting.OwnsClipboard(now)) is { } earlier) {
            earlier.CloseNotTakenIfShown();
            Copy = earlier.Copy; earlier.Copy = null; earlier.restored = true; returns.Waiting.Remove(earlier);
            from = earlier; SourceSequence = now;
        }
    }
    /// A ready background copy never replaces a copy taken from a waiting return.
    protected bool Adopt(T ready, uint sequence, uint now)
    {
        if (Copy != null || sequence != now) { Free(ready); return Copy != null; }
        Copy = ready; SourceSequence = sequence; return true;
    }
    /// "Copy dictation to clipboard" on: pFlow's words stay.
    public void Keep()
    {
        CloseNotTakenIfShown();
        restored = true;
        LogPutBack(PutBackRule.Kept);
    }
    /// ClipboardReturn.Plan.WhenAppAnswers: the app may still read the clipboard, so pFlow's words stay; Dispose puts
    /// this in Returns until DeferredRestore says the app is done, then Restore.
    public void Defer(Func<bool> appAnswers, long now) { deferred = new DeferredRestore(now); this.appAnswers = appAnswers; }
    /// Begin Step B lazy tracking for this offer.
    public void BeginLazy(long targetAppId) => lazy = new LazyClipboardState(targetAppId);
    /// Record that the paste key is about to be sent (set BEFORE sending the key).
    public void MarkKeySent(long now) => lazy?.OnKeySent(now);
    /// Record a lazy clipboard format read (with the reader app ID when known, or null when unnamed).
    public void RecordRead(long now, long? readerAppId) => lazy?.OnRead(now, readerAppId);
    /// Record that Step A's post-paste timer has passed.
    public void MarkStepAReady() => lazy?.OnStepATimerReady();
    /// Update InstalledSequence after WM_RENDERFORMAT wrote a delayed format.
    protected void RecordRenderedSequence(uint sequence) => InstalledSequence = sequence;
    /// Evaluate the lazy state machine once at `now` (used by the paste path before handing off to Returns).
    public LazyHoldStep StepLazy(long now)
    {
        if (lazy == null) return new(false, PutBackRule.None, false, false);
        var step = lazy.Step(now);
        if (step.CloseNotTakenCard) OnCloseNotTakenCard?.Invoke();
        if (step.ShowNotTakenCard) OnShowNotTakenCard?.Invoke();
        return step;
    }
    /// The person's copy back, unless a newer copy took the place of pFlow's words (never overwritten).
    public bool Restore() => RestoreWithRule(PutBackRule.StepATimer);

    public bool RestoreWithRule(PutBackRule rule)
    {
        if (!Installed || restored) return true;
        bool? back = PutBack(Copy!, InstalledSequence, out uint clipboard);
        if (back == null) {
            CloseNotTakenIfShown();
            restored = true;
            LogPutBack(PutBackRule.NewerCopyMoot);
            return true;
        }
        InstalledSequence = clipboard; restored = back.Value;
        if (back.Value) {
            CloseNotTakenIfShown();
            LogPutBack(rule);
        }
        return back.Value;
    }

    /// Under the clipboard lock: the copy back only while the clipboard is still `ours` (pFlow's words). Null when it is
    /// not (a newer copy); otherwise whether every item went back, with the sequence number the clipboard has after.
    protected abstract bool? PutBack(T copy, uint ours, out uint clipboard);
    protected abstract void Free(T copy);
    /// Override on platforms where clipboard owner identity can be checked alongside the sequence number.
    protected virtual bool OwnsClipboard(uint clipboard) => clipboard == InstalledSequence;
    protected virtual void OnReleased() { }

    /// However the take ends: a return still to make waits in Returns. A take that took over a waiting return's copy
    /// and ended before its words went on gives the copy back to that return, which waits on as before.
    public void Dispose()
    {
        if (Preserve && Installed && !restored) { if (!returns.Waiting.Contains(this)) returns.Waiting.Add(this); return; }
        if (from is { } earlier && !Installed && Copy != null) {
            earlier.Copy = Copy; Copy = null; earlier.restored = false; returns.Waiting.Add(earlier); from = null;
            return;
        }
        Release();
    }
    /// The return is over (the copy is back, kept, or moot): the saved copy is not needed any more.
    void Release()
    {
        CloseNotTakenIfShown();
        restored = true;
        if (Copy != null) Free(Copy);
        Copy = null;
        OnReleased();
    }
    void CloseNotTakenIfShown() { if (lazy?.TakeCardClose() == true) OnCloseNotTakenCard?.Invoke(); }
    void LogPutBack(PutBackRule rule)
    {
        if (loggedRule || rule == PutBackRule.None) return;
        loggedRule = true;
        CompletedRule = rule;
        OnPutBack?.Invoke(rule);
    }
    /// Nothing left to give back: the copy is already back, or the clipboard no longer holds pFlow's words.
    bool Moot(uint clipboard) => restored || !OwnsClipboard(clipboard);
}
