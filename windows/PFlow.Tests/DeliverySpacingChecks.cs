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
        Check(!Delivery.ShouldKeepOnRefusal(r1, keepClipboard: true) && !Delivery.ShouldKeepOnRefusal(r1, keepClipboard: false), "password refusal never writes the clipboard");

        // Refusal 2: terminal or remote
        var r2Term = Delivery.Decide(ok with { TerminalOrRemoteReason = NoTypePlaces.Terminal });
        Check(!r2Term.ShouldSend && r2Term.Refusal == DeliveryRefusal.TerminalOrRemote && r2Term.Card == DeliveryCard.CopyOnly && !r2Term.PutWordsOnClipboard, "refusal 2 terminal");
        Check(Delivery.ShouldKeepOnRefusal(r2Term, keepClipboard: true) && !Delivery.ShouldKeepOnRefusal(r2Term, keepClipboard: false), "refusal 2 terminal honors CopyDictationToClipboard");
        var r2Remote = Delivery.Decide(ok with { TerminalOrRemoteReason = NoTypePlaces.Remote });
        Check(!r2Remote.ShouldSend && r2Remote.Refusal == DeliveryRefusal.TerminalOrRemote && r2Remote.Card == DeliveryCard.CopyOnly && !r2Remote.PutWordsOnClipboard, "refusal 2 remote");
        Check(Delivery.ShouldKeepOnRefusal(r2Remote, keepClipboard: true) && !Delivery.ShouldKeepOnRefusal(r2Remote, keepClipboard: false), "refusal 2 remote honors CopyDictationToClipboard");

        // Refusal 3: switched app or top-level window
        var r3App = Delivery.Decide(ok with { FrontApp = 200 });
        Check(!r3App.ShouldSend && r3App.Refusal == DeliveryRefusal.FocusChanged && r3App.Card == DeliveryCard.ClipboardPaste && r3App.PutWordsOnClipboard, "refusal 3 app changed");
        var r3Win = Delivery.Decide(ok with { FrontWindow = 600 });
        Check(!r3Win.ShouldSend && r3Win.Refusal == DeliveryRefusal.FocusChanged && r3Win.Card == DeliveryCard.ClipboardPaste && r3Win.PutWordsOnClipboard, "refusal 3 top-level window changed");
        var r3NoWin = Delivery.Decide(ok with { KeyDownWindow = null, FrontWindow = 600 });
        Check(r3NoWin.ShouldSend, "refusal 3 missing key-down window compares app only");

        // Refusal 4: elevated, accessibility off, keys held, SendInput 0
        var r4Elev = Delivery.Decide(ok with { Elevated = true });
        Check(!r4Elev.ShouldSend && r4Elev.Refusal == DeliveryRefusal.KeysBlocked && r4Elev.Card == DeliveryCard.ClipboardPaste && r4Elev.PutWordsOnClipboard, "refusal 4 elevated");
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
        Check(!r6.ShouldSend && r6.Refusal == DeliveryRefusal.Composing && r6.Card == DeliveryCard.ClipboardPaste && r6.PutWordsOnClipboard, "refusal 6 composing");

        // Refusal 7: read-only/disabled or open menu
        var r7Ro = Delivery.Decide(ok with { FieldEditable = false });
        Check(!r7Ro.ShouldSend && r7Ro.Refusal == DeliveryRefusal.NotEditable && r7Ro.Card == DeliveryCard.ClickAndPaste && r7Ro.PutWordsOnClipboard, "refusal 7 read-only/disabled");
        var r7Menu = Delivery.Decide(ok with { MenuOpen = true });
        Check(!r7Menu.ShouldSend && r7Menu.Refusal == DeliveryRefusal.NotEditable && r7Menu.Card == DeliveryCard.ClickAndPaste && r7Menu.PutWordsOnClipboard, "refusal 7 open menu");

        // Combined focus change + unavailable clipboard leaves clipboard untouched.
        var combo = Delivery.Decide(ok with { FrontApp = 200, ClipboardUnavailable = true });
        Check(!combo.ShouldSend && combo.Card == DeliveryCard.CopyOnly && !combo.PutWordsOnClipboard, "unavailable clipboard prevents writing on refusal");
    }

    static void SpacingChecks()
    {
        var tracker = new CaretSpacing();
        Check(tracker.State == BeforeCaret.Unknown, "initial state unknown");

        // Take 1 in empty unreadable doc: no leading space, trailing space on sentence end.
        var p1 = InsertionSpacing.PrepareForDelivery("Hello.", null, null, null, tracker.State);
        Check(p1.Text == "Hello. " && p1.ReadKind == SpacingReadKind.None, "take 1 sentence end gets trailing space, no leading space");
        tracker.OnPasted(p1.Text, 500);
        Check(tracker.State == BeforeCaret.Space, "pasted trailing space leaves Space state");

        // Take 2 immediately after: no double space.
        var p2 = InsertionSpacing.PrepareForDelivery("How are you?", null, null, null, tracker.State);
        Check(p2.Text == "How are you? ", "take 2 after sentence has single space between");
        tracker.OnPasted(p2.Text, 500);

        // Take ending on a word: no trailing space, sets Gap; next take gets leading space.
        var p3 = InsertionSpacing.PrepareForDelivery("hello", null, null, null, BeforeCaret.Unknown);
        Check(p3.Text == "hello", "non-sentence gets no trailing space");
        tracker.OnPasted(p3.Text, 500);
        Check(tracker.State == BeforeCaret.Gap, "word end sets Gap");
        var p4 = InsertionSpacing.PrepareForDelivery("world", null, null, null, tracker.State);
        Check(p4.Text == " world", "next take after word gets leading space");

        // Pasted text ending with a NoGapAfter char sets NoGapAfter, so next take adds no leading space.
        tracker.OnPasted("Call Sam (", 500);
        Check(tracker.State == BeforeCaret.NoGapAfter, "pasted open paren sets NoGapAfter");
        Check(InsertionSpacing.PrepareForDelivery("after lunch)", null, null, null, tracker.State).Text == "after lunch)", "NoGapAfter adds no leading space");

        // All NoGapAfter characters classify as NoGapAfter and never add a leading space.
        foreach (char noGap in "([{\u2018\u201C_-/'\\@#") {
            var nt = new CaretSpacing();
            nt.OnKeyDown(0x30, false, false, false, noGap);
            Check(nt.State == BeforeCaret.NoGapAfter, $"'{noGap}' classifies as NoGapAfter");
            Check(InsertionSpacing.PrepareForDelivery("Sam", null, null, null, nt.State).Text == "Sam", $"'{noGap}' adds no leading space");
        }

        // Notepad-like truthful box: type "Call Sam (" then take gives no space after "(", and a later click then take is spaced from the read.
        {
            var notepad = new CaretSpacing();
            notepad.OnWindowChanged(900);
            notepad.OnKeyDown(0x10, false, false, false, null); // Shift alone does not clear
            notepad.OnKeyDown(0x39, false, false, false, '(');
            Check(notepad.State == BeforeCaret.NoGapAfter, "typed '(' sets NoGapAfter");
            var callRead = new FieldState(900, 300, "edit", "Call Sam (", 10, 0);
            var afterParen = InsertionSpacing.PrepareForDelivery("after lunch).", null, callRead, null, notepad.State);
            Check("Call Sam (" + afterParen.Text == "Call Sam (after lunch).", "Notepad: typed 'Call Sam (' then take has no space after '('");
            notepad.OnPasted(afterParen.Text, 900);

            // Later in the same Notepad, click between "Hello" and " world" and dictate "there" -> spaced from read.
            notepad.OnClick();
            Check(notepad.State == BeforeCaret.Unknown, "click clears fact to Unknown");
            var clickRead = new FieldState(900, 300, "edit", "Hello world", 5, 0);
            var afterClick = InsertionSpacing.PrepareForDelivery("there", null, clickRead, null, notepad.State);
            Check(afterClick.Text == " there", "Notepad: click between 'Hello' and ' world' then take is spaced from read");
        }

        // "@" then a take -> no space in truthful, empty, residue-only, and 16-char boxes.
        foreach (var box in new FieldState?[] {
            new FieldState(901, 300, "edit", "Hi @", 4, 0),
            new FieldState(901, 300, "", "", 0, 0),
            new FieldState(901, 300, "", new string('\u200B', 16), 16, 0),
            new FieldState(901, 300, "", "unrelated text  ", 16, 0)
        }) {
            var t = new CaretSpacing();
            t.OnWindowChanged(901);
            t.OnKeyDown(0x32, false, false, false, '@');
            Check(t.State == BeforeCaret.NoGapAfter, "typed '@' sets NoGapAfter");
            var res = InsertionSpacing.PrepareForDelivery("Sam", null, box, null, t.State);
            Check("Hi @" + res.Text == "Hi @Sam", "typed '@' then take adds no space");
        }

        // Type "Hi Sam," then a take in empty, residue-only, and 16 unrelated characters boxes -> one space each time.
        var emptyBox = new FieldState(700, 100, "", "", 0, 0);
        var residueBox = new FieldState(701, 100, "", new string('\u200B', 16), 16, 0);
        var lying16Space = new FieldState(702, 100, "", "unrelated text  ", 16, 0);
        var lying16Zero = new FieldState(703, 100, "", "0123456789abcdef", 0, 0);
        var lying16MidWord = new FieldState(704, 100, "", "unrelated buffer", 3, 0);
        foreach (var (name, box, expectKind) in new (string, FieldState, SpacingReadKind)[] {
            ("empty", emptyBox, SpacingReadKind.Empty),
            ("residue-only", residueBox, SpacingReadKind.ResidueOnly),
            ("16-char trailing spaces", lying16Space, SpacingReadKind.Usable),
            ("16-char caret at 0", lying16Zero, SpacingReadKind.Usable),
            ("16-char mid-word", lying16MidWord, SpacingReadKind.Usable),
        }) {
            var t = new CaretSpacing();
            t.OnWindowChanged(box.Window);
            t.OnKeyDown(0x48, false, false, false, 'H');
            t.OnKeyDown(0x20, false, false, false, ' ');
            Check(t.State == BeforeCaret.Space, "Space key sets Space");
            t.OnKeyDown(0xBC, false, false, false, ',');
            Check(t.State == BeforeCaret.Gap, "comma key sets Gap");
            var res = InsertionSpacing.PrepareForDelivery("please check.", null, box, null, t.State);
            Check(res.ReadKind == expectKind, $"read kind matches for {name}");
            Check(("Hi Sam," + res.Text).StartsWith("Hi Sam, please check.", StringComparison.Ordinal) && !res.Text.StartsWith("  ", StringComparison.Ordinal),
                $"typed 'Hi Sam,' then take has one space in {name} box");
        }

        // Two takes in a row in each kind of box (empty, residue-only, 16-char lying, unreadable, truthful) -> one space between.
        foreach (var (name, box) in new (string, FieldState?)[] {
            ("empty", emptyBox),
            ("residue-only", residueBox),
            ("16-char trailing spaces", lying16Space),
            ("16-char caret at 0", lying16Zero),
            ("16-char mid-word", lying16MidWord),
            ("unreadable", null)
        }) {
            var st = new CaretSpacing();
            var s1 = InsertionSpacing.PrepareForDelivery("Harbor lights.", null, box, null, st.State);
            st.OnPasted(s1.Text, 700);
            var s2 = InsertionSpacing.PrepareForDelivery("Boats are in.", null, box, null, st.State);
            string combined = s1.Text + s2.Text;
            Check(combined.StartsWith("Harbor lights. Boats are in.", StringComparison.Ordinal) && !combined.Contains("  "),
                $"two sentence takes have one space between in {name} box");

            var wt = new CaretSpacing();
            var w1 = InsertionSpacing.PrepareForDelivery("Harbor lights", null, box, null, wt.State);
            wt.OnPasted(w1.Text, 700);
            var w2 = InsertionSpacing.PrepareForDelivery("near the pier", null, box, null, wt.State);
            string wordCombined = w1.Text + w2.Text;
            Check(wordCombined.StartsWith("Harbor lights near the pier", StringComparison.Ordinal) && !wordCombined.Contains("  "),
                $"two word takes have one space between in {name} box");
        }

        // Truthful Notepad-like box across ten takes: no double spaces, clean spacing.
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
                var padded = InsertionSpacing.PrepareForDelivery(takes[i], null, state, null, notepad.State);
                doc += padded.Text;
                notepad.OnPasted(padded.Text, 900);
            }
            Check(!doc.Contains("  "), "truthful Notepad box has no double spaces across ten takes");
            Check(doc == "First sentence. Second sentence. Third phrase fourth phrase. Fifth sentence! Sixth? Seventh line.\nEighth sentence. Ninth phrase Tenth sentence.",
                "truthful Notepad box spaces ten takes cleanly");
        }

        // Click back to the end of a finished sentence in an empty-reading box -> spaced by the sentence-end space.
        {
            var t = new CaretSpacing();
            var e1 = InsertionSpacing.PrepareForDelivery("Harbor lights.", null, emptyBox, null, t.State);
            t.OnPasted(e1.Text, 700);
            var e2 = InsertionSpacing.PrepareForDelivery("Boats are in.", null, emptyBox, null, t.State);
            t.OnPasted(e2.Text, 700);
            t.OnClick();
            Check(t.State == BeforeCaret.Unknown, "click clears fact before third take");
            var e3 = InsertionSpacing.PrepareForDelivery("Rain is coming.", null, emptyBox, null, t.State);
            Check(e1.Text + e2.Text + e3.Text == "Harbor lights. Boats are in. Rain is coming. ",
                "click back to end of finished sentence in empty-reading box is spaced by sentence-end space");
        }

        // Dead key, zero characters, more than one character, and control chars give Unknown.
        foreach (var (name, count, chars) in new (string, int, string)[] {
            ("dead key", -1, "^"),
            ("no char", 0, ""),
            ("two chars", 2, "ae"),
            ("backspace control", 1, "\b"),
            ("escape control", 1, "\x1B")
        }) {
            var t = new CaretSpacing();
            t.OnPasted("Hello", 500);
            Check(t.State == BeforeCaret.Gap, $"before {name} state is Gap");
            char? translated = CaretSpacing.SingleTypedChar(count, chars);
            Check(translated == null, $"{name} translates to null");
            t.OnKeyDown(0xDD, false, false, false, translated);
            Check(t.State == BeforeCaret.Unknown, $"{name} sets Unknown");
        }
        Check(CaretSpacing.SingleTypedChar(1, "(") == '(', "single visible char '(' translates");
        Check(CaretSpacing.SingleTypedChar(1, "@") == '@', "single visible char '@' translates");

        // Arrow key, Backspace, Delete, shortcut, tab switch, and window switch + back all give Unknown and nothing carries over.
        foreach (var reset in new Action[] {
            () => tracker.OnKeyDown(0x25, false, false, false, null), // Left arrow
            () => tracker.OnKeyDown(0x08, false, false, false, null), // Backspace
            () => tracker.OnKeyDown(0x2E, false, false, false, null), // Delete
            () => tracker.OnKeyDown(0x43, true, false, false, null),  // Ctrl+C
            () => tracker.OnKeyDown(0x09, true, false, false, null),  // Ctrl+Tab
            () => { tracker.OnWindowChanged(999); tracker.OnWindowChanged(500); } // switch window and back
        }) {
            tracker.OnPasted("word", 500);
            reset();
            Check(tracker.State == BeforeCaret.Unknown, "navigation/edit/shortcut/tab/window switch resets to Unknown");
        }

        // Switching from a lying Docs tab to a Gmail tab in the same Chrome window carries nothing over.
        {
            var chrome = new CaretSpacing();
            var d1 = InsertionSpacing.PrepareForDelivery("Harbor lights.", null, lying16Space, null, chrome.State);
            chrome.OnPasted(d1.Text, 500);
            var d2 = InsertionSpacing.PrepareForDelivery("Boats are in.", null, lying16Space, null, chrome.State);
            chrome.OnPasted(d2.Text, 500);
            // Ctrl+Tab to Gmail tab in same window 500, click after "Thanks", dictate "for the help."
            chrome.OnKeyDown(0x09, true, false, false, null);
            chrome.OnClick();
            Check(chrome.State == BeforeCaret.Unknown, "Ctrl+Tab + click gives Unknown");
            var gmailRead = new FieldState(500, 100, "compose", "Thanks", 6, 0);
            var gmailTake = InsertionSpacing.PrepareForDelivery("for the help.", null, gmailRead, null, chrome.State);
            Check("Thanks" + gmailTake.Text == "Thanks for the help.", "nothing carries over from Docs tab to Gmail tab in same window");
        }

        // Enter sets LineBreak; LineBreak adds no leading space; sentence-end rules hold.
        tracker.OnKeyDown(0x0D, false, false, false, '\r');
        Check(tracker.State == BeforeCaret.LineBreak, "Enter sets LineBreak");
        Check(InsertionSpacing.PrepareForDelivery("Next line.", null, null, null, BeforeCaret.LineBreak).Text == "Next line. ", "LineBreak adds no leading space");
        Check(!InsertionSpacing.EndsSentence("Done.\n"), "line break end gets no trailing space");
        Check(InsertionSpacing.EndsSentence("He said \"hi.\""), "closing quote after period ends sentence");
        Check(InsertionSpacing.EndsSentence("Done!\u201D"), "curly closing quote after exclamation ends sentence");

        IntPtr[] ownWindows = [100, 200];
        Check(CaretSpacing.ClickInOwnWindow(100, ownWindows) && CaretSpacing.ClickInOwnWindow(200, ownWindows),
            "frontmost capsule and card clicks are pFlow's");
        Check(!CaretSpacing.ClickInOwnWindow(300, ownWindows) && !CaretSpacing.ClickInOwnWindow(0, ownWindows),
            "an app over a pFlow window and unknown targets count as outside clicks");

        // Readable field with placeholder (empty T3 Code / Chat box): no stray space before first word, sentence-end space after.
        var emptyWeb = new FieldState(1, 2, "id", "Write a message", 15, 0);
        var pEmpty = InsertionSpacing.PrepareForDelivery("Hello", null, emptyWeb, new EditorPlaceholder.Start("Write a message"), BeforeCaret.Unknown);
        Check(pEmpty.Text == "Hello" && pEmpty.ReadKind == SpacingReadKind.Empty, "readable placeholder box gets no stray leading space");
        var pEmptySentence = InsertionSpacing.PrepareForDelivery("See you at noon.", null, emptyWeb, new EditorPlaceholder.Start("Write a message"), BeforeCaret.Unknown);
        Check(pEmptySentence.Text == "See you at noon. ", "empty box gets sentence-end trailing space");

        // Web residue-only placeholder reports ResidueOnly with raw length in word-free log summary.
        var webResidue = new FieldState(1, 2, "id", new string('\u200B', 16), 16, 0);
        var pResidue = InsertionSpacing.PrepareForDelivery("Secret words.", null, webResidue, new EditorPlaceholder.Start(null), BeforeCaret.Gap);
        string summary = pResidue.LogSummary();
        Check(summary == "spacing: read=residue-only len=16 fact=Gap decided=fact:Gap", "word-free log summary reports read kind, length, and deciding fact");
        Check(!summary.Contains("Secret", StringComparison.OrdinalIgnoreCase), "spacing log summary contains no dictated words");
        var pTruthful = InsertionSpacing.PrepareForDelivery("Secret words.", null, new FieldState(1, 2, "id", "Private text", 12, 0), null, BeforeCaret.Unknown);
        string readSummary = pTruthful.LogSummary();
        Check(readSummary == "spacing: read=usable len=12 fact=Unknown decided=read" && !readSummary.Contains("Private", StringComparison.OrdinalIgnoreCase),
            "word-free log summary reports usable read without document words");

        // SpacingFactMode.Watched vs SpacingFactMode.Unwatched (Linux):
        // Watched: known fact outranks usable read. Unwatched: usable read outranks stale fact; fact used only when read is not usable.
        {
            var trailingSpaceRead = new FieldState(1, 2, "id", "Hello ", 6, 0);
            var watchedOverSpace = InsertionSpacing.PrepareForDelivery("world", null, trailingSpaceRead, null, BeforeCaret.Gap, SpacingFactMode.Watched);
            Check(watchedOverSpace.Text == " world" && watchedOverSpace.LogSummary() == "spacing: read=usable len=6 fact=Gap decided=fact:Gap",
                "Watched: known Gap fact outranks usable read ending in space");

            var unwatchedOverSpace = InsertionSpacing.PrepareForDelivery("world", null, trailingSpaceRead, null, BeforeCaret.Gap, SpacingFactMode.Unwatched);
            Check(unwatchedOverSpace.Text == "world" && unwatchedOverSpace.LogSummary() == "spacing: read=usable len=6 fact=Gap decided=read",
                "Unwatched: usable read ending in space outranks stale Gap fact");

            var wordEndRead = new FieldState(1, 2, "id", "Hello", 5, 0);
            var watchedSpaceFact = InsertionSpacing.PrepareForDelivery("world", null, wordEndRead, null, BeforeCaret.Space, SpacingFactMode.Watched);
            Check(watchedSpaceFact.Text == "world" && watchedSpaceFact.LogSummary() == "spacing: read=usable len=5 fact=Space decided=fact:Space",
                "Watched: known Space fact outranks usable read ending in word");

            var unwatchedSpaceFact = InsertionSpacing.PrepareForDelivery("world", null, wordEndRead, null, BeforeCaret.Space, SpacingFactMode.Unwatched);
            Check(unwatchedSpaceFact.Text == " world" && unwatchedSpaceFact.LogSummary() == "spacing: read=usable len=5 fact=Space decided=read",
                "Unwatched: usable read ending in word outranks stale Space fact");

            var unwatchedNoRead = InsertionSpacing.PrepareForDelivery("world", null, null, null, BeforeCaret.Gap, SpacingFactMode.Unwatched);
            Check(unwatchedNoRead.Text == " world" && unwatchedNoRead.LogSummary() == "spacing: read=none len=0 fact=Gap decided=fact:Gap",
                "Unwatched: falls back to Gap fact when read is missing");

            var unwatchedEmptyRead = InsertionSpacing.PrepareForDelivery("world", null, new FieldState(1, 2, "id", "", 0, 0), null, BeforeCaret.Gap, SpacingFactMode.Unwatched);
            Check(unwatchedEmptyRead.Text == " world" && unwatchedEmptyRead.LogSummary() == "spacing: read=empty len=0 fact=Gap decided=fact:Gap",
                "Unwatched: falls back to Gap fact when read is empty");

            var unwatchedTracker = new CaretSpacing();
            unwatchedTracker.OnPasted("Hello", 10);
            unwatchedTracker.OnWindowChanged(20);
            var unwatchedAfterSwitch = InsertionSpacing.PrepareForDelivery("world", null, null, null, unwatchedTracker.State, SpacingFactMode.Unwatched);
            Check(unwatchedAfterSwitch.Text == "world" && unwatchedAfterSwitch.LogSummary() == "spacing: read=none len=0 fact=Unknown decided=none",
                "Unwatched: window change resets fact to Unknown");
        }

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
