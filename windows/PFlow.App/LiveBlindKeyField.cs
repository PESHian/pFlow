using System.Windows.Automation;

namespace PFlow.Windows;

internal sealed class LiveBlindKeyField : IBlindLiveTextField
{
    readonly LiveKeyField guard;
    readonly InputWatch? takeWatch = LiveKeyField.TakeWatch;
    readonly uint process;
    public string TypedText { get; private set; } = "";
    public bool Uncertain { get; private set; }
    public bool LastReplaceSentKeys { get; private set; }
    public string Method => "blind keys";
    public string LineBreak => " ";
    public bool AppendOnly => true;
    public bool ReadyToWrite => guard.ReadyToWrite;
    internal LiveBlindKeyField(AutomationElement element, IntPtr window, uint process)
    {
        this.process = process;
        guard = new LiveKeyField(element, window, LiveTextField.FocusedControl(window), LiveTextField.TargetAboveUs(process));
    }
    internal bool Safe => BlindLive.CanLand(Uncertain, PersonActedDuringTake(), guard.Unsafe() == null);
    public bool PersonActedDuringTake() => takeWatch?.ActedSoFar() ?? true;
    public bool PersonActedSinceSelect() => PersonActedDuringTake();
    public bool CanWriteRanges() => !Uncertain && !PersonActedDuringTake() && guard.Unsafe(false) == null && !LiveTextField.TargetAboveUs(process);
    public LiveFieldState State() => new(process, LiveFieldState.Target, false, true,
        CanWriteRanges() ? TypedText : null, CanWriteRanges() ? new TextSpan(TypedText.Length, 0) : null);
    public bool Replace(TextSpan range, string text)
    {
        LastReplaceSentKeys = false;
        if (range != new TextSpan(TypedText.Length, 0) || !BlindLive.Allowed(TypedText + text) || !Safe) return false;
        bool sent = guard.SendChecked(Native.UnicodeText(text));
        LastReplaceSentKeys = guard.LastReplaceSentKeys;
        if (!sent) { Uncertain = true; return false; }
        TypedText += text;
        return true;
    }
    public bool Select(TextSpan range) => false; // Only the guarded landing may select with keys.
    internal void Collapse() { if (CleanupSafe) guard.SendChecked(Native.Key(0x27), Native.Key(0x27, true)); }
    internal bool CleanupSafe => !PersonActedDuringTake() && guard.Unsafe() == null;
    internal void ReleaseModifiers() {
        if (guard.Unsafe(false) == null) {
            try { Native.Send(Native.Key(0x10, true), Native.Key(0x11, true)); }
            catch (InvalidOperationException) { }
        }
    }
    internal bool LastSendDispatched { get; private set; }
    internal bool Send(params Native.Input[] inputs)
    {
        LastSendDispatched = false;
        if (Uncertain || PersonActedDuringTake()) return false;
        if (!guard.SendChecked(inputs)) { LastSendDispatched = guard.LastSendDispatched; Uncertain = true; if (guard.LastSendDispatched) ReleaseModifiers(); return false; }
        LastSendDispatched = true;
        return true;
    }
}
