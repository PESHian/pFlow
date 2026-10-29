using PFlow.Core;

// W3 (Windows 0.1.29 S4): an empty editor's placeholder counts as empty, the Mac's EditorPlaceholder and its tests
// (Tests/EditorPlaceholderTests.swift) ported case by case, plus where Windows applies the rule: the spacing and the
// expected text of a write (InsertionSpacing.Prepare), the read-back (ReadBack), live typing's start state (the
// browser field's view, as LiveKeyField reads it) and the end replace's selection check (OwnedWords). Fictional text.
internal static class EditorPlaceholderChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }

    public static async Task<int> Run()
    {
        passed = 0;
        Rule(); Typing(); NativeFields(); Writes(); await ReadBackChecks(); EndReplace();
        Console.WriteLine($"{passed} empty-editor placeholder checks passed.");
        return passed;
    }

    /// A web editor read through UI Automation: it shows a placeholder until the first character lands, then drops it or
    /// keeps it at one end (T3 Code's ProseMirror, Tiptap, Lexical, Slate, a webmail body). Keys land at the caret. It
    /// reads and selects the way LiveKeyField does once the take began as a placeholder (EditorPlaceholder.Seen, FieldRange).
    sealed class Editor : ILiveTextField
    {
        public enum Shape { Drops, KeepsTrailing, KeepsLeading }
        public string Raw;
        public TextSpan Caret;
        readonly Shape shape;
        /// Decided once, from what the field held when the take began (as InsertionTarget.EmptyEditor does).
        public readonly EditorPlaceholder.Start? Placeholder;
        public readonly List<TextSpan> Selects = [];
        /// Stands in for what the editor does with typed keys (default: they land at the caret).
        public Action<string>? Keys;
        public Editor(string raw, int caret, Shape shape = Shape.Drops, string? placeholderText = null, bool markedEmpty = false, bool webContent = true)
        {
            Raw = raw; Caret = new(caret, 0); this.shape = shape;
            Placeholder = EditorPlaceholder.AtStart(raw, placeholderText, () => markedEmpty, webContent);
        }
        public string LineBreak => " ";
        public string Method => "keys";
        public bool AppendOnly => true;
        public void Type(string text)
        {
            if (shape == Shape.Drops && EditorPlaceholder.Only(Raw, Placeholder?.Text)) { Raw = ""; Caret = new(0, 0); }
            Raw = Raw[..Caret.Start] + text + Raw[Caret.End..]; Caret = new(Caret.Start + text.Length, 0);
        }
        public LiveFieldState State()
        {
            var state = new LiveFieldState(1, LiveFieldState.Target, false, true, Raw, Caret);
            return Placeholder == null ? state : EditorPlaceholder.Seen(state, Placeholder.Text);
        }
        public bool CanWriteRanges() => true;
        /// As LiveKeyField.Replace: keys only at the caret right after pFlow's words, then read back as pFlow sees the field.
        public bool Replace(TextSpan range, string text)
        {
            var now = State();
            if (range.Length != 0 || text.Length == 0 || now.Value is not string value || now.Selection != new TextSpan(range.Start, 0)) return false;
            string expected = value[..range.Start] + text + value[range.Start..];
            if (Keys != null) Keys(text); else Type(text);
            var after = State();
            return after.Value == expected && after.Selection == new TextSpan(range.Start + text.Length, 0);
        }
        public bool Select(TextSpan range)
        {
            var at = Placeholder == null ? range : EditorPlaceholder.FieldRange(range, Raw, Placeholder.Text);
            Selects.Add(at); Caret = at;
            return State().Selection == range;
        }
        public bool Collapse() { Caret = new(Caret.End, 0); return true; }
    }

    /// A native field written with range writes, as LiveTextField does: the placeholder decision is the production one
    /// (EditorPlaceholder.AtStart, not web content), and a write under a placeholder view is refused.
    sealed class NativeField : ILiveTextField
    {
        public string Raw;
        public TextSpan Caret;
        readonly EditorPlaceholder.Start? placeholder;
        public NativeField(string raw, int caret, string? placeholderText = null)
        {
            Raw = raw; Caret = new(caret, 0);
            placeholder = EditorPlaceholder.AtStart(raw, placeholderText, () => false, webContent: false);
        }
        public string LineBreak => "\r\n";
        public LiveFieldState State()
        {
            var state = new LiveFieldState(1, LiveFieldState.Target, false, true, Raw, Caret);
            return placeholder == null ? state : EditorPlaceholder.Seen(state, placeholder.Text);
        }
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text)
        {
            if (placeholder != null) return false;
            Raw = Raw[..range.Start] + text + Raw[range.End..]; Caret = new(range.Start + text.Length, 0); return true;
        }
        public bool Select(TextSpan range) { Caret = range; return true; }
    }

    static readonly string[] Spoken = ["the harbor", "the harbor lights", "the harbor lights glow", "the harbor lights glow softly"];
    const string Finished = "The harbor lights glow softly.";

    /// One take of live words, then the end. A stop while words come is (Kept, stop), as the Mac's helper returns it.
    static (LiveFinal Result, LiveStop? Stop, LiveInlineSession? Session) Take(ILiveTextField field)
    {
        var session = LiveInlineSession.Begin("t", field, out var refused);
        if (session == null) return (LiveFinal.Kept, refused, null);
        foreach (string words in Spoken) if (session.Update(words) is LiveStop stop) return (LiveFinal.Kept, stop, session);
        var (result, final) = session.Finalize(Finished);
        return (result, final, session);
    }

    static void Rule()
    {
        Check("the rule applies in web content: a lone line break, text equal to the placeholder, an editor marked empty",
            EditorPlaceholder.AtStart("\n", null, () => false, true) != null && EditorPlaceholder.AtStart("Reply", "Reply", () => false, true) != null
            && EditorPlaceholder.AtStart("Write a message\n", null, () => true, true) != null);
        Check("never in a native field: a native line break is the person's, native text equal to the placeholder is typed text",
            EditorPlaceholder.AtStart("\n", null, () => false, false) == null && EditorPlaceholder.AtStart("Search", "Search", () => false, false) == null);
        Check("real text is never a placeholder", EditorPlaceholder.AtStart("Dear Sam,", null, () => false, true) == null);
        Check("what counts as only a placeholder: line breaks, a zero-width space, BOM, word joiner, line and paragraph separators, or exactly the placeholder text",
            EditorPlaceholder.Only("\n", null) && EditorPlaceholder.Only("\u200B", null) && EditorPlaceholder.Only("\uFEFF\n", null) && EditorPlaceholder.Only("\r\n\u2060\u2028\u2029", null)
            && EditorPlaceholder.Only("Write a message", "Write a message"));
        Check("what does not: empty is simply empty, a space is the person's, real text, other text than the placeholder, an empty placeholder",
            !EditorPlaceholder.Only("", null) && !EditorPlaceholder.Only(" ", null) && !EditorPlaceholder.Only("Dear Sam,\n", null)
            && !EditorPlaceholder.Only("Dear Sam,", "Write a message") && !EditorPlaceholder.Only("Write", ""));
        Check("an editor marks itself empty with Tiptap's is-editor-empty or Quill's ql-blank in its class attribute, as a whole class",
            EditorPlaceholder.MarksEmpty("is-empty is-editor-empty") && EditorPlaceholder.MarksEmpty("ql-editor ql-blank") && !EditorPlaceholder.MarksEmpty("tiptap ProseMirror")
            && !EditorPlaceholder.MarksEmpty("ql-blank-ish") && !EditorPlaceholder.MarksEmpty(null) && !EditorPlaceholder.MarksEmpty(""));
        int asked = 0; bool Marked() { asked++; return true; }
        _ = EditorPlaceholder.AtStart("\n", null, Marked, true); _ = EditorPlaceholder.AtStart("", null, Marked, true);
        _ = EditorPlaceholder.AtStart("Write a message", "Write a message", Marked, true); _ = EditorPlaceholder.AtStart("Dear Sam,", null, Marked, false);
        Check("the page is asked for its classes only when the answer matters (never for residue, empty, a matching placeholder, a native field)", asked == 0);
        Check("and when it matters, once", EditorPlaceholder.AtStart("Dear Sam,", null, Marked, true) is { Text: "Dear Sam," } && asked == 1);
    }

    static void Typing()
    {
        {
            // T3 Code: the empty composer reads "\n" and drops it when the first key lands. 0.3.14 (Mac) stopped after the first words.
            var editor = new Editor("\n", 0, Editor.Shape.Drops);
            var (result, stop, session) = Take(editor);
            Check($"an editor that drops its line break is typed into, and pFlow's own words are selected for the finished text ({result} {stop})",
                result == LiveFinal.Replace && editor.Raw == "the harbor lights glow" && editor.Selects[^1] == new TextSpan(0, 22) && session!.Selection == new OwnedWords(0, "the harbor lights glow"));
        }
        {
            var editor = new Editor("\n", 0, Editor.Shape.KeepsTrailing);
            var (result, _, session) = Take(editor);
            Check("an editor that keeps its line break after the words: typed, no space added, selected in place",
                result == LiveFinal.Replace && editor.Raw == "the harbor lights glow\n" && editor.Selects[^1] == new TextSpan(0, 22)
                && session!.Selection!.Mismatch(editor.Raw, editor.Caret.Start, editor.Caret.Length, editor.Placeholder) == null);
        }
        {
            var editor = new Editor("\u200B", 1, Editor.Shape.KeepsLeading);
            var (result, _, _) = Take(editor);
            Check("an editor that keeps a zero-width space before the words: the select lands one unit in", result == LiveFinal.Replace && editor.Raw == "\u200Bthe harbor lights glow" && editor.Selects[^1] == new TextSpan(1, 22));
        }
        {
            // Slate and some others read as their placeholder text until a key lands.
            var editor = new Editor("Write a message", 0, Editor.Shape.Drops, placeholderText: "Write a message");
            var (result, _, _) = Take(editor);
            Check("an editor that reads as its placeholder text: typed with no space after the placeholder", result == LiveFinal.Replace && editor.Raw == "the harbor lights glow");
        }
        {
            // Tiptap in Chromium: its CSS placeholder reads out as text, then a line break.
            var editor = new Editor("Write a message\n", 0, Editor.Shape.Drops, markedEmpty: true);
            var (result, _, _) = Take(editor);
            Check("an editor marked empty reads as its CSS placeholder: typed into", result == LiveFinal.Replace && editor.Raw == "the harbor lights glow");
            Check("unmarked, the same text is real text", EditorPlaceholder.AtStart("Write a message\n", null, () => false, true) == null);
        }
        {
            var editor = new Editor("Write a message", 15, Editor.Shape.KeepsTrailing, placeholderText: "Write a message");
            var (result, stop, _) = Take(editor);
            Check($"the placeholder text left beside pFlow's words is not only pFlow's: typing stops ({stop})", result == LiveFinal.Kept && stop == LiveStop.Uncertain);
        }
        {
            // Placeholder "Reply", spoken "Reply": the typed key lands and the field reads as before.
            var editor = new Editor("Reply", 0, Editor.Shape.Drops, placeholderText: "Reply");
            var session = LiveInlineSession.Begin("r", editor, out _)!;
            session.Update("Reply"); session.Update("Reply");
            var (result, _) = session.Finalize("Reply");
            Check($"words equal to the web placeholder: the key landed, the take counts as typed, never confirmed, never pasted again (the card) ({result})",
                editor.Raw == "Reply" && session.Touched && result == LiveFinal.Left);
        }
        {
            // A field with real text keeps the exact check: an editor that shows a lone extra line break and none of pFlow's words.
            var editor = new Editor("Dear Sam,\n", 9, Editor.Shape.KeepsTrailing);
            editor.Keys = _ => editor.Raw += "\n";
            var session = LiveInlineSession.Begin("t", editor, out _)!;
            session.Update("the harbor");
            Check("real text: a lone line break never stands in for pFlow's words, typing stops", editor.Placeholder == null && session.Update("the harbor lights") != null);
            Check("and the finished text does not go over it", session.Finalize("The harbor lights.").Result == LiveFinal.Left);
        }
    }

    static void NativeFields()
    {
        {
            // Notepad: the person pressed Enter, then dictates. The words go on line 2, where the caret is.
            var field = new NativeField("\n", 1);
            var (result, _, _) = Take(field);
            Check($"a native line break is real text and the words go at the caret, once ({result})",
                result == LiveFinal.Applied && field.Raw.StartsWith("\nThe harbor lights glow softly", StringComparison.Ordinal) && field.Raw.Split("harbor").Length == 2);
        }
        {
            var field = new NativeField("Search", 6, placeholderText: "Search");
            var (result, _, _) = Take(field);
            Check("native text equal to the placeholder is kept, before the words, with a space", result == LiveFinal.Applied && field.Raw.StartsWith("Search The harbor", StringComparison.Ordinal) && field.Raw.Split("harbor").Length == 2);
        }
    }

    /// The finished text written at the end (a paste or typed keys, Off mode): spacing and the expected text.
    static void Writes()
    {
        FieldState Field(string text, int start, int length = 0) => new(1, 2, "3", text, start, length);
        var line = EditorPlaceholder.AtStart("\n", null, () => false, true);
        var zero = EditorPlaceholder.AtStart("\u200B", null, () => false, true);
        var shown = EditorPlaceholder.AtStart("Write a message", "Write a message", () => false, true);
        Check("a line-break placeholder: the words alone, and they must be all of the field",
            InsertionSpacing.Prepare(Field("\n", 0), "The harbor.", null, line) == ("The harbor.", null, "The harbor."));
        Check("a zero-width-space placeholder: no space before the words (0.1.28 added one)",
            InsertionSpacing.Prepare(Field("\u200B", 1), "The harbor.", null, zero) == ("The harbor.", null, "The harbor.")
            && InsertionSpacing.Prepare(Field("\u200B", 1), "The harbor.", null, null).Text == " The harbor.");
        Check("placeholder text: no space after the placeholder, and the placeholder is not part of what must show",
            InsertionSpacing.Prepare(Field("Write a message", 15), "The harbor.", null, shown) == ("The harbor.", null, "The harbor.")
            && InsertionSpacing.Prepare(Field("Write a message", 15), "The harbor.", null, null) == (" The harbor.", null, "Write a message The harbor."));
        Check("real text keeps its spacing and its exact expected text", InsertionSpacing.Prepare(Field("Dear Sam,", 9), "The harbor.", null, null) == (" The harbor.", null, "Dear Sam, The harbor."));
        var rich = InsertionSpacing.Prepare(Field("Write a message", 15), "The harbor.", @"{\rtf1 The harbor.}", shown);
        Check("rich text over a placeholder gets no padding either", rich.Rtf == RichText.Pad(@"{\rtf1 The harbor.}", "", ""));
        Check("the view a write uses: a placeholder reads as an empty field with the caret at 0",
            EditorPlaceholder.Seen(Field("Write a message", 15), shown) == Field("", 0) && EditorPlaceholder.Seen(Field("Dear Sam,", 9), null) == Field("Dear Sam,", 9));
    }

    static async Task ReadBackChecks()
    {
        Check("the land check after a placeholder demands the words exactly once",
            ReadBack.Shows("The harbor.", "The harbor.\n", emptyEditor: true) != null && ReadBack.Shows("\u200BThe harbor.", "The harbor.", emptyEditor: true) != null
            && ReadBack.Shows("\n", "The harbor.\n", emptyEditor: true) == null && ReadBack.Shows("", "The harbor.", emptyEditor: true) == null
            && ReadBack.Shows("The harbor.The harbor.", "The harbor.", emptyEditor: true) == null && ReadBack.Shows("The harbor.\nThe harbor.", "The harbor.", emptyEditor: true) == null
            && ReadBack.Shows("The harbor", "The harbor.", emptyEditor: true) == null);
        Check("a write of nothing but placeholder characters never counts as shown", ReadBack.Shows("\u200B", "\n", emptyEditor: true) == null);
        Check("a zero-width space kept before the words only counts in a field that began as a placeholder",
            ReadBack.Shows("\u200BThe harbor.", "The harbor.") == null);
        Check("a field with real text keeps its check: a lone line break never stands in for the words; a no-break space is a space",
            !EditorPlaceholder.Only("Dear Sam,\n", null) && ReadBack.Shows("Dear Sam,\n", "Dear Sam, The harbor.") == null && ReadBack.Shows("Dear Sam,\u00A0The harbor.\n", "Dear Sam, The harbor.\n") == "exact");
        // The Mac also refuses "Dear Sam, The harbor." for an expected "...\n"; Windows' read-back forgives reflowed line
        // breaks in a field with real text (S1, W9 cause 3), and that stays.
        Check("a read that looks as before never counts as landed (Mac cases)",
            ReadBack.Landed("Reply", "Reply", "Reply", true) == null && ReadBack.Landed("Reply\n", "Reply\n", "Reply", true) == null
            && ReadBack.Landed("Reply", "Reply\n", "Reply", true) != null && ReadBack.Landed("Reply", "Reply", "Rep", true) == null
            && ReadBack.Landed("Rep", "Reply", "Rep", true) != null && ReadBack.Landed("Reply", "Reply", "Reply now", true) == null
            && ReadBack.Landed("Reply now", "Reply", "Reply now", true) != null);
        Check("native: a selected word replaced by the same word cannot be seen to land; a real change can",
            ReadBack.Landed("Dear Reply,", "Dear Reply,", "Dear Reply,") == null && ReadBack.Landed("Dear Sam, Reply", "Dear Sam,", "Dear Sam, Reply") == "exact");
        long now = 0;
        async Task<ReadBack.Result> Paste(string before, string expected, Func<long, string> reads, bool emptyEditor) =>
            await ReadBack.Wait(() => reads(now), before, expected, ReadBack.PasteMs, () => true, ms => { now += ms; return Task.CompletedTask; }, () => now, emptyEditor);
        now = 0;
        var kept = await Paste("\u200B", "The harbor.", at => at < 300 ? "\u200B" : "\u200BThe harbor.", true);
        Check($"a paste into a zero-width-space editor that keeps it: landed, no card ({kept.Outcome} at {kept.Ms} ms)", kept.Outcome == ReadBack.Outcome.Landed && kept.Ms >= 300);
        now = 0;
        var dropped = await Paste("Write a message", "The harbor.", at => at < 200 ? "Write a message" : "The harbor.", true);
        Check("a paste into an editor that read as its placeholder text: landed when the words are all of it", dropped.Outcome == ReadBack.Outcome.Landed);
        now = 0;
        var same = await Paste("Reply", "Reply", _ => "Reply", true);
        Check($"words equal to the placeholder that never read differently: not landed; the field reads as before (the card) ({same.Outcome})", same.Outcome == ReadBack.Outcome.NothingLanded);
        now = 0;
        var twice = await Paste("\n", "The harbor.", _ => "The harbor. The harbor.\n", true);
        Check("the words twice are never landed", twice.Outcome == ReadBack.Outcome.Unconfirmed);
    }

    /// The end of a Type-mode take in Chrome or Edge: the finished text goes over pFlow's selected words. The field and its
    /// selection are judged the way pFlow saw them while it typed (InsertionTarget: OwnedWords.Mismatch, Prepare, ReadBack).
    static void EndReplace()
    {
        var start = EditorPlaceholder.AtStart("\u200B", null, () => false, true);
        var own = new OwnedWords(0, "the harbor lights glow");
        const string raw = "\u200Bthe harbor lights glow";
        Check("a zero-width space before pFlow's selected words: the selection is still pFlow's words", own.Mismatch(raw, 1, 22, start) == null);
        Check("judged without the view it would read as moved, so the finished text would be refused (0.1.28)", own.Mismatch(raw, 1, 22) == "the selection moved");
        Check("a selection that really moved is still refused", own.Mismatch(raw, 2, 22, start) == "the selection moved" && own.Mismatch("\u200B", 0, 0, start) is not null);
        var payload = InsertionSpacing.Prepare(new FieldState(1, 2, "3", raw, 1, 22), Finished, null, start);
        Check("over the selection: no padding, and the finished text is all the field must show",
            payload.Text == Finished && payload.Expected == Finished
            && ReadBack.Landed("\u200B" + Finished, raw, payload.Expected, true) == "exact" && ReadBack.Landed(Finished + "\n", raw, payload.Expected, true) != null);
    }
}
