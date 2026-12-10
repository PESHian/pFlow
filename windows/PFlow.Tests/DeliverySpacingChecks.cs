using PFlow.Core;

static class DeliverySpacingChecks
{
    static int checks;
    public static void Run()
    {
        checks = 0;
        DecisionChecks();
        SpacingChecks();
        Console.WriteLine($"PASS: Delivery decision and spacing checks ({checks} checks)");
    }

    static void DecisionChecks()
    {
        var ok = new DeliveryFacts(KeyDownApp: 100, KeyDownWindow: 500, FrontApp: 100, FrontWindow: 500, FieldEditable: true);
        Check(Delivery.Decide(ok).ShouldSend, "healthy take sends");

        // Unreadable field and unreadable window identity never refuse.
        var unreadable = new DeliveryFacts(KeyDownApp: 100, KeyDownWindow: null, FrontApp: 100, FrontWindow: null, FieldEditable: null);
        Check(Delivery.Decide(unreadable).ShouldSend, "unreadable field and missing window id send");

        var sameWindowOtherField = new DeliveryFacts(KeyDownApp: 100, KeyDownWindow: 500, FrontApp: 100, FrontWindow: 500, FieldEditable: null);
        Check(Delivery.Decide(sameWindowOtherField).ShouldSend, "different field or tab in same window sends");

        // Refusal 1: password
        var r1 = Delivery.Decide(ok with { Password = true });
        Check(!r1.ShouldSend && r1.Refusal == DeliveryRefusal.Password && r1.Card == DeliveryCard.CopyOnly && !r1.PutWordsOnClipboard, "refusal 1 password");
        Check(Delivery.ShouldKeepOnRefusal(r1, keepClipboard: true) && !Delivery.ShouldKeepOnRefusal(r1, keepClipboard: false), "refusal 1 honors CopyDictationToClipboard");

        // Refusal 2: terminal or remote
        var r2Term = Delivery.Decide(ok with { TerminalOrRemoteReason = NoTypePlaces.Terminal });
        Check(!r2Term.ShouldSend && r2Term.Refusal == DeliveryRefusal.TerminalOrRemote && r2Term.Card == DeliveryCard.CopyOnly && !r2Term.PutWordsOnClipboard, "refusal 2 terminal");
        Check(Delivery.ShouldKeepOnRefusal(r2Term, keepClipboard: true) && !Delivery.ShouldKeepOnRefusal(r2Term, keepClipboard: false), "refusal 2 terminal honors CopyDictationToClipboard");
        var r2Remote = Delivery.Decide(ok with { TerminalOrRemoteReason = NoTypePlaces.Remote });
        Check(!r2Remote.ShouldSend && r2Remote.Refusal == DeliveryRefusal.TerminalOrRemote && r2Remote.Card == DeliveryCard.CopyOnly && !r2Remote.PutWordsOnClipboard, "refusal 2 remote");
        Check(Delivery.ShouldKeepOnRefusal(r2Remote, keepClipboard: true) && !Delivery.ShouldKeepOnRefusal(r2Remote, keepClipboard: false), "refusal 2 remote honors CopyDictationToClipboard");

        // Refusal 3: switched app or top-level window
        var r3App = Delivery.Decide(ok with { FrontApp = 200 });
        Check(!r3App.ShouldSend && r3App.Refusal == DeliveryRefusal.FocusChanged && r3App.Card == DeliveryCard.ClipboardPaste && r3App.PromptReason == Delivery.PressPaste && r3App.PutWordsOnClipboard, "refusal 3 app changed");
        var r3Win = Delivery.Decide(ok with { FrontWindow = 600 });
        Check(!r3Win.ShouldSend && r3Win.Refusal == DeliveryRefusal.FocusChanged && r3Win.Card == DeliveryCard.ClipboardPaste && r3Win.PutWordsOnClipboard, "refusal 3 top-level window changed");
        var r3NoWin = Delivery.Decide(ok with { KeyDownWindow = null, FrontWindow = 600 });
        Check(r3NoWin.ShouldSend, "refusal 3 missing key-down window compares app only");

        // Refusal 4: elevated, accessibility off, keys held, SendInput 0
        var r4Elev = Delivery.Decide(ok with { Elevated = true });
        Check(!r4Elev.ShouldSend && r4Elev.Refusal == DeliveryRefusal.KeysBlocked && r4Elev.Card == DeliveryCard.ClipboardPaste && r4Elev.PromptReason == Delivery.PressPaste && r4Elev.PutWordsOnClipboard, "refusal 4 elevated");
        var r4Acc = Delivery.Decide(ok with { AccessibilityOff = true });
        Check(!r4Acc.ShouldSend && r4Acc.Refusal == DeliveryRefusal.KeysBlocked && r4Acc.Card == DeliveryCard.ClipboardPaste && r4Acc.PutWordsOnClipboard, "refusal 4 accessibility off");
        var r4Held = Delivery.Decide(ok with { KeysStillHeld = true });
        Check(!r4Held.ShouldSend && r4Held.Refusal == DeliveryRefusal.KeysBlocked && r4Held.Card == DeliveryCard.ClipboardPaste && r4Held.PutWordsOnClipboard, "refusal 4 keys held");
        var r4Send = Delivery.SendFailed();
        Check(!r4Send.ShouldSend && r4Send.Refusal == DeliveryRefusal.KeysBlocked && r4Send.Card == DeliveryCard.ClipboardPaste && r4Send.PutWordsOnClipboard, "refusal 4 SendInput 0");

        // Refusal 5: clipboard unavailable
        var r5 = Delivery.Decide(ok with { ClipboardUnavailable = true });
        Check(!r5.ShouldSend && r5.Refusal == DeliveryRefusal.ClipboardUnavailable && r5.Card == DeliveryCard.CopyOnly && !r5.PutWordsOnClipboard, "refusal 5 clipboard unavailable");

        // Refusal 6: IME composing
        var r6 = Delivery.Decide(ok with { Composing = true });
        Check(!r6.ShouldSend && r6.Refusal == DeliveryRefusal.Composing && r6.Card == DeliveryCard.ClipboardPaste && r6.PromptReason == Delivery.PressPaste && r6.PutWordsOnClipboard, "refusal 6 composing");

        // Refusal 7: read-only/disabled or open menu
        var r7Ro = Delivery.Decide(ok with { FieldEditable = false });
        Check(!r7Ro.ShouldSend && r7Ro.Refusal == DeliveryRefusal.NotEditable && r7Ro.Card == DeliveryCard.ClickAndPaste && r7Ro.PromptReason == Delivery.ClickAndPaste && r7Ro.PutWordsOnClipboard, "refusal 7 read-only/disabled");
        var r7Menu = Delivery.Decide(ok with { MenuOpen = true });
        Check(!r7Menu.ShouldSend && r7Menu.Refusal == DeliveryRefusal.NotEditable && r7Menu.Card == DeliveryCard.ClickAndPaste && r7Menu.PromptReason == Delivery.ClickAndPaste && r7Menu.PutWordsOnClipboard, "refusal 7 open menu");

        // Combined focus change + unavailable clipboard leaves clipboard untouched.
        var combo = Delivery.Decide(ok with { FrontApp = 200, ClipboardUnavailable = true });
        Check(!combo.ShouldSend && combo.Card == DeliveryCard.CopyOnly && !combo.PutWordsOnClipboard, "unavailable clipboard prevents writing on refusal");
    }

    static void SpacingChecks()
    {
        var tracker = new CaretSpacing();
        Check(tracker.State == BeforeCaret.Unknown, "initial state unknown");

        // Take 1 in empty unreadable doc: no leading space, trailing space on sentence end.
        var (p1, _) = InsertionSpacing.PrepareForDelivery("Hello.", null, null, null, tracker.State);
        Check(p1 == "Hello. ", "take 1 sentence end gets trailing space, no leading space");
        tracker.OnPasted(p1, 500);
        Check(tracker.State == BeforeCaret.Space, "pasted trailing space leaves Space state");

        // Take 2 immediately after: no double space.
        var (p2, _) = InsertionSpacing.PrepareForDelivery("How are you?", null, null, null, tracker.State);
        Check(p2 == "How are you? ", "take 2 after sentence has single space between");
        tracker.OnPasted(p2, 500);

        // Take ending on a word: no trailing space, sets NeedsGap; next take gets leading space.
        var (p3, _) = InsertionSpacing.PrepareForDelivery("hello", null, null, null, BeforeCaret.Unknown);
        Check(p3 == "hello", "non-sentence gets no trailing space");
        tracker.OnPasted(p3, 500);
        Check(tracker.State == BeforeCaret.NeedsGap, "word end sets NeedsGap");
        var (p4, _) = InsertionSpacing.PrepareForDelivery("world", null, null, null, tracker.State);
        Check(p4 == " world", "next take after word gets leading space");

        // Typed "Hi Sam," then dictated take.
        tracker.OnKeyDown(0x10, false, false, false); // Shift alone does not clear
        tracker.OnKeyDown(0x48, false, false, false); // H
        tracker.OnKeyDown(0x20, false, false, false); // Space
        Check(tracker.State == BeforeCaret.Space, "Space key sets Space");
        tracker.OnKeyDown(0xBC, false, false, false); // comma
        Check(tracker.State == BeforeCaret.NeedsGap, "punctuation key sets NeedsGap");
        var (p5, _) = InsertionSpacing.PrepareForDelivery("please check.", null, null, null, tracker.State);
        Check(p5 == " please check. ", "typed comma then take is spaced");

        // Click resets state to Unknown so no stray space is added.
        tracker.OnPasted("hello", 500);
        Check(tracker.State == BeforeCaret.NeedsGap, "before click NeedsGap");
        tracker.OnClick();
        Check(tracker.State == BeforeCaret.Unknown, "click resets to Unknown");
        var (pClick, _) = InsertionSpacing.PrepareForDelivery("next", null, null, null, tracker.State);
        Check(pClick == "next", "after click no leading space added");

        // Arrow key, Backspace, Delete, shortcut, window change all reset to Unknown.
        foreach (var reset in new Action[] {
            () => tracker.OnKeyDown(0x25, false, false, false), // Left arrow
            () => tracker.OnKeyDown(0x08, false, false, false), // Backspace
            () => tracker.OnKeyDown(0x2E, false, false, false), // Delete
            () => tracker.OnKeyDown(0x43, true, false, false),  // Ctrl+C
            () => tracker.OnWindowChanged(999)
        }) {
            tracker.OnPasted("word", 500);
            reset();
            Check(tracker.State == BeforeCaret.Unknown, "navigation/edit/shortcut/window change resets to Unknown");
        }

        // Enter sets LineBreak; line-break end gets no trailing space.
        tracker.OnKeyDown(0x0D, false, false, false);
        Check(tracker.State == BeforeCaret.LineBreak, "Enter sets LineBreak");
        Check(InsertionSpacing.ForUnreadable("Next line.", BeforeCaret.LineBreak) == new InsertionSpacing.Padding("", " "), "LineBreak adds no leading space");
        Check(!InsertionSpacing.EndsSentence("Done.\n"), "line break end gets no trailing space");
        Check(InsertionSpacing.EndsSentence("He said \"hi.\""), "closing quote after period ends sentence");
        Check(InsertionSpacing.EndsSentence("Done!\u201D"), "curly closing quote after exclamation ends sentence");

        // Readable field with empty text (Docs hidden input box) counts as unreadable for spacing.
        var emptyReadable = new FieldState(1, 2, "", "", 0, 0);
        var docsTracker = new CaretSpacing();
        var (d1, _) = InsertionSpacing.PrepareForDelivery("Harbor lights.", null, emptyReadable, null, docsTracker.State);
        Check(d1 == "Harbor lights. ", "first take in empty readable box has no leading space");
        docsTracker.OnPasted(d1, 1);
        var (d2, _) = InsertionSpacing.PrepareForDelivery("Boats are in.", null, emptyReadable, null, docsTracker.State);
        Check(d1 + d2 == "Harbor lights. Boats are in. ", "two takes in empty readable box have one space between");
        docsTracker.OnKeyDown(0xBC, false, false, false); // typed comma
        var (d3, _) = InsertionSpacing.PrepareForDelivery("please check.", null, emptyReadable, null, docsTracker.State);
        Check("Hi Sam," + d3 == "Hi Sam, please check. ", "typed comma then take in empty readable box is spaced");

        // Clicking pFlow's own capsule/waveform does not reset the spacing fact.
        var ownBounds = new[] { new WorkArea(100, 200, 120, 40) };
        Check(CaretSpacing.ClickInOwnWindow(150, 220, ownBounds), "click inside capsule rect is own window");
        Check(!CaretSpacing.ClickInOwnWindow(50, 50, ownBounds), "click outside capsule rect is not own window");
        var capTracker = new CaretSpacing();
        capTracker.OnPasted("hello", 500);
        capTracker.OnClick(onOwnWindow: true);
        Check(capTracker.State == BeforeCaret.NeedsGap, "own-window click preserves spacing fact");
        var (afterCap, _) = InsertionSpacing.PrepareForDelivery("world", null, emptyReadable, null, capTracker.State);
        Check(afterCap == " world", "take after clicking waveform stays spaced");

        // Readable field with placeholder (empty T3 Code / Chat box): no stray space.
        var emptyWeb = new FieldState(1, 2, "id", "Write a message", 0, 0);
        var (pEmpty, _) = InsertionSpacing.PrepareForDelivery("Hello", null, emptyWeb, new EditorPlaceholder.Start("Write a message"), BeforeCaret.NeedsGap);
        Check(pEmpty == "Hello", "readable placeholder box gets no stray space");

        // Readable field with text before caret uses AtCaret.
        var readable = new FieldState(1, 2, "id", "Hello", 5, 0);
        var (pRead, _) = InsertionSpacing.PrepareForDelivery("world", null, readable, null, BeforeCaret.Unknown);
        Check(pRead == " world", "readable field uses AtCaret");

        // Card lines never repeat "Press Ctrl+V" or "Click where you want it".
        foreach (var (status, card) in new[] {
            (Delivery.FocusChangedStatus, DeliveryCard.ClipboardPaste),
            (Delivery.KeysHeldStatus, DeliveryCard.ClipboardPaste),
            (Delivery.KeysBlockedStatus, DeliveryCard.ClipboardPaste),
            (Delivery.ComposingStatus, DeliveryCard.ClipboardPaste),
            (Delivery.MenuOpenStatus, DeliveryCard.ClickAndPaste),
            (Delivery.NotEditableStatus, DeliveryCard.ClickAndPaste),
        }) {
            var (_, reason, hint) = InsertionPrompt.CardLines(status, card);
            Check(!reason.Contains("Press Ctrl+V", StringComparison.OrdinalIgnoreCase), "card reason omits Press Ctrl+V: " + status);
            Check(hint.Contains("Ctrl+V", StringComparison.OrdinalIgnoreCase), "card hint carries Ctrl+V action once: " + status);
        }
    }

    static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); checks++; }
}
