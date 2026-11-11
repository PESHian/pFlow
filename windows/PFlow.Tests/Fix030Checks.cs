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
        public bool PersonActedDuringTake() => Acted || LateAction && ++QuietReads > 1;
        public bool PersonActedSinceSelect() => false;
    }
    public static void Run(string? only = null)
    {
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
