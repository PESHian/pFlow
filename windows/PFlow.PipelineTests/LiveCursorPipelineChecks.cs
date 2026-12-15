using PFlow.Core;
using PFlow.Windows;

internal static class LiveCursorPipelineChecks
{
    sealed class FakeLiveChannel : ICursorChannel
    {
        public FakeLiveChannel() => FocusState = new(this);
        public DeliveryFocus FocusState { get; }
        internal long[] Peers = [10];
        internal uint[] Threads = [7];
        public IEnumerable<long> Connections(uint pid) => Peers;
        public IEnumerable<uint> ServiceThreads(uint pid) => Threads;
        public uint ControlThread(IntPtr control) => 7;
        public bool IsRegistered { get; set; } = true;
        public bool AutoAckMark { get; set; } = true;
        public bool FailMarkAck { get; set; }
        public bool ZeroCharMarkAck { get; set; }
        public bool AutoAckClear { get; set; } = true;
        public bool ClearLeftover { get; set; }
        public ulong LastToken { get; private set; }
        public string LastMark { get; private set; } = "";
        public uint LastClearSeq { get; private set; }
        public List<string> Events { get; } = [];

        public event Action<long, TextServiceFocusReport>? FocusReceived;
        public event Action<long, TextServiceAck>? AckReceived;
        public event Action<long, TextServiceTerminated>? TerminatedReceived;
        public event Action<long>? ClientDisconnected;

        internal Func<TextServiceFocusReport?>? Focus;
        public TextServiceFocusHit? QueryFocus(uint pid, long hwnd, int waitMs = 60) =>
            Focus?.Invoke() is { } report ? new TextServiceFocusHit(10, report) : null;

        public bool SendMark(long connId, ulong token, uint sequence, string text)
        {
            LastMark = text;
            Events.Add($"mark:{connId}:{sequence}:{text.Length}");
            if (FailMarkAck)
                AckReceived?.Invoke(connId, new TextServiceAck(token, sequence, TextServiceAckFlags.None, 0));
            else if (ZeroCharMarkAck)
                AckReceived?.Invoke(connId, new TextServiceAck(token, sequence, TextServiceAckFlags.Ok | TextServiceAckFlags.Composing, 0));
            else if (AutoAckMark)
                AckReceived?.Invoke(connId, new TextServiceAck(token, sequence, TextServiceAckFlags.Ok | TextServiceAckFlags.Composing, (uint)text.Length));
            return true;
        }

        public bool SendClear(long connId, ulong token, uint sequence)
        {
            LastToken = token;
            LastClearSeq = sequence;
            Events.Add($"clear:{connId}:{sequence}");
            if (AutoAckClear) {
                var flags = TextServiceAckFlags.Ok | TextServiceAckFlags.Cleared | (ClearLeftover ? TextServiceAckFlags.Leftover : 0);
                AckReceived?.Invoke(connId, new TextServiceAck(token, sequence, flags, 0));
            }
            return true;
        }

        public void EmitAck(long connId, TextServiceAck ack) => AckReceived?.Invoke(connId, ack);

        public void EmitFocus(long connId, TextServiceFocusReport r) => FocusReceived?.Invoke(connId, r);
        public void EmitTerminated(long connId, TextServiceTerminated t) => TerminatedReceived?.Invoke(connId, t);
        public void EmitDisconnect(long connId) => ClientDisconnected?.Invoke(connId);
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
        IsComposing: _ => false, IsNonTextEditComposing: _ => false,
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

        {
            var channel = new FakeLiveChannel();
            var old = channel.FocusState.Ask(10);
            channel.EmitFocus(10, new(500, 100, TextServiceFocusFlags.HasFocus, 5, 1));
            var current = channel.FocusState.Ask(10);
            channel.FocusState.Finish(old);
            Check("no cached report on next query", old.Task.IsCompletedSuccessfully && !current.Task.IsCompleted);
            channel.EmitFocus(10, new(500, 100, TextServiceFocusFlags.HasFocus, 5, 2));
            Check("same tick new reply", current.Task.IsCompletedSuccessfully && current.Task.Result.ContextId == 2);
            channel.FocusState.Finish(current);

            var first = channel.FocusState.Ask(10);
            var second = channel.FocusState.Ask(10);
            var unrelated = channel.FocusState.Ask(11);
            channel.EmitFocus(10, new(500, 100, TextServiceFocusFlags.HasFocus, 6, 3));
            Check("overlapping queries both receive the reply", first.Task.IsCompletedSuccessfully &&
                second.Task.IsCompletedSuccessfully && first.Task.Result == second.Task.Result &&
                first.Task.Result.ContextId == 3 && !unrelated.Task.IsCompleted);
            channel.FocusState.Finish(first);
            channel.FocusState.Finish(second);
            channel.FocusState.Finish(unrelated);
        }

        string longDraft = new string('r', 4096);
        string tail = LiveCursorState.Shown(longDraft, 0).Text;
        // The accessibility tree can still contain the last acknowledged mark after the add-on cleared it.
        foreach (var (name, prior, read, expected, replace) in new[] {
            ("empty", "", "River", "Trail", true),
            ("long", "", tail, "Trail", true),
            ("caret moved", "a b", "aRiver b", " Trail", true),
            ("start selection", "a", "Rivera", " Trail", false),
            ("slow", "", "River", " Trail", false),
            ("late password", "", "River", " Trail", false),
            ("large", longDraft + "a", longDraft + "aRiver", " Trail", false),
            ("limit", longDraft, longDraft + "River", " Trail", true),
            ("changed pid", "", "River", " Trail", false),
            ("seed", "a", "aRiver", " Trail", true),
            ("repeat", "River", "RiverRiver", " Trail", true),
            ("real ending", "River", "River", " Trail", false),
            ("middle", "a b", "aRiver b", " Trail", true),
            ("changed prefix", "a", "bRiver", " Trail", false),
            ("wrong draft", "", "Other", " Trail", false),
            ("other field", "", "River", " Trail", false),
            ("no identity", "", "River", " Trail", false),
            ("wrong position", "a", "Rivera", " Trail", false),
            ("changed window", "", "River", " Trail", false),
            ("selected", "", "River", "Trail", false),
            ("placeholder", "\uFFFC", "River", "Trail", true),
            ("leftover", "", "River", " Trail", false),
            ("interrupted", "", "River", " Trail", false),
            ("pending", "", "River", " Trail", false),
            ("unconfirmed", "", "River", " Trail", false),
            ("watched", "", "River", " Trail", true)
        }) {
            int at = name is "middle" or "caret moved" ? 1 : name == "start selection" ? 0 : prior.Length;
            var ch = new FakeLiveChannel { AutoAckMark = name != "unconfirmed", ClearLeftover = name == "leftover" };
            var id = name == "no identity" ? "" : "field";
            var target = new InsertionTarget("") { Probes = CleanProbes(), ReadableState = new(500, 100, id, prior, at, name == "start selection" ? 1 : 0), DelaySnapshot = name == "slow" };
            if (name == "placeholder") target.EmptyEditor = new(prior);
            bool detected = false;
            target.LogHook = line => detected |= line == "spacing: ignored cleared draft";
            using var cursor = new LiveCursorSession(ch, () => {}, _ => {}, () => {});
            cursor.BeginTake(CleanFacts(), 10, 1, target);
            if (name == "pending") { cursor.ApplyUpdate("Riv"); ch.AutoAckMark = false; }
            if (name == "late password") target.PasswordSeen = true;
            cursor.ApplyUpdate(name == "long" ? longDraft : "River");
            if (name == "late password") target.PasswordSeen = false;
            if (name == "interrupted") cursor.OnPersonInputInHook();
            target.EmptyEditor = null;
            target.ReadableState = new(name == "changed window" ? 501 : 500, name == "changed pid" ? 101u : 100u, name == "other field" ? "different" : id,
                read, name == "caret moved" ? 0 : name == "middle" ? 6 : name == "selected" ? 4 : read.Length, name == "selected" ? 1 : 0);
            target.ClipboardPrepared = true;
            var lease = target.PreparedClipboard = new ClipboardLease();
            var spacing = new CaretSpacing();
            if (name == "watched") spacing.OnPasted("unfinished", 500);
            await target.DeliverTake("Trail", IntPtr.Zero, false, spacing, () => false, default, liveClear: cursor.ClearBeforePasteAsync);
            Check("cleared draft " + name, lease.Dispatches == 1 && lease.LastPutText == expected && detected == replace);
        }

        {
            var secure = new InsertionTarget("") { PasswordSeen = true };
            using var cursor = new LiveCursorSession(new FakeLiveChannel(), () => {}, _ => {}, () => {});
            cursor.BeginTake(CleanFacts(), 10, 1, secure);
            Check("no snapshot of a known password", !secure.SnapshotStarted);
        }
        foreach (bool live in new[] { true, false })
        foreach (string name in new[] { "empty", "text left", "other composition", "candidate", "missing",
            "stale", "foreign", "wrong window", "unfocused", "no context", "unavailable", "normal", "moved", "two peers", "wrong thread", "unknown thread", "two threads" }) {
            bool fallback = live && name is not ("other composition" or "candidate");
            bool allow = name is "empty" or "text left" or "normal" || fallback;
            var ch = new FakeLiveChannel();
            if (name == "two peers") ch.Peers = [10, 11];
            if (name == "wrong thread") ch.Threads = [8];
            if (name == "unknown thread") ch.Threads = [];
            if (name == "two threads") ch.Threads = [7, 8];
            var flags = TextServiceFocusFlags.HasFocus | TextServiceFocusFlags.CanCompose;
            if (name == "unfocused") flags &= ~TextServiceFocusFlags.HasFocus;
            if (name == "unavailable") flags &= ~TextServiceFocusFlags.CanCompose;
            if (name == "other composition") flags |= TextServiceFocusFlags.OtherComposing;
            ch.Focus = () => name is "missing" or "normal" ? null : new TextServiceFocusReport(
                name == "wrong window" ? 501 : 500, name == "foreign" ? 101u : 100u, flags,
                Environment.TickCount64 - (name == "stale" ? 500 : 0), name == "no context" ? 0u : 1u);
            int reads = 0, windows = 0;
            var probes = CleanProbes() with {
                GetForegroundWindow = () => name == "moved" && ++windows > 1 ? 501 : 500,
                IsComposing = _ => { reads++; return name is not ("normal" or "other composition"); },
                IsNonTextEditComposing = _ => name == "candidate"
            };
            string content = name == "text left" ? "River" : "";
            var target = new InsertionTarget("") { Probes = probes, ReadableState = new(500, 100, "f", content, content.Length, 0) };
            using var cursor = new LiveCursorSession(ch, () => {}, _ => {}, () => {});
            cursor.BeginTake(CleanFacts() with { LiveEnabled = live }, 10, 1, target);
            if (live) cursor.ApplyUpdate("Draft");
            target.ClipboardPrepared = true;
            var lease = target.PreparedClipboard = new ClipboardLease();
            var result = await target.DeliverTake("Trail", IntPtr.Zero, false, new CaretSpacing(), () => false, default, liveClear: cursor.ClearBeforePasteAsync);
            Check("composition " + name, allow ? lease.Dispatches == 1 && lease.LastPutText == (content.Length == 0 ? "Trail" : " Trail")
                : lease.Dispatches == 0 && result.Status == Delivery.ComposingStatus);
            Check("accessibility fallback " + name, reads == (fallback || name is "empty" or "text left" or "other composition" or "candidate" ? 0 : 1));
        }

        foreach (string scenario in new[] { "unconfirmed", "leftover", "clean later", "new context", "other token", "ordinary" }) {
            var ch = new FakeLiveChannel();
            uint context = 1;
            ch.Focus = () => new TextServiceFocusReport(500, 100, TextServiceFocusFlags.HasFocus |
                TextServiceFocusFlags.CanCompose, Environment.TickCount64, context);
            for (int i = 0; i < 6; i++) {
                bool live = i < 3;
                bool held = scenario != "ordinary" && i >= 2;
                var lease = new ClipboardLease();
                if (i == 3 && scenario == "new context") context++;
                var target = new InsertionTarget("") {
                    Probes = CleanProbes() with { IsComposing = _ => true },
                    ReadableState = new(500, 100, "f", "seed", 4, 0), ClipboardPrepared = true,
                    PreparedClipboard = lease
                };
                using var cursor = new LiveCursorSession(ch, () => {}, _ => {}, () => {});
                cursor.BeginTake(CleanFacts() with { LiveEnabled = live }, 10, context, target);
                if (live) cursor.ApplyUpdate("River");
                ch.ClearLeftover = held && scenario == "leftover";
                ch.AutoAckClear = !(held && i == 2 && scenario != "leftover");
                if (!ch.AutoAckClear) {
                    cursor.OnPersonInputInHook(0);
                    if (scenario is "clean later" or "other token") ch.EmitAck(10, new(scenario == "other token" ? ch.LastToken + 1 : ch.LastToken, ch.LastClearSeq,
                        TextServiceAckFlags.Ok | TextServiceAckFlags.Cleared, 0));
                    continue;
                }
                var result = await target.DeliverTake("Trail", 0, false, new CaretSpacing(), () => false,
                    default, liveClear: cursor.ClearBeforePasteAsync);
                bool refuse = !live && held && scenario is ("unconfirmed" or "leftover" or "other token");
                Check($"composition {scenario} {i}", refuse ? result.Status == Delivery.ComposingStatus :
                    result.Sent && lease.Dispatches == 1);
            }
        }

        int foreignReads = 0;
        var moved = new InsertionTarget("") { ApplicationId = "Code", Probes = CleanProbes() with {
            GetForegroundWindow = () => (IntPtr)501,
            FocusedElement = () => { foreignReads++; return new object(); },
            IsEditor = _ => true
        }};
        Check("no re-read in another window", !moved.CanMarkFirstDraft() && foreignReads == 0);

        using var table = System.Text.Json.JsonDocument.Parse(File.ReadAllText(SharedData.PathOf("live-cursor/state-table.json")));
        foreach (var row in table.RootElement.GetProperty("editorTerminalFocus").GetProperty("cases").EnumerateArray())
        foreach (var app in new[] { "Code", "Cursor", "Windsurf", "VSCodium" }) {
            var kind = row.GetProperty("beforeMark").GetString();
            var expected = row.GetProperty("draft").GetString();
            int reads = 0;
            var channel = new FakeLiveChannel();
            var probes = CleanProbes() with {
                FocusedElement = () => { reads++; return kind == "unreadable" ? null : new object(); },
                IsUiaPassword = _ => kind == "password",
                FocusedClassName = _ => kind == "terminal" ? "xterm-helper-textarea" : "",
                IsEditor = _ => kind is "terminal" or "editor" or "password"
            };
            var target = new InsertionTarget("") { ApplicationId = app, Probes = probes };
            bool preview = false;
            using var cursor = new LiveCursorSession(channel, () => preview = true, _ => preview = true, () => preview = false);
            Check("start before reread", cursor.BeginTake(CleanFacts(),10,1,target) && reads == 0);
            cursor.ApplyUpdate("");
            Check("empty update must not use the first read", reads == 0);
            cursor.ApplyUpdate("First"); cursor.ApplyUpdate("Second");
            Check(app+" first mark "+kind, reads == 1 && preview == (expected=="preview")
                && (channel.LastMark.Length > 0) == (expected=="cursor") && target.PasswordSeen == (expected=="off"));
        }
        foreach (string host in new[] { "WindowsTerminal", "mintty", "Code", "Cursor", "VSCodium", "Windsurf", "conhost" }) {
            var route = TerminalPaste.Identify("", "", host, host == "conhost" ? null : "xterm-helper-textarea");
            var channel = new FakeLiveChannel();
            bool preview = false;
            using var cursor = new LiveCursorSession(channel, () => preview = true, _ => { }, () => { });
            Check(host + " waits for qualification", route.Key != PasteKey.None && !route.Qualified && !cursor.BeginTake(CleanFacts(),10,1,new InsertionTarget("") { StartedAt = route }) && preview);
        }

        foreach (string mode in new[] { "probe", "unqualified", "guard", "off", "secure", "remote", "manual" }) {
            var channel = new FakeLiveChannel();
            var target = new InsertionTarget("") {
                StartedAt = mode == "remote" ? default : new("fixture", mode == "manual" ? PasteKey.Manual : PasteKey.CtrlShiftV, mode != "unqualified"),
                Remote = mode == "remote"
            };
            bool preview = false;
            using var session = new LiveCursorSession(channel, () => preview = true, _ => preview = true, () => preview = false);
            var facts = CleanFacts() with { LiveEnabled = mode != "off", StartChecksPassed = mode != "guard", IsPassword = mode == "secure" };
            bool showing = session.BeginTake(facts, 10, 1, target);
            session.ApplyUpdate(new string('a', 200) + "\r\nNew line");
            Check("guarded terminal draft " + mode, showing == (mode == "probe")
                && preview == (mode is "unqualified" or "guard" or "manual" or "remote")
                && (showing ? channel.LastMark == "… New line" : channel.Events.Count == 0));
            channel.EmitFocus(10, new TextServiceFocusReport(500, 100,
                TextServiceFocusFlags.HasFocus | TextServiceFocusFlags.IsPassword | TextServiceFocusFlags.CanCompose, 2, ContextId: 1));
            session.ApplyUpdate("Later");
            Check("reported password stops draft " + mode, target.PasswordSeen && !preview &&
                (!showing || channel.LastClearSeq != 0 && session.UpdatesSent == 1));
        }

        // 1. Clear-then-paste ordering: clear confirms BEFORE clipboard put/paste, preview never shown
        {
            var chan = new FakeLiveChannel();
            var timeline = new List<string>();
            int previewShown = 0;
            using var cursor = new LiveCursorSession(chan, () => previewShown++, _ => { }, () => { });
            bool atCursor = cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            string full = new string('x', 20000) + " tail";
            cursor.ApplyUpdate(full);
            Check("cursor starts active with confirmed shown update and no preview",
                atCursor && previewShown == 0 && cursor.IsComposingActive && cursor.ConfirmedShownUpdates == 1);

            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var target = new InsertionTarget("") { Probes = CleanProbes(), ReadableState = new FieldState(500, 100, "f", "", 0, 0) };
            InsertionTarget.ClipboardStep = (step, _) => timeline.Add(step);
            try {
                var store = new StateStore(Path.Combine(root, "lc-order"));
                var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
                var result = await pipeline.Deliver(new DictationPipeline.Prepared(full, null, 3, TemplateTakeOutcome.None), 2.0, target, IntPtr.Zero, (_, _) => { },
                    CancellationToken.None, spacing: new CaretSpacing(), liveClear: async ct => {
                        var res = await cursor.ClearBeforePasteAsync(ct);
                        timeline.Add("clear-done");
                        return res;
                    });
                Check("clear-then-paste succeeded once with zero preview",
                    result.Status == "Inserted" && result.Prompt == null && previewShown == 0 && lease.Dispatches == 1);
                Check("finished take and history keep the whole draft", lease.LastPutText == full && store.History.Single().Text == full);
                Check("clear confirmed strictly BEFORE clipboard put and paste",
                    timeline.IndexOf("clear-done") >= 0
                    && timeline.IndexOf("put") > timeline.IndexOf("clear-done")
                    && timeline.IndexOf("pasted") > timeline.IndexOf("put")
                    && chan.Events.Any(e => e.StartsWith("clear:10:")));
            } finally {
                InsertionTarget.ClipboardStep = null;
            }
        }

        // 2. Refusal 6 on missing clear confirmation while composition is open
        {
            var chan = new FakeLiveChannel { AutoAckClear = false };
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { }, clearTimeoutMs: 60);
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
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
            bool atCursor = cursor.BeginTake(CleanFacts(hasFocus: false), connectionId: 0);
            cursor.ApplyUpdate("Backup preview text");
            Check("no focus report falls back to preview with zero marks",
                !atCursor && previewShown == 1 && previewWords == "Backup preview text" && chan.Events.Count == 0);

            var clear = await cursor.ClearBeforePasteAsync(CancellationToken.None);
            Check("backup preview delivery does not block or refuse", !clear.RefuseComposing && !clear.Cleared);
        }

        // 4. S3: Mark ACK without Ok|Composing counts as not shown -> Stopped, Clear, preview opens
        {
            var chan = new FakeLiveChannel { FailMarkAck = true };
            int previewShown = 0;
            string previewWords = "";
            using var cursor = new LiveCursorSession(chan, () => previewShown++, w => previewWords = w, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Refused composition");
            Check("S3 failed Mark ACK stops cursor, counts 0 confirmed shown, sends Clear, opens preview",
                cursor.ConfirmedShownUpdates == 0
                && cursor.Phase == LiveCursorPhase.Stopped
                && previewShown == 1
                && previewWords == "Refused composition"
                && chan.Events.Any(e => e.StartsWith("clear:10:")));
            cursor.ApplyUpdate("Later words");
            Check("S3 subsequent updates go to preview", previewWords == "Later words" && chan.Events.Count(e => e.StartsWith("mark:")) == 1);
        }

        // 5. Hook-first clear (Rule L5) + S4 unconfirmed hook clear re-checked at release
        {
            var chan = new FakeLiveChannel();
            int previewShown = 0;
            string previewWords = "";
            using var cursor = new LiveCursorSession(chan, () => previewShown++, w => previewWords = w, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Words before click");
            Check("before hook input: composing at cursor, preview hidden", cursor.IsComposingActive && previewShown == 0);

            bool intercepted = cursor.OnPersonInputInHook(150);
            Check("hook-first clear sends Clear synchronously, stops cursor mode, opens preview with prior words",
                intercepted
                && chan.Events.Any(e => e.StartsWith("clear:10:"))
                && cursor.Phase == LiveCursorPhase.Stopped
                && !cursor.IsComposingActive
                && previewShown == 1
                && previewWords == "Words before click");

            cursor.ApplyUpdate("Words after click");
            Check("subsequent updates go to backup preview, not cursor",
                previewWords == "Words after click" && chan.Events.Count(e => e.StartsWith("mark:")) == 1);
            var rel = await cursor.ClearBeforePasteAsync(CancellationToken.None);
            Check("confirmed hook clear delivers cleanly at release", !rel.RefuseComposing && rel.Cleared);
        }
        {
            var chan = new FakeLiveChannel { AutoAckClear = false };
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { }, clearTimeoutMs: 50);
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Busy app words");
            cursor.OnPersonInputInHook(40);
            var rel = await cursor.ClearBeforePasteAsync(CancellationToken.None);
            Check("S4 unconfirmed hook clear re-checked at release and refuses composing on timeout",
                rel.RefuseComposing && chan.Events.Count(e => e.StartsWith("clear:10:")) == 2);
        }
        {
            var chan = new FakeLiveChannel { AutoAckClear = false };
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { }, clearTimeoutMs: 50);
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Busy focus words");
            chan.EmitFocus(10, new TextServiceFocusReport(500, 100, TextServiceFocusFlags.CanCompose, 2, ContextId: 2));
            chan.AutoAckClear = true;
            chan.ClearLeftover = true;
            var rel = await cursor.ClearBeforePasteAsync(CancellationToken.None);
            Check("S4 unconfirmed focus clear re-checked at release delivers once when leftover reported",
                !rel.RefuseComposing && rel.Leftover && chan.Events.Count(e => e.StartsWith("clear:10:")) == 2);
        }

        // 6. S2: Per-connection isolation — second UI thread disconnecting does not kill active take
        {
            var chan = new FakeLiveChannel();
            int previewShown = 0;
            using var cursor = new LiveCursorSession(chan, () => previewShown++, _ => { }, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Main thread words");
            chan.EmitDisconnect(11);
            Check("S2 sibling UI thread disconnect does not stop active take",
                cursor.Phase == LiveCursorPhase.Showing && previewShown == 0 && cursor.IsComposingActive);
            var rel = await cursor.ClearBeforePasteAsync(CancellationToken.None);
            Check("S2 active connection clears and delivers cleanly after sibling disconnect",
                !rel.RefuseComposing && rel.Cleared && chan.Events.Any(e => e.StartsWith("clear:10:")));
        }

        // 7. S6: Same-window field/context change stops live cursor, clears, and opens preview
        {
            var chan = new FakeLiveChannel();
            int shown = 0; string text = "";
            using var cursor = new LiveCursorSession(chan, () => shown++, w => text = w, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("First field words");
            chan.EmitFocus(10, new TextServiceFocusReport(500, 100, TextServiceFocusFlags.CanCompose, 2, ContextId: 2));
            Check("S6 same-window ContextId change clears and opens backup preview",
                cursor.Phase == LiveCursorPhase.Stopped && shown == 1 && text == "First field words"
                && chan.Events.Any(e => e.StartsWith("clear:10:")));
        }

        // 8. Long takes keep the full transcript but only compose a bounded suffix
        {
            var chan = new FakeLiveChannel();
            int shown = 0; string text = "";
            using var cursor = new LiveCursorSession(chan, () => shown++, w => text = w, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Short acked words");
            string big = new string('x', LiveCursorState.DefaultMaxBytes + 50);
            cursor.ApplyUpdate(big);
            Check("long take stays at cursor with a bounded mark",
                cursor.Phase == LiveCursorPhase.Showing && shown == 0 && chan.LastMark.StartsWith("… ")
                && System.Text.Encoding.UTF8.GetByteCount(chan.LastMark) <= LiveCursorState.DefaultMaxBytes
                && !chan.Events.Any(e => e.StartsWith("clear:10:")));
            string first = chan.LastMark;
            cursor.ApplyUpdate(big + " more");
            Check("long cursor cut stays still while the suffix fits", chan.LastMark == first + " more");
            cursor.OnPersonInputInHook();
            Check("interruption shows full text", shown == 1 && text == big + " more");
            cursor.ApplyUpdate(big + " again");
            Check("backup keeps receiving full text", text == big + " again");
        }

        // 9. Leftover flag: still delivers once and logs word-free `live: leftover=1`
        {
            var chan = new FakeLiveChannel { ClearLeftover = true };
            var logs = new List<string>();
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { }, log: logs.Add);
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Stubborn words");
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

        // 10. Cancel clears open composition cleanly
        {
            var chan = new FakeLiveChannel();
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Canceled words");
            cursor.CancelTake(150);
            Check("cancel clears open composition and transitions to Stopped",
                chan.Events.Any(e => e.StartsWith("clear:10:")) && cursor.Phase == LiveCursorPhase.Stopped);
        }

        // 11. Focus steal, stale terminated token, and helper disconnect
        {
            var chan = new FakeLiveChannel();
            int shown = 0; string text = "";
            using var cursor = new LiveCursorSession(chan, () => shown++, w => text = w, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Before steal");
            chan.EmitFocus(99, new TextServiceFocusReport(900, 999, TextServiceFocusFlags.CanCompose | TextServiceFocusFlags.HasFocus, 1, ContextId: 5));
            Check("focus steal clears and opens backup preview", cursor.Phase == LiveCursorPhase.Stopped && shown == 1 && text == "Before steal");
        }
        {
            var chan = new FakeLiveChannel();
            int shown = 0;
            using var cursor = new LiveCursorSession(chan, () => shown++, _ => { }, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Before disconnect");
            chan.EmitTerminated(10, new TextServiceTerminated(1UL, 1, TextServiceAckFlags.Cleared));
            Check("terminated with stale token ignored", cursor.Phase == LiveCursorPhase.Showing && shown == 0);
            chan.EmitDisconnect(10);
            Check("helper disconnect switches to backup preview", cursor.Phase == LiveCursorPhase.Stopped && shown == 1);
        }

        // 12. R2 (N3): multi-UI-thread process — unfocused sibling/new threads never stop the take; real focus change always does
        {
            var chan = new FakeLiveChannel();
            int shown = 0;
            using var cursor = new LiveCursorSession(chan, () => shown++, _ => { }, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Explorer rename text");
            // Unfocused sibling reply and new window thread starting mid-take (HasFocus=false, even with same/other/0 hwnd)
            chan.EmitFocus(11, new TextServiceFocusReport(600, 100, TextServiceFocusFlags.None, 2, ContextId: 9));
            chan.EmitFocus(12, new TextServiceFocusReport(0, 100, TextServiceFocusFlags.None, 3, ContextId: 0));
            chan.EmitFocus(13, new TextServiceFocusReport(500, 100, TextServiceFocusFlags.HasDoc, 4, ContextId: 12));
            Check("R2 unfocused sibling and new window thread starting mid-take do not stop active take",
                cursor.Phase == LiveCursorPhase.Showing && shown == 0 && cursor.IsComposingActive);

            // Real focus change (another thread now holds keyboard focus: HasFocus=true) ALWAYS stops the take
            chan.EmitFocus(11, new TextServiceFocusReport(600, 100, TextServiceFocusFlags.HasFocus | TextServiceFocusFlags.CanCompose, 5, ContextId: 9));
            Check("R2 real focus change (HasFocus=true on another thread) stops take and opens preview",
                cursor.Phase == LiveCursorPhase.Stopped && shown == 1 && chan.Events.Any(e => e.StartsWith("clear:10:")));
        }
        {
            var chan = new FakeLiveChannel();
            int shown = 0;
            using var cursor = new LiveCursorSession(chan, () => shown++, _ => { }, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Target thread focus loss");
            // Target thread itself losing keyboard focus (HasFocus=false on same connection) stops the take
            chan.EmitFocus(10, new TextServiceFocusReport(500, 100, TextServiceFocusFlags.HasDoc, 2, ContextId: 1));
            Check("R2 target thread losing keyboard focus stops active take",
                cursor.Phase == LiveCursorPhase.Stopped && shown == 1);
        }

        // 13. M3: empty-text Mark revision does not count as MarkFailed; non-empty 0-char Mark still fails (S3)
        {
            var chan = new FakeLiveChannel();
            int shown = 0;
            using var cursor = new LiveCursorSession(chan, () => shown++, _ => { }, () => { });
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Initial words");
            cursor.ApplyUpdate("");
            Check("M3 empty revision ACK(Ok|Composing, chars=0) stays Showing and does not increment ConfirmedShownUpdates",
                cursor.Phase == LiveCursorPhase.Showing && shown == 0 && cursor.ConfirmedShownUpdates == 1);
            chan.ZeroCharMarkAck = true;
            cursor.ApplyUpdate("Non-empty rejected");
            Check("S3 non-empty Mark ACK with chars=0 still fails to Stopped + preview",
                cursor.Phase == LiveCursorPhase.Stopped && shown == 1);
        }

        // 14. L5 hook-clear with leftover delivers once; unconfirmed hook-clear + disconnect refuses composing (Refusal 6)
        {
            var chan = new FakeLiveChannel { ClearLeftover = true };
            var logs = new List<string>();
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { }, log: logs.Add);
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Hook leftover words");
            cursor.OnPersonInputInHook(LiveCursorState.L5ClearHoldMs);
            Check("hook leftover recorded before release", logs.Count(l => l == "live: leftover=1") == 1);
            var rel = await cursor.ClearBeforePasteAsync(CancellationToken.None);
            Check("L5 hook-clear leftover delivers once without second Clear",
                !rel.RefuseComposing && !rel.Leftover && logs.Count(l => l == "live: leftover=1") == 1 && chan.Events.Count(e => e.StartsWith("clear:10:")) == 1);
        }
        {
            var chan = new FakeLiveChannel { AutoAckClear = false };
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { }, clearTimeoutMs: 50);
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Hook timeout then disconnect");
            cursor.OnPersonInputInHook(30);
            chan.EmitDisconnect(10);
            var rel = await cursor.ClearBeforePasteAsync(CancellationToken.None);
            Check("L5 unconfirmed hook-clear followed by HelperDied refuses composing (Refusal 6) without extra Clear",
                rel.RefuseComposing && chan.Events.Count(e => e.StartsWith("clear:10:")) == 1);
        }

        // 15. Late clearLeftover after unconfirmed hook clear logs word-free leftover=1 once, never twice at release
        foreach (bool terminated in new[] { true, false }) {
            var chan = new FakeLiveChannel { AutoAckClear = false };
            var logs = new List<string>();
            using var cursor = new LiveCursorSession(chan, () => { }, _ => { }, () => { }, clearTimeoutMs: 50, log: logs.Add);
            cursor.BeginTake(CleanFacts(), connectionId: 10, contextId: 1);
            cursor.ApplyUpdate("Late leftover words");
            cursor.OnPersonInputInHook(25);
            var flags = TextServiceAckFlags.Ok | TextServiceAckFlags.Cleared | TextServiceAckFlags.Leftover;
            if (terminated) chan.EmitTerminated(10, new TextServiceTerminated(chan.LastToken, chan.LastClearSeq, flags));
            else chan.EmitAck(10, new TextServiceAck(chan.LastToken, chan.LastClearSeq, flags, 0));
            Check("late clearLeftover after unconfirmed hook clear immediately logs leftover=1 once",
                logs.Count(l => l.Contains("live: leftover=1")) == 1);

            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var target = new InsertionTarget("") {
                Probes = CleanProbes(),
                ReadableState = new FieldState(500, 100, "f", "", 0, 0),
                LogHook = logs.Add
            };
            var store = new StateStore(Path.Combine(root, "lc-late-leftover"));
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var result = await pipeline.Deliver(new DictationPipeline.Prepared("Final words.", null, 2, TemplateTakeOutcome.None), 2.0, target, IntPtr.Zero, (_, _) => { },
                CancellationToken.None, spacing: new CaretSpacing(), liveClear: ct => cursor.ClearBeforePasteAsync(ct));
            Check("release after late clearLeftover delivers once and never logs leftover=1 a second time",
                result.Status == "Inserted"
                && lease.Dispatches == 1
                && chan.Events.Count(e => e.StartsWith("clear:10:")) == 1
                && logs.Count(l => l.Contains("live: leftover=1")) == 1
                && !logs.Any(l => l.Contains("Late leftover") || l.Contains("Final")));
        }

        Console.WriteLine($"pipeline: {passed} live-cursor pipeline checks PASS");
    }
}
