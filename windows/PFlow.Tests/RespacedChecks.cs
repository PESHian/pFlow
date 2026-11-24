using PFlow.Core;

internal static class RespacedChecks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: respaced " + name); Console.WriteLine("PASS: respaced " + name); }
    static LiveFieldState State(string value, int caret) => new(1, LiveFieldState.Target, false, true, value, new(caret, 0));
    static LiveInlineOwnership Begin(out string typed, out string tail)
    {
        tail = new string('z', 107);
        var own = LiveInlineOwnership.Begin(State("\uFFFC" + tail, 0), true, out _)!;
        string[] batches = ["aaaaaa bbbbbb ", .. Enumerable.Repeat("ccccccc ddddddd ", 17), "eeeeee fffff "];
        typed = "";
        foreach (string batch in batches) {
            bool first = typed.Length == 0;
            var state = first ? State("\uFFFC" + tail, 0) : State("\u200B" + typed + tail, 1 + typed.Length);
            typed += batch;
            var write = (LiveStep.Write)own.Update(typed.Trim(), state, committed: true);
            Check("batch appends", write.Range.Length == 0 && write.Text == batch);
            Check("batch confirmed", own.Confirm(!first, State("\u200B" + typed + tail, 1 + typed.Length), true, true) is LiveStep.Nothing);
        }
        Check("19 writes to 299 characters", batches.Length == 19 && typed.Length == 299 && typed[157] == ' ');
        return own;
    }
    public static void Run()
    {
        var own = Begin(out var typed, out var tail);
        string missing = typed.Remove(157, 1), read = "\u200B" + missing + tail;
        Check("owner numbers and live continues", read.Length == 406 && own.Check(State(read, 299)) == null && own.Owned == missing && own.Caret.Start == 299);
        Check("one space diagnostic positions", own.RespacedGone == 1 && own.RespacedAt == 158);
        Check("space returns", own.Check(State("\u200B" + typed + tail, 300)) == null && own.Owned == typed && own.Caret.Start == 300);
        own.Check(State(read, 299));
        var next = (LiveStep.Write)own.Update(typed.Trim() + " next", State(read, 299), committed: true);
        Check("next batch appends at observed caret", next.Range == new TextSpan(299, 0) && next.Text == "next ");
        string nextRead = "\u200B" + missing + next.Text + tail;
        Check("confirm compares canonical typed words", own.Confirm(true, State(nextRead, 304), true, true) is LiveStep.Nothing);
        Check("final selects exactly read words", own.OwnSpan(State(nextRead, 304), true) == new TextSpan(1, 302));
        var final = (LiveStep.Write)own.Finalize("Finished sentence.", State(nextRead, 304));
        string finished = nextRead[..final.Range.Start] + final.Text + nextRead[final.Range.End..];
        Check("final preserves signature", finished == "\u200BFinished sentence. " + tail);
        foreach (string bad in new[] { typed.Remove(10, 1), typed[..10] + "Q" + typed[11..], typed.Insert(20, " "), typed[..^1] }) {
            var test = Begin(out _, out _); string value = "\u200B" + bad + tail;
            Check("changed words refused", test.Check(State(value, 1 + bad.Length)) != null);
        }
        {
            var test = LiveInlineOwnership.Begin(State("", 0), true, out _)!;
            var write = (LiveStep.Write)test.Update("harbor lights glow", State("", 0), committed: true);
            test.Confirm(true, State(write.Text, write.Text.Length));
            string value = write.Text.Remove(3, 1);
            Check("letter removed between letters stops live typing", test.Check(State(value, value.Length)) != null);
        }
        foreach (int kind in new[] { 0, 1, 2 }) {
            var test = Begin(out _, out _); var state = State(read, 299);
            state = kind switch { 0 => state with { Value = "X" + read[1..] }, 1 => state with { Value = read[..^1] + "X" }, _ => state with { Selection = new TextSpan(298, 0) } };
            Check("boundary or caret refused", test.Check(state) != null);
        }
        foreach (int count in new[] { 1, 2, 3 }) {
            var test = LiveInlineOwnership.Begin(State("", 0), true, out _)!;
            var write = (LiveStep.Write)test.Update("one two three four", State("", 0), committed: true);
            test.Confirm(true, State(write.Text, write.Text.Length));
            string value = write.Text; for (int i = 0; i < count; i++) value = value.Remove(value.IndexOf(' '), 1);
            Check("bounded space removal " + count, (test.Check(State(value, value.Length)) == null) == (count <= 2));
        }
        var cancel = Begin(out _, out _); var removal = (LiveStep.Write)cancel.Cancel(State(read, 299));
        Check("cancel uses observed length", removal.Range == new TextSpan(1, 298));
        var confirm = Begin(out _, out _);
        var more = (LiveStep.Write)confirm.Update(typed.Trim() + " more", State("\u200B" + typed + tail, 300), committed: true);
        string observed = "\u200B" + missing + more.Text + tail;
        Check("missing space during confirm", confirm.Confirm(false, State(observed, 1 + missing.Length + more.Text.Length), true, true) is LiveStep.Nothing && confirm.RespacedGone == 1);
        var edge = LiveInlineOwnership.Begin(State("X", 1), true, out _)!;
        var edgeWrite = (LiveStep.Write)edge.Update("one two", State("X", 1), committed: true);
        edge.Confirm(true, State("X" + edgeWrite.Text, 1 + edgeWrite.Text.Length));
        Check("first whitespace refused", edge.Check(State("X" + edgeWrite.Text[1..], edgeWrite.Text.Length)) != null);
        SessionDiagnostics();
    }
    sealed class Field : ILiveTextField
    {
        public string Value = ""; public TextSpan Caret; public bool AppendOnly => true; public string LineBreak => " ";
        public LiveFieldState State() => RespacedChecks.State(Value, Caret.Start);
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text) { Value = Value[..range.Start] + text + Value[range.End..]; Caret = new(range.Start + text.Length, 0); return true; }
        public bool Select(TextSpan range) { Caret = range; return true; }
        public string LineStart(int at) => "yes";
    }
    static void SessionDiagnostics()
    {
        var saved = Diagnostics.Recorder; var recorder = new DiagnosticRecorder(); var lines = new List<string>(); recorder.Compact = lines.Add; Diagnostics.Recorder = recorder;
        try {
            var field = new Field(); var session = LiveInlineSession.Begin("fiction", field, out _, out _)!;
            session.Update("Secretfiction words here", true);
            field.Value = field.Value.Replace("fiction words", "fictionwords"); field.Caret = new(field.Value.Length, 0);
            Check("session continues", session.Update("Secretfiction words here more", true) == null);
            Check("respaced diagnostic", lines.Any(x => x.Contains("typing.respaced") && x.Contains("gone=1") && x.Contains("lineStart=yes")));
            field.Value = "Q" + field.Value[1..]; session.Update("Secretfiction words here more again", true);
            Check("stop line diagnostic", lines.Any(x => x.Contains("typing.stop") && x.Contains("lineStart=yes")));
            Check("diagnostics contain no fictional words", lines.All(x => !x.Contains("Secretfiction") && !x.Contains("fictionwords")));
        } finally { Diagnostics.Recorder = saved; }
    }
}
