using PFlow.Core;
using PFlow.Windows;
using System.Runtime.InteropServices;

internal static class BlindNativeChecks
{
    internal static async Task Run()
    {
        int count = 0;
        foreach (string mode in new[] { "replace", "append", "identical", "mismatch", "readonly", "partial", "postPasteThrow", "cancel", "readonly-identical", "readonly-append", "safeException", "busy", "focusAfterBatch", "cancelBeforeBatch", "keepBusy" })
        foreach (bool keep in new[] { false, true }) {
            BlindNative.Reset(mode);
            var field = new LiveBlindKeyField();
            string typed = field.TypedText, final = mode.EndsWith("identical") ? typed : mode.EndsWith("append") ? typed + " today." : "Fictional finished text.";
            var target = new InsertionTarget("") { StandIn = true, ClipboardPrepared = true, PreparedClipboard = new ClipboardLease() };
            InsertionTarget.PasteWrites = true;
            InsertionTarget.AfterWrite = mode == "postPasteThrow" ? "throw" : null;
            string? result = null;
            using var cancel = new CancellationTokenSource();
            BlindNative.Cancel = mode is "cancel" or "cancelBeforeBatch" ? cancel.Cancel : null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { result = await target.DeliverStandInOverLive(final, field, IntPtr.Zero, keep, cancel.Token); }
            catch (InvalidOperationException) when (mode == "postPasteThrow") { }
            if (target.Validations > 3) throw new Exception("Heavy per-batch validation");
            if (mode == "busy") ClipboardLease.Used!.CompleteDeferred();
            bool success = mode is "replace" or "append" or "identical" or "busy" or "keepBusy";
            if (success && (BlindNative.Doc != final || result != InsertionTarget.Pasted + (mode == "busy" ? InsertionTarget.BusyNote : "") || BlindNative.Clipboard != (keep && mode != "keepBusy" ? final : "marker"))) throw new Exception("Production blind success: " + mode);
            if (success && mode != "busy" && clock.ElapsedMilliseconds < 750) throw new Exception("Clipboard restored before paste settled");
            if (mode == "busy" && !BlindNative.Deferred) throw new Exception("Busy clipboard was not deferred");
            if (!success && mode != "postPasteThrow" && (result != LiveInlineText.LiveLeft || BlindNative.Clipboard != "marker" || BlindNative.Pastes != 0)) throw new Exception("Production blind refusal: " + mode);
            if (mode == "cancelBeforeBatch" && BlindNative.Rights != 0) throw new Exception("Cleanup arrow without selection");
            if (mode == "partial" && BlindNative.Rights != 1 || mode == "postPasteThrow" && BlindNative.Rights != 0) throw new Exception("Production blind cleanup: " + mode);
            count++;
        }
        InsertionTarget.AfterWrite = null;
        Console.WriteLine($"production blind landing: {count} checks PASS");
    }
}
namespace PFlow.Windows
{
    internal static class BlindNative
    {
        internal static string Mode = "", Doc = "", Clipboard = "", Copied = "";
        internal static uint Sequence;
        internal static int Selection, Batches, Rights, Pastes;
        internal static bool Deferred;
        internal static Action? Cancel;
        internal static void Reset(string mode) { Mode = mode; Doc = new string('a', 70) + " fictional words"; Clipboard = "marker"; Copied = ""; Sequence = 10; Selection = Batches = Rights = Pastes = 0; Cancel = null; Deferred = false; }
        internal static void Paste(string text) { Pastes++; Doc = Doc[..(Doc.Length - Selection)] + text; Selection = 0; Clipboard = text; }
    }
    internal sealed class LiveBlindKeyField
    {
        internal string TypedText => new string('a', 70) + " fictional words";
        int safeReads;
        internal bool Safe { get { if (BlindNative.Mode == "cancelBeforeBatch" && ++safeReads == 2) BlindNative.Cancel?.Invoke(); return BlindNative.Mode == "focusAfterBatch" && BlindNative.Batches > 0 ? false : BlindNative.Mode == "safeException" && BlindNative.Batches > 0 ? throw new COMException() : true; } }
        internal bool CleanupSafe => BlindNative.Mode != "focusAfterBatch";
        internal void ReleaseModifiers() { }
        internal void Collapse() { BlindNative.Rights++; BlindNative.Selection = 0; }
        internal bool LastSendDispatched { get; private set; }
        internal bool Send(params Native.Input[] keys) {
            LastSendDispatched = true;
            if (keys.Any(k => k.Key == 0x25)) {
                BlindNative.Batches++;
                if (BlindNative.Mode == "partial" && BlindNative.Batches == 2) return false;
                BlindNative.Selection += keys.Count(k => k.Key == 0x25 && !k.Up);
            }
            if (keys.Any(k => k.Key == 0x43)) {
                BlindNative.Copied = (BlindNative.Mode == "mismatch" || BlindNative.Mode.StartsWith("readonly")) ? "unrelated" : BlindNative.Doc[^BlindNative.Selection..];
                BlindNative.Clipboard = BlindNative.Copied; BlindNative.Sequence += 4; BlindNative.Cancel?.Invoke();
            }
            return true;
        }
    }
    internal static class Native
    {
        internal record struct Input(ushort Key, bool Up);
        internal static Input Key(ushort key, bool up = false) => new(key, up);
        internal static void Send(params Input[] keys) { if (BlindNative.Mode == "focusAfterBatch") throw new Exception("Key sent to unfocused window"); }
        internal static uint GetClipboardSequenceNumber() => BlindNative.Sequence;
        internal static uint GetWindowThreadProcessId(IntPtr window, out uint process) { process = 42; return 1; }
    }
}
namespace System.Windows.Automation { public class ElementNotAvailableException : Exception { } }
