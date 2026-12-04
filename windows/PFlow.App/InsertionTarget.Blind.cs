namespace PFlow.Windows;

internal sealed partial class InsertionTarget
{
    internal async Task<string> DeliverStandInOverLive(string final, LiveBlindKeyField field, IntPtr owner, bool keep, CancellationToken cancel)
    {
        using var lease = Lease(owner, keep);
        string status = Pasted;
        bool Safe() {
            if (cancel.IsCancellationRequested || !field.Safe) return false;
            try { Validate(); return true; } catch (InvalidOperationException) { return false; }
        }
        int selected = 0, copiedLength = 0; long copyMs = 0; bool match = false;
        try {
            bool landed = await BlindLanding.Run(field.TypedText, final, Safe, n => {
                selected = n;
                // Each batch releases Shift, including a partially sent batch.
                for (int at = 0; at < n; at += 32) {
                    var keys = BlindLive.SelectKeys(Math.Min(32, n - at)).Select(k => Native.Key(k.Key, k.Up)).ToArray();
                    if (!Safe() || !field.Send(keys)) { Native.Send(Native.Key(0x10, true)); return false; }
                }
                return true;
            }, async () => {
                uint before = lease.CopySequence;
                if (Native.GetClipboardSequenceNumber() != before || !Safe()) return null;
                var clock = Stopwatch.StartNew();
                if (!field.Send(Native.Key(0x11), Native.Key(0x43), Native.Key(0x43, true), Native.Key(0x11, true))) { Native.Send(Native.Key(0x11, true)); return null; }
                uint after;
                do {
                    await Task.Delay(10, cancel);
                    after = Native.GetClipboardSequenceNumber();
                } while (after == before && clock.ElapsedMilliseconds < 1000);
                copyMs = clock.ElapsedMilliseconds;
                string? copied = lease.AcceptExternalCopy(before, after);
                copiedLength = copied?.Length ?? 0;
                match = copied != null && BlindLive.Matches(copied, field.TypedText[^selected..]);
                return copied;
            }, async text => {
                if (!Safe()) throw new InvalidOperationException("The field changed. Your text is in History.");
                // Existing paste checks the take watch immediately before Ctrl+V and returns the clipboard.
                status = await Paste(lease, text, null, keep, "path=blind replace standIn=yes", async () => {
                    await Task.Delay(300);
                    return Pasted;
                }, () => false, () => true, cancel);
            }, () => field.Send(Native.Key(0x27), Native.Key(0x27, true)), async () => {
                if (keep) return;
                bool restored = lease.Restore();
                for (int i = 0; !restored && i < 10; i++) { await Task.Delay(50); restored = lease.Restore(); }
                if (!restored) Log("blind clipboard restore pending");
            });
            return landed ? status : LiveInlineText.LiveLeft;
        } finally {
            Log($"typing.final mode=\"blind replace\" selected={selected} copiedLength={copiedLength} match={(match ? "yes" : "no")} copyMs={copyMs}");
        }
    }
}
