// Only OS boundaries are substituted: production Deliver, InsertOverSelection, Lease,
// TypeFallback, preparation and pipeline routing execute unchanged on Linux.
using PFlow.Core;
using PFlow.Windows;
internal static class DeliveryChecks
{
    internal static async Task Run(string root)
    {
        int checks = 0;
        foreach (bool refused in new[] { false, true }) {
            var docsStore = new StateStore(Path.Combine(root, "standin-" + refused));
            docsStore.Preferences.CopyDictationToClipboard = false;
            docsStore.Preferences.Cleanup = false; docsStore.Preferences.Paragraphs = false;
            docsStore.Preferences.Templates.Clear(); docsStore.Preferences.ActiveTemplateId = null;
            var docsPipeline = new DictationPipeline(docsStore, new Whisper(), new LocalTextModel());
            var docsPayload = await docsPipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var docs = new InsertionTarget("") { StandIn = StandInEditor.Matches(["about:blank", "https://docs.google.com/document/d/fictional"]), Changed = refused };
            ClipboardLease.NextReady = new ClipboardLease(); ClipboardLease.NewReads = 0; ClipboardLease.Used = null;
            InsertionTarget.PasteWrites = true;
            Phase last = Phase.Saved;
            try {
                var outcome = await docsPipeline.Deliver(docsPayload, 3, docs, IntPtr.Zero, (phase, _) => last = phase, default);
                Check(docs.Types == 0 && !ClipboardLease.LastTypeable, "stand-in zero typed keys or fallback");
                Check(docs.Pastes == (refused ? 0 : 1), "stand-in guarded single paste");
                Check(refused ? outcome.Prompt != null : outcome.Prompt == null && last == Phase.Inserted, "stand-in closes preview with no Copy card on success");
                if (!refused) Check(ReferenceEquals(ClipboardLease.NextReady, ClipboardLease.Used) && ClipboardLease.NewReads == 0, "stand-in retains clipboard lease");
            } finally { InsertionTarget.PasteWrites = false; }
        }
        foreach (bool saved in new[] { false, true }) {
            var store = new StateStore(Path.Combine(root, "stand-in-clipboard-" + saved));
            store.Preferences.CopyDictationToClipboard = false;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { StandIn = true };
            ClipboardLease.NextReady = saved ? new ClipboardLease() : null;
            InsertionTarget.PasteWrites = false;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default);
            Check(target.Pastes == 0 && target.Types == 0 && outcome.Prompt != null,
                saved ? "stand-in changed clipboard refuses without typing" : "stand-in clipboard save failure refuses without typing");
        }
        void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL delivery: " + name); checks++; }
        foreach (string route in new[] { "none", "saved", "spoken" }) foreach (bool ready in new[] { false, true }) {
            var store = new StateStore(Path.Combine(root, "delivery-" + route + ready));
            store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false; store.Preferences.CopyDictationToClipboard = false;
            store.Preferences.Templates.Clear();
            var template = new DictationTemplate { Name = route == "saved" ? "Saved layout" : "Spoken layout", Sections = [new() { IncludeFullDictation = true }] };
            // Render fixture distinguishes the two template outputs; Shape selects the template.
            store.Preferences.Templates.Add(template);
            store.Preferences.ActiveTemplateId = route == "saved" ? template.Id : null;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape(route == "spoken" ? "Template Spoken layout. Harbor lights." : "Harbor lights.", root, (_, _) => {}, default);
            Check(payload.Text == (route == "none" ? "Harbor lights." : template.Name + "\nHarbor lights."), route + " actual preparation");
            var target = new InsertionTarget("harbor lights");
            ClipboardLease.NextReady = ready ? new ClipboardLease() : null; ClipboardLease.NewReads = 0; ClipboardLease.Used = null;
            var result = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default,
                new LiveTyping(_ => (LiveFinal.Replace, null), () => true, () => (LiveCancel.Removed, null), () => true, () => new OwnedWords(0, "harbor lights")));
            Check(result.Prompt == null && result.Status.StartsWith("Inserted"), route + " no card");
            Check(target.Next!.Value == InsertionTarget.OneLine(payload.Text) && target.Next.Types == 1, route + " finished text once");
            Check(ClipboardLease.NewReads == 0 && (!ready || ReferenceEquals(ClipboardLease.NextReady, ClipboardLease.Used)), "selection retained prepared clipboard (including null)");
            Check(ClipboardLease.LastTypeable, "live multiline may type after clipboard timeout");
        }
        foreach (string text in new[] { "Already finished.", "- First item\n- Second item", "First paragraph.\n\nSecond paragraph." }) {
            var target = new InsertionTarget(InsertionTarget.OneLine(text));
            target.ClipboardPrepared = true;
            var status = await target.InsertOverSelection(text, new OwnedWords(0, target.Value), IntPtr.Zero, false, default);
            Check(status.StartsWith("Inserted") && target.Next!.Types == 0, "already finished is success without retype");
            target = new InsertionTarget(InsertionTarget.OneLine(text)) { Changed = true, ClipboardPrepared = true };
            try { await target.InsertOverSelection(text, new OwnedWords(0, target.Value), IntPtr.Zero, false, default); throw new Exception("Changed field accepted"); }
            catch (InvalidOperationException) { Check(true, "changed field still refused"); }
        }
        foreach (string residue in new[] { "", "\n", "\u200B" }) foreach (bool nbsp in new[] { false, true }) {
            const string finished = "- First item\n- Second item";
            string shown = InsertionTarget.OneLine(finished).Replace(' ', nbsp ? '\u00A0' : ' ') + residue;
            var target = new InsertionTarget(shown);
            if (residue.Length > 0) target.BeganEmpty();
            var store = new StateStore(Path.Combine(root, "finished-" + checks));
            store.Preferences.CopyDictationToClipboard = false;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            ClipboardLease.NextReady = null;
            int collapsed = 0; bool selected = false;
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var result = await pipeline.Deliver(payload with { Text = finished, Rtf = null }, 3, target, IntPtr.Zero, (_, _) => {}, default,
                new LiveTyping(_ => (LiveFinal.Replace, null), () => true, () => (LiveCancel.Removed, null),
                    () => { collapsed++; selected = false; return true; },
                    () => { selected = true; return new OwnedWords(0, shown); }));
            Check(result.Prompt == null && result.Status.StartsWith("Inserted"), "finished residue/nbsp no card");
            Check(target.Next!.Types == 0 && target.Next.Value == shown, "finished residue/nbsp no retype");
            Check(collapsed == 1 && !selected, "successful no-op ends owned selection");
        }
        foreach (bool paste in new[] { false, true }) foreach (string? after in new string?[] { null, "unconfirmed", "throw", "cancel" }) {
            var store = new StateStore(Path.Combine(root, "written-selection-" + paste + (after ?? "success")));
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights glow tonight.", root, (_, _) => {}, default);
            var target = new InsertionTarget("live words");
            int collapsed = 0;
            InsertionTarget.AfterWrite = after; InsertionTarget.PasteWrites = paste;
            ClipboardLease.NextReady = new ClipboardLease();
            try {
                var result = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default,
                    new LiveTyping(_ => (LiveFinal.Replace, null), () => true, () => (LiveCancel.Removed, null),
                        () => { collapsed++; return true; }, () => new OwnedWords(0, "live words")));
                if (after == null) Check(result.Prompt == null && result.Status.StartsWith("Inserted"), "real replace no card");
                Check(after != "cancel", "post-write cancellation propagated");
            } catch (OperationCanceledException) { Check(after == "cancel", "post-write cancellation propagated"); }
            finally { InsertionTarget.AfterWrite = null; InsertionTarget.PasteWrites = false; }
            Check(paste ? target.Next!.Pastes == 1 && target.Next.Types == 0 : target.Next!.Types == 1 && target.Next.Pastes == 0, "real replace wrote once");
            Check(collapsed == 0, "real replace preserves later person selection: " + (after ?? "success"));
        }
        foreach (bool canceled in new[] { false, true }) {
            var store = new StateStore(Path.Combine(root, "selection-end-" + canceled));
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("live words") { Changed = true };
            int collapsed = 0;
            try {
                await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default,
                    new LiveTyping(_ => (LiveFinal.Replace, null), () => true, () => (LiveCancel.Removed, null),
                        () => { collapsed++; return true; },
                        () => canceled ? throw new OperationCanceledException() : new OwnedWords(0, "live words")));
                Check(!canceled, "cancellation propagated");
            } catch (OperationCanceledException) { Check(canceled, "cancellation propagated"); }
            Check(collapsed == 1, "refusal/cancellation ends owned selection");
        }
        Console.WriteLine($"delivery: {checks} production path checks passed");
    }
}
namespace System.Windows.Automation {
    internal sealed class ValuePattern { internal static readonly object Pattern = new(); internal ValuePattern Current => this; internal bool IsReadOnly => false; }
}
namespace PFlow.Windows {
    internal interface IInsertionTarget {
        bool CanInsert { get; } string ApplicationName { get; } string ApplicationId { get; }
        Task<string> Insert(string text, IntPtr owner, bool keep, CancellationToken cancel, string? rtf = null);
        Task<string> InsertOverSelection(string text, OwnedWords own, IntPtr owner, bool keep, CancellationToken cancel, string? rtf = null, SelectionWrite? write = null);
    }
    internal sealed partial class InsertionTarget(string initial) : IInsertionTarget {
        internal string Value = initial; internal int Types, Pastes; internal bool Changed; internal InsertionTarget? Next;
        internal ClipboardLease? PreparedClipboard; internal bool ClipboardPrepared;
        internal Func<string, IntPtr, bool, CancellationToken, Task<string>>? BlindFinish;
        bool standIn => StandIn;
        internal bool StandIn;
        internal bool CanType(string text) => !StandIn && TypingSafe(false, text);
        readonly string before = initial; readonly int start = 0, length = initial.Length; readonly bool readable = true, cut = false, placeholder = false;
        readonly object? weak = null; readonly int[] runtimeId = [1]; readonly IntPtr control = IntPtr.Zero, foreground = IntPtr.Zero;
        readonly bool Win32 = false; readonly FakeElement element = new();
        OwnedWords? own; EditorPlaceholder.Start? emptyEditor; bool emptyEditorRead;
        EditorPlaceholder.Start? EmptyEditor => emptyEditorRead ? emptyEditor : null;
        FieldState State => new(0, 0, "1", before, start, length);
        public bool CanInsert => true; public string ApplicationName => "Fictional browser"; public string ApplicationId => "fictional"; internal string Kind => "fixture";
        internal static string? AfterWrite; internal static bool PasteWrites;
        internal static Action<bool>? Landing { get; set; }
        internal const string SavedToHistory = "Saved to History", Unreachable = "Unreachable", Unconfirmed = "Unconfirmed", PlainOnly = "Inserted as plain text";
        internal const string Pasted = "Pasted into the app; pFlow could not check it.", BusyNote = " Busy";
        internal static bool WentInUnchecked(string status) => status.StartsWith(Pasted, StringComparison.Ordinal);
        internal InsertionTarget Capture() => Next = new(Value) { Changed = Changed, emptyEditor = emptyEditor, emptyEditorRead = emptyEditorRead };
        internal void BeganEmpty() { emptyEditor = new EditorPlaceholder.Start(null); emptyEditorRead = true; }
        bool SameWindow(InsertionTarget other) => true;
        internal int Validations;
        void Validate() { Validations++; if (Changed || own?.Mismatch(Value, start, length) != null) throw new InvalidOperationException("Field changed"); }
        void Ready(bool keys) => Validate();
        void Log(string message) { }
        FieldState ValidatePaste() => State;
        void ValidateFocus() => Validate();
        string Read() => Value;
        static bool Answers(IntPtr app, uint ms) => BlindNative.Mode != "busy";
        static bool ApplyPlainValue(FakeElement e, System.Windows.Automation.ValuePattern p, string value, int caret, Action validate) => throw new Exception("Unexpected Win32 path");
        string Unmatched(string a, string b) => "Unmatched";
        public Task<string> Insert(string text, IntPtr owner, bool keep, CancellationToken cancel, string? rtf = null) => StandIn ? DeliverStandIn(text, owner, keep, cancel, rtf) : Deliver(text, owner, keep, cancel, rtf);
        Task<string> TypeUnicode(string text, string expected, CancellationToken cancel) {
            Validate(); Types++; Value = expected;
            Wrote();
            if (AfterWrite == "throw") throw new InvalidOperationException("Fictional restore failure");
            if (AfterWrite == "cancel") throw new OperationCanceledException();
            // Production ReadBack rejects unchanged text. The no-op success must happen before here.
            return Task.FromResult(AfterWrite == "unconfirmed" ? "Unconfirmed" : expected == before ? "Nothing landed" : "Inserted");
        }
        void Wrote() {
            if (selectionWrite != null) selectionWrite.Written = true;
        }
        Task<(string Status, bool Late)> Confirm(string expected, int ms, bool pasted, string beforeText) => Task.FromResult(("Inserted", false));
        async Task<string> Paste(ClipboardLease lease, string text, string? rtf, bool keep, string log,
            Func<Task<string>> confirm, Func<bool> busy, Func<bool> answers, CancellationToken cancel,
            Func<Payload>? refresh = null, Func<string, Task<string>>? fallback = null, Action? dispatched = null) {
            ClipboardLease.Used = lease;
            if (PasteWrites) {
                Validate(); cancel.ThrowIfCancellationRequested();
                Pastes++; Value = Prepare(State, text).Expected; Wrote(); dispatched?.Invoke();
                BlindNative.Paste(text);
                if (AfterWrite == "throw") throw new InvalidOperationException("Fictional restore failure");
                if (AfterWrite == "cancel") throw new OperationCanceledException();
                var confirmed = await confirm();
                BlindNative.Deferred = busy();
                return AfterWrite == "unconfirmed" ? "Unconfirmed" : confirmed;
            }
            // A clipboard changed after Ready. Exercise the real delivery fallback callback.
            if (fallback == null) throw new InvalidOperationException("No safe fallback");
            return await fallback(text);
        }
    }
    internal sealed class FakeElement { internal bool TryGetCurrentPattern(object pattern, out object value) { value = null!; return false; } }
    internal sealed class ClipboardLease : IDisposable {
        internal static ClipboardLease? NextReady, Used; internal static bool LastTypeable, LastKeep; internal static int NewReads;
        internal ClipboardLease() { }
        internal ClipboardLease(IntPtr owner, bool restore) { NewReads++; throw new InvalidOperationException("Unexpected synchronous clipboard read"); }
        internal static ClipboardCapture<ClipboardLease>? BeginCapture(bool skip) => null;
        internal static Task<ClipboardLease?> Ready(IntPtr owner, bool keep, bool typeable, ClipboardCapture<ClipboardLease>? capture, CancellationToken cancel) { LastKeep = keep; LastTypeable = typeable; return Task.FromResult(NextReady); }
        Action? afterRestore;
        internal void AfterRestore(Action action) => afterRestore = action;
        internal void CompleteDeferred() { Restore(); afterRestore?.Invoke(); }
        internal uint CopySequence => BlindNative.Sequence;
        internal void BeginExternalCopy(uint process, IntPtr window) { }
        internal void SawExternalCopy(uint current) { }
        internal void FinishExternalCopy(bool sent = true) { }
        internal string? AcceptExternalCopy(uint before, uint after) => AcceptExternalCopy(before);
        internal string? AcceptExternalCopy(uint before) => BlindNative.Copied;
        internal bool Restore() { BlindNative.Clipboard = "marker"; return true; }
        internal static void KeepCopy(IntPtr owner, string text) { if (BlindNative.Mode == "keepBusy") throw new InvalidOperationException(); BlindNative.Clipboard = text; }
        public void Dispose() { }
    }
}
