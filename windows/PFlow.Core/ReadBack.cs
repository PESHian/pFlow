namespace PFlow.Core;

/// W9: the one read-back rule for a write that went out (a paste or typed keys): how long pFlow looks,
/// what counts as the words showing, and what a field that never shows them means. 0.1.28 looked for
/// 1 s after a paste: a slow app or PC that showed the words later was told nothing landed, the Copy
/// card came up, and the words arrived anyway. Now pFlow keeps looking for a bounded time (the
/// clipboard still holds pFlow's words meanwhile; the person's clipboard comes back after), a read
/// that fails is a look that saw nothing (never the take's outcome), and only a field that held text
/// and still reads exactly as before, in an app that answers, has taken nothing.
public static class ReadBack
{
    /// Between two looks.
    public const int LookMs = 50;
    /// How long a paste gets to show (the weak path's wait; the Mac reads 20 to 30 times).
    public const int PasteMs = 2500;
    /// How long an app that shows nothing gets to answer before pFlow counts it as busy (the weak path's wait).
    public const uint AnswerMs = 2000;
    /// Typed keys get at least as long; longer text takes longer to arrive.
    public static int TypedMs(int length) => Math.Max(PasteMs, 2000 + 2 * Math.Max(0, length));
    /// W029 FINAL: the 0.1.28 wait after a paste, for a field that showed no readable text before the write.
    public const int HiddenMs = 1000;

    /// A field that shows UI Automation only its label (its name) as its text, with an empty value, shows no text:
    /// an empty Chromium field, or VS Code's editor ("The editor is not accessible at this time...", never the file).
    public static bool LabelOnly(string text, string? name, string? value) => text.Length > 0 && value is { Length: 0 } && text == name;

    /// How long pFlow looks after a write. A field that showed no readable text before it (`hidden`: LabelOnly) can
    /// never show the words, so waiting cannot confirm them: pFlow looks for the 0.1.28 wait, long enough for an app
    /// to read pFlow's words off the clipboard before the person's copy comes back, and the next take can start then.
    /// Every other field keeps `limitMs`.
    public static int Limit(int limitMs, bool hidden) => hidden ? Math.Min(limitMs, HiddenMs) : limitMs;

    public enum Outcome { Landed, NothingLanded, Unconfirmed, Busy }

    /// What an editor changes without changing the words: any line break kind and a no-break space
    /// (ShownText.Plain), and curly quotes and apostrophes for straight ones (an editor's own autocorrect).
    public static string Plain(string text) => ShownText.Plain(text)
        .Replace('\u2018', '\'').Replace('\u2019', '\'').Replace('\u201A', '\'').Replace('\u201B', '\'')
        .Replace('\u201C', '"').Replace('\u201D', '"').Replace('\u201E', '"').Replace('\u201F', '"');

    /// How a field that reads `read` shows `expected`: "exact", "words" (the same words with other spaces
    /// or line breaks; editors reflow what they are given), or null when it does not. W3: in a field that
    /// began as an empty editor's placeholder (`emptyEditor`), the placeholder characters at either end are
    /// set aside on both sides first (EditorPlaceholder.Seen), so the words must be all of it, exactly once.
    public static string? Shows(string? read, string expected, bool emptyEditor = false)
    {
        if (read == null) return null;
        string shown = Plain(read), wanted = Plain(expected);
        if (shown == wanted) return "exact";
        if (TextProcessing.SameWords(shown, wanted)) return "words";
        if (!emptyEditor) return null;
        shown = Plain(EditorPlaceholder.Seen(read, null, null).Value); wanted = Plain(EditorPlaceholder.Seen(expected, null, null).Value);
        return wanted.Trim().Length == 0 ? null : shown == wanted ? "exact" : TextProcessing.SameWords(shown, wanted) ? "words" : null;
    }

    /// The field reads exactly as it did before the write (any line break kind counts as one).
    public static bool AsBefore(string? read, string before) => read != null && TextProcessing.SameText(read, before);

    /// W3 (the Mac's EditorPlaceholder.landed): a write landed when the field shows `expected` (Shows) and does
    /// not read exactly as it did before: a read that looks the same whether or not pFlow's words went in (a
    /// placeholder equal to the words, a selection replaced by the same text) proves nothing. How, or null.
    public static string? Landed(string? read, string before, string expected, bool emptyEditor = false) =>
        AsBefore(read, before) ? null : Shows(read, expected, emptyEditor);

    /// After the wait, for a write that never showed: a field that held text and still reads exactly as
    /// before took nothing (NothingLanded: the Copy card) while its app answers; an app that does not
    /// answer may still take it (Busy: no card, and a paste keeps pFlow's words on the clipboard so a late
    /// paste is still the words). Anything else (changed another way, empty, unreadable) is Unconfirmed:
    /// the words are most likely there. `answers` is asked only for a field that reads as before.
    public static Outcome Decide(string before, string? read, Func<bool> answers) =>
        before.Length > 0 && read is { Length: > 0 } && AsBefore(read, before)
            ? answers() ? Outcome.NothingLanded : Outcome.Busy
            : Outcome.Unconfirmed;

    public readonly record struct Result(Outcome Outcome, string? How, long Ms, string? Read);

    /// Looks every LookMs until the write has landed (Landed) or `limitMs` has passed (measured, so slow reads
    /// never stretch it much), then decides. `read` returns null when the field could not be read this time.
    /// `emptyEditor`: the field held only an empty editor's placeholder when the take began (EditorPlaceholder).
    /// `hidden`: the field showed no readable text before the write (Limit).
    public static async Task<Result> Wait(Func<string?> read, string before, string expected, int limitMs, Func<bool> answers,
        Func<int, Task>? delay = null, Func<long>? clock = null, bool emptyEditor = false, bool hidden = false)
    {
        delay ??= ms => Task.Delay(ms);
        clock ??= () => Environment.TickCount64;
        limitMs = Limit(limitMs, hidden);
        long started = clock(); string? now;
        do {
            await delay(LookMs);
            now = Look(read);
            if (Landed(now, before, expected, emptyEditor) is string how) return new(Outcome.Landed, how, clock() - started, now);
        } while (clock() - started < limitMs);
        return new(Decide(before, now, answers), null, clock() - started, now);
    }

    /// One look: a read that fails (the app busy, its element rebuilt) saw nothing.
    static string? Look(Func<string?> read)
    {
        try { return read(); }
        catch (Exception error) when (error is not OperationCanceledException) { return null; }
    }
}

/// W3, the Mac's EditorPlaceholder (Sources/Services/EditorPlaceholder.swift). An empty rich-text editor in a web
/// page (ProseMirror, Tiptap, Lexical, Slate, Quill, a webmail compose body) often reads through UI Automation as a
/// placeholder instead of as empty: a lone line break, a zero-width space, or the placeholder text itself (Chromium
/// reads a CSS placeholder out as text). The placeholder goes away or moves once the first character lands. A field
/// that held only a placeholder when the take began is treated as empty: placeholder characters at either end of
/// what it reads are set aside, and pFlow's words must then be everything in it, exactly once. A field that held
/// real text keeps the exact check.
///
/// Only in web content (Chrome, Edge and Electron apps: UI Automation framework "Chrome"): a native field never puts
/// its placeholder in its value; there a lone line break is a line the person made and a value equal to the
/// placeholder is text the person typed. The rule never changes where pFlow writes: keys and the paste go to the
/// caret. A write is never called landed when the field reads exactly as before (ReadBack.Landed).
public static class EditorPlaceholder
{
    /// Characters an empty editor shows in place of nothing.
    public static bool IsResidue(char c) => c is '\n' or '\r' or '\u2028' or '\u2029' or '\u200B' or '\uFEFF' or '\u2060';

    static bool AllResidue(string value) => value.All(IsResidue);

    /// Classes an editor puts on itself (or its first block) only while the whole editor is empty: Tiptap and
    /// ProseMirror's placeholder extension, and Quill. Their placeholder is drawn with CSS, which Chromium reads
    /// out as text. Chromium's UI Automation ClassName carries a web element's class attribute.
    public static readonly IReadOnlySet<string> EmptyEditorClasses = new HashSet<string>(StringComparer.Ordinal) { "is-editor-empty", "ql-blank" };

    /// A class attribute (space-separated) that marks an editor empty.
    public static bool MarksEmpty(string? classes) =>
        !string.IsNullOrEmpty(classes) && classes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(EmptyEditorClasses.Contains);

    /// A field that began as a placeholder, and the placeholder text it showed then (null when it showed only
    /// placeholder characters).
    public sealed record Start(string? Text);

    /// The placeholder of a field that holds only a placeholder when the take begins, or null when it holds
    /// anything real. `placeholderText` is what the field reports as its placeholder (UI Automation HelpText in
    /// Chromium); `markedEmpty` says whether the editor marks itself empty (EmptyEditorClasses), in which case the
    /// whole value it shows is its placeholder. It is asked only when the answer matters (it reads the page).
    public static Start? AtStart(string? value, string? placeholderText, Func<bool> markedEmpty, bool webContent)
    {
        if (!webContent || string.IsNullOrEmpty(value)) return null;
        string? text = string.IsNullOrEmpty(placeholderText) ? null : placeholderText;
        if (text == null && !AllResidue(value) && markedEmpty()) text = value.Trim();
        return Only(value, text) ? new Start(text) : null;
    }

    /// The field holds nothing but a placeholder: one or more placeholder characters, or exactly its own
    /// placeholder text. An empty value is not a placeholder (it is simply empty) and nor is any real text.
    public static bool Only(string? value, string? placeholderText)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (AllResidue(value)) return true;
        if (placeholderText == null) return false;
        string placeholder = placeholderText.Trim();
        return placeholder.Length > 0 && value.Trim() == placeholder;
    }

    /// What a field holds as pFlow sees it once it began as a placeholder: placeholder characters at both ends
    /// set aside, the selection moved to match. `Leading` is how many UTF-16 units were set aside before the text.
    public readonly record struct View(string Value, TextSpan? Selection, int Leading);

    public static View Seen(string value, TextSpan? selection, string? placeholderText)
    {
        if (Only(value, placeholderText)) return new("", selection.HasValue ? new TextSpan(0, 0) : null, 0);
        int start = 0, end = value.Length;
        while (start < end && IsResidue(value[start])) start++;
        while (end > start && IsResidue(value[end - 1])) end--;
        // A caret inside the leading placeholder is at the start of the text; one past the text (after a trailing
        // line break) stays past it, so it never reads as the caret pFlow left.
        TextSpan? moved = selection is TextSpan s ? new TextSpan(Math.Max(s.Start - start, 0), s.Length) : null;
        return new(value[start..end], moved, start);
    }

    /// A live field's state as pFlow sees it once the field began as a placeholder.
    public static LiveFieldState Seen(LiveFieldState state, string? placeholderText)
    {
        if (state.Value is not string raw) return state;
        var view = Seen(raw, state.Selection, placeholderText);
        return state with { Value = view.Value, Selection = view.Selection, EmptyViewAmbiguous = raw.Length > 0 && !string.IsNullOrEmpty(placeholderText) && Only(raw, placeholderText) };
    }

    /// The field a write goes to, as pFlow sees it: unchanged unless it began as a placeholder (`start`). The
    /// selection stays inside what pFlow sees.
    public static FieldState Seen(FieldState state, Start? start)
    {
        if (start == null) return state;
        var view = Seen(state.Text, new TextSpan(state.Start, state.Length), start.Text);
        var selection = view.Selection!.Value;
        int at = Math.Min(selection.Start, view.Value.Length);
        return state with { Text = view.Value, Start = at, Length = Math.Min(selection.Length, view.Value.Length - at) };
    }

    /// A range in what pFlow sees, as a range in the field itself.
    public static TextSpan FieldRange(TextSpan range, string? raw, string? placeholderText) =>
        raw == null ? range : new(range.Start + Seen(raw, null, placeholderText).Leading, range.Length);
}
