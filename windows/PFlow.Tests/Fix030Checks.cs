using PFlow.Core;

internal static class Fix030Checks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    sealed class Field : ILiveTextField
    {
        public string Value = "Note: "; public TextSpan Caret = new(6, 0);
        public bool Accept = true, Send = true, Acted, Secure; public int QuietReads; public bool LateAction; public long App = 1; public string Element = LiveFieldState.Target;
        public bool AppendOnly => true;
        public bool LastReplaceSentKeys => Send;
        public bool SuggestionView, Delayed;
        string? expected; TextSpan expectedCaret;
        LiveFieldState Read() {
            expected ??= Value;
            return new(App, Element, Secure, true, SuggestionView ? LiveSuggestion.View(Value, Caret, expected, expectedCaret) : Value, Caret);
        }
        public string LineBreak => " ";
        public LiveFieldState State() => Read();
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text) {
            expected = Value[..range.Start] + text + Value[range.End..]; expectedCaret = new(range.Start + text.Length, 0);
            if (Send && !Delayed) { Value = Value[..range.Start] + text + Value[range.End..]; Caret = new(range.Start + text.Length, 0); }
            return Accept;
        }
        public bool Select(TextSpan range) { Caret = range; return true; }
        public bool Select(TextSpan range, bool requireQuiet) {
            if (requireQuiet && PersonActedDuringTake()) return false;
            var anchor = LiveSuggestion.SelectAnchor(range, Caret);
            string view = SuggestionView ? LiveSuggestion.View(Value, anchor, expected, expectedCaret) : Value;
            // The page drops its fictional suggestion on select, but retains any real trailing word.
            string settled = Value.Replace("fictional suggestion", "", StringComparison.Ordinal);
            if (!LiveSuggestion.Settled(requireQuiet, settled, view)) return false;
            Value = settled;
            return Select(range);
        }
        public bool PersonActedDuringTake() => Acted || LateAction && ++QuietReads > 1;
        public bool PersonActedSinceSelect() => false;
    }
    public static void Run(string? only = null)
    {
        if (only == null || only == "review-r1") {
            foreach (var (spoken, oldWord, split) in new[] {
                ("Let us meet at lunchtime tomorrow", "lunchtime", "lunch time"),
                ("Saturday meet the on", "the", "to day") })
            foreach (string suffix in new[] { "", "Signature" })
            foreach (string ghost in new[] { "", "fictional suggestion" }) {
                var f = new Field { Value = "Note: " + suffix, SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", spoken, spoken);
                f.Value = f.Value.Replace(oldWord, split, StringComparison.Ordinal);
                int at = f.Value.IndexOf(split, StringComparison.Ordinal) + split.Length;
                f.Value = f.Value.Insert(at, ghost); f.Caret = new(at, 0); string unchanged = f.Value;
                Check("R1 split word refuses " + spoken + "/" + suffix + "/" + ghost,
                    slot.Finalize("t", spoken + ".").Result == LiveFinal.Left && f.Value == unchanged && slot.Selection("t") == null);
            }
            Check("R1 unchanged take may keep suggestion", LiveSuggestion.Settled(false, "words suggestion", "words"));
            Check("R1 dismissed suggestion permits rewritten take", LiveSuggestion.Settled(true, "harbour", "harbour"));
        }
        if (only == null || only == "review-r3") {
            foreach (string whitespace in new[] { " ", "\t", "\u00a0" })
            foreach (bool pageSide in new[] { true, false }) {
                string suffix = pageSide ? "" : whitespace;
                var f = new Field { Value = "Note: " + suffix }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights glow", "harbor lights glow");
                f.Value = "Note: harbour lights glow" + (pageSide ? whitespace : ""); f.Caret = new(25, 0);
                string unchanged = f.Value;
                Check("R3 F preserves whitespace " + (int)whitespace[0] + "/" + pageSide,
                    slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Left && f.Value == unchanged);
            }
        }
        if (only == null || only == "round3-words") {
            foreach (var (prefix, late, words) in new[] { ("Hi ", "Bob,", "thanks for"), ("", "Hi", "thanks for"), ("Note: ", "Ana:", "harbor lights") }) {
                var f = new Field { Value = prefix, Caret = new(prefix.Length, 0), SuggestionView = true };
                var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", words, words);
                f.Value = prefix + late + words; f.Caret = new(f.Value.Length, 0);
                string unchanged = f.Value;
                Check("R3 glued typed word survives " + late, slot.Finalize("t", "Thanks for the notes.").Result == LiveFinal.Left && f.Value == unchanged && f.Caret.Length == 0 && slot.Selection("t") == null);
            }
            {
                var f = new Field(); var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "teh harbor lights", "teh harbor lights");
                f.Value = "Note: the harbor lights"; f.Caret = new(f.Value.Length, 0);
                Check("R3 first word autocorrect lands", slot.Finalize("t", "The harbor lights glow.").Result == LiveFinal.Replace);
            }
        }
        if (only == null || only == "round3-batch") {
            var f = new Field(); var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
            f.Send = false; f.Accept = false;
            slot.ReconcileCommitted("t", "harbor lights glow softly", "harbor lights glow softly");
            f.Value = "Note: harbour lights"; f.Caret = new(f.Value.Length, 0);
            Check("R3 unsent batch compares confirmed words", slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Replace);
        }
        if (only == null || only == "round3-tags") {
            Check("R3 own and person tags differ", PFlow.Windows.Native.OwnInputTag != PFlow.Windows.Native.PersonInputTag);
            var keys = new[] { PFlow.Windows.Native.Key(0x51), PFlow.Windows.Native.Key(0x51), PFlow.Windows.Native.Key(0x51) };
            keys[1].Data.Keyboard.Extra = PFlow.Windows.Native.PersonInputTag; keys[2].Data.Keyboard.Extra = 123;
            PFlow.Windows.Native.TagOwnInput(keys);
            Check("R3 untagged key gets own tag", keys[0].Data.Keyboard.Extra == PFlow.Windows.Native.OwnInputTag);
            Check("R3 tagged keys keep tags", keys[1].Data.Keyboard.Extra == PFlow.Windows.Native.PersonInputTag && keys[2].Data.Keyboard.Extra == 123);
        }
        if (only == "round2" || only == null) {
            foreach (string alien in new[] { "other writer's text at pFlow's start", "harbor lights plus extra", "one two three four" }) {
                var f = new Field { SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
                f.Value = "Note: " + alien; f.Caret = new(f.Value.Length, 0);
                Check("R2 alien span refuses " + alien, slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Left && f.Caret.Length == 0);
            }
            {
                var f = new Field { Value = "Hi Bo", Caret = new(5, 0), SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "thanks for the notes", "thanks for the notes");
                f.Value = "Hi Bob, thanks for the notes"; f.Caret = new(f.Value.Length, 0);
                Check("R2 stale hand typed prefix refuses", slot.Finalize("t", "Thanks for the notes.").Result == LiveFinal.Left);
            }
            Check("R2 suggestion preserves words beyond earlier caret", LiveSuggestion.View("Note: harbor lights glow softly", new(19, 0), "Note: harbor lights glow softly", new(31, 0)) == "Note: harbor lights glow softly");
            foreach (int at in new[] { 12, 19 }) {
                var f = new Field { SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights glow softly", "harbor lights glow softly");
                f.Caret = new(at, 0);
                Check("R2 caret inside own words refuses " + at, slot.Finalize("t", "Harbor lights glow softly.").Result == LiveFinal.Left && f.Caret.Length == 0);
            }
            foreach (bool first in new[] { true, false }) {
                var f = new Field { SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                if (!first) slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
                f.Delayed = true; f.Accept = false;
                slot.ReconcileCommitted("t", "harbor lights glow softly", "harbor lights glow softly");
                Check("R2 delayed sent keys stay uncertain " + first, slot.Finalize("t", "Harbor lights glow softly.").Result == LiveFinal.Left && f.Caret.Length == 0);
            }
            {
                var f = new Field { Value = "Hi Bob,\u00a0", Caret = new(8, 0), SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
                f.Value = "Hi Bob, harbour lights"; f.Caret = new(f.Value.Length, 0);
                Check("R2 Gmail trailing space rewrite lands", slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Replace && slot.Selection("t")?.Text == "harbour lights");
            }
        }
        if (only == null || only == "pause") {
            var planner = new FinishedPiecePlanner();
            planner.Append(Enumerable.Repeat((short)10000, 10 * 16000).ToArray());
            planner.Append(Enumerable.Range(0, 11200).Select(i => (short)(i % 2 == 0 ? 49 : -49)).ToArray());
            Check("ten seconds speech plus 0.7 seconds room noise never cuts at release", planner.Cuts == 0 && planner.Next() == null);
            Check("trailing pause stays with last words", planner.Tail(171200) is { Start: 0, Samples.Length: 171200 });
            planner.Append(Enumerable.Repeat((short)10000, 1600).ToArray());
            Check("resumed speech closes prior pause", planner.Next() is { End: 171200 });
            Check("resumed words stay in tail", planner.Tail(172800) is { Start: 171200, Samples.Length: 1600 });
        }
        if (only == null || only == "landing") {
            foreach (bool sent in new[] { true, false }) {
                var f = new Field { Accept = false, Send = sent }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
                Check("late read / refused batch safely lands " + sent, slot.Finalize("t", "Harbor lights glow.").Result == (sent ? LiveFinal.Replace : LiveFinal.NotTyped));
                Check("late read selects exactly pFlow words " + sent, sent ? slot.Selection("t")?.Text == "harbor lights" : f.Caret == new TextSpan(6, 0));
            }
            foreach (bool acted in new[] { false, true }) {
                var f = new Field { Acted = acted }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
                f.Value = "Note: harbour lights"; f.Caret = new(f.Value.Length, 0);
                slot.ReconcileCommitted("t", "harbor lights glow", "harbor lights glow");
                Check("rewritten word requires quiet take " + acted, slot.Finalize("t", "Harbor lights glow.").Result == (acted ? LiveFinal.Left : LiveFinal.Replace));
                Check("prefix survives rewrite " + acted, f.Value.StartsWith("Note: "));
            }
            {
                var f = new Field { LateAction = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
                f.Value = "Note: harbour lights"; f.Caret = new(f.Value.Length, 0);
                Check("input before selecting a rewrite refuses landing", slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Left && f.Caret.Length == 0);
            }
            foreach (string change in new[] { "prefix", "suffix", "selection", "focus", "secure" }) {
                var f = new Field(); var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
                if (change == "prefix") f.Value = "Mine: harbour lights";
                if (change == "suffix") f.Value = "Note: harbour lights own";
                if (change == "selection") f.Caret = new(6, 3);
                if (change == "focus") f.Element = "other";
                if (change == "secure") f.Secure = true;
                Check("changed boundaries or selection refuse " + change, slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Left);
            }
        }
        if (only == null || only == "consult") {
            // C1: the page shortens a word pFlow typed (the caret ends one before the caret pFlow expected) and shows a suggestion at the caret.
            foreach (var (was, now) in new[] { ("Saturday", "harbour"), ("market", "harbour"), ("morning", "harbour") }) {
                var f = new Field { SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "On Saturday morning the market", "On Saturday morning the market");
                string typed = "On Saturday morning the market".Replace(was, now);
                f.Value = "Note: " + typed + "fictional suggestion"; f.Caret = new(6 + typed.Length, 0);
                var final = slot.Finalize("t", "On Saturday morning, the market.");
                Check("C1 rewritten word (" + was + ", " + (now.Length - was.Length) + ") with a suggestion showing lands", final.Result == LiveFinal.Replace && slot.Selection("t") == new OwnedWords(6, typed));
            }
            // C1b: the same with text after pFlow's words, so pFlow typed a space behind them.
            {
                var f = new Field { Value = "Note: Signature", Caret = new(6, 0), SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "On Saturday morning the market", "On Saturday morning the market");
                Check("C1b pFlow typed a space before the signature", f.Value == "Note: On Saturday morning the market Signature");
                string typed = "On harbour morning the market ";
                f.Value = "Note: " + typed + "fictional suggestion" + "Signature"; f.Caret = new(6 + typed.Length, 0);
                var final = slot.Finalize("t", "On Saturday morning, the market.");
                Check("C1b rewritten word before a signature with a suggestion showing lands", final.Result == LiveFinal.Replace && slot.Selection("t") == new OwnedWords(6, typed.TrimEnd()));
            }
            // C2: still refused: the caret inside pFlow's unchanged words (R2), with and without a suggestion after them.
            foreach (bool ghost in new[] { false, true }) {
                var f = new Field { SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights glow softly", "harbor lights glow softly");
                if (ghost) f.Value += "fictional suggestion";
                f.Caret = new(19, 0); string unchanged = f.Value;
                Check("C2 caret inside own unchanged words refuses, suggestion " + ghost, slot.Finalize("t", "Harbor lights glow softly.").Result == LiveFinal.Left && f.Value == unchanged);
            }
            // C3: still refused: a rewritten word and the caret inside pFlow's words (the word rule holds it without the caret guard).
            foreach (int back in new[] { 1, 3, 7, 12 }) {
                var f = new Field { SuggestionView = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "On Saturday morning the market", "On Saturday morning the market");
                string typed = "On harbour morning the market";
                f.Value = "Note: " + typed; f.Caret = new(6 + typed.Length - back, 0); string unchanged = f.Value;
                Check("C3 rewritten word and caret " + back + " before the end refuses", slot.Finalize("t", "On Saturday morning, the market.").Result == LiveFinal.Left && f.Value == unchanged);
            }
            // C5: the anchor while pFlow's own words are selected.
            {
                string expected = "Fictional prefix.\nharbor lights Fictional signature."; var caret = new TextSpan(32, 0); var range = new TextSpan(18, 13);
                string shown = expected[..32] + "fictional suggestion" + expected[32..];
                var anchor = LiveSuggestion.SelectAnchor(range, caret);
                Check("C5 selecting own words hides a suggestion behind pFlow's own space", LiveSuggestion.View(shown, anchor, expected, caret) == expected);
                Check("C5 the view is the same once the page drops the suggestion", LiveSuggestion.View(expected, anchor, expected, caret) == expected);
                Check("C5 a caret before the end of the selection is not the anchor", LiveSuggestion.SelectAnchor(range, new TextSpan(25, 0)) == new TextSpan(31, 0));
                Check("C5 a selection is not the anchor", LiveSuggestion.SelectAnchor(range, new TextSpan(18, 14)) == new TextSpan(31, 0));
                Check("C5 an unreadable caret is not the anchor", LiveSuggestion.SelectAnchor(range, null) == new TextSpan(31, 0));
                // after a page rewrite the real caret is the anchor, not the caret pFlow expected
                string rewritten = "Fictional prefix.\nharbr lights " + "fictional suggestion" + "Fictional signature.";
                var real = LiveSuggestion.SelectAnchor(new TextSpan(18, 12), new TextSpan(31, 0));
                Check("C5 after a rewrite the real caret anchors the view", LiveSuggestion.View(rewritten, real, expected, caret) == "Fictional prefix.\nharbr lights Fictional signature."
                    && LiveSuggestion.View("Fictional prefix.\nharbr lights Fictional signature.", real, expected, caret) == "Fictional prefix.\nharbr lights Fictional signature.");
            }
            // C6: an empty line right under a line of text: the page puts the line break in front of pFlow's words and the one behind them goes.
            foreach (var (start, shownAfter) in new[] { ("Fictional greeting,\n", ""), ("Fictional first paragraph.\nFictional signature.", "\nFictional signature.") }) {
                int at = start.IndexOf('\n');
                var f = new Field { Value = start, Caret = new(at, 0), SuggestionView = true, Accept = false, Delayed = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights glow", "harbor lights glow");
                f.Value = start[..at] + "\n harbor lights glow" + shownAfter; f.Caret = new(at + 1 + 19, 0);
                var final = slot.Finalize("t", "Harbor lights glow.");
                Check("C6 words typed on an empty line under text land, after=" + shownAfter.Length, final.Result == LiveFinal.Replace && slot.Selection("t") == new OwnedWords(at + 2, "harbor lights glow"));
            }
            // C6b: still refused: other text right behind pFlow's words.
            {
                var f = new Field { Value = "Fictional greeting,\n", Caret = new(19, 0), SuggestionView = true, Accept = false, Delayed = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
                slot.ReconcileCommitted("t", "harbor lights glow", "harbor lights glow");
                f.Value = "Fictional greeting,\n harbor lights glow\nAna: call first"; f.Caret = new(39, 0); string unchanged = f.Value;
                Check("C6b other text behind pFlow's words still refuses", slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Left && f.Value == unchanged);
            }
            // C4: the view itself.
            {
                string expected = "Fictional prefix.\nharbor lights Fictional signature."; var caret = new TextSpan(32, 0);
                string shown = expected[..32] + "fictional suggestion" + expected[32..];
                Check("C4 a caret inside pFlow's unchanged words hides nothing", LiveSuggestion.View(shown, new(25, 0), expected, caret) == shown);
                Check("C4 a caret before pFlow's own space hides nothing while the space is there", LiveSuggestion.View(shown, new(31, 0), expected, caret) == shown);
                string rewritten = "Fictional prefix.\nharbr lights " + "fictional suggestion" + "Fictional signature.";
                Check("C4 after a page rewrite the suggestion at the real caret is hidden", LiveSuggestion.View(rewritten, new(31, 0), expected, caret) == "Fictional prefix.\nharbr lights Fictional signature.");
            }
        }
        if (only == null || only == "suggestion") {
            string expected = "Note: harbor lights signature";
            var caret = new TextSpan(19, 0);
            string raw = expected[..19] + "fictional suggestion" + expected[19..];
            Check("suggestion after caret is outside ownership", LiveSuggestion.View(raw, caret, expected, caret) == expected);
            Check("dismissed suggestion preserves same view", LiveSuggestion.View(expected, caret, expected, caret) == expected);
            Check("changed suffix remains visible", LiveSuggestion.View("Note: harbor lights changed", caret, expected, caret) != expected);
            Check("unreadable caret never hides text", LiveSuggestion.View(raw, null, expected, caret) == raw);
            var f = new Field { Value = expected, Caret = caret }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "glow", "glow");
            string withSuggestion = f.Value[..f.Caret.Start] + "fictional suggestion" + f.Value[f.Caret.Start..];
            f.Value = LiveSuggestion.View(withSuggestion, f.Caret, f.Value, f.Caret);
            Check("suggestion permits next live words", slot.ReconcileCommitted("t", "glow tonight", "glow tonight") == null);
            Check("suggestion permits final replace", slot.Finalize("t", "Glow tonight.").Result == LiveFinal.Replace);
        }
    }
}
