namespace PFlow.Core;

/// W029 fix round 2: the person's copy (what pFlow saved from the clipboard before its words went on), from the save
/// until it is back on the clipboard or a newer copy made giving it back moot, however the take ends. The app's
/// ClipboardLease does the clipboard work under the clipboard lock (save, put, put back, free); this holds the copy and
/// decides who has it and when it goes back, so the checks run the same rule against a pretend clipboard. `T` is the
/// saved copy.
public abstract class ClipboardHold<T> : IDisposable where T : class
{
    /// The returns still to make: a paste into an app that did not answer (Defer) or a blocked restore. The app has
    /// one (ClipboardLease.Pending); each check makes its own.
    public sealed class Returns
    {
        internal readonly List<ClipboardHold<T>> Waiting = [];
        public int Count => Waiting.Count;
        /// Every 200 ms, with the clipboard's sequence number: a return that can no longer happen ends at once (Moot);
        /// the others give the person's copy back when their moment comes (a blocked one at once) and the lock allows.
        public void Tick(long now, uint clipboard)
        {
            foreach (var hold in Waiting.ToArray())
                if (hold.Moot(clipboard) || (hold.deferred == null || hold.deferred.Due(now, hold.appAnswers!)) && hold.Restore()) { Waiting.Remove(hold); hold.Release(); }
        }
        /// Quit, the uninstaller and an update wait only while a return is still to make: a newer copy on the clipboard,
        /// or the person's copy already back, ends the wait at once instead of after up to 30 s.
        public bool Any(uint clipboard)
        {
            foreach (var hold in Waiting.ToArray()) if (hold.Moot(clipboard)) { Waiting.Remove(hold); hold.Release(); }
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
    protected bool ExternalCopyPending { get; private set; }
    long externalStarted; uint? observedCopy;
    public void BeginExternalCopy(long now = 0) { externalStarted = now; observedCopy = null; ExternalCopyPending = true; Installed = true; InstalledSequence = SourceSequence; }
    // Only a transition seen during the immediate Ctrl+C poll can ever be adopted.
    public void SawExternalCopy(uint current) { if (ExternalCopyPending && current != SourceSequence) observedCopy ??= current; }
    public bool FinishExternalCopy(long now, bool sent, Func<bool> answers, Func<bool> inspect)
    {
        if (!ExternalCopyPending) return true;
        if (!sent || now - externalStarted >= ClipboardReturn.LimitMs) { AbandonExternalCopy(); return true; }
        bool responsive = answers(); // Never called from inside the clipboard lock.
        if (!inspect()) return false; // Locked clipboard: keep the saved copy until inspection is possible.
        if (ExternalCopyPending && responsive) AbandonExternalCopy();
        return !ExternalCopyPending;
    }
    protected bool InspectExternalCopy(uint current, bool targetOwner)
    {
        if (current == SourceSequence) return true;
        if (!ObserveExternalCopy(SourceSequence, current, targetOwner)) AbandonExternalCopy();
        return true;
    }
    public bool ObserveExternalCopy(uint before, uint current, bool targetOwner) {
        if (!ExternalCopyPending || before != SourceSequence || current == before || current != observedCopy || !targetOwner) return false;
        InstalledSequence = current; ExternalCopyPending = false; return true;
    }
    public void AbandonExternalCopy() { ExternalCopyPending = false; Installed = false; }
    protected virtual bool ResolveExternalCopy() => !ExternalCopyPending;
    Action? afterRestore;
    public void AfterRestore(Action action) { if (restored) action(); else afterRestore = action; }
    bool restored;
    DeferredRestore? deferred;
    Func<bool>? appAnswers;
    /// The waiting return whose copy this take took over: it gets it back if this take's words never go on.
    ClipboardHold<T>? from;

    /// `now` is the clipboard's sequence number as the take starts. Fix round 1: a return still waiting with pFlow's
    /// words on the clipboard holds the person's copy, and this take takes it over, so pFlow never saves its own words
    /// in the person's place. Otherwise the caller saves the clipboard into Copy.
    protected ClipboardHold(Returns returns, bool preserve, uint now)
    {
        this.returns = returns; Preserve = preserve;
        if (preserve && returns.Waiting.FirstOrDefault(waiting => waiting.Preserve && waiting.Installed && !waiting.restored && waiting.InstalledSequence == now) is { } earlier) {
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
    public void Keep() => restored = true;
    /// ClipboardReturn.Plan.WhenAppAnswers: the app may still read the clipboard, so pFlow's words stay; Dispose puts
    /// this in Returns until DeferredRestore says the app is done, then Restore.
    public void Defer(Func<bool> appAnswers, long now) { deferred = new DeferredRestore(now); this.appAnswers = appAnswers; }
    /// The person's copy back, unless a newer copy took the place of pFlow's words (never overwritten).
    public bool Restore()
    {
        if (!ResolveExternalCopy()) return false;
        if (!Installed || restored) return true;
        bool? back = PutBack(Copy!, InstalledSequence, out uint clipboard);
        if (back == null) { restored = true; return true; }
        InstalledSequence = clipboard; restored = back.Value;
        if (restored) { var action = afterRestore; afterRestore = null; action?.Invoke(); }
        return back.Value;
    }
    /// Under the clipboard lock: the copy back only while the clipboard is still `ours` (pFlow's words). Null when it is
    /// not (a newer copy); otherwise whether every item went back, with the sequence number the clipboard has after.
    protected abstract bool? PutBack(T copy, uint ours, out uint clipboard);
    protected abstract void Free(T copy);
    /// However the take ends. A return still to make waits in Returns. Fix round 2: a take that took over a waiting
    /// return's copy and ended before its words went on (a refused check, Escape, a busy or changed clipboard, any
    /// throw) gives the copy back to that return, which waits on as before: the same app, the same 30 s, never over a
    /// newer copy. Only a copy nobody needs any more is freed.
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
    void Release() { restored = true; if (Copy != null) Free(Copy); Copy = null; }
    /// Nothing left to give back: the copy is already back, or the clipboard no longer holds pFlow's words.
    bool Moot(uint clipboard) => !ExternalCopyPending && (restored || clipboard != InstalledSequence);
}
