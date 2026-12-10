// Exercises production DictationPipeline, DictationPreparation, and InsertionTarget.DeliverTake on Linux.
using PFlow.Core;
using PFlow.Windows;

internal static class DeliveryChecks
{
    internal static async Task Run(string root)
    {
        int checks = 0;
        void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL delivery: " + name); checks++; }

        // 1. Healthy paste into unreadable field (Google Docs): one dispatch, zero typed keys, no card, unpadded History.
        {
            var store = new StateStore(Path.Combine(root, "healthy-unreadable"));
            store.Preferences.CopyDictationToClipboard = false;
            store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
            store.Preferences.Templates.Clear(); store.Preferences.ActiveTemplateId = null;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var spacing = new CaretSpacing();
            var target = new InsertionTarget("") { NextFacts = new DeliveryFacts(100, 500, 100, 500, FieldEditable: null) };
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease; ClipboardLease.NewReads = 0; ClipboardLease.KeptCopy = null;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: spacing);
            Check(outcome.Status == "Inserted" && outcome.Prompt == null, "healthy unreadable take has no card");
            Check(lease.Dispatches == 1 && lease.LastPutText == "Harbor lights. ", "one paste with sentence-end trailing space");
            Check(lease.Restored && !lease.Kept, "clipboard restored when CopyDictationToClipboard is off");
            Check(store.History[^1].Text == "Harbor lights.", "History stores unpadded text");
            Check(spacing.State == BeforeCaret.Space, "spacing fact remembers trailing space");
            Check(!ClipboardLease.LastTypeable && ClipboardLease.NewReads == 0, "no typed fallback and prepared lease reused");
        }

        // 2. CopyDictationToClipboard keeps unpadded words on clipboard.
        {
            var store = new StateStore(Path.Combine(root, "keep-unpadded"));
            store.Preferences.CopyDictationToClipboard = true;
            store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { NextFacts = new DeliveryFacts(100, 500, 100, 500, FieldEditable: null) };
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Prompt == null && lease.Dispatches == 1, "keep copy sends once with no card");
            Check(lease.Kept && lease.LastPutText == "Harbor lights.", "kept clipboard holds unpadded text");
        }

        // 3. Busy app defers restore and shows no card.
        {
            var store = new StateStore(Path.Combine(root, "busy-defer"));
            store.Preferences.CopyDictationToClipboard = false;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { NextFacts = new DeliveryFacts(100, 500, 100, 500, FieldEditable: null), BusyApp = true };
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Status == "Inserted" && outcome.Prompt == null && lease.Deferred && !lease.Restored, "busy app defers restore with no card");
        }

        // 4. All 7 refusals through production DictationPipeline + DeliverTake.
        var okFacts = new DeliveryFacts(100, 500, 100, 500, FieldEditable: true);
        var refusals = new (string Name, DeliveryFacts Facts, bool NullLease, DeliveryCard ExpectedCard, bool ExpectClipboard)[] {
            ("password", okFacts with { Password = true }, false, DeliveryCard.CopyOnly, false),
            ("terminal", okFacts with { TerminalOrRemoteReason = NoTypePlaces.Terminal }, false, DeliveryCard.CopyOnly, false),
            ("focus", okFacts with { FrontWindow = 999 }, false, DeliveryCard.ClipboardPaste, true),
            ("elevated", okFacts with { Elevated = true }, false, DeliveryCard.ClipboardPaste, true),
            ("keys-held", okFacts with { KeysStillHeld = true }, false, DeliveryCard.ClipboardPaste, true),
            ("clipboard", okFacts with { ClipboardUnavailable = true }, true, DeliveryCard.CopyOnly, false),
            ("composing", okFacts with { Composing = true }, false, DeliveryCard.ClipboardPaste, true),
            ("readonly", okFacts with { FieldEditable = false }, false, DeliveryCard.ClickAndPaste, true),
            ("menu-open", okFacts with { MenuOpen = true }, false, DeliveryCard.ClickAndPaste, true),
        };
        foreach (var item in refusals) {
            var store = new StateStore(Path.Combine(root, "refusal-" + item.Name));
            store.Preferences.CopyDictationToClipboard = false;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { NextFacts = item.Facts };
            var lease = item.NullLease ? null : new ClipboardLease();
            ClipboardLease.NextReady = lease; ClipboardLease.KeptCopy = null;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Prompt is { } prompt && prompt.Card == item.ExpectedCard && prompt.Text == "Harbor lights.", "refusal card " + item.Name);
            Check((lease?.Dispatches ?? 0) == 0, "refusal sends zero pastes " + item.Name);
            Check(item.ExpectClipboard ? ClipboardLease.KeptCopy == "Harbor lights." : ClipboardLease.KeptCopy == null, "refusal clipboard rule " + item.Name);
        }

        // 5. SendInput returning 0 (DispatchPaste throws) produces Refusal 4 card once, never retries.
        {
            var store = new StateStore(Path.Combine(root, "send-zero"));
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { NextFacts = okFacts };
            var lease = new ClipboardLease { FailDispatch = true };
            ClipboardLease.NextReady = lease;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Prompt is { } prompt && prompt.Card == DeliveryCard.ClipboardPaste && lease.Dispatches == 1, "SendInput 0 refuses without retry");
            Check(lease.Kept && lease.LastPutText == "Harbor lights.", "SendInput 0 keeps unpadded text on clipboard");
        }

        // 6. Template formatting (none, saved default, spoken command): one paste, padded RTF, unpadded History.
        foreach (string route in new[] { "none", "saved", "spoken" }) {
            var store = new StateStore(Path.Combine(root, "template-" + route));
            store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false; store.Preferences.CopyDictationToClipboard = false;
            store.Preferences.Templates.Clear();
            var template = new DictationTemplate { Name = route == "saved" ? "Saved layout" : "Spoken layout", Sections = [new() { IncludeFullDictation = true }] };
            store.Preferences.Templates.Add(template);
            store.Preferences.ActiveTemplateId = route == "saved" ? template.Id : null;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape(route == "spoken" ? "Template Spoken layout. Harbor lights." : "Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { NextFacts = okFacts, ReadableState = new FieldState(500, 100, "1", "Prior", 5, 0) };
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Prompt == null && lease.Dispatches == 1, route + " template pastes once");
            Check(lease.LastPutText == " " + payload.Text, route + " readable caret adds leading space");
            Check(store.History[^1].Text == payload.Text, route + " History stays unpadded");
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
        Task<DeliveryResult> DeliverTake(string text, IntPtr clipboardOwner, bool keepClipboard, CaretSpacing spacing, Func<bool> triggerKeyDown, CancellationToken cancel, string? rtf = null);
    }

    internal sealed partial class InsertionTarget(string initial) : IInsertionTarget {
        internal string Value = initial;
        internal ClipboardLease? PreparedClipboard;
        internal bool ClipboardPrepared;
        internal DeliveryFacts NextFacts = new(100, 500, 100, 500, FieldEditable: true);
        internal FieldState? ReadableState;
        internal EditorPlaceholder.Start? EmptyEditor;
        internal bool BusyApp;
        internal bool StandIn;
        bool standIn => StandIn;
        internal Func<string, IntPtr, bool, CancellationToken, Task<string>>? BlindFinish;
        readonly string before = initial;
        readonly int start = 0, length = initial.Length;
        readonly bool readable = true, cut = false, placeholder = false, Win32 = false;
        readonly object? weak = null;
        readonly int[] runtimeId = [1];
        readonly IntPtr control = IntPtr.Zero, foreground = IntPtr.Zero;
        readonly FakeElement element = new();
        OwnedWords? own;
        EditorPlaceholder.Start? emptyEditor;
        bool emptyEditorRead;
        FieldState State => new(0, 0, "1", before, start, length);
        public bool CanInsert => true;
        public string ApplicationName => "Fictional browser";
        public string ApplicationId => "fictional";
        internal static Action<bool>? Landing { get; set; }
        internal static Action<string, uint>? ClipboardStep { get; set; }
        internal const string SavedToHistory = "Saved to History", Unreachable = "Unreachable", Unconfirmed = "Unconfirmed", PlainOnly = "Inserted as plain text";
        internal const string Pasted = "Pasted into the app; pFlow could not check it.", BusyNote = " Busy";
        internal int Validations;

        Task<bool> WaitForKeysUp(Func<bool> triggerKeyDown, CancellationToken cancel) => Task.FromResult(NextFacts.KeysStillHeld);
        DeliveryFacts ReadPasteFacts(bool keysStillHeld, bool clipboardUnavailable) => NextFacts with { KeysStillHeld = keysStillHeld || NextFacts.KeysStillHeld, ClipboardUnavailable = clipboardUnavailable || NextFacts.ClipboardUnavailable };
        (FieldState? State, EditorPlaceholder.Start? EmptyEditor) ReadCaretForSpacing() => (ReadableState, EmptyEditor);
        IntPtr PasteTargetWindow() => IntPtr.Zero;
        Task WaitAfterPaste(IntPtr app, Action<bool> setBusy) { setBusy(BusyApp); return Task.CompletedTask; }
        static bool Answers(IntPtr app, uint ms) => !false;
        void Log(string message) { }
        void Validate() { Validations++; }
        void Ready(bool keys) { }
        void ValidateFocus() { }
        FieldState ValidatePaste() => State;
        string Read() => Value;
        string Unmatched(string a, string b) => "Unmatched";
        static bool ApplyPlainValue(FakeElement e, System.Windows.Automation.ValuePattern p, string value, int caret, Action validate) => false;
        bool SameWindow(InsertionTarget other) => true;
        InsertionTarget Capture() => this;
        Task<string> TypeUnicode(string text, string expected, CancellationToken cancel) => Task.FromResult("Inserted");
        Task<(string Status, bool Late)> Confirm(string expected, int ms, bool pasted, string beforeText) => Task.FromResult(("Inserted", false));
        Task<string> Paste(ClipboardLease lease, string text, string? rtf, bool keep, string log, Func<Task<string>> confirm, Func<bool> busy, Func<bool> answers, CancellationToken cancel, Func<Payload>? refresh = null, Func<string, Task<string>>? fallback = null, Action? dispatched = null) => Task.FromResult("Inserted");
    }

    internal sealed class FakeElement { internal bool TryGetCurrentPattern(object pattern, out object value) { value = null!; return false; } }

    internal sealed class ClipboardLease : IDisposable {
        internal static ClipboardLease? NextReady, Used;
        internal static bool LastTypeable, LastKeep;
        internal static int NewReads;
        internal static string? KeptCopy;
        internal int Dispatches;
        internal string? LastPutText, LastPutRtf;
        internal bool FailDispatch, Kept, Restored, Deferred;
        internal uint InstalledSequence = 1;
        internal ClipboardLease() { }
        internal ClipboardLease(IntPtr owner, bool restore) { NewReads++; throw new InvalidOperationException("Unexpected synchronous clipboard read"); }
        internal static ClipboardCapture<ClipboardLease>? BeginCapture(bool skip) => null;
        internal static Task<ClipboardLease?> Ready(IntPtr owner, bool keep, bool typeable, ClipboardCapture<ClipboardLease>? capture, CancellationToken cancel) { LastKeep = keep; LastTypeable = typeable; return Task.FromResult(NextReady); }
        internal static void KeepCopy(IntPtr owner, string text) => KeptCopy = text;
        internal void Put(string text, string? rtf = null) { Used = this; LastPutText = text; LastPutRtf = rtf; InstalledSequence++; }
        internal void DispatchPaste(Action? dispatched = null) { Dispatches++; if (FailDispatch) throw new InvalidOperationException("Windows blocked keyboard input."); dispatched?.Invoke(); }
        internal void KeepUnpadded(string text) { LastPutText = text; Kept = true; }
        internal void Keep() => Kept = true;
        internal void Defer(Func<bool> answers) => Deferred = true;
        internal bool Restore() { Restored = true; return true; }
        internal uint CopySequence => InstalledSequence;
        internal void BeginExternalCopy(uint process, IntPtr window) { }
        internal void FinishExternalCopy(bool sent = true) { }
        internal string? AcceptExternalCopy(uint before) => null;
        internal void AfterRestore(Action action) { }
        public void Dispose() { }
    }
}
