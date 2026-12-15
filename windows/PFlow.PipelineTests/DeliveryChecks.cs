// Exercises production DictationPipeline, DictationPreparation, InsertionTarget.DeliverTake + ReadPasteFacts, and DocsMatch on Linux.
using PFlow.Core;
using PFlow.LiveTests;
using PFlow.Windows;

internal static class DeliveryChecks
{
    internal static async Task Run(string root)
    {
        int checks = 0;
        void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL delivery: " + name); checks++; }

        using var listenerData = System.Text.Json.JsonDocument.Parse(File.ReadAllText(SharedData.PathOf("listeners.json")));
        var firstChoice = listenerData.RootElement.GetProperty("firstChoice");
        // Only the Windows startup path should switch a saved Off once.
        foreach (string mode in new[] { "off", "type", "fresh", "bad" }) {
            string dir = Path.Combine(root, "live-start-" + mode);
            string file = Path.Combine(dir, "settings.json");
            if (mode != "fresh") {
                Directory.CreateDirectory(dir);
                File.WriteAllText(file, $$"""{"liveTextMode":"{{mode}}","templateCatalogVersion":2}""");
            }
            if (mode == "off")
                Check(new StateStore(dir).Preferences.LiveTextMode == LiveTextModes.Off, "shared load preserves saved Off");
            StateStore Start() => PFlow.Windows.Program.LoadStartupStore(dir, new LocalTextModel());
            var first = Start();
            Check(first.Preferences.SpeechListener == firstChoice.GetProperty(mode == "fresh" ? "new" : "existingWithoutChoice").GetString(), "Windows fresh Base or legacy Small " + mode);
            string expected = mode == "bad" ? LiveTextModes.Off : LiveTextModes.Show;
            Check(first.Preferences.LiveTextMode == expected && new StateStore(dir).Preferences.LiveTextMode == expected,
                "Windows first start saves the right live mode for " + mode);
            first.Preferences.LiveTextMode = LiveTextModes.Off;
            first.SavePreferences();
            var next = Start();
            Check(next.Preferences.LiveTextMode == LiveTextModes.Off, "chosen Off survives restart after " + mode);
            next.Preferences.Sounds = false;
            next.SavePreferences();
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            json["templateCatalogVersion"] = 1; // Exercise the automatic settings rewrite on update.
            File.WriteAllText(file, json.ToJsonString());
            Check(Start().Preferences.LiveTextMode == LiveTextModes.Off, "Off survives save and update after " + mode);
            json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            json["liveTextMode"] = "invalid";
            File.WriteAllText(file, json.ToJsonString());
            var recovered = Start();
            recovered.SavePreferences();
            Check(recovered.Preferences.LiveTextMode == LiveTextModes.Off && Start().Preferences.LiveTextMode == LiveTextModes.Off,
                "invalid live value recovers without repeating the switch after " + mode);
        }

        static PasteProbes OkProbes() => new(
            GetForegroundWindow: () => (IntPtr)500,
            GetWindowProcessId: _ => 100u,
            FocusedControl: _ => (IntPtr)600,
            FocusedElement: () => new object(),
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

        // 1. Healthy paste into empty readable field (Google Docs hidden input box):
        //    first take has no leading space, two takes in a row have one space between, typed "Hi Sam," then take is spaced.
        {
            var store = new StateStore(Path.Combine(root, "healthy-docs-empty"));
            store.Preferences.CopyDictationToClipboard = false;
            store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
            store.Preferences.Templates.Clear(); store.Preferences.ActiveTemplateId = null;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var emptyDocs = new FieldState(500, 100, "", "", 0, 0);
            var spacing = new CaretSpacing();

            var payload1 = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target1 = new InsertionTarget("") { Probes = OkProbes(), ReadableState = emptyDocs };
            var lease1 = new ClipboardLease();
            ClipboardLease.NextReady = lease1; ClipboardLease.NewReads = 0; ClipboardLease.KeptCopy = null;
            var outcome1 = await pipeline.Deliver(payload1, 3, target1, IntPtr.Zero, (_, _) => {}, default, spacing: spacing);
            Check(outcome1.Status == "Inserted" && outcome1.Prompt == null, "healthy Docs take 1 has no card");
            Check(lease1.Dispatches == 1 && lease1.LastPutText == "Harbor lights. ", "first take in empty box has no leading space and sentence-end trailing space");
            Check(lease1.Restored && !lease1.Kept, "clipboard restored when CopyDictationToClipboard is off");
            Check(store.History[^1].Text == "Harbor lights.", "History stores unpadded text");
            Check(spacing.State == BeforeCaret.Space, "spacing fact remembers trailing space");
            Check(!ClipboardLease.LastTypeable && ClipboardLease.NewReads == 0, "no typed fallback and prepared lease reused");

            // Take 2 in same Docs box (still reads empty): one space between sentences.
            var payload2 = await pipeline.Shape("Boats are in.", root, (_, _) => {}, default);
            var target2 = new InsertionTarget("") { Probes = OkProbes(), ReadableState = emptyDocs };
            var lease2 = new ClipboardLease();
            ClipboardLease.NextReady = lease2;
            var outcome2 = await pipeline.Deliver(payload2, 3, target2, IntPtr.Zero, (_, _) => {}, default, spacing: spacing);
            Check(outcome2.Prompt == null && lease2.Dispatches == 1, "healthy Docs take 2 pastes once");
            Check(lease1.LastPutText + lease2.LastPutText == "Harbor lights. Boats are in. ", "two sentence takes in Docs have one space between");

            // Non-sentence take followed by another take in empty readable Docs box: one space between.
            var wordSpacing = new CaretSpacing();
            var w1 = await pipeline.Shape("Harbor lights", root, (_, _) => {}, default);
            var wl1 = new ClipboardLease(); ClipboardLease.NextReady = wl1;
            await pipeline.Deliver(w1, 3, new InsertionTarget("") { Probes = OkProbes(), ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: wordSpacing);
            var w2 = await pipeline.Shape("near the pier", root, (_, _) => {}, default);
            var wl2 = new ClipboardLease(); ClipboardLease.NextReady = wl2;
            await pipeline.Deliver(w2, 3, new InsertionTarget("") { Probes = OkProbes(), ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: wordSpacing);
            Check(wl1.LastPutText + wl2.LastPutText == "Harbor lights near the pier", "two non-sentence takes in Docs have one space between");

            // Typed "Hi Sam," then dictated take into empty readable Docs box: spaced after comma.
            var typedSpacing = new CaretSpacing();
            typedSpacing.OnWindowChanged(500);
            typedSpacing.OnKeyDown(0x48, false, false, false, 'H');
            typedSpacing.OnKeyDown(0xBC, false, false, false, ',');
            var pTyped = await pipeline.Shape("please check.", root, (_, _) => {}, default);
            var lTyped = new ClipboardLease(); ClipboardLease.NextReady = lTyped;
            await pipeline.Deliver(pTyped, 3, new InsertionTarget("") { Probes = OkProbes(), ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: typedSpacing);
            Check("Hi Sam," + lTyped.LastPutText == "Hi Sam, please check. ", "typed Hi Sam, then take in Docs is spaced");

            // Lying 16-char Docs buffer through full DeliverTake: two takes spaced, and Ctrl+Tab to Gmail carries nothing over.
            var lyingSpacing = new CaretSpacing();
            var lying16 = new FieldState(500, 100, "", "unrelated text  ", 16, 0);
            var lm1 = new ClipboardLease(); ClipboardLease.NextReady = lm1;
            await pipeline.Deliver(payload1, 3, new InsertionTarget("") { Probes = OkProbes(), ReadableState = lying16 }, IntPtr.Zero, (_, _) => {}, default, spacing: lyingSpacing);
            var lm2 = new ClipboardLease(); ClipboardLease.NextReady = lm2;
            await pipeline.Deliver(payload2, 3, new InsertionTarget("") { Probes = OkProbes(), ReadableState = lying16 }, IntPtr.Zero, (_, _) => {}, default, spacing: lyingSpacing);
            Check(lm1.LastPutText + lm2.LastPutText == "Harbor lights. Boats are in.", "lying 16-char Docs box spaces two takes with one space");
            lyingSpacing.OnKeyDown(0x09, true, false, false, null); // Ctrl+Tab to Gmail tab in same window
            lyingSpacing.OnClick();
            var p3 = await pipeline.Shape("for the help.", root, (_, _) => {}, default);
            var lm3 = new ClipboardLease(); ClipboardLease.NextReady = lm3;
            await pipeline.Deliver(p3, 3, new InsertionTarget("") { Probes = OkProbes(), ReadableState = new FieldState(500, 100, "compose", "Thanks", 6, 0) }, IntPtr.Zero, (_, _) => {}, default, spacing: lyingSpacing);
            Check("Thanks" + lm3.LastPutText == "Thanks for the help.", "switching to Gmail tab in same Chrome window uses truthful read");

            // Typed "Call Sam (" in truthful Notepad-like box through full DeliverTake: no space after "(".
            var parenSpacing = new CaretSpacing();
            parenSpacing.OnWindowChanged(500);
            parenSpacing.OnKeyDown(0x39, false, false, false, '(');
            var pParen = await pipeline.Shape("after lunch).", root, (_, _) => {}, default);
            var lParen = new ClipboardLease(); ClipboardLease.NextReady = lParen;
            await pipeline.Deliver(pParen, 3, new InsertionTarget("") { Probes = OkProbes(), ReadableState = new FieldState(500, 100, "edit", "Call Sam (", 10, 0) }, IntPtr.Zero, (_, _) => {}, default, spacing: parenSpacing);
            Check("Call Sam (" + lParen.LastPutText == "Call Sam (after lunch).", "typed '(' in truthful box adds no space through DeliverTake");
        }

        // 2. CopyDictationToClipboard keeps unpadded words on clipboard.
        {
            var store = new StateStore(Path.Combine(root, "keep-unpadded"));
            store.Preferences.CopyDictationToClipboard = true;
            store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { Probes = OkProbes() with { ReadEditable = (_, _) => null } };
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
            var target = new InsertionTarget("") { Probes = OkProbes() with { ReadEditable = (_, _) => null }, BusyApp = true };
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Status == "Inserted" && outcome.Prompt == null && lease.Deferred && !lease.Restored, "busy app defers restore with no card");
        }

        // 4. All paste-time fact reads through REAL ReadPasteFacts + DeliverTake (one probe per fact).
        var ok = OkProbes();
        Check(TerminalPaste.Keys(PasteKey.CtrlShiftV).SequenceEqual(new ushort[] { 17, 16, 86 }) &&
            TerminalPaste.Keys(PasteKey.ShiftInsert).SequenceEqual(new ushort[] { 16, 45 }) &&
            TerminalPaste.Keys(PasteKey.CtrlV).SequenceEqual(new ushort[] { 17, 86 }), "paste chords without Enter");
        Check(TerminalPaste.Identify("Chrome_WidgetWin_1", "", "Code", "editor").Key == PasteKey.None &&
            TerminalPaste.Identify("Chrome_WidgetWin_1", "", "chrome", "xterm-helper-textarea").Key == PasteKey.Manual &&
            TerminalPaste.Identify("ConsoleWindowClass", "", "conhost", null).Key == PasteKey.Manual, "only verified hosts use shortcuts");
        foreach (bool toTerminal in new[] { true, false }) {
            var code = ok with { ProcessName = _ => "Code", FocusedClassName = _ => toTerminal ? "xterm-helper-textarea" : "editor" };
            var target = new InsertionTarget("") { Probes = code,
                StartedAt = TerminalPaste.Identify("Chrome_WidgetWin_1","","Code",toTerminal ? "editor" : "xterm-helper-textarea") };
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var pipeline = new DictationPipeline(new StateStore(Path.Combine(root,"cross"+toTerminal)),new Whisper(),new LocalTextModel());
            await pipeline.Deliver(new("one\ntwo",null,2),2,target,IntPtr.Zero,(_,_)=>{},default);
            Check(lease.Dispatches == 1 && lease.LastKey == (toTerminal ? "CtrlV" : "None") &&
                lease.LastPutText == (toTerminal ? "one two" : "one\ntwo"), "VS Code release field chooses paste " + toTerminal);
        }
        foreach (var (host, window, element, key) in new[] {
            ("WindowsTerminal","CASCADIA_HOSTING_WINDOW_CLASS","","CtrlShiftV"),
            ("mintty","mintty","","ShiftInsert"),
            ("Code","Chrome_WidgetWin_1","xterm-helper-textarea","CtrlV"),
            ("Cursor","Chrome_WidgetWin_1","xterm-helper-textarea","CtrlV"),
            ("VSCodium","Chrome_WidgetWin_1","input xterm-helper-textarea","CtrlV"),
            ("Windsurf","Chrome_WidgetWin_1","xterm-helper-textarea","CtrlV")
        }) {
            var route = TerminalPaste.Identify(window,window,host,element);
            var probes = ok with { ProcessName = _ => host, ClassName = _ => window, FocusedClassName = _ => element };
            var store = new StateStore(Path.Combine(root,host));
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            const string paragraphs = "First.\r\n\r\nNext.\nDone.";
            foreach (string scenario in new[] { "send","keep","failed","timeout","leftover","secret","remote","secret-off","remote-off","blocked","held","menu","focus" }) {
                var lines = new List<string>();
                var target = new InsertionTarget("") { StartedAt = route, LogHook = lines.Add, Probes = scenario switch {
                    "secret" or "secret-off" => probes with { IsStylePassword = _ => true },
                    "remote" or "remote-off" => probes with { ClassName = hwnd => hwnd == (IntPtr)500 ? "TscShellContainerClass" : window },
                    "blocked" => probes with { TargetAboveUs = _ => true },
                    "focus" => probes with { GetForegroundWindow = () => (IntPtr)810 },
                    "menu" => probes with { MenuOpen = _ => true },
                    _ => probes
                }, KeysStillHeld = scenario == "held" };
                var lease = new ClipboardLease { FailDispatch = scenario == "failed" };
                ClipboardLease.NextReady = lease;
                ClipboardLease.KeptCopy = null;
                store.Preferences.CopyDictationToClipboard = scenario is "keep" or "secret" or "remote";
                var result = await pipeline.Deliver(new(paragraphs,"rtf",3),3,target,IntPtr.Zero,(_,_)=>{},default,
                    liveClear: _ => Task.FromResult(new LiveReleaseClear(false,scenario=="leftover",scenario!="timeout",1)));
                bool sent = scenario is "send" or "keep";
                Check(lease.Dispatches == (sent || scenario=="failed" ? 1 : 0) && (result.Prompt == null) == sent, host+" "+scenario+" one-shot");
                Check(store.History[0].Text == paragraphs, "History retains paragraphs");
                Check(lines.Contains("terminal=" + host) && !lines.Any(l => l.Contains("First.")) &&
                    (sent ? lines.Contains("terminal sent=" + key) : lines.Any(l => l.Contains("refused"))), host + " terminal diagnostics " + scenario);
                if (!sent) {
                    var card = result.Prompt!.Value;
                    if (scenario == "blocked") Check(card.Reason == NoTypePlaces.Elevated,"administrator words");
                    var display = InsertionPrompt.CardLines(card.Reason, card.Card, card.Terminal != PasteKey.None);
                    Check(display.Title == "Not put in" && (display.Reason + display.Hint).Split("History").Length == 2, "History once " + scenario);
                    Check(card.Text == "First.  Next. Done.", "terminal card never copies line breaks");
                    bool hint = scenario is "blocked" or "held" or "menu" or "focus";
                    Check((TerminalPaste.Hint(card.Terminal) != null) == hint, "paste hint " + scenario);
                }
                if (sent) {
                    Check(lease.LastPutText=="First.  Next. Done." && lease.LastPutRtf==null && lease.LastKey==key, host+" terminal payload and key");
                    Check(lease.Restored == (scenario=="send") && lease.Kept == (scenario=="keep"), "terminal clipboard choice");
                } else if (scenario is "secret" or "remote") {
                    Check(lease.LastPutText == null && ClipboardLease.KeptCopy == "First.  Next. Done.", "explicit one-line copy " + scenario);
                } else if (scenario!="failed") Check(lease.LastPutText==null && ClipboardLease.KeptCopy==null, "refused before put "+scenario);
            }
        }
        var refusals = new (string Name, PasteProbes Probes, bool KeysHeld, bool NullLease, DeliveryCard ExpectedCard, bool ExpectClipboard)[] {
            ("password-uia", ok with { IsUiaPassword = _ => true }, false, false, DeliveryCard.CopyOnly, false),
            ("password-style", ok with { IsStylePassword = _ => true }, false, false, DeliveryCard.CopyOnly, false),
            ("password-msaa", ok with { IsMsaaPassword = (_, _) => true }, false, false, DeliveryCard.CopyOnly, false),
            ("terminal", ok with { ProcessName = _ => "conhost", ClassName = _ => "ConsoleWindowClass" }, false, false, DeliveryCard.CopyOnly, false),
            ("focus", ok with { GetForegroundWindow = () => (IntPtr)999 }, false, false, DeliveryCard.ClipboardPaste, true),
            ("elevated", ok with { TargetAboveUs = _ => true }, false, false, DeliveryCard.ClipboardPaste, true),
            ("keys-held", ok, true, false, DeliveryCard.ClipboardPaste, true),
            ("clipboard", ok, false, true, DeliveryCard.CopyOnly, false),
            ("composing", ok with { IsComposing = _ => true }, false, false, DeliveryCard.ClipboardPaste, true),
            ("readonly", ok with { ReadEditable = (_, _) => false }, false, false, DeliveryCard.ClickAndPaste, true),
            ("menu-open", ok with { MenuOpen = _ => true }, false, false, DeliveryCard.ClickAndPaste, true),
        };
        foreach (var item in refusals) {
            var store = new StateStore(Path.Combine(root, "refusal-" + item.Name));
            store.Preferences.CopyDictationToClipboard = false;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { Probes = item.Probes, KeysStillHeld = item.KeysHeld };
            var lease = item.NullLease ? null : new ClipboardLease();
            ClipboardLease.NextReady = lease; ClipboardLease.KeptCopy = null;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Prompt is { } prompt && prompt.Card == item.ExpectedCard && prompt.Text == "Harbor lights.", "refusal card " + item.Name);
            Check((lease?.Dispatches ?? 0) == 0, "refusal sends zero pastes " + item.Name);
            Check(item.ExpectClipboard ? ClipboardLease.KeptCopy == "Harbor lights." : ClipboardLease.KeptCopy == null, "refusal clipboard rule " + item.Name);
        }

        // 4b. Copy is independent of the permission to paste; card stays CopyOnly.
        foreach (var (name, probes) in new (string, PasteProbes)[] {
            ("remote-keep", ok with { ClassName = _ => "TscShellContainerClass" }),
            ("password-keep", ok with { IsUiaPassword = _ => true }),
            ("terminal-keep", ok with { ProcessName = _ => "conhost", ClassName = _ => "ConsoleWindowClass" })
        }) {
            var store = new StateStore(Path.Combine(root, "refusal-" + name));
            store.Preferences.CopyDictationToClipboard = true;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = new DictationPipeline.Prepared("Harbor\nlights.",null,2);
            var target = new InsertionTarget("") { Probes = probes };
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease; ClipboardLease.KeptCopy = null;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Prompt is { } prompt && prompt.Card == DeliveryCard.CopyOnly, name + " keeps same card");
            Check(lease.Dispatches == 0, name + " sends zero pastes");
            if (name == "terminal-keep") Check(TerminalPaste.Hint(outcome.Prompt!.Value.Terminal)
                == "Use the terminal’s Paste menu when it is safe.", "manual terminal paste menu");
            Check(ClipboardLease.KeptCopy == (name == "terminal-keep" ? "Harbor lights." : "Harbor\nlights."), name + " protects passwords and respects explicit Copy");
        }

        foreach (bool unavailable in new[] { true, false }) {
            bool draft = !unavailable;
            var target = new InsertionTarget("") { ApplicationId = "Code", Probes = ok with {
                FocusedClassName = _ => draft ? "xterm-helper-textarea" : "",
                ClassName = _ => draft ? "Chrome_WidgetWin_1" : "TscShellContainerClass"
            }};
            if (draft) Check(!target.CanMarkFirstDraft(), "cold Code terminal preview");
            draft = false;
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = unavailable ? null : lease;
            ClipboardLease.KeptCopy = null;
            var store = new StateStore(Path.Combine(root, "cold-copy"));
            store.Preferences.CopyDictationToClipboard = true;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            await pipeline.Deliver(new("One.\nTwo.", null, 2), 3, target, IntPtr.Zero, (_, _) => {}, default);
            Check(lease.Dispatches == 0 && ClipboardLease.KeptCopy == (unavailable ? null : "One. Two."),
                unavailable ? "remote clipboard unavailable" : "cold terminal to remote retains one line");
        }

        // 5. SendInput returning 0 (DispatchPaste throws) produces Refusal 4 card once, never retries.
        {
            var store = new StateStore(Path.Combine(root, "send-zero"));
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
            var target = new InsertionTarget("") { Probes = ok };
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
            var target = new InsertionTarget("") { Probes = ok, ReadableState = new FieldState(500, 100, "1", "Prior", 5, 0) };
            var lease = new ClipboardLease();
            ClipboardLease.NextReady = lease;
            var outcome = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
            Check(outcome.Prompt == null && lease.Dispatches == 1, route + " template pastes once");
            Check(lease.LastPutText == " " + payload.Text, route + " readable caret adds leading space");
            Check(store.History[^1].Text == payload.Text, route + " History stays unpadded");
        }

        // 7. DocsLive exact-match checks (cases 1-10, click-back, Gmail/Chat pages) normalize only line endings and reject extra spaces.
        {
            Check(DocsMatch.Exact("Line one.\r\n\r\nLine two.", "Line one.\n\nLine two."), "DocsMatch normalizes CRLF to LF");
            Check(!DocsMatch.Exact("Harbor lights.  Boats are in. ", "Harbor lights. Boats are in.", allowSingleSentenceSpace: true), "DocsMatch rejects double space between takes");
            Check(!DocsMatch.Exact(" Harbor lights. ", "Harbor lights.", allowSingleSentenceSpace: true), "DocsMatch rejects leading space");
            Check(!DocsMatch.Exact("Harbor lights.  ", "Harbor lights.", allowSingleSentenceSpace: true), "DocsMatch rejects double trailing space");
            Check(DocsMatch.Exact(DocsMatch.TrimSingleTerminator("Harbor lights.\r\n"), "Harbor lights."), "DocsMatch strips one app-added CRLF terminator");
            Check(DocsMatch.Exact(DocsMatch.TrimSingleTerminator("Harbor lights.\r"), "Harbor lights."), "DocsMatch strips one app-added CR terminator");
            Check(!DocsMatch.Exact(DocsMatch.TrimSingleTerminator("Harbor lights.\r\n\r\n"), "Harbor lights."), "DocsMatch rejects an extra line break beyond the single app terminator");
            Check(!DocsMatch.Exact(DocsMatch.TrimSingleTerminator("Harbor lights.\r\n"), "Harbor lights.\n"), "DocsMatch fails when expected text has one extra break");

            var store = new StateStore(Path.Combine(root, "docs-exact-suite"));
            store.Preferences.CopyDictationToClipboard = false;
            store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var emptyDocs = new FieldState(500, 100, "", "", 0, 0);

            // Simulated cases 1-10 in empty-reading Docs box through real DeliverTake + DocsMatch.Exact.
            var passSpacing = new CaretSpacing();
            string doc = "", expected = "";
            string[] passTakes = [
                "First take.", "Second take.", "Third take.", "Fourth take.", "Fifth take.",
                "Sixth take.", "Seventh take.", "Eighth take.", "Ninth take.", "Tenth take."
            ];
            for (int i = 0; i < passTakes.Length; i++) {
                var payload = await pipeline.Shape(passTakes[i], root, (_, _) => {}, default);
                var lease = new ClipboardLease(); ClipboardLease.NextReady = lease;
                await pipeline.Deliver(payload, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: passSpacing);
                doc += lease.LastPutText;
                expected = i == 0 ? passTakes[i] : expected + " " + passTakes[i];
                Check(DocsMatch.Exact(doc, expected, allowSingleSentenceSpace: true), $"DocsLive exact case {i + 1}/10");
            }

            // Simulated click-back case (case 12/13): two takes, click, third take.
            var clickSpacing = new CaretSpacing();
            string clickDoc = "";
            foreach (var (text, clickBefore) in new[] { ("Harbor lights.", false), ("Boats are in.", false), ("Rain is coming.", true) }) {
                if (clickBefore) clickSpacing.OnClick();
                var payload = await pipeline.Shape(text, root, (_, _) => {}, default);
                var lease = new ClipboardLease(); ClipboardLease.NextReady = lease;
                await pipeline.Deliver(payload, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: clickSpacing);
                clickDoc += lease.LastPutText;
            }
            Check(DocsMatch.Exact(clickDoc, "Harbor lights. Boats are in. Rain is coming.", allowSingleSentenceSpace: true), "DocsLive exact click-back case");

            // Simulated Gmail & Chat usable-reading boxes (cases 18 & 19 / 19 & 20): empty take 1 + take 2 spaced.
            foreach (string page in new[] { "gmail", "chat" }) {
                var pageSpacing = new CaretSpacing();
                string box = "";
                var l1 = new ClipboardLease(); ClipboardLease.NextReady = l1;
                await pipeline.Deliver(await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default), 2,
                    new InsertionTarget("") { Probes = ok, ReadableState = new FieldState(500, 100, page, box, box.Length, 0) }, IntPtr.Zero, (_, _) => {}, default, spacing: pageSpacing);
                box += l1.LastPutText;
                Check(DocsMatch.Exact(box, "Harbor lights.", allowSingleSentenceSpace: true), $"DocsLive exact {page} take 1");
                var l2 = new ClipboardLease(); ClipboardLease.NextReady = l2;
                await pipeline.Deliver(await pipeline.Shape("Boats are in.", root, (_, _) => {}, default), 2,
                    new InsertionTarget("") { Probes = ok, ReadableState = new FieldState(500, 100, page, box, box.Length, 0) }, IntPtr.Zero, (_, _) => {}, default, spacing: pageSpacing);
                box += l2.LastPutText;
                Check(DocsMatch.Exact(box, "Harbor lights. Boats are in.", allowSingleSentenceSpace: true), $"DocsLive exact {page} take 2");
            }
        }

        // 8. Settings item 7 (Templates availability & notice gate) end-to-end through Shape + Deliver.
        {
            var emptyDocs = new FieldState(500, 100, "", "", 0, 0);

            // (a) Saved template needing model + model missing -> cleared at startup and on Settings load, and no note after take.
            {
                string startupDir = Path.Combine(root, "tpl7-startup-missing");
                var setup = new StateStore(startupDir);
                var aiTpl = setup.Preferences.Templates.Single();
                setup.Preferences.ActiveTemplateId = aiTpl.Id;
                setup.Preferences.UseLocalAI = true;
                setup.Preferences.Cleanup = false; setup.Preferences.Paragraphs = false;
                setup.SavePreferences();

                var missingModel = new LocalTextModel { Ready = false };
                var started = PFlow.Windows.Program.LoadStartupStore(startupDir, missingModel);
                Check(started.Preferences.ActiveTemplateId == null && new StateStore(startupDir).Preferences.ActiveTemplateId == null,
                    "startup path clears saved AI template when model missing");

                // Settings load path also clears an unavailable saved choice and persists Plain dictation.
                string settingsDir = Path.Combine(root, "tpl7-settings-load-missing");
                var settingsSetup = new StateStore(settingsDir);
                var settingsAi = settingsSetup.Preferences.Templates.Single();
                settingsSetup.Preferences.ActiveTemplateId = settingsAi.Id;
                settingsSetup.SavePreferences();
                var loaded = new StateStore(settingsDir);
                bool settingsCleared = SettingsWindow.OnSettingsLoad(loaded, missingModel);
                Check(settingsCleared && loaded.Preferences.ActiveTemplateId == null && new StateStore(settingsDir).Preferences.ActiveTemplateId == null,
                    "Settings load path clears saved AI template when model missing");

                // Even if an un-cleared saved AI template reaches Shape/Deliver with model missing, no note shows.
                loaded.Preferences.ActiveTemplateId = settingsAi.Id;
                var pipeline = new DictationPipeline(loaded, new Whisper(), missingModel, new TemplateNoticeGate());
                var prep = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
                var lease = new ClipboardLease(); ClipboardLease.NextReady = lease;
                var res = await pipeline.Deliver(prep, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(res.Status == "Inserted" && res.Notice == null && res.Prompt == null, "saved AI template with model missing gives no note after take");
            }

            // (b) Settings switch-off and Plain dictation radio selection through real SettingsWindow actions.
            {
                var store = new StateStore(Path.Combine(root, "tpl7-settings-actions"));
                var aiTpl = store.Preferences.Templates.Single();
                var readyModel = new LocalTextModel { Ready = true };
                var missingModel = new LocalTextModel { Ready = false };

                Check(!SettingsWindow.OnTemplateChoiceSelected(store, missingModel, aiTpl) && store.Preferences.ActiveTemplateId == null,
                    "Settings refuses selecting AI template when model missing");
                Check(SettingsWindow.OnTemplateChoiceSelected(store, readyModel, aiTpl) && store.Preferences.ActiveTemplateId == aiTpl.Id,
                    "Settings selects AI template when model ready");
                Check(SettingsWindow.OnTemplateChoiceSelected(store, readyModel, null) && store.Preferences.ActiveTemplateId == null,
                    "Settings selecting Plain dictation turns off saved template");

                SettingsWindow.OnTemplateChoiceSelected(store, readyModel, aiTpl);
                SettingsWindow.OnUseLocalAIChanged(store, readyModel, false);
                Check(!store.Preferences.UseLocalAI && store.Preferences.ActiveTemplateId == null,
                    "Settings model switch turning off clears saved AI template");
            }

            // (c) Voice command + model missing -> one note on delivered take, none on refused take.
            {
                var store = new StateStore(Path.Combine(root, "tpl7-voice-missing"));
                store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
                var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel { Ready = false }, new TemplateNoticeGate());
                var prep = await pipeline.Shape("Template notes. Harbor lights.", root, (_, _) => {}, default);
                var lease = new ClipboardLease(); ClipboardLease.NextReady = lease;
                var sent = await pipeline.Deliver(prep, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(sent.Status == "Inserted" && sent.Notice == TemplateAvailability.DidNotRunNotice, "voice command + model missing shows one note on delivered take");

                var refusedLease = new ClipboardLease(); ClipboardLease.NextReady = refusedLease;
                var refused = await pipeline.Deliver(prep, 2, new InsertionTarget("") { Probes = ok with { GetForegroundWindow = () => (IntPtr)999 }, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(refused.Prompt != null && refused.Notice == null, "refused voice command take never gets template note");
            }

            // (d) Model ready, formatting fails on two takes in a row -> one note, not two; a working template take resets it so next failure shows again; refused take gets no note.
            {
                var store = new StateStore(Path.Combine(root, "tpl7-ready-fail-once"));
                store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
                store.Preferences.UseLocalAI = true;
                store.Preferences.ActiveTemplateId = store.Preferences.Templates.Single().Id;
                var model = new LocalTextModel { Ready = true, FailReport = true };
                var gate = new TemplateNoticeGate();

                // Refused failure first: no note, and does not consume the one-time notice.
                var p0 = new DictationPipeline(store, new Whisper(), model, gate);
                var prep0 = await p0.Shape("Harbor lights.", root, (_, _) => {}, default);
                var l0 = new ClipboardLease(); ClipboardLease.NextReady = l0;
                var r0 = await p0.Deliver(prep0, 2, new InsertionTarget("") { Probes = ok with { IsUiaPassword = _ => true }, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(r0.Prompt != null && r0.Notice == null, "refused saved template failure never gets template note");

                // First delivered failure -> notice shows once.
                var p1 = new DictationPipeline(store, new Whisper(), model, gate);
                var prep1 = await p1.Shape("Harbor lights.", root, (_, _) => {}, default);
                var l1 = new ClipboardLease(); ClipboardLease.NextReady = l1;
                var r1 = await p1.Deliver(prep1, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(r1.Status == "Inserted" && r1.Notice == TemplateAvailability.DidNotRunNotice, "first ready-model saved failure shows notice");

                // Second delivered failure -> quiet.
                var p2 = new DictationPipeline(store, new Whisper(), model, gate);
                var prep2 = await p2.Shape("Boats are in.", root, (_, _) => {}, default);
                var l2 = new ClipboardLease(); ClipboardLease.NextReady = l2;
                var r2 = await p2.Deliver(prep2, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(r2.Status == "Inserted" && r2.Notice == null, "second consecutive ready-model saved failure stays quiet");

                // Template take works -> resets gate quietly.
                model.FailReport = false;
                var p3 = new DictationPipeline(store, new Whisper(), model, gate);
                var prep3 = await p3.Shape("Rain is coming.", root, (_, _) => {}, default);
                var l3 = new ClipboardLease(); ClipboardLease.NextReady = l3;
                var r3 = await p3.Deliver(prep3, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(r3.Status == "Inserted" && r3.Notice == null && prep3.Rtf != null, "working template take formats cleanly and resets notice gate");

                // Next failure -> notice shows again.
                model.FailReport = true;
                var p4 = new DictationPipeline(store, new Whisper(), model, gate);
                var prep4 = await p4.Shape("Wind picked up.", root, (_, _) => {}, default);
                var l4 = new ClipboardLease(); ClipboardLease.NextReady = l4;
                var r4 = await p4.Deliver(prep4, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(r4.Status == "Inserted" && r4.Notice == TemplateAvailability.DidNotRunNotice, "failure after working template take shows notice again");
            }

            // (e) Template needing no model stays choosable and still formats with model missing.
            {
                var store = new StateStore(Path.Combine(root, "tpl7-no-model"));
                store.Preferences.Cleanup = false; store.Preferences.Paragraphs = false;
                var plainTpl = new DictationTemplate { Name = "Plain layout", Sections = [new() { Title = "Narrative", IncludeFullDictation = true }] };
                store.Preferences.Templates.Add(plainTpl);
                store.Preferences.ActiveTemplateId = plainTpl.Id;
                var missingModel = new LocalTextModel { Ready = false };
                Check(TemplateAvailability.CanChoose(plainTpl, missingModel.Availability(store.Preferences)), "no-model template stays choosable with model missing");
                Check(!TemplateAvailability.ClearUnavailableSaved(store.Preferences, missingModel.Availability(store.Preferences)) && store.Preferences.ActiveTemplateId == plainTpl.Id,
                    "no-model template is not cleared when model missing");
                var pipeline = new DictationPipeline(store, new Whisper(), missingModel, new TemplateNoticeGate());
                var prep = await pipeline.Shape("Harbor lights.", root, (_, _) => {}, default);
                var lease = new ClipboardLease(); ClipboardLease.NextReady = lease;
                var res = await pipeline.Deliver(prep, 2, new InsertionTarget("") { Probes = ok, ReadableState = emptyDocs }, IntPtr.Zero, (_, _) => {}, default, spacing: new CaretSpacing());
                Check(res.Status == "Inserted" && res.Notice == null && prep.Rtf != null && prep.Text.Contains("Plain layout"),
                    "no-model template still formats cleanly with model missing");
            }
        }

        Console.WriteLine($"delivery: {checks} production path checks passed");
    }
}

namespace PFlow.Windows {
    internal interface IInsertionTarget {
        bool CanInsert { get; } string ApplicationName { get; } string ApplicationId { get; }
        Task<DeliveryResult> DeliverTake(string text, IntPtr clipboardOwner, bool keepClipboard, CaretSpacing spacing, Func<bool> triggerKeyDown, CancellationToken cancel, string? rtf = null, Func<CancellationToken, Task<LiveReleaseClear>>? liveClear = null);
    }

    internal sealed partial class InsertionTarget(string initial) : IInsertionTarget {
        readonly IntPtr foreground = (IntPtr)500;
        readonly uint processId = 100;
        internal string Value = initial;
        internal ClipboardLease? PreparedClipboard;
        internal bool ClipboardPrepared;
        internal PasteProbes Probes = null!;
        internal bool KeysStillHeld;
        internal FieldState? ReadableState;
        internal EditorPlaceholder.Start? EmptyEditor { get; set; }
        internal bool BusyApp;
        public bool CanInsert => true;
        public string ApplicationName => "Fictional browser";
        public string ApplicationId { get; init; } = "fictional";
        internal static Action<bool>? Landing { get; set; }
        internal static Action<string, uint>? ClipboardStep { get; set; }

        Task<bool> WaitForKeysUp(Func<bool> triggerKeyDown, CancellationToken cancel) => Task.FromResult(KeysStillHeld);
        internal bool DelaySnapshot, SnapshotStarted;
        Task<Snapshot?> ReadSnapshot()
        {
            SnapshotStarted = true;
            if (DelaySnapshot) return Late();
            if (ReadableState is not { } field || SnapshotText(field.Length != 0, count => {
                if (count != 4097) throw new Exception("FAIL snapshot limit");
                return field.Text[..Math.Min(count, field.Text.Length)];
            }) == null) return Task.FromResult<Snapshot?>(null);
            return Task.FromResult(SnapshotOf(field, EmptyEditor));

            async Task<Snapshot?> Late()
            {
                await Task.Delay(2000);
                return SnapshotOf(ReadableState, EmptyEditor);
            }
        }
        (FieldState? State, EditorPlaceholder.Start? EmptyEditor) ReadCaretForSpacing() => (ReadableState, EmptyEditor);
        IntPtr PasteTargetWindow() => IntPtr.Zero;
        Task WaitAfterPaste(IntPtr app, Action<bool> setBusy) { setBusy(BusyApp); return Task.CompletedTask; }
        static bool Answers(IntPtr app, uint ms) => true;
        internal Action<string>? LogHook;
        void Log(string message) { LogHook?.Invoke(message); }
    }

    internal sealed class ClipboardLease : IDisposable {
        internal static ClipboardLease? NextReady, Used;
        internal static bool LastTypeable, LastKeep;
        internal static int NewReads;
        internal static string? KeptCopy;
        internal int Dispatches;
        internal string? LastKey;
        internal string? LastPutText, LastPutRtf;
        internal bool FailDispatch, Kept, Restored, Deferred;
        internal uint InstalledSequence = 1;
        internal ClipboardLease() { }
        internal ClipboardLease(IntPtr owner, bool restore) { NewReads++; throw new InvalidOperationException("Unexpected synchronous clipboard read"); }
        internal static ClipboardCapture<ClipboardLease>? BeginCapture(bool skip) => null;
        internal static Task<ClipboardLease?> Ready(IntPtr owner, bool keep, bool typeable, ClipboardCapture<ClipboardLease>? capture, CancellationToken cancel) { LastKeep = keep; LastTypeable = typeable; return Task.FromResult(NextReady); }
        internal static void KeepCopy(IntPtr owner, string text) => KeptCopy = text;
        internal void Put(string text, string? rtf = null) { Used = this; LastPutText = text; LastPutRtf = rtf; InstalledSequence++; }
        internal void DispatchPaste(PasteKey key = PasteKey.None) { LastKey = key.ToString(); Dispatches++; if (FailDispatch) throw new InvalidOperationException("Windows blocked keyboard input."); }
        internal void KeepUnpadded(string text) { LastPutText = text; Kept = true; }
        internal void Keep() => Kept = true;
        internal void Defer(Func<bool> answers) => Deferred = true;
        internal bool Restore() { Restored = true; return true; }
        public void Dispose() { }
    }
}
