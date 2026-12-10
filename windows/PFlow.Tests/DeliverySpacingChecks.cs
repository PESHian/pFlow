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
        var (p1, _) = InsertionSpacing.PrepareForDelivery("Hello.", null, null, null, tracker, 500);
        Check(p1 == "Hello. ", "take 1 sentence end gets trailing space, no leading space");
        tracker.OnPasted(p1, 500);
        Check(tracker.State == BeforeCaret.Space, "pasted trailing space leaves Space state");

        // Take 2 immediately after: no double space.
        var (p2, _) = InsertionSpacing.PrepareForDelivery("How are you?", null, null, null, tracker, 500);
        Check(p2 == "How are you? ", "take 2 after sentence has single space between");
        tracker.OnPasted(p2, 500);

        // Take ending on a word: no trailing space, sets NeedsGap; next take gets leading space.
        var (p3, _) = InsertionSpacing.PrepareForDelivery("hello", null, null, null, new CaretSpacing(), 500);
        Check(p3 == "hello", "non-sentence gets no trailing space");
        tracker.OnPasted(p3, 500);
        Check(tracker.State == BeforeCaret.NeedsGap, "word end sets NeedsGap");
        var (p4, _) = InsertionSpacing.PrepareForDelivery("world", null, null, null, tracker, 500);
        Check(p4 == " world", "next take after word gets leading space");

        // Typed "Hi Sam," then dictated take.
        tracker.OnKeyDown(0x10, false, false, false); // Shift alone does not clear
        tracker.OnKeyDown(0x48, false, false, false); // H
        tracker.OnKeyDown(0x20, false, false, false); // Space
        Check(tracker.State == BeforeCaret.Space, "Space key sets Space");
        tracker.OnKeyDown(0xBC, false, false, false); // comma
        Check(tracker.State == BeforeCaret.NeedsGap, "punctuation key sets NeedsGap");
        var (p5, _) = InsertionSpacing.PrepareForDelivery("please check.", null, null, null, tracker, 500);
        Check(p5 == " please check. ", "typed comma then take is spaced");

        // Click resets state to Unknown so no stray space is added.
        tracker.OnPasted("hello", 500);
        Check(tracker.State == BeforeCaret.NeedsGap, "before click NeedsGap");
        tracker.OnClick();
        Check(tracker.State == BeforeCaret.Unknown, "click resets to Unknown");
        var (pClick, _) = InsertionSpacing.PrepareForDelivery("next", null, null, null, tracker, 500);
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
        var (d1, _) = InsertionSpacing.PrepareForDelivery("Harbor lights.", null, emptyReadable, null, docsTracker, 1);
        Check(d1 == "Harbor lights. ", "first take in empty readable box has no leading space");
        docsTracker.OnPasted(d1, 1);
        var (d2, _) = InsertionSpacing.PrepareForDelivery("Boats are in.", null, emptyReadable, null, docsTracker, 1);
        Check(d1 + d2 == "Harbor lights. Boats are in. ", "two takes in empty readable box have one space between");
        docsTracker.OnKeyDown(0xBC, false, false, false); // typed comma
        var (d3, _) = InsertionSpacing.PrepareForDelivery("please check.", null, emptyReadable, null, docsTracker, 1);
        Check("Hi Sam," + d3 == "Hi Sam, please check. ", "typed comma then take in empty readable box is spaced");

        // Serious 1: lying 16-char Docs buffer (fact outranks read; mismatch marks window per window).
        var lying16 = new FieldState(700, 100, "", "unrelated text  ", 16, 0);
        var lying16Zwsp = new FieldState(701, 100, "", new string('\u200B', 16), 16, 0);
        var lying16AtZero = new FieldState(702, 100, "", "0123456789abcdef", 0, 0);
        // 1. Typed "Hi Sam," then a take in a box whose read is 16 unrelated characters -> one space.
        foreach (var lying in new[] { lying16, lying16AtZero }) {
            var t = new CaretSpacing();
            t.OnWindowChanged(lying.Window);
            t.OnKeyDown(0xBC, false, false, false); // typed comma
            var (typedTake, _) = InsertionSpacing.PrepareForDelivery("please check.", null, lying, null, t, lying.Window);
            Check("Hi Sam," + typedTake == "Hi Sam, please check. ", "typed Hi Sam, then take in 16-char lying box has one space");
            Check(t.ReadsMismatched(lying.Window), "lying 16-char read differing from typed fact marks window");
        }
        {
            // Rule (a) independently of (c): read agrees on kind (word before caret) but mid-word AtCaret would suppress space; fact still wins.
            var midWordRead = new FieldState(703, 100, "", "unrelated buffer", 3, 0);
            var t = new CaretSpacing();
            t.OnWindowChanged(703);
            t.OnKeyDown(0xBC, false, false, false);
            var (typedTake, _) = InsertionSpacing.PrepareForDelivery("please check.", null, midWordRead, null, t, 703);
            Check(typedTake.StartsWith(" please check.", StringComparison.Ordinal), "known fact outranks read for leading space even when read agrees on kind");
        }
        {
            var t = new CaretSpacing();
            t.OnWindowChanged(lying16Zwsp.Window);
            t.OnKeyDown(0xBC, false, false, false); // typed comma
            var (typedTake, _) = InsertionSpacing.PrepareForDelivery("please check.", null, lying16Zwsp, null, t, lying16Zwsp.Window);
            Check("Hi Sam," + typedTake == "Hi Sam, please check. ", "typed Hi Sam, then take in 16-char residue-only box has one space");
        }

        // 2. Two takes in a row in that 16-char lying box: one space, and window is marked after the second.
        {
            var t = new CaretSpacing();
            var (l1, _) = InsertionSpacing.PrepareForDelivery("Harbor lights.", null, lying16, null, t, 700);
            t.OnPasted(l1, 700);
            Check(!t.ReadsMismatched(700), "first take with unknown fact does not mark window yet");
            var (l2, _) = InsertionSpacing.PrepareForDelivery("Boats are in.", null, lying16, null, t, 700);
            t.OnPasted(l2, 700);
            Check(l1 + l2 == "Harbor lights. Boats are in. ", "two takes in a row in 16-char lying box have one space between");
            Check(t.ReadsMismatched(700), "window is marked after second take in lying box");

            // 3. After the mark, click back to end of finished sentence then a take -> spaced by sentence-end space.
            t.OnClick();
            Check(t.State == BeforeCaret.Unknown && t.ReadsMismatched(700), "click clears fact but preserves window mark");
            var lyingLetters = new FieldState(700, 100, "", "unrelated buffer", 16, 0);
            var (l3, _) = InsertionSpacing.PrepareForDelivery("Rain is coming.", null, lyingLetters, null, t, 700);
            Check(l1 + l2 + l3 == "Harbor lights. Boats are in. Rain is coming. ", "after mark, click back to end of sentence is spaced by sentence-end space");

            // 6. The mark is per window: another truthful window with unknown fact still reads and spaces cleanly.
            t.OnWindowChanged(800);
            Check(!t.ReadsMismatched(800) && t.ReadsMismatched(700), "mismatch mark is per window");
            var otherWindow = new FieldState(800, 200, "id", "Hello.", 6, 0);
            var (otherTake, _) = InsertionSpacing.PrepareForDelivery("world", null, otherWindow, null, t, 800);
            Check(otherTake == " world" && !t.ReadsMismatched(800), "unmarked window still gets space from truthful read when fact is unknown");
        }

        // 4. Truthful box (Notepad-like) is never marked across ten takes.
        {
            var notepad = new CaretSpacing();
            string doc = "";
            string[] takes = [
                "First sentence.", "Second sentence.", "Third phrase", "fourth phrase.",
                "Fifth sentence!", "Sixth?", "Seventh line.\n", "Eighth sentence.",
                "Ninth phrase", "Tenth sentence."
            ];
            for (int i = 0; i < takes.Length; i++) {
                var state = new FieldState(900, 300, "edit", doc, doc.Length, 0);
                var (padded, _) = InsertionSpacing.PrepareForDelivery(takes[i], null, state, null, notepad, 900);
                doc += padded;
                notepad.OnPasted(padded, 900);
                Check(!notepad.ReadsMismatched(900), $"truthful Notepad box never marked on take {i + 1}");
            }
            Check(!doc.Contains("  "), "truthful Notepad box has no double spaces across ten takes");
            Check(doc.Contains("First sentence. Second sentence. Third phrase fourth phrase."), "truthful Notepad box spaces ten takes cleanly");
        }

        // 5. Fact unknown in a truthful box with text before caret gets the space from the read.
        {
            var truthful = new FieldState(901, 300, "id", "Hello", 5, 0);
            var fresh = new CaretSpacing();
            var (pRead, _) = InsertionSpacing.PrepareForDelivery("world", null, truthful, null, fresh, 901);
            Check(pRead == " world" && !fresh.ReadsMismatched(901), "fact unknown in truthful box gets space from read");
        }

        // Clicking pFlow's own capsule/waveform is detected by ClickInOwnWindow so SpacingWatch does not call OnClick.
        var ownBounds = new[] { new WorkArea(100, 200, 120, 40) };
        Check(CaretSpacing.ClickInOwnWindow(150, 220, ownBounds), "click inside capsule rect is own window");
        Check(!CaretSpacing.ClickInOwnWindow(50, 50, ownBounds), "click outside capsule rect is not own window");

        // Readable field with placeholder (empty T3 Code / Chat box): no stray space before first word.
        var emptyWeb = new FieldState(1, 2, "id", "Write a message", 15, 0);
        var (pEmpty, _) = InsertionSpacing.PrepareForDelivery("Hello", null, emptyWeb, new EditorPlaceholder.Start("Write a message"), new CaretSpacing(), 1);
        Check(pEmpty == "Hello", "readable placeholder box gets no stray leading space");
        var (pEmptySentence, _) = InsertionSpacing.PrepareForDelivery("See you at noon.", null, emptyWeb, new EditorPlaceholder.Start("Write a message"), new CaretSpacing(), 1);
        Check(pEmptySentence == "See you at noon. ", "empty box gets sentence-end trailing space");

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
