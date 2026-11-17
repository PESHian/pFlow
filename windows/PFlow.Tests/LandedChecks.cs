using PFlow.Core;

/// W031: the owner's second Gmail take of 2026-11-17 typed 4 characters and stopped ("couldn't check"): the field
/// read 320 characters where pFlow expected 318, the caret stood 2 further, the first difference was at the insert
/// point. A page that puts its own line break in front of typed words no longer ends live typing
/// (LiveInlineOwnership.Landed); anything else still does.
internal static class LandedChecks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }

    /// A field typed with keys, as a web page behaves. The first batch lands behind what the page does at the
    /// caret: `Moves` line breaks that stood behind the caret now stand in front of the words, and `Adds` is put
    /// in front of them as well. Like the real field (LiveKeyField.Replace), a write is accepted only when the
    /// field then reads as sent; `SeesLanded` makes it accept the moved words too, as the real field does now.
    sealed class PageField : ILiveTextField
    {
        public string Value = ""; public TextSpan Caret; public int Moves, Drops; public string Adds = ""; public string Behind = "";
        public bool Keys = true, SeesLanded, Sent = true, Stray; public int Writes; bool typed;
        public bool AppendOnly => Keys;
        public string Method => Keys ? "keys" : "range write";
        public string LineBreak => " ";
        public bool LastReplaceSentKeys => Sent;
        public LiveFieldState State() => new(1, LiveFieldState.Target, false, true, Value, Caret);
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text)
        {
            if (range.Length != 0 || Caret != new TextSpan(range.Start, 0)) return false;
            // `Stray`: no key of pFlow's goes out, yet the very same characters show up in the field (from elsewhere).
            if (!Sent && !Stray) return false;
            if (Sent) Writes++;
            string head = Value[..range.Start], tail = Value[range.Start..], expected = head + text + tail;
            if (!typed) {
                typed = true;
                int moved = 0; while (moved < Moves && moved < tail.Length) moved++;
                head += tail[..moved] + Adds; tail = Behind + tail[(moved + Drops)..];
            }
            Value = head + text + tail; Caret = new(head.Length + text.Length, 0);
            return Value == expected && Caret.Start == range.Start + text.Length
                || SeesLanded && LiveInlineOwnership.Landed(expected[..range.Start], expected[(range.Start + text.Length)..], text, Value, Caret) != null;
        }
        public bool Select(TextSpan range) { Caret = range; return true; }
        public bool PersonActedSinceSelect() => false;
        public bool PersonActedDuringTake() => false;
    }

    static PageField Greeting(int moves = 1, string adds = "") => new() { Value = "Fictional greeting,\n", Caret = new(19, 0), Moves = moves, Adds = adds };

    public static void Run()
    {
        foreach (string standin in new[] { "\uFFFC", "\u200E", "\u200C", " " }) {
            var f = new PageField { Value = standin + new string('s', 107), Caret = new(0, 0), Drops = 1, Adds = "\u200B" };
            var slot = new LiveInlineSlot(); slot.Begin("replaced", f);
            string first = standin == " " ? "harbor lantern" : "harbor lights";
            slot.ReconcileCommitted("replaced", first + " shine", "");
            var stop = slot.ReconcileCommitted("replaced", first + " shine softly", "");
            Check("replaced: owner's 108 + 14 reads 122, caret 15", f.Value.Length == 122 && f.Caret == new TextSpan(15, 0));
            Check("replaced: live typing continues", stop == null);
            stop = slot.ReconcileCommitted("replaced", first + " shine softly tonight", first + " shine");
            Check("replaced: next batch follows", stop == null && f.Writes == 2);
            var final = slot.Finalize("replaced", "Harbor lights shine softly tonight.");
            Check("replaced: final owns only words at 1", final.Result == LiveFinal.Replace && slot.Selection("replaced") == new OwnedWords(1, first + " shine"));
        }
        foreach (string standin in new[] { "Q", "7", ".", "\u00A9", "\uFFFC\uFFFC\uFFFC\uFFFC\uFFFC" }) {
            Check("replaced: real text or five stand-ins refused", LiveInlineOwnership.Landed("", standin + "tail", "words", "\u200Bwordstail", new(6, 0)) == null);
        }
        foreach (string front in new[] { "Q", "\uFFFC" })
            Check("replaced: non-residue front refused", LiveInlineOwnership.Landed("", "\uFFFC\u200Etail", "words", front + "wordstail", new(6, 0)) == null);
        Check("replaced: changed tail refused", LiveInlineOwnership.Landed("", "\uFFFCtail", "words", "\u200BwordsTail", new(6, 0)) == null);
        Check("replaced: changed prefix refused", LiveInlineOwnership.Landed("head", "\uFFFCtail", "words", "Head\u200Bwordstail", new(10, 0)) == null);
        foreach (bool keys in new[] { false, true }) {
            var f = new PageField { Value = "\uFFFCtail", Caret = new(0, 0), Drops = 1, Adds = "\u200B", Keys = keys, Sent = !keys, Stray = keys };
            var slot = new LiveInlineSlot(); slot.Begin("refuse", f);
            slot.ReconcileCommitted("refuse", "harbor lights", "");
            Check("replaced: unsent keys or range write refused", slot.ReconcileCommitted("refuse", "harbor lights glow", "") == LiveStop.Uncertain);
        }
        // Fresh compose, with the owner's lengths and caret positions, fictional words only.
        foreach (string front in new[] { " ", "\u00A0", "\u200E", "Q" }) {
            string first = char.IsWhiteSpace(front[0]) ? "harbor glow" : "harbor sun";
            string suffix = char.IsWhiteSpace(front[0]) ? "" : " ";
            var f = new PageField { Value = front + new string('s', 107), Caret = new(0, 0), Moves = 1 };
            var slot = new LiveInlineSlot(); slot.Begin("fresh", f);
            slot.ReconcileCommitted("fresh", first + " lights", "");
            var stop = slot.ReconcileCommitted("fresh", first + " lights shine", "");
            Check("fresh compose: 108 plus 11 reads 119 with caret 12", f.Value.Length == 119 && f.Caret == new TextSpan(12, 0));
            Check("fresh compose: live typing continues", stop == null);
            stop = slot.ReconcileCommitted("fresh", first + " lights shine softly", first + " lights");
            Check("fresh compose: next batch follows", stop == null && f.Value == front + first + " lights" + suffix + new string('s', 107));
            var final = slot.Finalize("fresh", "Harbor glow lights shine softly.");
            Check("fresh compose: final selects only our words at 1", final.Result == LiveFinal.Replace && slot.Selection("fresh") == new OwnedWords(1, first + " lights"));
        }
        const string old = "Qtail", word = "fictional";
        Check("moved character changed is refused", LiveInlineOwnership.Landed("", old, word, "R" + word + "tail", new(10, 0)) == null);
        Check("five moved characters are refused", LiveInlineOwnership.Landed("", "abcdeTail", word, "abcde" + word + "Tail", new(14, 0)) == null);
        Check("moved prefix changed is refused", LiveInlineOwnership.Landed("head", old, word, "HeadQ" + word + "tail", new(14, 0)) == null);
        Check("surrogate pair cannot split", LiveInlineOwnership.Landed("", "😀tail", word, "\uD83D" + word + "\uDE00tail", new(10, 0)) == null);
        Check("whole surrogate pair may move", LiveInlineOwnership.Landed("", "😀tail", word, "😀" + word + "tail", new(11, 0)) == 2);
        Check("diagnostic character kinds", LiveInlineOwnership.CharacterKind("Q", 0) == "letter"
            && LiveInlineOwnership.CharacterKind("\u200E", 0) == "invisible U+200E"
            && LiveInlineOwnership.CharacterKind("\n", 0) == "lineBreak"
            && LiveInlineOwnership.CharacterKind("", 0) == "end");
        foreach (bool keys in new[] { false, true }) {
            var f = new PageField { Value = "Qtail", Caret = new(0, 0), Moves = 1, Keys = keys, Sent = !keys, Stray = keys };
            var slot = new LiveInlineSlot(); slot.Begin("refused", f);
            slot.ReconcileCommitted("refused", "harbor glow", "");
            Check("moved text cannot prove a range write or unsent keys", slot.ReconcileCommitted("refused", "harbor glow lights", "") == LiveStop.Uncertain);
        }
        var savedRecorder = Diagnostics.Recorder;
        var recorder = new DiagnosticRecorder(); var records = new List<string>();
        recorder.Compact = records.Add; recorder.Keeping = true; Diagnostics.Recorder = recorder;
        try {
            foreach (string front in new[] { "Q", "\u200E", "\n" }) {
                var f = new PageField { Value = front + "tail", Caret = new(0, 0), Moves = 1 };
                var slot = new LiveInlineSlot(); slot.Begin("log", f);
                slot.ReconcileCommitted("log", "harbor glow", ""); slot.ReconcileCommitted("log", "harbor glow lights", "");
            }
            var replaced = new PageField { Value = "\uFFFCtail", Caret = new(0, 0), Drops = 1, Adds = "\u200B" };
            var replacement = new LiveInlineSlot(); replacement.Begin("replacement-log", replaced);
            replacement.ReconcileCommitted("replacement-log", "harbor lights", ""); replacement.ReconcileCommitted("replacement-log", "harbor lights glow", "");
            var bad = new PageField { Value = "tail", Caret = new(0, 0), Adds = "Q" };
            var stopped = new LiveInlineSlot(); stopped.Begin("stop", bad);
            stopped.ReconcileCommitted("stop", "harbor glow", ""); stopped.ReconcileCommitted("stop", "harbor glow lights", "");
            string report = string.Join("\n", records);
            Check("replaced diagnostics kinds only", report.Contains("caretBefore=end caretAt=\"object U+FFFC\"")
                && report.Contains("shape=replaced") && report.Contains("dropped=1 droppedAt=\"object U+FFFC\"")
                && report.Contains("originalAt=letter") && LiveInlineOwnership.CharacterKind("\uFFFC", 0) == "object U+FFFC");
            Check("moved log names shape and front kinds", report.Contains("shape=moved front=letter") && report.Contains("shape=moved front=\"invisible U+200E\"") && report.Contains("shape=moved front=lineBreak"));
            Check("stop log names kinds without fictional text", report.Contains("readAt=letter expectedAt=letter") && !report.Contains("harbor") && !report.Contains("tail") && !report.Contains("Q"));
        } finally { Diagnostics.Recorder = savedRecorder; }
        // 1. The consult's page (2026-11-12, G1): an empty line under a line of text. UI Automation gives the caret in
        //    front of that line's line break; the typed words land behind it.
        foreach (bool seesLanded in new[] { false, true }) {
            string name = seesLanded ? " (the field sees it at once)" : " (the field waited in vain)";
            var f = Greeting(); f.SeesLanded = seesLanded; var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "harbor lights", "");
            var stop = slot.ReconcileCommitted("t", "harbor lights glow", "");
            Check("words behind the page's own line break are in the field" + name, f.Value == "Fictional greeting,\n harbor" && f.Caret == new TextSpan(27, 0));
            Check("and live typing goes on" + name, stop == null && slot.Typed("t"));
            stop = slot.ReconcileCommitted("t", "harbor lights glow softly", "harbor lights");
            Check("the next words follow right behind them" + name, stop == null && f.Value == "Fictional greeting,\n harbor lights" && f.Writes == 2);
            var final = slot.Finalize("t", "Harbor lights glow softly.");
            Check("the finished text goes over exactly pFlow's words" + name, final.Result == LiveFinal.Replace && f.Caret == new TextSpan(21, 13)
                && slot.Selection("t") == new OwnedWords(21, "harbor lights"));
        }

        // 2. The owner's take 2, by its numbers: 314 characters, caret at 207, a first batch of 4. Read back: 320
        //    characters where 318 were expected, the caret at 213, the first difference at 207.
        {
            string before = string.Concat(Enumerable.Repeat("fictional words here ", 10))[..206] + ".", after = "\n" + new string('s', 106);
            var f = new PageField { Value = before + after, Caret = new(207, 0), Adds = "\n\n" }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "and then", "");
            var stop = slot.ReconcileCommitted("t", "and then more", "");
            Check("take 2's numbers: 4 characters typed at 207, 320 read where 318 were expected, the caret at 213",
                f.Writes == 1 && f.Value.Length == 320 && f.Caret == new TextSpan(213, 0) && f.Value[207] != ' ' && f.Value.Substring(209, 4) == " and");
            Check("live typing goes on behind the page's two line breaks", stop == null);
            stop = slot.ReconcileCommitted("t", "and then more words", "and then");
            Check("and the next words land", stop == null && f.Value == before + "\n\n and then" + after);
            var final = slot.Finalize("t", "And then more words.");
            Check("the finished text goes over exactly pFlow's words there", final.Result == LiveFinal.Replace && f.Caret == new TextSpan(210, 8) && slot.Selection("t")?.Text == "and then");
        }

        // 3. Still "couldn't check", as before: anything that is not only the page's line structure.
        LiveStop? First(PageField f, out LiveInlineSlot slot)
        {
            slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "harbor lights", "");
            return slot.ReconcileCommitted("t", "harbor lights glow", "");
        }
        Check("letters in front of the words stop live typing", First(Greeting(0, "xx"), out _) == LiveStop.Uncertain);
        Check("a space in front of the words stops live typing", First(Greeting(0, " "), out _) == LiveStop.Uncertain);
        Check("a line break and a letter in front stop live typing", First(Greeting(1, "x"), out _) == LiveStop.Uncertain);
        Check("more than four characters in front stop live typing", First(Greeting(0, "\n\n\n\n\n"), out _) == LiveStop.Uncertain
            && First(Greeting(0, "\n\n\n\n"), out _) == null);
        Check("changed text behind the caret stops live typing", First(new PageField { Value = "Fictional greeting,\nFictional signature.", Caret = new(19, 0), Moves = 1, Behind = "x" }, out _) == LiveStop.Uncertain);
        Check("a field not typed with keys keeps the exact rule", First(new PageField { Value = "Fictional greeting,\n", Caret = new(19, 0), Moves = 1, Keys = false }, out _) == LiveStop.Uncertain);
        {
            var f = Greeting(); f.Sent = false;
            Check("no key sent: nothing is taken as landed", First(f, out var slot) == LiveStop.Uncertain && f.Value == "Fictional greeting,\n" && f.Writes == 0);
            Check("and the take ends with nothing of pFlow's to replace", slot.Finalize("t", "Harbor lights.").Result is LiveFinal.NotTyped or LiveFinal.Left);
            var stray = Greeting(); stray.Sent = false; stray.Stray = true;
            Check("no key sent, the same words in the field from elsewhere: they are not pFlow's", First(stray, out _) == LiveStop.Uncertain && stray.Value == "Fictional greeting,\n harbor" && stray.Writes == 0);
        }
        {
            // The words must stand in one piece: a line break inside them (the second batch on a new line) is not this.
            var f = new PageField { Value = "Note: ", Caret = new(6, 0) }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "harbor lights", ""); slot.ReconcileCommitted("t", "harbor lights glow", "");
            Check("the first words landed where they were sent", f.Value == "Note: harbor" && f.Writes == 1);
            f.Value += "\n"; f.Caret = new(13, 0);
            Check("a line break behind pFlow's words that it did not type stops live typing", slot.ReconcileCommitted("t", "harbor lights glow softly", "harbor lights") != null && f.Value == "Note: harbor\n");
        }

        // 4. The rule itself.
        const string head = "Dear all,", tail = "\nFictional signature.";
        Check("landed: one line break in front, the text behind unchanged", LiveInlineOwnership.Landed(head, tail, " words", head + "\n words" + tail, new TextSpan(16, 0)) == 10);
        Check("landed: the line break behind the caret moved in front", LiveInlineOwnership.Landed(head, tail, " words", head + "\n wordsFictional signature.", new TextSpan(16, 0)) == 10);
        Check("landed: an invisible character counts as the page's own", LiveInlineOwnership.Landed(head, tail, " words", head + "​ words" + tail, new TextSpan(16, 0)) == 10);
        Check("landed: a no-break space for pFlow's space is still pFlow's words", LiveInlineOwnership.Landed(head, tail, " words", head + "\n words" + tail, new TextSpan(16, 0)) == 10);
        Check("not landed: the words where they were sent (that is the exact rule's)", LiveInlineOwnership.Landed(head, tail, " words", head + " words" + tail, new TextSpan(15, 0)) == null);
        Check("not landed: text selected", LiveInlineOwnership.Landed(head, tail, " words", head + "\n words" + tail, new TextSpan(10, 6)) == null);
        Check("not landed: the caret is not behind the words", LiveInlineOwnership.Landed(head, tail, " words", head + "\n words" + tail, new TextSpan(15, 0)) == null);
        Check("not landed: other words in front of the caret", LiveInlineOwnership.Landed(head, tail, " words", head + "\n wards" + tail, new TextSpan(16, 0)) == null);
        Check("not landed: the text before the insert point changed", LiveInlineOwnership.Landed(head, tail, " words", "Dear you,\n words" + tail, new TextSpan(16, 0)) == null);
        Check("not landed: text behind the caret gone", LiveInlineOwnership.Landed(head, tail, " words", head + "\n words", new TextSpan(16, 0)) == null);
        Check("not landed: text added behind the caret", LiveInlineOwnership.Landed(head, tail, " words", head + "\n words suggestion" + tail, new TextSpan(16, 0)) == null);
        Check("not landed: nothing read, or nothing typed", LiveInlineOwnership.Landed(head, tail, " words", null, new TextSpan(16, 0)) == null
            && LiveInlineOwnership.Landed(head, tail, " words", head + "\n words" + tail, null) == null && LiveInlineOwnership.Landed(head, tail, "", head + "\n" + tail, new TextSpan(10, 0)) == null);
    }
}
