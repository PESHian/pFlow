using PFlow.Core;

internal static class Fix030Checks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    sealed class Field : ILiveTextField
    {
        public string Value = "Note: "; public TextSpan Caret = new(6, 0);
        public bool Accept = true, Send = true, Acted, Secure; public int QuietReads; public bool LateAction; public long App = 1; public string Element = LiveFieldState.Target;
        public bool AppendOnly => true;
        public string LineBreak => " ";
        public LiveFieldState State() => new(App, Element, Secure, true, Value, Caret);
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text) {
            if (Send) { Value = Value[..range.Start] + text + Value[range.End..]; Caret = new(range.Start + text.Length, 0); }
            return Accept;
        }
        public bool Select(TextSpan range) { Caret = range; return true; }
        public bool PersonActedDuringTake() => Acted || LateAction && ++QuietReads > 1;
        public bool PersonActedSinceSelect() => false;
    }
    public static void Run(string? only = null)
    {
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
