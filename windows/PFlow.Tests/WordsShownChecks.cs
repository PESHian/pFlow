using PFlow.Core;

// W029 S1 (Windows 0.1.29), the owner's two reports on 0.1.28. W9: a Copy card only when the words did not go
// in (the read-back rule after a paste or typed keys; the end of a Type-mode take). W10: live words always show
// somewhere (where they show; the preview's placement on every display). W4b: one more try before the preview
// (which refusals at the start get the two looks).
internal static class WordsShownChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }

    public static async Task<int> Run()
    {
        passed = 0;
        await ReadBackWait(); await HiddenField(); ReadBackRule(); ClipboardBack(); TypedEnd(); WhereWordsShow(); TakeSequence(); StartLooks(); HeldKey(); Placement();
        Console.WriteLine($"{passed} card and live-words checks passed.");
        return passed;
    }

    /// A simulated app that shows a write `showsAt` ms after it went out. The clock moves only while pFlow
    /// waits (and by `readCost` per read), so the checks run at once and the times are exact.
    static async Task<ReadBack.Result> Simulate(string before, string expected, int limit, int showsAt, Func<long, string?>? reads = null, bool answers = true, int readCost = 0, bool hidden = false)
    {
        long now = 0;
        return await ReadBack.Wait(() => { now += readCost; return reads != null ? reads(now) : now >= showsAt ? expected : before; }, before, expected, limit, () => answers,
            delay: ms => { now += ms; return Task.CompletedTask; }, clock: () => now, hidden: hidden);
    }

    /// W029 FINAL: a field that showed no readable text before the write (only its label, as VS Code's editor shows
    /// UI Automation) is looked at for the 0.1.28 wait, not S1's 2.5 s, so the next take and the person's clipboard
    /// are not held up; a field that could be read keeps S1's wait, and the busy rule stays as it is.
    static async Task HiddenField()
    {
        const string label = "The editor is not accessible at this time. Fictional label.", expected = "Harbor lights glow.";
        Check("a field whose text is only its label, with an empty value, shows no text (VS Code's editor)", ReadBack.LabelOnly(label, label, ""));
        Check("a value, a text that is not the label, no value pattern or no text at all is not a label alone",
            !ReadBack.LabelOnly("Fictional prefix.", "Find", "Fictional prefix.") && !ReadBack.LabelOnly("Fictional prefix.", "Find", "")
            && !ReadBack.LabelOnly("Find", "Find", null) && !ReadBack.LabelOnly("", "", ""));
        var paste = await Simulate("", expected, ReadBack.PasteMs, int.MaxValue, hidden: true);
        Check($"a paste into a field that showed only its label ends after the 0.1.28 wait, unconfirmed, no card ({paste.Outcome} after {paste.Ms} ms)",
            paste.Outcome == ReadBack.Outcome.Unconfirmed && paste.Ms >= 1000 && paste.Ms < 1100);
        var typed = await Simulate("", expected, ReadBack.TypedMs(expected.Length), int.MaxValue, hidden: true);
        Check($"typed keys into such a field end after the same wait ({typed.Ms} ms)", typed.Outcome == ReadBack.Outcome.Unconfirmed && typed.Ms >= 1000 && typed.Ms < 1100);
        var shows = await Simulate("", expected, ReadBack.PasteMs, showsAt: 300, hidden: true);
        Check("such a field that shows the words after all has landed", shows.Outcome == ReadBack.Outcome.Landed && shows.Ms >= 300);
        var readable = await Simulate("", expected, ReadBack.PasteMs, int.MaxValue);
        Check($"an empty field that could be read keeps S1's 2.5 s ({readable.Outcome} after {readable.Ms} ms)", readable.Outcome == ReadBack.Outcome.Unconfirmed && readable.Ms >= ReadBack.PasteMs);
        var busy = await Simulate("T", "T " + expected, ReadBack.PasteMs, int.MaxValue, answers: false, hidden: true);
        Check("the busy rule stays: reads as before in an app that stopped answering is busy, no card", busy.Outcome == ReadBack.Outcome.Busy);
    }

    static async Task ReadBackWait()
    {
        const string before = "Fictional prefix. ", expected = "Fictional prefix. Harbor lights glow.";
        var late = await Simulate(before, expected, ReadBack.PasteMs, showsAt: 1500);
        Check($"W9 cause 1: a paste a slow app shows after 1.5 s has landed, not 'nothing landed' (0.1.28 looked for 1 s) ({late.Outcome} at {late.Ms} ms)",
            late.Outcome == ReadBack.Outcome.Landed && late.Ms >= 1500);
        var typed = await Simulate(before, expected, ReadBack.TypedMs(19), showsAt: 2300);
        Check($"W9 cause 1: typed keys a slow app shows after 2.3 s have landed ({typed.Outcome})", typed.Outcome == ReadBack.Outcome.Landed);
        var never = await Simulate(before, expected, ReadBack.PasteMs, showsAt: int.MaxValue);
        Check($"never weakened: a field that still reads exactly as before after the wait took nothing, the card shows ({never.Outcome} after {never.Ms} ms)",
            never.Outcome == ReadBack.Outcome.NothingLanded && never.Ms >= ReadBack.PasteMs && never.Ms < ReadBack.PasteMs + 2 * ReadBack.LookMs);
        var hung = await Simulate(before, expected, ReadBack.PasteMs, showsAt: int.MaxValue, answers: false);
        Check("an app that reads as before but stopped answering may still take the write: busy, no card", hung.Outcome == ReadBack.Outcome.Busy);
        int asked = 0; long clock = 0;
        var quick = await ReadBack.Wait(() => expected, before, expected, ReadBack.PasteMs, () => { asked++; return true; }, ms => { clock += ms; return Task.CompletedTask; }, () => clock);
        Check("a write that shows at the first look is landed then, and the app is never asked whether it answers", quick.Outcome == ReadBack.Outcome.Landed && quick.Ms == ReadBack.LookMs && asked == 0);
        var failing = await Simulate(before, expected, ReadBack.PasteMs, 0, reads: _ => throw new InvalidOperationException("fictional COM failure"));
        Check($"W9 cause 4: reads that fail after the write are looks that saw nothing, never the take's outcome: unconfirmed, no card ({failing.Outcome})",
            failing.Outcome == ReadBack.Outcome.Unconfirmed);
        var unreadable = await Simulate(before, expected, ReadBack.PasteMs, 0, reads: _ => null);
        Check("a field that cannot be read at all after the write is unconfirmed, not 'nothing landed'", unreadable.Outcome == ReadBack.Outcome.Unconfirmed);
        var flaky = await Simulate(before, expected, ReadBack.PasteMs, 0, reads: now => now < 600 ? throw new TimeoutException("fictional busy app") : now >= 900 ? expected : before);
        Check("reads that fail for a moment, then the words: landed", flaky.Outcome == ReadBack.Outcome.Landed);
        var empty = await Simulate("", "Harbor lights.", ReadBack.PasteMs, int.MaxValue);
        Check("an empty field that stays empty cannot be told from a late one: unconfirmed, no card", empty.Outcome == ReadBack.Outcome.Unconfirmed);
        var slow = await Simulate(before, expected, ReadBack.PasteMs, int.MaxValue, readCost: 400);
        Check($"slow reads stretch the wait by one read at most ({slow.Ms} ms)", slow.Ms < ReadBack.PasteMs + 400 + 2 * ReadBack.LookMs);
        Check("typed text gets at least the paste's wait, longer text longer", ReadBack.TypedMs(0) == ReadBack.PasteMs && ReadBack.TypedMs(2000) > ReadBack.PasteMs);
    }

    /// Fix round 1, finding 1: after a paste into an app that did not answer, the person's clipboard is deferred,
    /// never dropped, and comes back once the app has answered again for a second (or after 30 s).
    static void ClipboardBack()
    {
        Check("fix 1: a busy app may still read the clipboard: the person's copy comes back when it answers again, never dropped",
            ClipboardReturn.After(keepCopy: false, appMayStillRead: true) == ClipboardReturn.Plan.WhenAppAnswers);
        Check("'Copy dictation to clipboard' keeps pFlow's words, busy or not; otherwise the person's copy comes back at once",
            ClipboardReturn.After(true, true) == ClipboardReturn.Plan.KeepWords && ClipboardReturn.After(true, false) == ClipboardReturn.Plan.KeepWords && ClipboardReturn.After(false, false) == ClipboardReturn.Plan.Now);
        bool answers = false; int asked = 0;
        var restore = new DeferredRestore(0);
        bool Due(long now) => restore.Due(now, () => { asked++; return answers; });
        bool early = Enumerable.Range(1, 59).Any(i => Due(i * 500 - 1));
        Check($"fix 1: an app that never answers keeps pFlow's words until 30 s, then the person's copy comes back ({asked} asks)", !early && Due(ClipboardReturn.LimitMs) && asked <= 60);
        restore = new DeferredRestore(0); asked = 0; answers = false;
        Due(4000); answers = true;
        Check("fix 1: the app answering again is not enough at once: its queued paste may still run", !Due(5000) && !Due(5500));
        Check("fix 1: after a second of answers the person's copy comes back", Due(6000));
        restore = new DeferredRestore(0); answers = true;
        Due(1000); Due(1500); answers = false; Due(2000); answers = true;
        Check("fix 1: a miss starts the second again", !Due(2500) && !Due(3000) && Due(3500));
        restore = new DeferredRestore(0); answers = true; asked = 0;
        for (long t = 0; t < 400; t += 50) Due(t);
        Check("fix 1: the app is asked at most every half second (each ask may wait on pFlow's UI)", asked == 1);
    }

    static void ReadBackRule()
    {
        Check("the field shows the text exactly", ReadBack.Shows("Fictional prefix. Harbor lights.", "Fictional prefix. Harbor lights.") == "exact");
        Check("W9 cause 3: any line break kind, a no-break space and an editor's curly quotes are the same text",
            ReadBack.Shows("Line one.\r\nIt\u2019s two.\u00A0Three", "Line one.\nIt's two. Three") == "exact" && ReadBack.Shows("\u201CQuoted\u201D \u2018here\u2019", "\"Quoted\" 'here'") == "exact");
        Check("W9 cause 3: a trailing space or reflowed lines are the same words",
            ReadBack.Shows("Harbor lights glow. ", "Harbor lights glow.") == "words" && ReadBack.Shows("Harbor\nlights  glow.", "Harbor lights glow.") == "words");
        Check("other words, letters or punctuation are never forgiven", ReadBack.Shows("Harbor lights glow", "Harbor lights glow.") == null
            && ReadBack.Shows("harbor lights glow.", "Harbor lights glow.") == null && ReadBack.Shows("Harbor light glow.", "Harbor lights glow.") == null && ReadBack.Shows(null, "x") == null);
        Check("only a field that held text and reads exactly as before took nothing; changed another way, empty or unreadable: unconfirmed",
            ReadBack.Decide("Dear Sam, ", "Dear Sam, ", () => true) == ReadBack.Outcome.NothingLanded && ReadBack.Decide("Dear Sam, ", "Dear Sam, thanks", () => true) == ReadBack.Outcome.Unconfirmed
            && ReadBack.Decide("", "", () => true) == ReadBack.Outcome.Unconfirmed && ReadBack.Decide("Dear Sam, ", "", () => true) == ReadBack.Outcome.Unconfirmed
            && ReadBack.Decide("Dear Sam, ", null, () => true) == ReadBack.Outcome.Unconfirmed && ReadBack.Decide("Dear Sam,\r\n", "Dear Sam,\n", () => true) == ReadBack.Outcome.NothingLanded);
    }

    /// A browser field typed into with keys (append only), owned by the test: it can refuse a key batch the way
    /// a guard does (no key goes out), lose the focus (the person switched windows), or hold a key down.
    sealed class KeysField(string value) : ILiveTextField
    {
        public string Value = value;
        public TextSpan Caret = new(value.Length, 0);
        public bool Away, RefuseNext, Held;
        public int Selects;
        public string LineBreak => " ";
        public string Method => "keys";
        public bool AppendOnly => true;
        public bool ReadyToWrite => !Held;
        public LiveFieldState State() => Away ? new(9, "other", false, true, null, null) : new(7, LiveFieldState.Target, false, true, Value, Caret);
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text)
        {
            if (RefuseNext) { RefuseNext = false; return false; }
            Value = Value[..range.Start] + text + Value[range.End..]; Caret = new(range.Start + text.Length, 0); return true;
        }
        public bool Select(TextSpan range) { Selects++; Caret = range; return true; }
        public bool Collapse() { Caret = new(Caret.End, 0); return true; }
    }

    static (LiveInlineSlot Slot, KeysField Field) Typed(string prefix, params string[] updates)
    {
        var field = new KeysField(prefix); var slot = new LiveInlineSlot();
        slot.Begin("t", field);
        foreach (string update in updates) slot.Reconcile("t", update);
        return (slot, field);
    }

    static void TypedEnd()
    {
        {
            var (slot, field) = Typed("Note: ", "harbor lights", "harbor lights glow");
            Check("typed so far: the settled words", field.Value == "Note: harbor lights");
            field.Caret = new(0, 0);
            var final = slot.Finalize("t", "harbor lights");
            Check($"W9 cause 2: typed words that are the finished text end the take as done after the caret moved, nothing selected, no card ({final.Result})",
                final.Result == LiveFinal.Applied && field.Value == "Note: harbor lights" && field.Selects == 0);
        }
        {
            var (slot, field) = Typed("Note: ", "harbor lights", "harbor lights glow");
            field.RefuseNext = true;
            var stop = slot.Reconcile("t", "harbor lights glow over");
            Check("a key batch a guard refused stops live typing for the take (uncertain)", stop == LiveStop.Uncertain && field.Value == "Note: harbor lights");
            var final = slot.Finalize("t", "harbor lights");
            Check($"W9 cause 2: after typing stopped, a field that shows the finished text is done, no card ({final.Result})", final.Result == LiveFinal.Applied);
        }
        {
            var (slot, field) = Typed("Note: ", "harbor lights", "harbor lights glow");
            field.Away = true;
            var final = slot.Finalize("t", "harbor lights");
            Check($"W9 cause 2: typed words that are the finished text and read back right are done when the field cannot be read now (another window in front) ({final.Result})",
                final.Result == LiveFinal.Applied);
        }
        {
            var (slot, field) = Typed("Note: ", "it's late", "it's late now");
            Check("typed so far: the settled words, with an apostrophe", field.Value == "Note: it's late");
            field.Value = field.Value.Replace('\'', '\u2019');
            var final = slot.Finalize("t", "it's late");
            Check($"W9 cause 3: an editor's own curly apostrophe in the typed words is still the finished text, no card ({final.Result})", final.Result == LiveFinal.Applied);
        }
        {
            var (slot, field) = Typed("Note: ", "harbor lights", "harbor lights glow");
            field.RefuseNext = true; slot.Reconcile("t", "harbor lights glow over");
            field.Away = true;
            Check("never weakened: after a write that did not read back, a field pFlow cannot read keeps the card", slot.Finalize("t", "harbor lights").Result == LiveFinal.Left);
        }
        {
            var (slot, field) = Typed("Note: ", "harbor lights", "harbor lights glow");
            field.Away = true;
            Check("never weakened: typed words that are not the finished text, in a field pFlow cannot read now, keep the card", slot.Finalize("t", "Harbor lights glow tonight.").Result == LiveFinal.Left);
        }
        {
            var (slot, field) = Typed("Note: ", "harbor lights", "harbor lights glow");
            field.Value += " QQ"; field.Caret = new(field.Value.Length, 0);
            Check("never weakened: a field the person changed keeps the card", slot.Finalize("t", "harbor lights").Result == LiveFinal.Left);
        }
        {
            var (slot, field) = Typed("Note: ", "harbor lights", "harbor lights glow");
            var final = slot.Finalize("t", "Harbor lights glow.");
            Check("unchanged: other finished text still selects pFlow's own words for the checked replace", final.Result == LiveFinal.Replace && field.Caret == new TextSpan(6, "harbor lights".Length));
        }
    }

    static void WhereWordsShow()
    {
        var states = Enum.GetValues<LiveTypingState>();
        string type = LiveTextModes.TypeInApp;
        Check("W10: Off shows nothing live, whatever typing or recognition does (and stays the default)",
            states.All(s => !LiveTextModes.ShowsCard(LiveTextModes.Off, s, 5000, false) && !LiveTextModes.ShowsCard(LiveTextModes.Off, s, 5000, true) && !LiveTextModes.ShowsCard(null, s, 5000, true))
            && LiveTextModes.Resolve(null) == LiveTextModes.Off);
        Check("W10: while pFlow writes into the app the words are there: only the recording control", !LiveTextModes.ShowsCard(type, LiveTypingState.Writing, 0, false) && !LiveTextModes.ShowsCard(type, LiveTypingState.Writing, 60_000, false));
        Check("W10: typing that never started shows the words in the card at once", LiveTextModes.ShowsCard(type, LiveTypingState.NotStarted, 0, false));
        Check("W10: typing that stopped partway shows the words in the card", LiveTextModes.ShowsCard(type, LiveTypingState.Stopped, 0, false));
        Check("W10: a short wait (the field getting ready, a key held) keeps the recording control; from about a second the card shows",
            !LiveTextModes.ShowsCard(type, LiveTypingState.Waiting, 0, false) && !LiveTextModes.ShowsCard(type, LiveTypingState.Waiting, LiveTextModes.WaitMs - 1, false)
            && LiveTextModes.ShowsCard(type, LiveTypingState.Waiting, LiveTextModes.WaitMs, false) && LiveTextModes.WaitMs == 1000);
        Check("W10: live recognition that stops shows the card's plain line, even while typing went on", states.All(s => LiveTextModes.ShowsCard(type, s, 0, true)));
        Check("W10: a saved 'Preview in pFlow' follows the same rule as Type", states.All(s => LiveTextModes.ShowsCard("preview", s, 1500, false) == LiveTextModes.ShowsCard(type, s, 1500, false)));
        Check("the card's plain lines are one short line", LiveInlineText.HeldBackNote.Length <= 50 && LiveTake.TooSlowNote.Length <= 70 && "Live words stopped".Length <= 50);
    }

    /// W10 as a take runs: what the app tells LiveWordsPlace, and where the words show at each moment.
    static void TakeSequence()
    {
        string type = LiveTextModes.TypeInApp;
        var place = new LiveWordsPlace();
        place.Begin(1000);
        place.Refused(LiveStop.Unsupported, looking: true);
        Check("W10/W4b: a field getting more looks keeps the recording control for now (the looks end before a second)", !place.Shows(type, recording: true, typing: false, now: 1500) && place.State(true, false) == LiveTypingState.Waiting);
        place.LooksOver();
        Check("W10/W4b: when the looks find nothing the card shows the words at once, with the reason", place.Shows(type, true, false, 1800) && place.Note(true, false) == LiveInlineText.PreviewNote(LiveStop.Unsupported));
        Check("the log says why without words", place.Why(true, false) == "typing did not start");
        place.Begin(5000);
        Check("W10: a take whose typing started shows only the recording control", !place.Shows(type, true, typing: true, now: 5100));
        Check("W10: a held key: the control for under a second", place.Held(true, 6000) && !place.Held(true, 6100) && !place.Shows(type, true, true, 6999));
        Check("W10: a key held past a second shows the words in the card, saying why", place.Shows(type, true, true, 7000) && place.Note(true, true) == LiveInlineText.HeldBackNote && place.Why(true, true) == "a key is held");
        place.Released();
        Check("fix 4: the key let go in silence: the card keeps the words (none typed yet) but no longer says a key is held",
            place.Shows(type, true, true, 7100) && place.Note(true, true) == null && !place.HeldDown);
        Check("W10: the next update finds the key up: the words go into the app again", place.Held(false, 7200) && !place.Shows(type, true, true, 7300) && !place.KeyUp);
        place.TypingStopped(LiveStop.Caret);
        Check("W10: typing that stops shows the words in the card with the stop's note", place.Shows(type, true, true, 7400) && place.Note(true, true) == LiveInlineText.StoppedNote(LiveStop.Caret));
        place.RecognitionStopped(LiveTake.TooSlowNote);
        Check("W10: recognition that stops shows the plain line", place.Shows(type, true, true, 7500) && place.Note(true, true) == LiveTake.TooSlowNote && place.Why(true, true) == "live words stopped");
        place.Begin(9000); place.Held(true, 9000);
        Check("W10: once recording stops nothing waits: a held key no longer brings the card", !place.Shows(type, recording: false, typing: true, now: 12000));
        place.Begin(20000); place.Refused(LiveStop.Permission, looking: false);
        Check("W10: a refusal that cannot pass shows the card at once, and keeps it while finishing", place.Shows(type, true, false, 20000) && place.Shows(type, false, false, 21000) && place.Note(true, false) == LiveInlineText.PreviewNote(LiveStop.Permission));
        Check("W10: Off never shows the card", !place.Shows(LiveTextModes.Off, true, false, 21000));
        place.Begin(30000);
        Check("a new take starts clean", !place.Looking && place.Stopped == null && place.LiveStopNote == null && place.StartNote == null && place.Shows(type, true, false, 30000));
    }

    sealed class Stub(LiveFieldState state) : ILiveTextField
    {
        public LiveFieldState State() => state;
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text) => false;
        public bool Select(TextSpan range) => false;
        public string LineBreak => "\r\n";
    }

    static void StartLooks()
    {
        Check("W4b: two more looks, about 0.3 s and 0.8 s into the take, both before the card's wait is over",
            LiveStartRetry.LooksMs.SequenceEqual([300, 800]) && LiveStartRetry.LooksMs.All(ms => ms < LiveTextModes.WaitMs));
        foreach (string why in new[] { LiveStartRetry.WentAway, LiveStartRetry.WentAway + " (COMException)", LiveStartRetry.CaretUnreadable + " (no selection)", LiveStartRetry.Settling + " (no focused window control)",
            LiveStartRetry.TextUnreadable, "control class other is not an edit or rich edit; " + LiveStartRetry.WentAway + " (ElementNotAvailableException)",
            "control class other is not an edit or rich edit; " + LiveStartRetry.WentAway + " (web field check: ArgumentException)" })
            Check("W4b: a reason that can pass gets the looks: " + why, LiveStartRetry.CanPass(why));
        foreach (string why in new[] { "password field", "Chromium app other than Chrome or Edge", "control class other is not an edit or rich edit; not a Chromium field (Win32)", "text is selected",
            "no range write (read-only, disabled or above pFlow)", "an input method that composes text is active", "Chromium placeholder pane (field not readable yet)", "field not readable: read-only",
            "field longer than 100000", "the take moved on", "" })
            Check("W4b: a refusal that cannot pass goes to the card at once: " + (why.Length == 0 ? "(empty)" : why), !LiveStartRetry.CanPass(why));
        Check("W4b: no reason, no looks", !LiveStartRetry.CanPass(null));
        var slot = new LiveInlineSlot();
        Check("W4b: a field whose text cannot be read this moment can pass", slot.Begin("a", new Stub(new(7, LiveFieldState.Target, false, true, null, new TextSpan(0, 0))), out string text) == LiveStop.Unsupported && LiveStartRetry.CanPass(text));
        Check("W4b: a caret that cannot be read this moment can pass", slot.Begin("b", new Stub(new(7, LiveFieldState.Target, false, true, "Note", null)), out string caret) == LiveStop.Unsupported && LiveStartRetry.CanPass(caret));
        Check("W4b: focus still moving to the field can pass", slot.Begin("c", new Stub(new(7, "other", false, true, "Note", new TextSpan(4, 0))), out string focus) == LiveStop.Unsupported && LiveStartRetry.CanPass(focus));
        Check("W4b: a password field never gets the looks", slot.Begin("d", new Stub(new(7, LiveFieldState.Target, true, true, "", new TextSpan(0, 0))), out string secret) == LiveStop.Secure && !LiveStartRetry.CanPass(secret));
        Check("W4b: an app above pFlow never gets the looks", slot.Begin("e", new Stub(new(7, LiveFieldState.Target, false, false, "Note", new TextSpan(4, 0))), out string admin) == LiveStop.Permission && !LiveStartRetry.CanPass(admin));
        Check("W4b: a field that takes live words starts at once", slot.Begin("f", new Stub(new(7, LiveFieldState.Target, false, true, "Note", new TextSpan(4, 0))), out string ok) == null && ok == "ok");
        Check("without a field the slot says so, and that is no reason to look again", slot.Begin("g", null, out string none) == LiveStop.Unsupported && none == "no field" && !LiveStartRetry.CanPass(none));
        // Fix round 1, finding 2: Chromium fields share one window; the looks hold to the very element focused at key down.
        int[] fieldA = [42, 7, 1001], fieldB = [42, 7, 1002];
        Check("fix 2: the looks need the element focused at key down: none known, no looks (the card at once)",
            LiveStartRetry.Looks(LiveStartRetry.WentAway, fieldA) && !LiveStartRetry.Looks(LiveStartRetry.WentAway, []) && !LiveStartRetry.Looks(LiveStartRetry.WentAway, null) && !LiveStartRetry.Looks("password field", fieldA));
        Check("fix 2: another field in the same window is never the same element", LiveStartRetry.SameElement(fieldA, [42, 7, 1001]) && !LiveStartRetry.SameElement(fieldA, fieldB) && !LiveStartRetry.SameElement([], []) && !LiveStartRetry.SameElement(fieldA, null));
        Check("fix 2: a look never starts typing after the person clicked or typed since key down", LiveStartRetry.Adopts(true, false) && !LiveStartRetry.Adopts(true, true) && !LiveStartRetry.Adopts(false, false));
    }

    static void HeldKey()
    {
        var field = new KeysField("Note: ") { Held = true }; var slot = new LiveInlineSlot(); slot.Begin("h", field);
        slot.Reconcile("h", "harbor lights"); var held = slot.Reconcile("h", "harbor lights glow");
        Check("W10: a held key holds the words back: nothing written, typing goes on, the slot says it waits", held == null && field.Value == "Note: " && slot.HeldBack("h") && !slot.HeldBack("other"));
        field.Held = false;
        Check("fix 4: with no update coming (silence), asking the field again finds the key up", !slot.RecheckHeld("h") && !slot.HeldBack("h") && !slot.RecheckHeld("other"));
        field.Held = true; slot.Reconcile("h", "harbor lights glow");
        Check("fix 4: a key still down is still held when asked again", slot.RecheckHeld("h"));
        field.Held = false; slot.Reconcile("h", "harbor lights glow"); slot.Reconcile("h", "harbor lights glow over");
        Check("W10: once the key is up the words go in and the wait is over", field.Value == "Note: harbor lights glow" && !slot.HeldBack("h"));
    }

    static void Placement()
    {
        var primary = new WorkArea(0, 0, 1920, 1040);
        var left = new WorkArea(-2560, -360, 2560, 1400, 1.5);
        var (x, y) = LivePreviewPlacement.Place([primary, left], new WorkArea(-1300, 900, 180, 48), 404, 150, 4);
        Check($"W10: on a 150% display left of and above the primary (negative coordinates) the card sits above the control, inside that display ({x}, {y})",
            x >= -2560 && x + 404 * 1.5 <= 0 && y == 900 - 4 * 1.5 - 150 * 1.5 && y >= -360);
        var right = new WorkArea(1920, 0, 3840, 2080, 2);
        (x, y) = LivePreviewPlacement.Place([primary, right], new WorkArea(1920 + 3700, 1950, 140, 40), 404, 150, 4);
        Check($"W10: mixed DPI: measured for the 200% display it goes to, the card stays on that display ({x}, {y})", x >= 1920 && x + 404 * 2 <= 1920 + 3840 && y >= 0 && y + 150 * 2 <= 2080);
        (x, y) = LivePreviewPlacement.Place([primary, right], new WorkArea(100, 980, 140, 40), 404, 150, 4);
        Check($"W10: on the 100% primary the same card keeps its 100% size ({x}, {y})", x == 0 && y == 980 - 4 - 150);
        (x, y) = LivePreviewPlacement.Place([primary, left], new WorkArea(-9000, 400, 140, 40), 404, 150, 4);
        Check($"W10: a control off every display puts the card on the nearest display, never off every screen ({x}, {y})", x >= -2560 && x + 404 * 1.5 <= 0 && y >= -360 && y + 150 * 1.5 <= 1040);
        (x, y) = LivePreviewPlacement.Place([primary, left], new WorkArea(500, 5000, 140, 40), 404, 150, 4);
        Check($"W10: below every display, the nearest one is used ({x}, {y})", x >= 0 && x + 404 <= 1920 && y >= 0 && y + 150 <= 1040);
        Check("W10: the card's room on a display is its width in the card's own units", LivePreviewPlacement.Room(right, 4) == 1912 && LivePreviewPlacement.Room(primary, 4) == 1912);
        Check("an unknown scale counts as 100%", LivePreviewPlacement.Place([primary with { Scale = 0 }], new WorkArea(900, 980, 120, 32), 404, 150, 4) == LivePreviewPlacement.Place([primary], new WorkArea(900, 980, 120, 32), 404, 150, 4));
    }
}
