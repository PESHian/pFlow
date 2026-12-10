using PFlow.Core;
using PFlow.Windows;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;

// W028 fix round 1, in the private window station (its clipboard is the test's own): pFlow's clipboard
// writes are private to clipboard history and the cloud clipboard, the person's clipboard comes back
// without that marking, Ctrl+V never waits on a busy clipboard after the last check, a refused end-of-take
// replace ends in Collapse and the Copy card, and Collapse leaves a field that lost the focus alone.
internal static partial class Program
{
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();

    /// The registered privacy formats on the clipboard now, with their data ("" for an empty item); null when absent.
    static string?[] PrivacyFormats(IntPtr owner)
    {
        if (!Native.OpenClipboard(owner)) throw new Exception("Private clipboard was busy.");
        try {
            return ClipboardLease.Private.Select(p => {
                uint format = Native.RegisterClipboardFormat(p.Name);
                if (!IsClipboardFormatAvailable(format)) return null;
                IntPtr data = Native.GetClipboardData(format); long size = data == IntPtr.Zero ? -1 : (long)Native.GlobalSize(data).ToUInt64();
                if (size <= 0) return size == 0 ? "" : "?";
                var bytes = new byte[size]; var pointer = Native.GlobalLock(data); Marshal.Copy(pointer, bytes, 0, bytes.Length); Native.GlobalUnlock(data);
                return Convert.ToHexString(bytes);
            }).ToArray();
        } finally { Native.CloseClipboard(); }
    }

    /// W029 fix round 1: a paste into an app that did not answer keeps pFlow's words only while the app may still
    /// read them. The person's copy comes back once the app has answered again for a second, never before, never
    /// over a newer copy, and it is never dropped (0.1.29 S1 kept the words and freed the person's copy).
    static void NativeDeferredClipboard(IntPtr owner)
    {
        void Pump(int ms) { var clock = Stopwatch.StartNew(); while (clock.ElapsedMilliseconds < ms) { ClipboardLease.RestorePending(); Thread.Sleep(50); } }
        Clipboard.SetText("Fictional person's own copy");
        bool answers = false;
        using (var lease = new ClipboardLease(owner, true)) { lease.Put("Fictional dictated words."); lease.Defer(() => answers); }
        Check("a busy app's paste: the lease waits for its moment instead of dropping the person's copy", ClipboardLease.Pending.Count == 1 && Clipboard.GetText() == "Fictional dictated words.");
        Pump(1500);
        Check("while the app does not answer, pFlow's words stay on the clipboard", ClipboardLease.Pending.Count == 1 && Clipboard.GetText() == "Fictional dictated words.");
        answers = true; Pump(600);
        Check("an app that only just answered may still be pasting: the words stay a moment longer", ClipboardLease.Pending.Count == 1 && Clipboard.GetText() == "Fictional dictated words.");
        Pump(1200);
        Check("once the app has answered for a second, the person's copy comes back", ClipboardLease.Pending.Count == 0 && Clipboard.GetText() == "Fictional person's own copy");
        answers = false;
        using (var lease = new ClipboardLease(owner, true)) { lease.Put("Fictional dictated words."); lease.Defer(() => answers); }
        Clipboard.SetText("Fictional newer copy");
        answers = true; Pump(2000);
        Check("a newer copy made meanwhile is never overwritten, and the wait ends", ClipboardLease.Pending.Count == 0 && Clipboard.GetText() == "Fictional newer copy");
        Clipboard.SetText("Fictional person's own copy"); answers = false;
        using (var lease = new ClipboardLease(owner, true)) { lease.Put("Fictional dictated words."); lease.Defer(() => answers); }
        using (var next = new ClipboardLease(owner, true)) {
            next.Put("Fictional second take.");
            Check("a take during the wait takes over the person's copy (never backs up pFlow's words) and gives it back", ClipboardLease.Pending.Count == 0 && next.Restore() && Clipboard.GetText() == "Fictional person's own copy");
        }

        // Fix round 2: a second take that took the copy over and then ended before its words went on (a refused
        // check, Escape, a clipboard another program holds) gives it back to the waiting return (0.1.29 fix round 1
        // freed it): pFlow's first words stay while the app is silent, the person's copy is back once it answered.
        foreach (string exit in new[] { "focus changed", "Escape", "clipboard busy" }) {
            Clipboard.SetText("Fictional person's own copy"); answers = false;
            using (var lease = new ClipboardLease(owner, true)) { lease.Put("Fictional dictated words."); lease.Defer(() => answers); }
            string? ended = null; Thread? holder = null; using var release = new ManualResetEventSlim();
            try {
                using var second = new ClipboardLease(owner, true);
                if (ClipboardLease.Pending.Count != 0) throw new Exception("the second take did not take the copy over");
                if (exit == "focus changed") throw new InvalidOperationException("The focus changed. Your text is in History.");
                if (exit == "Escape") { using var escape = new CancellationTokenSource(); escape.Cancel(); escape.Token.ThrowIfCancellationRequested(); }
                using var held = new ManualResetEventSlim();
                holder = new Thread(() => { if (OpenClipboard(IntPtr.Zero)) { held.Set(); release.Wait(5000); CloseClipboard(); } else held.Set(); });
                holder.Start(); held.Wait(5000);
                second.Put("Fictional second take.");
            } catch (Exception error) when (error is InvalidOperationException or OperationCanceledException) { ended = error.Message; }
            finally { release.Set(); holder?.Join(5000); }
            Console.WriteLine($"second take ended before its words went on ({exit}): [{ended}] waiting={ClipboardLease.Pending.Count}");
            Check($"fix round 2, {exit}: the person's copy goes back to the waiting return, pFlow's first words stay on", ended != null && ClipboardLease.Pending.Count == 1 && ClipboardLease.Waiting && Clipboard.GetText() == "Fictional dictated words.");
            Pump(700);
            Check($"fix round 2, {exit}: while the app does not answer, the words stay", ClipboardLease.Pending.Count == 1 && Clipboard.GetText() == "Fictional dictated words.");
            answers = true; Pump(2000);
            Check($"fix round 2, {exit}: once the app has answered for a second, the person's copy is back and nothing waits", ClipboardLease.Pending.Count == 0 && !ClipboardLease.Waiting && Clipboard.GetText() == "Fictional person's own copy");
        }
        // Fix round 2, finding 2: a newer copy ends the wait at once, so Quit, the uninstaller and updates go ahead.
        Clipboard.SetText("Fictional person's own copy"); answers = false;
        using (var lease = new ClipboardLease(owner, true)) { lease.Put("Fictional dictated words."); lease.Defer(() => answers); }
        Check("a return still to make holds Quit and updates", ClipboardLease.Waiting);
        Clipboard.SetText("Fictional newer copy");
        Check("a newer copy ends the wait at once (no 30 s wait for Quit and updates), and stays", !ClipboardLease.Waiting && ClipboardLease.Pending.Count == 0 && Clipboard.GetText() == "Fictional newer copy");
    }

    static void NativeClipboardPrivacy(IntPtr owner)
    {
        Clipboard.SetText("Fictional person's own copy");
        Check("fixture: the person's own copy carries no privacy marking", PrivacyFormats(owner).All(x => x == null));
        using (var lease = new ClipboardLease(owner, true)) {
            lease.Put("Fictional dictated words.");
            var formats = PrivacyFormats(owner);
            Console.WriteLine("privacy formats during the paste: " + string.Join(", ", ClipboardLease.Private.Select((p, i) => p.Name + "=" + (formats[i] ?? "absent"))));
            Check("pFlow's words on the clipboard are kept out of clipboard history and the cloud clipboard (ExcludeClipboardContentFromMonitorProcessing, CanIncludeInClipboardHistory 0, CanUploadToCloudClipboard 0)",
                formats[0] == "00000000" && formats[1] == "00000000" && formats[2] == "00000000" && Clipboard.GetText() == "Fictional dictated words.");
            Check("the person's clipboard comes back exactly, without the marking", lease.Restore() && Clipboard.GetText() == "Fictional person's own copy" && PrivacyFormats(owner).All(x => x == null));
        }
        // The card's Copy and "Copy dictation to clipboard" go through the same write.
        ClipboardLease.KeepCopy(owner, "Fictional copied words.");
        Check("the Copy card's copy is private too", PrivacyFormats(owner) is [ "00000000", "00000000", "00000000" ] && Clipboard.GetText() == "Fictional copied words.");
        // A later take saves and restores that marked copy as it was, the marking included.
        using (var lease = new ClipboardLease(owner, true)) {
            lease.Put("Fictional next take.");
            Check("a later take puts pFlow's own marked copy back exactly", lease.Restore() && Clipboard.GetText() == "Fictional copied words." && PrivacyFormats(owner) is [ "00000000", "00000000", "00000000" ]);
        }

        // Fix round 2: Windows refuses one of the privacy formats. The words never go on the clipboard unmarked
        // (the marking is set first and the text is not set at all), and the person's clipboard comes back.
        {
            Clipboard.SetText("Fictional person's own copy");
            uint refusedFormat = Native.RegisterClipboardFormat(ClipboardLease.Private[1].Name); var set = ClipboardLease.SetData;
            ClipboardLease.SetData = (format, data) => format == refusedFormat ? IntPtr.Zero : set(format, data);
            using var lease = new ClipboardLease(owner, true); string? refused = null;
            try { lease.Put("Fictional words that must stay private."); } catch (InvalidOperationException error) { refused = error.Message; }
            finally { ClipboardLease.SetData = set; }
            bool textOn = Clipboard.ContainsText();
            Console.WriteLine($"privacy format refused: [{refused}] text on the clipboard={textOn}");
            Check("a refused privacy format: no text goes on the clipboard, the take is refused with the Copy card", refused != null && InsertionPrompt.Needed(refused, false) && !textOn);
            Check("a refused privacy format: the person's clipboard comes back", lease.Restore() && Clipboard.GetText() == "Fictional person's own copy");
        }

        // Another program holds the clipboard right after Put (clipboard history does): Ctrl+V goes out at once,
        // never after a wait that follows the last focus check.
        Clipboard.SetText("Fictional person's own copy");
        var sent = new List<Native.Input[]>(); var send = ClipboardLease.SendKeys;
        ClipboardLease.SendKeys = inputs => sent.Add(inputs);
        try {
            using var lease = new ClipboardLease(owner, true);
            lease.Put("Fictional dictated words.");
            using var held = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            var holder = new Thread(() => { if (OpenClipboard(IntPtr.Zero)) { held.Set(); release.Wait(5000); CloseClipboard(); } else held.Set(); });
            holder.Start(); held.Wait(5000);
            var clock = Stopwatch.StartNew(); string? refused = null;
            try { lease.DispatchPaste(); } catch (InvalidOperationException error) { refused = error.Message; }
            long took = clock.ElapsedMilliseconds;
            Console.WriteLine($"paste with the clipboard held elsewhere: {took} ms, keys sent {sent.Count}, refused [{refused}]");
            Check("a clipboard held by another program does not delay Ctrl+V after the last check (no wait, keys sent once)", took < 20 && refused == null && sent.Count == 1 && sent[0].Length == 4);
            // Still held when pFlow wants to set its words: the paste is refused (Copy card), nothing sent.
            using var second = new ClipboardLease(owner, false); string? busy = null; var wait = Stopwatch.StartNew();
            try { second.Put("Fictional words that must not go."); } catch (InvalidOperationException error) { busy = error.Message; }
            Console.WriteLine($"put with the clipboard held elsewhere: {wait.ElapsedMilliseconds} ms, [{busy}]");
            Check("a clipboard still held after half a second refuses before any check or key (Copy card)", busy != null && busy.StartsWith("The clipboard is busy.", StringComparison.Ordinal)
                && InsertionPrompt.Needed(busy, false) && wait.ElapsedMilliseconds is >= 400 and < 2000 && sent.Count == 1);
            release.Set(); holder.Join(5000);
            Check("the person's clipboard comes back after the held clipboard is free", lease.Restore() && Clipboard.GetText() == "Fictional person's own copy");
        } finally { ClipboardLease.SendKeys = send; }
    }

    static void NativeReplaceEnd() { }
    static void NativeRoundTwo() { }
}
