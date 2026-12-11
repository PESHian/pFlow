using PFlow.Core;
using PFlow.Windows;

internal static class LiveCursorPipelineChecks
{
    sealed class FakeLiveChannel : ILiveTextChannel
    {
        public bool IsRegistered { get; set; } = true;
        public bool AutoAckMark { get; set; } = true;
        public bool AutoAckClear { get; set; } = true;
        public bool ClearLeftover { get; set; }
        public List<string> Events { get; } = [];

        public event Action<uint, TextServiceFocusReport>? FocusReceived;
        public event Action<uint, TextServiceAck>? AckReceived;
        public event Action<uint, TextServiceTerminated>? TerminatedReceived;
        public event Action<uint>? ClientDisconnected;

        public TextServiceFocusReport? QueryFocus(uint pid, long hwnd, int waitMs = 60) => null;

        public bool SendMark(uint pid, ulong token, uint sequence, string text)
        {
            Events.Add($"mark:{sequence}:{text.Length}");
            if (AutoAckMark)
                AckReceived?.Invoke(pid, new TextServiceAck(token, sequence, TextServiceAckFlags.Ok | TextServiceAckFlags.Composing, (uint)text.Length));
            return true;
        }

        public bool SendClear(uint pid, ulong token, uint sequence)
        {
            Events.Add($"clear:{sequence}");
            if (AutoAckClear) {
                var flags = TextServiceAckFlags.Ok | TextServiceAckFlags.Cleared | (ClearLeftover ? TextServiceAckFlags.Leftover : 0);
                AckReceived?.Invoke(pid, new TextServiceAck(token, sequence, flags, 0));
            }
            return true;
        }

        public void EmitFocus(uint pid, TextServiceFocusReport r) => FocusReceived?.Invoke(pid, r);
        public void EmitTerminated(uint pid, TextServiceTerminated t) => TerminatedReceived?.Invoke(pid, t);
        public void EmitDisconnect(uint pid) => ClientDisconnected?.Invoke(pid);
    }

    static PasteProbes CleanProbes() => new(
        GetForegroundWindow: () => (IntPtr)500,
        GetWindowProcessId: _ => 100u,
        FocusedControl: _ => (IntPtr)501,
        FocusedElement: () => null,
        IsUiaPassword: _ => false,
        IsStylePassword: _ => false,
        IsMsaaPassword: (_, _) => false,
        ClassName: _ => "Chrome_WidgetWin_1",
        ProcessName: _ => "chrome",
        FocusedClassName: _ => null,
        TargetAboveUs: _ => false,
        IsComposing: _ => false,
        MenuOpen: _ => false,
        ReadEditable: (_, _) => true);

    static LiveCursorStartFacts CleanFacts(bool hasFocus = true, bool registered = true) => new(
        LiveEnabled: true, ServiceRegistered: registered, HasFocusReport: hasFocus,
        FrontWindow: 500, FrontPid: 100, FocusWindow: 500, FocusPid: 100,
        CanCompose: true, IsPassword: false, HasSelection: false,
        OtherComposing: false, ReadOnly: false, StartChecksPassed: true, ImeComposing: false);

    public static async Task Run(string root)
    {
        int passed = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception("FAIL: " + name); passed++; }

        // 1. Clear-then-paste ordering: clear confirms BEFORE clipboard put/paste, preview never shown
        {
            var chan = new FakeLiveChannel();
            var timeline = new List<string>();
            int previewShown = 0;
            using var cursor = new LiveCursorSession(chan, () => previewShown++, _ => { }, () => { });
            bool atCursor = cursor.BeginTake(CleanFacts());
            cursor.ApplyUpdate("Fictional live words");
            Check("cursor starts active without preview", atCursor && previewShown == 0 && cursor.IsComposingActive);

            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var target = new InsertionTarget("") { Probes = CleanProbes(), ReadableState = new FieldState(500, 100, "f", "", 0, 0) };
            InsertionTarget.ClipboardStep = (step, _) => timeline.Add(step);
            try {
                var store = new StateStore(Path.Combine(root, "lc-order"));
                var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
                var result = await pipeline.Deliver(new DictationPipeline.Prepared("Fictional finished words.", null, 3, TemplateTakeOutcome.None), 2.0, target, IntPtr.Zero, (_, _) => { },
                    CancellationToken.None, spacing: new CaretSpacing(), liveClear: async ct => {
                        var res = await cursor.ClearBeforePasteAsync(ct);
                        timeline.Add("clear-done");
                        return res;
                    });
                Check("clear-then-paste succeeded once with zero preview",
                    result.Status == "Inserted" && result.Prompt == null && previewShown == 0 && lease.Dispatches == 1);
                Check("clear confirmed strictly BEFORE clipboard put and paste",
                    timeline.IndexOf("clear-done") >= 0
                    && timeline.IndexOf("put") > timeline.IndexOf("clear-done")
                    && timeline.IndexOf("pasted") > timeline.IndexOf("put")
                    && chan.Events.Any(e => e.StartsWith("clear:")));
            } finally {
                InsertionTarget.ClipboardStep = null;
            }
        }

        // 2. Refusal 6 on missing clear confirmation while composition is open
        {
            var chan = new FakeLiveChannel { AutoAckClear = false };
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { }, clearTimeoutMs: 60);
            cursor.BeginTake(CleanFacts());
            cursor.ApplyUpdate("Still open at caret");

            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var target = new InsertionTarget("") { Probes = CleanProbes(), ReadableState = new FieldState(500, 100, "f", "", 0, 0) };
            var store = new StateStore(Path.Combine(root, "lc-refusal6"));
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var result = await pipeline.Deliver(new DictationPipeline.Prepared("Finished text.", null, 2, TemplateTakeOutcome.None), 2.0, target, IntPtr.Zero, (_, _) => { },
                CancellationToken.None, spacing: new CaretSpacing(), liveClear: ct => cursor.ClearBeforePasteAsync(ct));
            Check("missing clear confirmation refuses with refusal 6 (Composing) and zero paste",
                result.Status == Delivery.ComposingStatus
                && result.Prompt is { Card: DeliveryCard.ClipboardPaste }
                && lease.Dispatches == 0);
        }

        // 3. Fallback to backup preview when no focus report arrives
        {
            var chan = new FakeLiveChannel();
            int previewShown = 0;
            string previewWords = "";
            using var cursor = new LiveCursorSession(chan, () => previewShown++, w => previewWords = w, () => { });
            bool atCursor = cursor.BeginTake(CleanFacts(hasFocus: false));
            cursor.ApplyUpdate("Backup preview text");
            Check("no focus report falls back to preview with zero marks",
                !atCursor && previewShown == 1 && previewWords == "Backup preview text" && chan.Events.Count == 0);

            var clear = await cursor.ClearBeforePasteAsync(CancellationToken.None);
            Check("backup preview delivery does not block or refuse", !clear.RefuseComposing && !clear.Cleared);
        }

        // 4. Hook-first clear (Rule L5): clears synchronously inside hook, opens preview, and subsequent updates go to preview
        {
            var chan = new FakeLiveChannel();
            int previewShown = 0;
            string previewWords = "";
            using var cursor = new LiveCursorSession(chan, () => previewShown++, w => previewWords = w, () => { });
            cursor.BeginTake(CleanFacts());
            cursor.ApplyUpdate("Words before click");
            Check("before hook input: composing at cursor, preview hidden", cursor.IsComposingActive && previewShown == 0);

            bool intercepted = cursor.OnPersonInputInHook(150);
            Check("hook-first clear sends Clear synchronously, stops cursor mode, opens preview with prior words",
                intercepted
                && chan.Events.Any(e => e.StartsWith("clear:"))
                && cursor.Phase == LiveCursorPhase.Stopped
                && !cursor.IsComposingActive
                && previewShown == 1
                && previewWords == "Words before click");

            cursor.ApplyUpdate("Words after click");
            Check("subsequent updates go to backup preview, not cursor",
                previewWords == "Words after click" && chan.Events.Count(e => e.StartsWith("mark:")) == 1);
        }

        // 5. Leftover flag: still delivers once and logs word-free `live: leftover=1`
        {
            var chan = new FakeLiveChannel { ClearLeftover = true };
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { });
            cursor.BeginTake(CleanFacts());
            cursor.ApplyUpdate("Stubborn words");
            var logs = new List<string>();
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var target = new InsertionTarget("") {
                Probes = CleanProbes(),
                ReadableState = new FieldState(500, 100, "f", "", 0, 0),
                LogHook = line => logs.Add(line)
            };
            var store = new StateStore(Path.Combine(root, "lc-leftover"));
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var result = await pipeline.Deliver(new DictationPipeline.Prepared("Final words.", null, 2, TemplateTakeOutcome.None), 2.0, target, IntPtr.Zero, (_, _) => { },
                CancellationToken.None, spacing: new CaretSpacing(), liveClear: ct => cursor.ClearBeforePasteAsync(ct));
            Check("leftover still delivers once and logs word-free leftover=1",
                result.Status == "Inserted"
                && lease.Dispatches == 1
                && logs.Any(l => l.Contains("live: leftover=1"))
                && !logs.Any(l => l.Contains("Stubborn") || l.Contains("Final")));
        }

        // 6. Cancel clears open composition cleanly
        {
            var chan = new FakeLiveChannel();
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { });
            cursor.BeginTake(CleanFacts());
            cursor.ApplyUpdate("Canceled words");
            cursor.CancelTake(150);
            Check("cancel clears open composition and transitions to Stopped",
                chan.Events.Any(e => e.StartsWith("clear:")) && cursor.Phase == LiveCursorPhase.Stopped);
        }

        // 7. Focus steal, stale terminated token, and helper disconnect
        {
            var chan = new FakeLiveChannel();
            int shown = 0; string text = "";
            using var cursor = new LiveCursorSession(chan, () => shown++, w => text = w, () => { });
            cursor.BeginTake(CleanFacts());
            cursor.ApplyUpdate("Before steal");
            chan.EmitFocus(999, new TextServiceFocusReport(900, 999, TextServiceFocusFlags.CanCompose, 1));
            Check("focus steal clears and opens backup preview", cursor.Phase == LiveCursorPhase.Stopped && shown == 1 && text == "Before steal");
        }
        {
            var chan = new FakeLiveChannel();
            int shown = 0;
            using var cursor = new LiveCursorSession(chan, () => shown++, _ => { }, () => { });
            cursor.BeginTake(CleanFacts());
            cursor.ApplyUpdate("Before disconnect");
            chan.EmitTerminated(100, new TextServiceTerminated(1UL, 1, TextServiceAckFlags.Cleared));
            Check("terminated with stale token ignored", cursor.Phase == LiveCursorPhase.Showing && shown == 0);
            chan.EmitDisconnect(100);
            Check("helper disconnect switches to backup preview", cursor.Phase == LiveCursorPhase.Stopped && shown == 1);
        }

        Console.WriteLine($"pipeline: {passed} live-cursor pipeline checks PASS");
    }
}
