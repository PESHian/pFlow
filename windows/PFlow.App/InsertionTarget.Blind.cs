using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
namespace PFlow.Windows;

internal sealed partial class InsertionTarget
{
    internal async Task<string> DeliverStandInOverLive(string final, LiveBlindKeyField field, IntPtr owner, bool keep, CancellationToken cancel)
    {
        using var lease = Lease(owner, false);
        bool Safe() {
            try { return !cancel.IsCancellationRequested && field.Safe; }
            catch (Exception error) when (error is InvalidOperationException or ElementNotAvailableException or COMException) { return false; }
        }
        int selected = 0, copiedLength = 0; long copyMs = 0;
        bool selectedKeys = false;
        bool match = false, busy = false, dispatched = false;
        string status = Pasted, guard = "none";
        IntPtr app = control != IntPtr.Zero ? control : foreground;
        try {
            guard = "validate";
            Validate();
            guard = "none";
            bool landed = await BlindLanding.Run(field.TypedText, final, Safe, n => {
                selected = n;
                for (int at = 0; at < n; at += 32) {
                    if (!Safe()) { guard = "focusOrInput"; return false; }
                    var keys = BlindLive.SelectKeys(Math.Min(32, n - at)).Select(k => Native.Key(k.Key, k.Up)).ToArray();
                    // Each batch contains Shift-up; never send cleanup keys to a different window.
                    bool sent = field.Send(keys);
                    selectedKeys |= field.LastSendDispatched;
                    if (!sent) { guard = "shortSend"; return false; }
                }
                return true;
            }, async () => {
                uint before = lease.CopySequence;
                if (Native.GetClipboardSequenceNumber() != before || !Safe()) { guard = "clipboardOrFocus"; return null; }
                var clock = Stopwatch.StartNew();
                Native.GetWindowThreadProcessId(foreground, out uint process);
                lease.BeginExternalCopy(process, app);
                bool copySent = field.Send(Native.Key(0x11), Native.Key(0x43), Native.Key(0x43, true), Native.Key(0x11, true));
                if (!copySent) {
                    guard = "shortSend";
                    if (!field.LastSendDispatched) { lease.FinishExternalCopy(false); return null; }
                }
                // Once copy was dispatched, finish its handoff even after cancellation.
                string? copied = null;
                do {
                    await Task.Delay(10);
                    if (Native.GetClipboardSequenceNumber() != before) {
                        lease.SawExternalCopy(Native.GetClipboardSequenceNumber());
                        try { copied = lease.AcceptExternalCopy(before); }
                        catch (InvalidOperationException) { guard = "clipboard"; }
                        break;
                    }
                } while (clock.ElapsedMilliseconds < 1000);
                lease.FinishExternalCopy();
                copyMs = clock.ElapsedMilliseconds;
                copiedLength = copied?.Length ?? 0;
                match = copied != null && BlindLive.Matches(copied, field.TypedText[^selected..]);
                if (!match && guard == "none") guard = copied == null ? "copyTimeout" : "copyMismatch";
                return copySent ? copied : null;
            }, async text => {
                if (!Safe()) throw new InvalidOperationException("The field changed. Your text is in History.");
                try { status = await Paste(lease, text, null, false, "path=blind replace standIn=yes", async () => {
                    await Task.Delay(300);
                    busy = !Answers(app, ReadBack.AnswerMs);
                    if (!busy) await Task.Delay(500);
                    return busy ? Pasted + BusyNote : Pasted;
                }, () => busy, () => Answers(app, ClipboardReturn.AskWaitMs), cancel,
                    dispatched: () => dispatched = true); }
                catch { if (dispatched) field.ReleaseModifiers(); throw; }
            }, () => field.Collapse(), async () => {
                // Paste owns deferred restoration when Chrome has not answered yet.
                if (busy && dispatched) return;
                bool restored = lease.Restore();
                for (int i = 0; !restored && i < 10; i++) { await Task.Delay(50); restored = lease.Restore(); }
                if (!restored) Log("blind clipboard restore pending");
            }, () => dispatched, () => selectedKeys && field.CleanupSafe);
            if (landed && keep) {
                if (busy) lease.AfterRestore(() => {
                    try { ClipboardLease.KeepCopy(owner, final); }
                    catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { Log("blind finished clipboard copy failed"); }
                });
                else {
                    try { ClipboardLease.KeepCopy(owner, final); }
                    catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { Log("blind finished clipboard copy failed"); }
                }
            }
            if (!landed && guard == "none") guard = "focusOrInput";
            return landed ? status : LiveInlineText.LiveLeft;
        } finally {
            Log($"typing.final mode=\"blind replace\" selected={selected} copiedLength={copiedLength} match={(match ? "yes" : "no")} copyMs={copyMs} guard={guard}");
        }
    }
}
