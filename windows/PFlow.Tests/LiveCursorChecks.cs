using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using PFlow.Core;

internal static class LiveCursorChecks
{
    public static void Run()
    {
        int passed = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception("FAIL: " + name); passed++; }

        // 1. Run every case in the shared cross-OS L3-L6 state table (`shared/live-cursor/state-table.json`).
        // Read `constants.all` (ignoring Mac-only `constants.mac`), with fallback to flat `constants`.
        string tablePath = FindSharedStateTable();
        using var doc = JsonDocument.Parse(File.ReadAllText(tablePath));
        var rawConstants = doc.RootElement.GetProperty("constants");
        var constants = rawConstants.TryGetProperty("all", out var allConst) ? allConst : rawConstants;
        Check("shared constants match core",
            constants.GetProperty("ackTimeoutMs").GetInt32() == LiveCursorState.AckTimeoutMs
            && constants.GetProperty("clearTimeoutMs").GetInt32() == LiveCursorState.ClearTimeoutMs
            && (!constants.TryGetProperty("l5ClearHoldMs", out var l5Hold) || l5Hold.GetInt32() == LiveCursorState.L5ClearHoldMs)
            && constants.GetProperty("maxBytes").GetInt32() == LiveCursorState.DefaultMaxBytes);

        var terminals = doc.RootElement.GetProperty("terminals");
        Check("terminal mark limit", terminals.GetProperty("maxBytes").GetInt32() == TerminalText.MaxBytes);
        foreach (var row in terminals.GetProperty("routes").EnumerateArray()) {
            JsonElement Field(string key) => row.TryGetProperty(key, out var v) ? v : terminals.GetProperty("defaults").GetProperty(key);
            bool Flag(string key) => Field(key).GetBoolean();
            var draft = TerminalText.Draft(Flag("live"),Flag("qualified"),Flag("guard"),Flag("password"),Flag("remote"),Flag("blocked"),Flag("key"));
            string? clear = Field("clear").GetString();
            var release = new LiveReleaseClear(false, clear == "leftover", clear == "empty", Flag("marked") ? 1 : 0);
            bool send = TerminalText.CanPaste(Flag("key"), Flag("password"), Flag("remote"), Flag("blocked"), Flag("cancel"), release);
            Check("terminal " + Field("name"), draft.ToString().ToLowerInvariant() == Field("draft").GetString() && (send ? 1 : 0) == Field("pastes").GetInt32());
        }
        foreach (var row in terminals.GetProperty("payloads").EnumerateArray())
            Check("terminal payload", TerminalText.Payload(row.GetProperty("input").GetString()!) == row.GetProperty("paste").GetString());
        foreach (var row in terminals.GetProperty("utf16Payloads").EnumerateArray()) {
            string Units(string key) => new(row.GetProperty(key).EnumerateArray().Select(x => (char)x.GetInt32()).ToArray());
            Check("terminal lone surrogate", TerminalText.Payload(Units("input")) == Units("paste"));
        }
        foreach (var row in terminals.GetProperty("marks").EnumerateArray()) {
            var mark = TerminalText.Mark(row.GetProperty("full").GetString()!,row.GetProperty("prevCut").GetInt32());
            Check("terminal tail", mark.Text == row.GetProperty("shown").GetString() && mark.Cut == row.GetProperty("cut").GetInt32() && Encoding.UTF8.GetByteCount(mark.Text) <= 38);
        }

        var vectors = doc.RootElement.GetProperty("tailVectors");
        Check("shared long-draft vectors present", vectors.GetArrayLength() >= 12);
        foreach (var row in vectors.EnumerateArray()) {
            int Number(string key) => row.GetProperty(key).GetInt32();
            string full = new string('x', Number("prefixBytes")) + row.GetProperty("middle").GetString()
                + new string('y', Number("suffixBytes"));
            var shown = LiveCursorState.Shown(full, Number("prevCut"));
            byte[] bytes = Encoding.UTF8.GetBytes(full);
            Check("shared tail " + row.GetProperty("name").GetString(),
                bytes.Length == Number("fullBytes") && shown.Cut == Number("expectedCut")
                && Encoding.UTF8.GetByteCount(shown.Text) == Number("shownBytes")
                && shown.Text == (shown.Cut == 0 ? "" : "… ") + Encoding.UTF8.GetString(bytes.AsSpan(shown.Cut)));
        }
        string revised = new string('a', 2000) + "e\u0301" + new string('b', 2000);
        Check("a revised cut never splits a combined character", LiveCursorState.Shown(revised, 2001).Cut == 1670);
        for (int size = 3499, cut = 0; size <= 20100; size += 113) {
            var shown = LiveCursorState.Shown(new string('x', size), cut);
            Check("rolling draft stays bounded", Encoding.UTF8.GetByteCount(shown.Text) <= 3500);
            cut = shown.Cut;
        }

        // Keep the required scenarios in sync with LiveCursorM1Tests on Mac.
        HashSet<string> required = [
            "live_off_ignores_updates_and_delivers",
            "l2_disallowed_starts_in_backup_preview",
            "happy_path_attach_mark_ack_clear_deliver",
            "early_update_before_attach_marks_upon_attach",
            "attach_timeout_1800ms_restores_and_falls_back_to_preview",
            "release_before_any_mark_restores_without_clear_wait",
            "release_while_waiting_attach_restores_and_delivers",
            "clear_timeout_500ms_with_open_composition_refuses_composing",
            "helper_dies_during_release_clear_wait_refuses_composing",
            "ack_timeout_unconfirmed_waits_for_clear_and_refuses_if_clear_times_out",
            "ack_timeout_confirmed_clear_before_release_delivers",
            "ack_timeout_confirmed_during_release_clear_wait_delivers",
            "ack_timeout_after_ack_is_ignored",
            "user_key_or_click_mid_take_clears_stops_and_switches_to_preview",
            "app_ended_composition_mid_take_clears_stops_and_switches_to_preview",
            "focus_changed_mid_take_clears_stops_and_switches_to_preview",
            "helper_died_after_mark_switches_to_preview_and_refuses_composing_on_release",
            "helper_died_while_armed_before_mark_delivers_on_release",
            "helper_died_attached_before_any_mark_delivers_on_release",
            "long_updates_keep_marking_then_clear_and_deliver",
            "cancel_while_showing_marked_clears_restores_cancels",
            "cancel_while_waiting_attach_restores_and_cancels",
            "cancel_after_stopped_only_cancels_take",
            "stopped_is_sticky_against_late_attach_and_ack",
            "events_during_release_clear_wait_are_ignored_until_clear_confirmed",
            "cancel_during_release_clear_wait_clears_restores_cancels",
            "long_update_before_attach_marks_then_cancels",
            "second_key_down_resets_previous_take_state",
            "l5_tap_clear_leftover_reports_leftover_and_delivers",
            "l5_tap_clear_unconfirmed_rechecks_at_release_and_delivers_when_cleared",
            "l5_tap_clear_unconfirmed_rechecks_at_release_and_delivers_with_leftover_when_app_kept",
            "l5_tap_clear_unconfirmed_rechecks_at_release_and_refuses_6_on_timeout",
            "l5_tap_clear_unconfirmed_helper_dies_before_release_refuses_6",
            "ordinary_release_app_kept_words_delivers_with_leftover",
            "late_clear_leftover_before_release_records_leftover_and_delivers",
        ];
        int tableCases = 0;
        foreach (var testCase in doc.RootElement.GetProperty("cases").EnumerateArray()) {
            string caseName = testCase.GetProperty("name").GetString()!;
            required.Remove(caseName);
            var machine = new LiveCursorState();
            int stepIndex = 0;
            foreach (var step in testCase.GetProperty("steps").EnumerateArray()) {
                var ev = ParseEvent(step);
                var actions = machine.Handle(ev);
                string wantState = step.GetProperty("expectState").GetString()!;
                string gotState = machine.Phase.ToString().ToLowerInvariant();
                var wantActions = step.GetProperty("expectActions").EnumerateArray().Select(e => e.GetString()!).ToArray();
                var gotActions = actions.Select(FormatAction).ToArray();
                Check($"state-table {caseName}[{stepIndex}] state={gotState} want={wantState}", gotState == wantState);
                Check($"state-table {caseName}[{stepIndex}] actions=[{string.Join(',', gotActions)}] want=[{string.Join(',', wantActions)}]",
                    gotActions.SequenceEqual(wantActions));
                stepIndex++;
            }
            tableCases++;
        }
        Check("missing shared scenarios " + string.Join(", ", required), required.Count == 0);

        // 1b. Windows state-machine extensions (S3 MarkFailed, S4 unconfirmed clear & LeftoverReported)
        {
            var m = new LiveCursorState();
            m.Handle(LiveCursorEvent.KeyDown(true, true));
            m.Handle(LiveCursorEvent.Attached());
            m.Handle(LiveCursorEvent.Update(12, 1));
            var failActs = m.Handle(LiveCursorEvent.MarkFailed());
            Check("S3 MarkFailed stops, clears, and opens preview",
                m.Phase == LiveCursorPhase.Stopped
                && m.UnconfirmedClear
                && failActs.SequenceEqual([LiveCursorAction.Clear, LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview]));
            var rel = m.Handle(LiveCursorEvent.ReleaseReady());
            Check("S3 unconfirmed clear re-checked at release", rel.SequenceEqual([LiveCursorAction.ClearAndWait]));
            var to = m.Handle(LiveCursorEvent.ClearTimeout());
            Check("S3 clear timeout at release refuses composing", to.SequenceEqual([LiveCursorAction.RestoreSource, LiveCursorAction.RefuseComposing]));
        }
        {
            var m = new LiveCursorState();
            m.Handle(LiveCursorEvent.KeyDown(true, true));
            m.Handle(LiveCursorEvent.Attached());
            m.Handle(LiveCursorEvent.Update(12, 1));
            m.Handle(LiveCursorEvent.Ack(1));
            var acts = m.Handle(LiveCursorEvent.UserKeyOrClick(clearConfirmed: false));
            Check("S4 unconfirmed hook clear sets UnconfirmedClear",
                m.Phase == LiveCursorPhase.Stopped && m.UnconfirmedClear
                && acts.SequenceEqual([LiveCursorAction.Clear, LiveCursorAction.RestoreSource, LiveCursorAction.ShowPreview]));
            Check("S4 release checks unconfirmed hook clear",
                m.Handle(LiveCursorEvent.ReleaseReady()).SequenceEqual([LiveCursorAction.ClearAndWait]));
            Check("S4 timeout while unconfirmed refuses composing",
                m.Handle(LiveCursorEvent.ClearTimeout()).SequenceEqual([LiveCursorAction.RestoreSource, LiveCursorAction.RefuseComposing]));
        }
        {
            var m = new LiveCursorState();
            m.Handle(LiveCursorEvent.KeyDown(true, true));
            m.Handle(LiveCursorEvent.Attached());
            m.Handle(LiveCursorEvent.Update(12, 1));
            m.Handle(LiveCursorEvent.FocusChanged(clearConfirmed: false));
            Check("S4 unconfirmed focus clear sets UnconfirmedClear", m.UnconfirmedClear);
            m.Handle(LiveCursorEvent.LeftoverReported());
            Check("S4 leftover reported clears UnconfirmedClear and delivers once",
                !m.UnconfirmedClear && m.Handle(LiveCursorEvent.ReleaseReady()).SequenceEqual([LiveCursorAction.Deliver]));
        }
        {
            var m = new LiveCursorState();
            m.Handle(LiveCursorEvent.KeyDown(true, true));
            m.Handle(LiveCursorEvent.Attached());
            m.Handle(LiveCursorEvent.Update(12, 1));
            m.Handle(LiveCursorEvent.ReleaseReady());
            var acts = m.Handle(LiveCursorEvent.LeftoverReported());
            Check("S4 leftover during release clear delivers once",
                m.Phase == LiveCursorPhase.Stopped && acts.SequenceEqual([LiveCursorAction.RestoreSource, LiveCursorAction.Deliver]));
        }

        // 2. L2 eligibility checks (every precondition)
        var okFacts = new LiveCursorStartFacts(
            LiveEnabled: true, ServiceRegistered: true, HasFocusReport: true,
            FrontWindow: 100, FrontPid: 42, FocusWindow: 100, FocusPid: 42,
            CanCompose: true, IsPassword: false, HasSelection: false,
            OtherComposing: false, ReadOnly: false, StartChecksPassed: true, ImeComposing: false);
        Check("L2 allows clean editable target", LiveCursorPolicy.CanShowAtCursor(okFacts));
        Check("L2 refuses live off", !LiveCursorPolicy.CanShowAtCursor(okFacts with { LiveEnabled = false }));
        Check("L2 refuses unregistered service", !LiveCursorPolicy.CanShowAtCursor(okFacts with { ServiceRegistered = false }));
        Check("L2 refuses missing focus report", !LiveCursorPolicy.CanShowAtCursor(okFacts with { HasFocusReport = false }));
        Check("L2 refuses wrong process", !LiveCursorPolicy.CanShowAtCursor(okFacts with { FocusPid = 99 }));
        Check("L2 refuses wrong window", !LiveCursorPolicy.CanShowAtCursor(okFacts with { FocusWindow = 200 }));
        Check("L2 refuses non-composable field", !LiveCursorPolicy.CanShowAtCursor(okFacts with { CanCompose = false }));
        Check("L2 refuses password box", !LiveCursorPolicy.CanShowAtCursor(okFacts with { IsPassword = true }));
        Check("L2 refuses selected text", !LiveCursorPolicy.CanShowAtCursor(okFacts with { HasSelection = true }));
        Check("L2 refuses other IME composing", !LiveCursorPolicy.CanShowAtCursor(okFacts with { OtherComposing = true }));
        Check("L2 refuses read-only field", !LiveCursorPolicy.CanShowAtCursor(okFacts with { ReadOnly = true }));
        Check("L2 refuses failed slice 1a start checks", !LiveCursorPolicy.CanShowAtCursor(okFacts with { StartChecksPassed = false }));
        Check("L2 refuses active Win32 IME", !LiveCursorPolicy.CanShowAtCursor(okFacts with { ImeComposing = true }));

        // 3. Protocol codec, bounds, wrong version, wrong user, multi-account SIDs, stale token, replay, coalescing
        Check("pipe name binds user SID and session", TextServiceProtocol.PipeName("S-1-5-21-1", 1) == "pflow-live-v1-S-1-5-21-1-1");
        Check("wake event binds user SID, session, and integrity level",
            TextServiceProtocol.WakeEventName("S-1-5-21-1", 1, 8192) == @"Local\pflow-live-wake-v1-S-1-5-21-1-1-8192"
            && TextServiceProtocol.WakeEventName("S-1-5-21-1", 1, 8192) != TextServiceProtocol.WakeEventName("S-1-5-21-1", 1, 12288));
        Check("second Windows account gets distinct pipe and wake event",
            TextServiceProtocol.PipeName("S-1-5-21-1", 1) != TextServiceProtocol.PipeName("S-1-5-21-2", 1)
            && TextServiceProtocol.WakeEventName("S-1-5-21-1", 1, 8192) != TextServiceProtocol.WakeEventName("S-1-5-21-2", 1, 8192));
        Check("wrong user SID rejected", !TextServiceProtocol.SameUserSid("S-1-5-21-1", "S-1-5-21-2") && !TextServiceProtocol.SameUserSid("S-1-5-21-1", null));
        Check("same user SID accepted", TextServiceProtocol.SameUserSid("S-1-5-21-1", "s-1-5-21-1"));

        Check("zero take token refused on EncodeMark", TextServiceProtocol.EncodeMark(0, 1, "hi") == null);
        Check("oversize Mark payload refused", TextServiceProtocol.EncodeMark(99, 1, new string('a', TextServiceProtocol.MaxMarkUtf8Bytes + 1)) == null);
        Check("max-size Mark payload accepted", TextServiceProtocol.EncodeMark(99, 1, new string('a', TextServiceProtocol.MaxMarkUtf8Bytes)) != null);
        Check("frame length bounds enforced",
            !TextServiceProtocol.ValidFrameLength(0)
            && !TextServiceProtocol.ValidFrameLength(3)
            && TextServiceProtocol.ValidFrameLength(4)
            && TextServiceProtocol.ValidFrameLength(TextServiceProtocol.MaxFrameBytes)
            && !TextServiceProtocol.ValidFrameLength(TextServiceProtocol.MaxFrameBytes + 1));

        // Decode Focus (24 bytes with ContextId and HasFocus flag)
        var focusBody = new byte[24];
        BinaryPrimitives.WriteUInt16LittleEndian(focusBody.AsSpan(0, 2), TextServiceProtocol.Version);
        BinaryPrimitives.WriteUInt16LittleEndian(focusBody.AsSpan(2, 2), (ushort)TextServiceMessageType.Focus);
        BinaryPrimitives.WriteUInt64LittleEndian(focusBody.AsSpan(4, 8), 0x1234UL);
        BinaryPrimitives.WriteUInt32LittleEndian(focusBody.AsSpan(12, 4), 777u);
        BinaryPrimitives.WriteUInt32LittleEndian(focusBody.AsSpan(16, 4), (uint)(TextServiceFocusFlags.HasDoc | TextServiceFocusFlags.HasCtx | TextServiceFocusFlags.CanCompose | TextServiceFocusFlags.HasFocus));
        BinaryPrimitives.WriteUInt32LittleEndian(focusBody.AsSpan(20, 4), 42u);
        Check("Focus frame decodes cleanly with ContextId and HasFocus", TextServiceProtocol.TryDecodeBody(focusBody, 500, out var decodedFocus)
            && decodedFocus.Type == TextServiceMessageType.Focus
            && decodedFocus.Focus is { WindowHandle: 0x1234, ProcessId: 777, CanCompose: true, IsPassword: false, ContextId: 42, HasFocus: true });

        // Wrong version rejected
        focusBody[0] = 99;
        Check("wrong protocol version rejected", !TextServiceProtocol.TryDecodeBody(focusBody, 500, out _));
        // Truncated frame rejected
        Check("truncated frame rejected", !TextServiceProtocol.TryDecodeBody(focusBody.AsSpan(0, 20), 500, out _));

        // Ack round-trip
        var ackBody = new byte[24];
        BinaryPrimitives.WriteUInt16LittleEndian(ackBody.AsSpan(0, 2), TextServiceProtocol.Version);
        BinaryPrimitives.WriteUInt16LittleEndian(ackBody.AsSpan(2, 2), (ushort)TextServiceMessageType.Ack);
        BinaryPrimitives.WriteUInt64LittleEndian(ackBody.AsSpan(4, 8), 0xABCDUL);
        BinaryPrimitives.WriteUInt32LittleEndian(ackBody.AsSpan(12, 4), 5u);
        BinaryPrimitives.WriteUInt32LittleEndian(ackBody.AsSpan(16, 4), (uint)(TextServiceAckFlags.Ok | TextServiceAckFlags.Cleared | TextServiceAckFlags.Leftover));
        BinaryPrimitives.WriteUInt32LittleEndian(ackBody.AsSpan(20, 4), 0u);
        Check("Ack frame decodes with counts & leftover", TextServiceProtocol.TryDecodeBody(ackBody, 600, out var decodedAck)
            && decodedAck.Ack is { TakeToken: 0xABCDUL, Sequence: 5, Ok: true, Cleared: true, Leftover: true, CharCount: 0 });

        // Channel tracker: token, stale, replay, coalescing
        var tracker = new LiveChannelTracker();
        tracker.BeginTake(1001);
        uint s1 = tracker.EnqueueUpdate("first");
        uint s2 = tracker.EnqueueUpdate("second");
        uint s3 = tracker.EnqueueUpdate("third");
        Check("coalescing keeps only newest update (no backlog)",
            s1 == 1 && s2 == 2 && s3 == 3
            && tracker.TryTakePending(out uint takenSeq, out string takenText)
            && takenSeq == 3 && takenText == "third"
            && !tracker.TryTakePending(out _, out _));

        Check("stale token ack rejected", !tracker.AcceptAck(new TextServiceAck(999, 3, TextServiceAckFlags.Ok, 5)));
        Check("future seq ack rejected", !tracker.AcceptAck(new TextServiceAck(1001, 4, TextServiceAckFlags.Ok, 5)));
        Check("zero seq ack rejected", !tracker.AcceptAck(new TextServiceAck(1001, 0, TextServiceAckFlags.Ok, 5)));
        Check("valid ack accepted", tracker.AcceptAck(new TextServiceAck(1001, 2, TextServiceAckFlags.Ok, 6)));
        Check("replayed seq ack rejected", !tracker.AcceptAck(new TextServiceAck(1001, 2, TextServiceAckFlags.Ok, 6)));
        Check("older seq ack rejected", !tracker.AcceptAck(new TextServiceAck(1001, 1, TextServiceAckFlags.Ok, 5)));
        Check("newer seq ack with leftover accepted", tracker.AcceptAck(new TextServiceAck(1001, 3, TextServiceAckFlags.Ok | TextServiceAckFlags.Cleared | TextServiceAckFlags.Leftover, 0)) && tracker.LeftoverReported);
        Check("stale terminated rejected", !tracker.AcceptTerminated(new TextServiceTerminated(999, 1, TextServiceAckFlags.Leftover)));

        // Install/update policy (K2/N2/N4): 64-bit ProgramFilesDir root, protocol version, helper presence, no HostExe
        const string pfDir = @"C:\Program Files";
        string pfRoot = TextServiceInstallPolicy.MachineRoot(pfDir);
        string shaA = new string('a', 64);
        string shaB = new string('b', 64);
        Check("ProgramFilesDir validator accepts drive-rooted path and rejects traversal/UNC/relative",
            TextServiceInstallPolicy.IsValidProgramFilesPath(pfDir)
            && TextServiceInstallPolicy.HelperPath(pfDir) == @"C:\Program Files\pFlow\pFlowTextServiceHelper.exe"
            && !TextServiceInstallPolicy.IsValidProgramFilesPath(@"\\server\share\Program Files")
            && !TextServiceInstallPolicy.IsValidProgramFilesPath(@"C:\Program Files\..\Temp")
            && !TextServiceInstallPolicy.IsValidProgramFilesPath(@"C:/Program Files")
            && !TextServiceInstallPolicy.IsValidProgramFilesPath("Program Files")
            && !TextServiceInstallPolicy.IsValidProgramFilesPath(""));
        Check("hash check requires 64 hex chars",
            TextServiceInstallPolicy.MatchesCompiledHash(shaA, shaA.ToUpperInvariant())
            && !TextServiceInstallPolicy.MatchesCompiledHash(shaA, shaB)
            && !TextServiceInstallPolicy.MatchesCompiledHash("deadbeef", "deadbeef"));
        Check("unchanged Program Files registration skips UAC (including for a second Windows account)",
            !TextServiceInstallPolicy.NeedsRegistration(true, pfRoot + @"\abc\pFlowTextService.dll", true, shaA, shaA.ToUpperInvariant(), pfRoot, TextServiceProtocol.Version, helperExists: true));
        Check("legacy ProgramData path requires migration to Program Files",
            TextServiceInstallPolicy.NeedsRegistration(true, @"C:\ProgramData\pFlow\TextService\abc\pFlowTextService.dll", true, shaA, shaA, pfRoot, TextServiceProtocol.Version, helperExists: true));
        Check("traversal path rejected by IsUnderTrustedRoot",
            !TextServiceInstallPolicy.IsUnderTrustedRoot(pfRoot + @"\..\evil\pFlowTextService.dll", pfRoot));
        Check("changed DLL bytes require re-registration",
            TextServiceInstallPolicy.NeedsRegistration(true, pfRoot + @"\abc\pFlowTextService.dll", true, shaA, shaB, pfRoot, TextServiceProtocol.Version, helperExists: true));
        Check("missing helper in Program Files requires re-registration",
            TextServiceInstallPolicy.NeedsRegistration(true, pfRoot + @"\abc\pFlowTextService.dll", true, shaA, shaA, pfRoot, TextServiceProtocol.Version, helperExists: false));
        Check("older ProtocolVersion falls back to preview and requires Setup re-registration",
            !TextServiceInstallPolicy.IsUsableRegistration(true, pfRoot + @"\abc\pFlowTextService.dll", true, pfRoot, 0)
            && !TextServiceInstallPolicy.IsUsableRegistration(true, pfRoot + @"\abc\pFlowTextService.dll", true, pfRoot, TextServiceProtocol.Version + 1)
            && TextServiceInstallPolicy.NeedsRegistration(true, pfRoot + @"\abc\pFlowTextService.dll", true, shaA, shaA, pfRoot, 0, helperExists: true));
        Check("missing registered file requires re-registration",
            TextServiceInstallPolicy.NeedsRegistration(true, pfRoot + @"\abc\pFlowTextService.dll", false, shaA, shaA, pfRoot, TextServiceProtocol.Version, helperExists: true));
        Check("unregistered requires registration",
            TextServiceInstallPolicy.NeedsRegistration(false, null, false, null, shaA, pfRoot, 0, helperExists: false));
        Check("LiveTextModes note mentions cursor and preview backup",
            LiveTextModes.Note(LiveTextModes.Show).Contains("cursor", StringComparison.OrdinalIgnoreCase)
            && LiveTextModes.Note(LiveTextModes.Show).Contains("preview", StringComparison.OrdinalIgnoreCase));

        Console.WriteLine($"{passed} live-cursor core & state-table checks passed ({tableCases} shared table cases).");
    }

    static string FindSharedStateTable()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null) {
            string candidate = Path.Combine(dir.FullName, "shared", "live-cursor", "state-table.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("shared/live-cursor/state-table.json not found from " + AppContext.BaseDirectory);
    }

    static LiveCursorEvent ParseEvent(JsonElement step)
    {
        string ev = step.GetProperty("event").GetString()!;
        return ev switch {
            "keyDown" => LiveCursorEvent.KeyDown(step.GetProperty("liveEnabled").GetBoolean(), step.GetProperty("allowed").GetBoolean()),
            "attached" => LiveCursorEvent.Attached(),
            "attachTimeout" => LiveCursorEvent.AttachTimeout(),
            "update" => LiveCursorEvent.Update(step.GetProperty("bytes").GetInt32(), step.GetProperty("seq").GetInt32()),
            "ack" => LiveCursorEvent.Ack(step.GetProperty("seq").GetInt32()),
            "markFailed" => LiveCursorEvent.MarkFailed(),
            "ackTimeout" => LiveCursorEvent.AckTimeout(),
            "appEndedComposition" => LiveCursorEvent.AppEndedComposition(),
            "focusChanged" => LiveCursorEvent.FocusChanged(),
            "userKeyOrClick" => LiveCursorEvent.UserKeyOrClick(),
            "userKeyOrClickLeftover" => LiveCursorEvent.UserKeyOrClickLeftover(),
            "userKeyOrClickUnconfirmed" => LiveCursorEvent.UserKeyOrClickUnconfirmed(),
            "leftoverReported" => LiveCursorEvent.LeftoverReported(),
            "clearLeftover" => LiveCursorEvent.ClearLeftover(),
            "helperDied" => LiveCursorEvent.HelperDied(),
            "releaseReady" => LiveCursorEvent.ReleaseReady(),
            "clearConfirmed" => LiveCursorEvent.ClearConfirmed(),
            "clearTimeout" => LiveCursorEvent.ClearTimeout(),
            "cancel" => LiveCursorEvent.Cancel(),
            _ => throw new InvalidOperationException("Unknown event: " + ev)
        };
    }

    static string FormatAction(LiveCursorAction a) => a switch {
        LiveCursorAction.SelectSource => "selectSource",
        LiveCursorAction.Mark => "mark",
        LiveCursorAction.Clear => "clear",
        LiveCursorAction.ClearAndWait => "clearAndWait",
        LiveCursorAction.RestoreSource => "restoreSource",
        LiveCursorAction.ShowPreview => "showPreview",
        LiveCursorAction.UpdatePreview => "updatePreview",
        LiveCursorAction.Deliver => "deliver",
        LiveCursorAction.RefuseComposing => "refuseComposing",
        LiveCursorAction.CancelTake => "cancelTake",
        LiveCursorAction.RecordLeftover => "recordLeftover",
        _ => throw new InvalidOperationException()
    };
}
