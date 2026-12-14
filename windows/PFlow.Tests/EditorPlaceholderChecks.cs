using PFlow.Core;

internal static class EditorPlaceholderChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }

    public static Task<int> Run()
    {
        passed = 0;
        Rule();
        Writes();
        Console.WriteLine($"{passed} editor placeholder checks passed.");
        return Task.FromResult(passed);
    }

    static void Rule()
    {
        Check("web content placeholder: line break, placeholder text, empty-editor class",
            EditorPlaceholder.AtStart("\n", null, () => false, true) != null
            && EditorPlaceholder.AtStart("Reply", "Reply", () => false, true) != null
            && EditorPlaceholder.AtStart("Write a message\n", null, () => true, true) != null);
        Check("native fields ignore placeholders",
            EditorPlaceholder.AtStart("\n", null, () => false, false) == null
            && EditorPlaceholder.AtStart("Search", "Search", () => false, false) == null);
        Check("real text is never a placeholder", EditorPlaceholder.AtStart("Dear Sam,", null, () => false, true) == null);
        Check("only placeholder characters or matching hint",
            EditorPlaceholder.Only("\n", null) && EditorPlaceholder.Only("\u200B", null) && EditorPlaceholder.Only("\uFEFF\n", null)
            && EditorPlaceholder.Only("\r\n\u2060\u2028\u2029", null) && EditorPlaceholder.Only("Write a message", "Write a message"));
        Check("empty, space, or real text are not placeholders",
            !EditorPlaceholder.Only("", null) && !EditorPlaceholder.Only(" ", null) && !EditorPlaceholder.Only("Dear Sam,\n", null)
            && !EditorPlaceholder.Only("Dear Sam,", "Write a message") && !EditorPlaceholder.Only("Write", ""));
        Check("empty-editor classes match whole class names",
            EditorPlaceholder.MarksEmpty("is-empty is-editor-empty") && EditorPlaceholder.MarksEmpty("ql-editor ql-blank")
            && !EditorPlaceholder.MarksEmpty("tiptap ProseMirror") && !EditorPlaceholder.MarksEmpty("ql-blank-ish")
            && !EditorPlaceholder.MarksEmpty(null) && !EditorPlaceholder.MarksEmpty(""));
        int asked = 0; bool Marked() { asked++; return true; }
        _ = EditorPlaceholder.AtStart("\n", null, Marked, true); _ = EditorPlaceholder.AtStart("", null, Marked, true);
        _ = EditorPlaceholder.AtStart("Write a message", "Write a message", Marked, true); _ = EditorPlaceholder.AtStart("Dear Sam,", null, Marked, false);
        Check("page classes asked only when needed", asked == 0);
        Check("page classes asked once when needed", EditorPlaceholder.AtStart("Dear Sam,", null, Marked, true) is { Text: "Dear Sam," } && asked == 1);
    }

    static void Writes()
    {
        FieldState Field(string text, int start, int length = 0) => new(1, 2, "3", text, start, length);
        var line = EditorPlaceholder.AtStart("\n", null, () => false, true);
        var zero = EditorPlaceholder.AtStart("\u200B", null, () => false, true);
        var shown = EditorPlaceholder.AtStart("Write a message", "Write a message", () => false, true);
        Check("line-break placeholder gets no space", InsertionSpacing.Prepare(Field("\n", 0), "The harbor.", null, line) == ("The harbor.", null, "The harbor."));
        Check("zero-width-space placeholder gets no space",
            InsertionSpacing.Prepare(Field("\u200B", 1), "The harbor.", null, zero) == ("The harbor.", null, "The harbor.")
            && InsertionSpacing.Prepare(Field("\u200B", 1), "The harbor.", null, null).Text == " The harbor.");
        Check("placeholder text gets no space",
            InsertionSpacing.Prepare(Field("Write a message", 15), "The harbor.", null, shown) == ("The harbor.", null, "The harbor.")
            && InsertionSpacing.Prepare(Field("Write a message", 15), "The harbor.", null, null) == (" The harbor.", null, "Write a message The harbor."));
        Check("real text keeps spacing", InsertionSpacing.Prepare(Field("Dear Sam,", 9), "The harbor.", null, null) == (" The harbor.", null, "Dear Sam, The harbor."));
        var rich = InsertionSpacing.Prepare(Field("Write a message", 15), "The harbor.", @"{\rtf1 The harbor.}", shown);
        Check("rich text over placeholder gets no padding", rich.Rtf == RichText.Pad(@"{\rtf1 The harbor.}", "", ""));
        Check("placeholder view reads as empty at caret 0",
            EditorPlaceholder.Seen(Field("Write a message", 15), shown) == Field("", 0) && EditorPlaceholder.Seen(Field("Dear Sam,", 9), null) == Field("Dear Sam,", 9));
        Check("label-only editor text treated as empty",
            EditorPlaceholder.LabelOnly("Find", "Find", "") && !EditorPlaceholder.LabelOnly("Hello", "Find", ""));
    }
}
