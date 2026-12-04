using System.Globalization;
using System.Text;

namespace PFlow.Core;

/// A range in a text field, in UTF-16 code units, the unit .NET strings, UI
/// Automation text and Win32 edit controls use.
public readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;
}

/// What a live-typing take sees in the destination at one moment. Same shape
/// as the Mac app (`LiveFieldState`) and the shared fixtures in
/// `fixtures/live-text/inline-ownership`.
public sealed record LiveFieldState(long App, string Element, bool Secure, bool Trusted, string? Value, TextSpan? Selection)
{
    /// The element value while the captured field still has focus.
    public const string Target = "target";
    public bool EmptyViewAmbiguous { get; init; }
}

/// Why live typing did not start or stopped for the take. The names match the
/// fixtures' `beginResult` and `reason` strings in lower case.
public enum LiveStop { Unsupported, Permission, App, Focus, Secure, Text, Caret, Uncertain, Revised }

/// One decision of the ownership rules: write nothing, make one write, or stop.
public abstract record LiveStep
{
    public static readonly LiveStep None = new Nothing();
    public sealed record Nothing : LiveStep;
    /// Replace `Range` with `Text`, then set the selection to `Select`, or leave the caret after `Text`.
    public sealed record Write(TextSpan Range, string Text, TextSpan? Select) : LiveStep;
    public sealed record Stopped(LiveStop Reason) : LiveStep;
}

/// Words two consecutive transcript updates agree on. A recognizer may still
/// change its newest words, and Whisper's first window sometimes invents a
/// phrase that the next window drops, so only agreed words are typed live.
/// Port of the Mac `LiveStableText`: characters are grapheme clusters,
/// compared code unit by code unit.
public static class LiveStableText
{
    public static string Agreed(string? previous, string current)
    {
        if (previous == null) return "";
        string[] old = Characters(previous), now = Characters(current);
        int count = 0;
        while (count < old.Length && count < now.Length && old[count] == now[count]) count++;
        if (count == old.Length && count == now.Length) return current.Trim();
        // Cut back to a point where a word has ended in both updates.
        while (count > 0 && !(EndsWord(old, count, true) && EndsWord(now, count, false))) count--;
        return string.Concat(now.Take(count)).Trim();
    }

    /// True when `prefix` is all of `text` or stops where a word ends.
    public static bool StartsWithWholeWords(string text, string prefix)
    {
        string[] characters = Characters(text), head = Characters(prefix);
        if (head.Length > characters.Length || !head.Zip(characters).All(pair => pair.First == pair.Second)) return false;
        return EndsWord(characters, head.Length, true);
    }

    /// The text's user-perceived characters (extended grapheme clusters), like Swift's `Character`.
    public static string[] Characters(string text)
    {
        var result = new List<string>(text.Length);
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext()) result.Add(elements.GetTextElement());
        return [.. result];
    }

    static bool EndsWord(string[] characters, int index, bool endIsBoundary)
    {
        if (index == characters.Length) return endIsBoundary;
        string next = characters[index];
        // An apostrophe or hyphen may continue the word ("don't", "follow-up").
        bool joins = next is "'" or "’" or "-" or "‐";
        if (IsWhitespace(next) || (IsPunctuation(next) && !joins) || InsertionSpacing.UsesUnspacedScript(next)) return true;
        return index > 0 && (IsWhitespace(characters[index - 1]) || InsertionSpacing.UsesUnspacedScript(characters[index - 1]));
    }

    static Rune First(string character) => Rune.GetRuneAt(character, 0);
    static bool IsWhitespace(string character) => Rune.IsWhiteSpace(First(character));
    static bool IsPunctuation(string character) => Rune.GetUnicodeCategory(First(character)) is UnicodeCategory.ConnectorPunctuation
        or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
        or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
}

/// The ownership rules for typing a take into another app while it is spoken.
/// Pure: it decides what to write and checks what it observed; the caller
/// performs the write with a native text-range operation and reports back.
/// pFlow owns exactly one span, starting at the person's caret or selection.
/// Anything outside that span, or any change pFlow did not make, stops live
/// typing for the take, and nothing is ever retried. Port of the Mac
/// `LiveInlineOwnership`; both run the shared fixtures.
public sealed class LiveInlineOwnership
{
    /// Longest field, in UTF-16 units, read on every update. Longer fields use Preview.
    public const int MaxFieldLength = 100_000;

    readonly long app;
    /// The field's text before and behind pFlow's span. They move with the span when a page puts its own line
    /// break in front of the words (Landed); otherwise they are the take's start.
    string before, after;
    /// The field and the caret as they were when the take began. The spaces around pFlow's words are decided from
    /// these and never change during the take, wherever the words stand.
    readonly string startValue;
    readonly TextSpan startSelection;
    public TextSpan Original { get; private set; }
    public string OriginalSelected { get; }
    /// Exactly what the owned span holds now.
    public string Owned { get; private set; }
    public TextSpan Caret { get; private set; }
    public LiveStop? Stopped { get; private set; }
    /// A write was attempted, so the destination may hold pFlow's text.
    public bool Touched { get; private set; }
    string typedWords = "";
    string asTyped = "";
    public int RespacedGone { get; private set; }
    public int RespacedAt { get; private set; }

    bool Observe(LiveFieldState state, string typed, string expected, TextSpan caret)
    {
        RespacedGone = 0;
        if (state.Value is not string read) return false;
        if (ReadBack.Shows(read, before + expected + after) != null && state.Selection == caret) { Owned = expected; Caret = caret; return true; }
        if (typed.Length == 0) return false;
        if (state.Selection is not { Length: 0 } end || read.Length < before.Length + after.Length
            || !read.StartsWith(before, StringComparison.Ordinal) || !read.EndsWith(after, StringComparison.Ordinal)
            || end.Start != read.Length - after.Length) return false;
        string span = read.Substring(before.Length, end.Start - before.Length);
        if (span == typed) { Owned = span; Caret = end; return true; }
        int gone = typed.Length - span.Length;
        if (gone is < 1 or > 2) return false;
        int j = 0, first = -1;
        for (int i = 0; i < typed.Length; i++) {
            if (j < span.Length && typed[i] == span[j]) { j++; continue; }
            if (i == 0 || i == typed.Length - 1 || !char.IsWhiteSpace(typed[i])
                || char.IsWhiteSpace(typed[i - 1]) || char.IsWhiteSpace(typed[i + 1])) return false;
            if (first < 0) first = before.Length + j;
        }
        if (j != span.Length) return false;
        Owned = span; Caret = end; RespacedGone = gone; RespacedAt = first; return true;
    }
    string? previous;
    (string Owned, string Words, TextSpan Caret)? attempted;
    (string Owned, string Words, TextSpan Caret)? pending;

    LiveInlineOwnership(long app, string value, TextSpan selection)
    {
        this.app = app;
        startValue = value; startSelection = selection;
        before = value[..selection.Start];
        after = value[selection.End..];
        Original = selection;
        OriginalSelected = value.Substring(selection.Start, selection.Length);
        Owned = OriginalSelected;
        Caret = selection;
    }

    /// Checks the destination captured before any pFlow window appeared.
    /// `writable` is the native probe, made without writing anything.
    public static LiveInlineOwnership? Begin(LiveFieldState state, bool writable, out LiveStop? refused) => Begin(state, writable, out refused, out _);

    /// As above; `detail` names the first check that refused (for the diagnostic report), or "ok".
    public static LiveInlineOwnership? Begin(LiveFieldState state, bool writable, out LiveStop? refused, out string detail)
    {
        refused = !state.Trusted ? LiveStop.Permission : state.Secure ? LiveStop.Secure : null;
        detail = !state.Trusted ? "app above pFlow or gone" : state.Secure ? "password field" : "ok";
        if (refused != null) return null;
        // A caret that cannot be read now comes first: it can pass (LiveStartRetry), unlike a field that takes no range write.
        detail = state.Selection is null ? LiveStartRetry.CaretUnreadable + " (or its units disagree)"
            : !writable ? "no range write (read-only, disabled or above pFlow)"
            : state.Element != LiveFieldState.Target ? LiveStartRetry.Settling + ": focus is not the captured field"
            : state.Value is not string text ? LiveStartRetry.TextUnreadable
            : text.Length > MaxFieldLength ? "field longer than " + MaxFieldLength
            : state.Selection is not TextSpan span ? LiveStartRetry.CaretUnreadable + " (or its units disagree)"
            : span.Start < 0 || span.Length < 0 || span.End > text.Length ? "selection outside the text"
            : SplitsCharacter(text, span.Start) || SplitsCharacter(text, span.End) ? "selection splits a character" : "ok";
        if (detail != "ok") { refused = LiveStop.Unsupported; return null; }
        return new LiveInlineOwnership(state.App, state.Value!, state.Selection!.Value);
    }

    /// How `state` differs from what pFlow expects, as numbers only (lengths, positions), for the
    /// diagnostic report when live typing stops. Never the text.
    public DiagField[] Compare(LiveFieldState state) => Compare(state, ExpectedValue, Caret);

    /// As `Compare`, against what the last write should have left (after a write that did not read back right).
    public DiagField[] CompareWritten(LiveFieldState state) => Compare(state, lastWrite.Expected ?? ExpectedValue, lastWrite.Caret ?? Caret);
    (string? Expected, TextSpan? Caret) lastWrite;

    DiagField[] Compare(LiveFieldState state, string expected, TextSpan caret)
    {
        int difference = -1;
        if (state.Value is string read) {
            int shared = 0;
            while (shared < read.Length && shared < expected.Length && read[shared] == expected[shared]) shared++;
            difference = shared == read.Length && shared == expected.Length ? -1 : shared;
        }
        return [new DiagField("sameApp", state.App == app), new DiagField("sameField", state.Element == LiveFieldState.Target), new DiagField("trusted", state.Trusted), new DiagField("password", state.Secure),
            new DiagField("textRead", state.Value != null), new DiagField("expectedLength", expected.Length), new DiagField("readLength", state.Value?.Length ?? -1), new DiagField("firstDifferenceAt", difference),
            new DiagField("readAt", CharacterKind(state.Value, difference)), new DiagField("expectedAt", CharacterKind(expected, difference)),
            new DiagField("caretExpected", caret.Start + "+" + caret.Length), new DiagField("caretRead", state.Selection is TextSpan s ? s.Start + "+" + s.Length : "-"),
            new DiagField("originalAt", CharacterKind(startValue, startSelection.Start)), new DiagField("ownedLength", Owned.Length), new DiagField("insertAt", Original.Start)];
    }

    public static string CharacterKind(string? text, int at)
    {
        if (text == null || at < 0 || at >= text.Length) return "end";
        char c = text[at];
        if (c is '\n' or '\r' or '\u2028' or '\u2029') return "lineBreak";
        if (c == '\uFFFC') return "object U+FFFC";
        if (c == '\t') return "tab";
        var kind = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(text, at);
        if (kind == System.Globalization.UnicodeCategory.Format || c is '\u200B' or '\uFEFF' or '\u2060')
            return "invisible U+" + char.ConvertToUtf32(text, at).ToString("X4");
        if (char.IsWhiteSpace(c)) return "space";
        if (char.IsLetter(text, at)) return "letter";
        if (char.IsDigit(text, at)) return "digit";
        if (char.IsPunctuation(text, at)) return "punctuation";
        if (char.IsSymbol(text, at)) return "symbol";
        return "other";
    }

    /// A position between the two halves of a surrogate pair is not a place text can go.
    static bool SplitsCharacter(string value, int position) =>
        position > 0 && position < value.Length && char.IsHighSurrogate(value[position - 1]) && char.IsLowSurrogate(value[position]);

    public string ExpectedValue => before + Owned + after;

    /// The first reason the destination is no longer exactly as pFlow left it.
    public LiveStop? Check(LiveFieldState state)
    {
        RespacedGone = 0;
        if (!state.Trusted) return LiveStop.Permission;
        if (state.App != app) return LiveStop.App;
        if (state.Element != LiveFieldState.Target) return LiveStop.Focus;
        if (state.Secure) return LiveStop.Secure;
        if (Observe(state, asTyped, Owned, Caret)) return null;
        // Some web editors lay out their empty paragraph after an earlier write was
        // already confirmed. Apply the same bounded placeholder rule as Confirm.
        if (keyTyped && Touched && Original.Length == 0 && Landed(before, after, Owned, state.Value, state.Selection) is int start) {
            AdoptLanding(state.Value!, start, Owned);
            return null;
        }
        if (state.Value == null || ReadBack.Shows(state.Value, ExpectedValue) == null) return LiveStop.Text;
        if (state.Selection != Caret) return LiveStop.Caret;
        return null;
    }

    /// A new whole transcript arrived. Returns the one write to make, if any.
    public LiveStep Update(string transcript, LiveFieldState state, bool committed = false)
    {
        if (Stopped != null || pending != null) return LiveStep.None;
        if (Check(state) is LiveStop reason) return Stop(reason);
        string words = committed ? transcript.Trim() : LiveStableText.Agreed(previous, transcript);
        previous = transcript;
        string spoken = transcript.Trim();
        // Keep what is typed while the newest words still begin with it,
        // so a recognizer that hesitates over its last word causes no flicker.
        if (Length(words) <= Length(typedWords) && LiveStableText.StartsWithWholeWords(spoken, typedWords)) return LiveStep.None;
        if (words.Length == 0 && !Touched) return LiveStep.None;
        return Plan(words, Spaced(words), preserveRead: true);
    }

    /// The finished, cleaned text replaces the owned span once.
    public LiveStep Finalize(string text, LiveFieldState state)
    {
        if (Stopped is LiveStop stopped) return new LiveStep.Stopped(stopped);
        if (pending != null) return Stop(LiveStop.Uncertain);
        if (Check(state) is LiveStop reason) return Stop(reason);
        return Plan(text, Spaced(text));
    }

    /// Takes pFlow's text back out, only while everything is exactly as pFlow
    /// left it. Never after an uncertain write, never over a later edit.
    public LiveStep Cancel(LiveFieldState state)
    {
        if (!Touched && pending == null) return LiveStep.None;
        if (Stopped == LiveStop.Uncertain || pending != null) return new LiveStep.Stopped(LiveStop.Uncertain);
        if (Check(state) is LiveStop reason) return new LiveStep.Stopped(reason);
        if (string.Equals(Owned, OriginalSelected, StringComparison.Ordinal) && Caret == Original) return LiveStep.None;
        pending = (OriginalSelected, "", Original);
        return new LiveStep.Write(new TextSpan(Original.Start, Owned.Length), OriginalSelected, Original);
    }

    /// Reports how the write went and what the field shows now. Anything but
    /// the exact expected result ends live typing for the take.
    /// `typedWithKeys`: the field takes typed characters (a web page): there a write also counts when the page put a
    /// line break of its own in front of the words (Landed), and pFlow's span moves behind it.
    bool unconfirmedKeys;
    bool keyTyped;
    public LiveStep Confirm(bool accepted, LiveFieldState state, bool keysSent = true, bool typedWithKeys = false)
    {
        if (pending is not { } written) return LiveStep.None;
        var (owned, words, caret) = written;
        pending = null;
        Touched = true;
        string expected = before + owned + after;
        lastWrite = (expected, caret);
        attempted = written;
        unconfirmedKeys = keysSent;
        keyTyped = typedWithKeys && keysSent;
        RespacedGone = 0;
        Moved = 0; MovedShape = ""; Dropped = 0; DroppedAt = "end";
        bool here = state.Trusted && state.App == app && state.Element == LiveFieldState.Target && !state.Secure;
        if (here && (accepted || typedWithKeys && keysSent) && Observe(state, Spaced(words), owned, caret)
            && (accepted || RespacedGone > 0)) {
            asTyped = Spaced(words); typedWords = words;
            return LiveStep.None;
        }
        if (typedWithKeys && keysSent && here && Original.Length == 0 && Landed(before, after, owned, state.Value, state.Selection) is int start) {
            AdoptLanding(state.Value!, start, owned);
            asTyped = Spaced(words); typedWords = words;
            return LiveStep.None;
        }
        return Stop(LiveStop.Uncertain);
    }

    void AdoptLanding(string value, int start, string owned)
    {
        MovedShape = IsMoved(before, after, owned, value, start) ? "moved" : "added";
        if (MovedShape == "added" && BehindLineBreaks(value[(start + owned.Length)..]) != BehindLineBreaks(after)) {
            MovedShape = "replaced";
            Dropped = Replaced(after, value[(start + owned.Length)..]); DroppedAt = CharacterKind(after, 0);
        }
        Moved = start - Original.Start;
        before = value[..start]; after = value[(start + owned.Length)..];
        Original = new TextSpan(start, 0); Owned = owned; Caret = new TextSpan(start + owned.Length, 0);
    }

    /// How far the last write's words stand behind where pFlow sent them (Landed), 0 when they stand there.
    public int Moved { get; private set; }
    public int Dropped { get; private set; }
    public string DroppedAt { get; private set; } = "end";
    public string MovedShape { get; private set; } = "";
    /// The most characters a page may put in front of the words.
    public const int MostMoved = 4;

    /// W031. A web page can put a line break of its own in front of typed words: the caret sat on a line boundary,
    /// where UI Automation gives the end of one line and the start of the next the same position (measured in Chrome
    /// on a Gmail-shaped page, 2026-11-12: "the cursor reads one further than expected"; the owner's Gmail,
    /// 2026-11-17: 320 characters read where 318 were expected, the caret 2 further, the first difference at the
    /// insert point). The exact rule called that "couldn't check" and ended live typing for the take.
    ///
    /// The words did land, behind the page's own characters, when all of this holds; then the result is where the
    /// words start now, otherwise null:
    ///  1. the caret is a caret, and `owned` (all of pFlow's words) stands whole right in front of it;
    ///  2. the text before the insert point is exactly as it was;
    ///  3. between the two stand 1 to `MostMoved` characters, each a line break or an invisible character
    ///     (EditorPlaceholder.IsResidue); a letter, a digit or a space there is somebody's text, never this;
    ///  4. the text behind the caret is what it was, apart from line breaks at its start (the page may have moved
    ///     one in front of the words).
    /// Alternatively, 1..MostMoved characters already at the start of `after` can stand in front of the words:
    /// before + after[..k] + owned + after[k..], exactly, without splitting a surrogate pair.
    /// A residue prefix may also replace 1..MostMoved invisible stand-ins (U+FFFC, Format, residue or
    /// whitespace) at the start of `after`, with the remaining suffix exact and no split surrogate pair.
    /// Nothing the person typed can differ, and the words are in the field once, in one piece.
    public static int? Landed(string before, string after, string owned, string? value, TextSpan? selection)
    {
        if (value == null || selection is not { Length: 0 } caret || owned.Length == 0 || caret.Start > value.Length) return null;
        int start = caret.Start - owned.Length, moved = start - before.Length;
        if (moved < 1 || moved > MostMoved) return null;
        if (SplitsCharacter(value, start) || SplitsCharacter(value, caret.Start)) return null;
        if (!string.Equals(value[..before.Length], before, StringComparison.Ordinal)) return null;
        if (IsMoved(before, after, owned, value, start)) return start;
        for (int index = before.Length; index < start; index++) if (!EditorPlaceholder.IsResidue(value[index])) return null;
        if (ReadBack.Plain(value.Substring(start, owned.Length)) != ReadBack.Plain(owned)) return null;
        return BehindLineBreaks(value[caret.Start..]) == BehindLineBreaks(after) || Replaced(after, value[caret.Start..]) > 0 ? start : null;
    }

    // Only invisible editor stand-ins may disappear behind a residue prefix.
    static int Replaced(string after, string behind)
    {
        for (int j = 1; j <= MostMoved && j <= after.Length; j++) {
            char c = after[j - 1];
            if (c != '\uFFFC' && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format
                && !EditorPlaceholder.IsResidue(c) && !char.IsWhiteSpace(c)) break;
            if (!SplitsCharacter(after, j) && after[j..] == behind) return j;
        }
        return 0;
    }

    // The existing field prefix moved across the insertion point. All existing text stays exact.
    static bool IsMoved(string before, string after, string owned, string value, int start)
    {
        int count = start - before.Length;
        return count > 0 && count <= MostMoved && after.Length >= count && !SplitsCharacter(after, count)
            && value == before + after[..count] + owned + after[count..];
    }

    /// A text without the line breaks and invisible characters at its start, line break kinds counted as one.
    static string BehindLineBreaks(string text)
    {
        string plain = ReadBack.Plain(text);
        int skip = 0;
        while (skip < plain.Length && EditorPlaceholder.IsResidue(plain[skip])) skip++;
        return plain[skip..];
    }

    /// An append-only field (typed characters) cannot take back what pFlow typed: when the recognizer
    /// revises a word already typed, live typing ends for the take and the planned write is dropped.
    public LiveStep Halt(LiveStop reason) { pending = null; return Stop(reason); }

    /// The end of a take in an append-only field: pFlow's own words, where they are, in a field still exactly
    /// as pFlow left them (a take stopped only because a word was revised still counts). The spaces pFlow put
    /// around them stay outside: the finished text replaces the words and keeps that spacing. Null otherwise.
    public bool PageRewritten { get; private set; }
    public TextSpan? OwnSpan(LiveFieldState state, bool personActed = true)
    {
        if (Stopped == null && pending == null) Check(state);
        // A late read can prove either the attempted write or the last confirmed state.
        if (Stopped == LiveStop.Uncertain && state.Trusted && !state.Secure && state.App == app && state.Element == LiveFieldState.Target) {
            if (attempted is { } write && state.Selection == write.Caret && ReadBack.Shows(state.Value ?? "", before + write.Owned + after) != null) {
                Owned = write.Owned; typedWords = write.Words; Caret = write.Caret; Stopped = null;
            } else if (!unconfirmedKeys && !state.EmptyViewAmbiguous && state.Value?.Length == ExpectedValue.Length && state.Selection == Caret && ReadBack.Shows(state.Value ?? "", ExpectedValue) != null) Stopped = null;
        }
        // A page rewrite is ours only with a quiet take and both original boundaries intact.
        if (!personActed && Touched && Original.Length == 0 && state.Trusted && !state.Secure && state.App == app
            && state.Element == LiveFieldState.Target && state.Value is string changed && state.Selection is { Length: 0 } end
            && end.Start > Original.Start && end.Start <= changed.Length && changed.Length >= before.Length && ReadBack.Plain(changed[..before.Length]) == ReadBack.Plain(before)
            && ReadBack.Plain(changed[end.Start..]).TrimStart('\n') == ReadBack.Plain(after).TrimStart('\n') && !SplitsCharacter(changed, end.Start)
            && WordRewrite(changed[Original.Start..end.Start], unconfirmedKeys && attempted is { } last ? last.Owned : Owned)) {
            PageRewritten = state.Selection != Caret || ReadBack.Shows(changed, ExpectedValue) == null;
            Owned = changed[Original.Start..end.Start]; Caret = end; Stopped = null;
        }
        if (pending != null || Stopped is LiveStop.Uncertain or LiveStop.App or LiveStop.Focus or LiveStop.Secure or LiveStop.Permission
            || Original.Length != 0 || !state.Trusted || state.Secure || state.App != app || state.Element != LiveFieldState.Target
            || state.Selection != Caret || state.Value is not string value || Original.Start + Owned.Length > value.Length
            || ReadBack.Shows(value.Substring(Original.Start, Owned.Length), Owned) == null) return null;
        int lead = Owned.Length - Owned.TrimStart().Length, words = Owned.Trim().Length;
        return words == 0 ? null : new TextSpan(Original.Start + lead, words);
    }

    static bool WordRewrite(string changed, string sent)
    {
        var a = ReadBack.Plain(changed).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var b = ReadBack.Plain(sent).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (a.Length == 0 || a.Length != b.Length) return false;
        if (a[0] != b[0] && a[0].EndsWith(b[0], StringComparison.Ordinal)) return false;
        if (a[^1] != b[^1] && (a[^1].StartsWith(b[^1], StringComparison.Ordinal) || b[^1].StartsWith(a[^1], StringComparison.Ordinal))) return false;
        return a.Zip(b).Count(pair => pair.First != pair.Second) <= 2;
    }

    /// The same words as the finished text: nothing to replace.
    public bool Finished(string text) => string.Equals(Owned, Spaced(text), StringComparison.Ordinal);

    /// W9: the field, read now, already shows the finished text where pFlow typed (the one read-back rule,
    /// ReadBack.Shows), whatever the caret or an earlier stop says: the take is done and no card is due.
    public bool Holds(string text, LiveFieldState state) =>
        pending == null && state.Trusted && state.App == app && state.Element == LiveFieldState.Target && !state.Secure
        && state.Value is string value && ReadBack.Shows(value, before + Spaced(text) + after) != null;

    /// W9: pFlow's typed words, as last read back, show the finished text, and nothing since could have
    /// changed them unseen: no write is pending or failed and no change to the text was seen (a stop for
    /// another app, field or cursor, or a revised word, leaves the words as they were read back).
    public bool TypedFinished(string text) =>
        pending == null && Touched && (Stopped is null or LiveStop.App or LiveStop.Focus or LiveStop.Caret or LiveStop.Revised)
        && ReadBack.Shows(Owned, Spaced(text)) != null;

    /// (W027, unused since W028's end-of-take replace) The finished text goes in only as an addition right after
    /// exactly what pFlow typed, in a field still exactly as pFlow left it, and never with a line break.
    /// Anything else keeps what is there (Stopped). A take stopped only because a word was revised may
    /// still end this way. None means the typed words already are the finished text.
    public LiveStep FinalizeAppend(string text, LiveFieldState state)
    {
        if (pending != null) return Stop(LiveStop.Uncertain);
        if (Stopped is LiveStop stopped && stopped != LiveStop.Revised) return new LiveStep.Stopped(stopped);
        if (Check(state) is LiveStop reason) return Stop(reason);
        string target = Spaced(text);
        if (target.IndexOfAny(['\r', '\n']) >= 0 || !target.StartsWith(Owned, StringComparison.Ordinal)) return Stop(LiveStop.Revised);
        return Plan(text, target);
    }

    LiveStep Stop(LiveStop reason)
    {
        Stopped = reason;
        return new LiveStep.Stopped(reason);
    }

    static int Length(string text) => new StringInfo(text).LengthInTextElements;

    string Spaced(string words) => words.Length == 0 ? ""
        : InsertionSpacing.AtCaret(words, startValue, startSelection.Start, startSelection.Length).Apply(words);

    /// The smallest replacement from the first differing character to the end
    /// of the owned span, so the caret ends after pFlow's text.
    LiveStep Plan(string words, string target, bool preserveRead = false)
    {
        if (string.Equals(Owned, target, StringComparison.Ordinal)) return LiveStep.None;
        if (preserveRead && asTyped.Length > 0 && Owned != asTyped && target.StartsWith(asTyped, StringComparison.Ordinal))
            target = Owned + target[asTyped.Length..];
        string[] old = LiveStableText.Characters(Owned), now = LiveStableText.Characters(target);
        int shared = 0, units = 0;
        while (shared < old.Length && shared < now.Length && old[shared] == now[shared]) { units += old[shared].Length; shared++; }
        string replacement = string.Concat(now.Skip(shared));
        int start = Original.Start;
        pending = (target, words, new TextSpan(start + target.Length, 0));
        return new LiveStep.Write(new TextSpan(start + units, Owned.Length - units), replacement, null);
    }
}

/// A text field pFlow may type into while a take is spoken. The real one is a
/// Win32 edit or rich edit control in another app; tests use their own.
public interface ILiveTextField
{
    LiveFieldState State();
    /// Whether text ranges can be selected and replaced here at all. Checked
    /// once at begin without writing anything.
    bool CanWriteRanges();
    /// Selects `range` and replaces it with `text` through a native text-range
    /// operation, never with keys or the clipboard.
    bool Replace(TextSpan range, string text);
    bool LastReplaceSentKeys => true;
    string LineStart(int position) => "unknown";
    bool Select(TextSpan range);
    bool Select(TextSpan range, bool requireQuiet) => (!requireQuiet || !PersonActedDuringTake()) && Select(range);
    /// The line break the field stores: "\r\n" for an edit control, "\r" for rich edit.
    string LineBreak { get; }
    /// How writes reach the field, for the diagnostic report.
    string Method => "range write";
    /// False while a write cannot be made safely right now (a key the person holds would change
    /// typed characters); the update is skipped, nothing is written and typing goes on.
    bool ReadyToWrite => true;
    /// True for a field typed into with keys: while words come, pFlow only ever adds characters at the caret
    /// after its own words, and a revised word ends live typing. At the end pFlow's own span is selected
    /// (Select, no keys) and the finished text goes over it the normal checked way; nothing else is touched.
    bool AppendOnly => false;
    /// Ends a selection pFlow made without a key, leaving the caret at its end. True when nothing is selected.
    bool Collapse() => true;
    /// After Select: whether the person pressed a key or a mouse button since (OwnedWords.PersonActed). Asked once,
    /// right before the first key; asking ends the watch. A field that does not watch cannot say: true.
    bool PersonActedSinceSelect() => true;
    bool PersonActedDuringTake() => true;
    void EndTakeTracking() { }
}

/// Replace: pFlow's own typed words are selected (no keys) for the finished text to go over them the normal,
/// checked way. Left: the live words stay as typed and the finished text is offered in the card.
public enum LiveFinal { Applied, NotTyped, Kept, Replace, Left }
public enum LiveCancel { NothingTyped, Removed, Left }

/// One take's live typing: the ownership rules applied to one real field.
/// Writes happen one at a time on the caller's thread and are read back
/// before the next. The first failure ends typing for the take.
public sealed class LiveInlineSession
{
    public string Id { get; }
    readonly ILiveTextField field;
    readonly LiveInlineOwnership ownership;
    static DiagnosticRecorder Recorder => Diagnostics.Recorder;

    LiveInlineSession(string id, ILiveTextField field, LiveInlineOwnership ownership) { Id = id; this.field = field; this.ownership = ownership; }

    public static LiveInlineSession? Begin(string id, ILiveTextField field, out LiveStop? refused) => Begin(id, field, out refused, out _);

    /// As above; `detail` names the first check that refused, or "ok" (LiveStartRetry.CanPass reads it).
    public static LiveInlineSession? Begin(string id, ILiveTextField field, out LiveStop? refused, out string detail)
    {
        var state = field.State();
        bool writable = state.Selection != null && field.CanWriteRanges();
        var ownership = LiveInlineOwnership.Begin(state, writable, out refused, out detail);
        Recorder.Event("typing.begin", new DiagField("result", refused?.ToString() ?? "started"), new DiagField("why", detail), new DiagField("method", field.Method),
            new DiagField("standIn", field is IBlindLiveTextField), new DiagField("textRead", state.Value != null), new DiagField("textLength", state.Value?.Length ?? -1), new DiagField("selection", state.Selection is TextSpan s ? s.Start + "+" + s.Length : "-"),
            new DiagField("caretBefore", LiveInlineOwnership.CharacterKind(state.Value, (state.Selection?.Start ?? 0) - 1)),
            new DiagField("caretAt", LiveInlineOwnership.CharacterKind(state.Value, state.Selection?.Start ?? -1)),
            new DiagField("sameField", state.Element == LiveFieldState.Target), new DiagField("trusted", state.Trusted), new DiagField("password", state.Secure));
        if (ownership == null) { field.EndTakeTracking(); return null; }
        return new LiveInlineSession(id, field, ownership);
    }

    public LiveStop? Stopped => ownership.Stopped;
    public bool Touched => ownership.Touched;
    public void EndTakeTracking() => field.EndTakeTracking();
    /// W10: the last update was held back because a key is held (nothing written, typing goes on).
    public bool HeldBack { get; private set; }
    /// Fix round 1: asks the field again, between updates, whether the key is still held; false once it is up.
    public bool RecheckHeld() { if (HeldBack && field.ReadyToWrite) HeldBack = false; return HeldBack; }

    /// Applies the newest transcript. Returns the reason when typing stops now.
    public LiveStop? UpdateCommitted(string transcript, string committed) => Update(field.AppendOnly ? settled.Next(transcript, committed) : transcript, committed: field.AppendOnly);
    /// What an append-only field gets: settled words, never behind the merger's kept words (LiveSettledWords).
    readonly LiveSettledWords settled = new();

    public LiveStop? Update(string transcript, bool committed = false)
    {
        // Once typing has stopped for the take, the field is not read again.
        if (ownership.Stopped != null) return null;
        if (!field.ReadyToWrite) {
            if (!HeldBack) Recorder.Event("typing.wait", new DiagField("why", "a key is held"));
            HeldBack = true;
            Recorder.Detail("typing.wait", new DiagField("why", "a key is held"), new DiagField("words", DiagnosticRecorder.Words(transcript))); return null;
        }
        HeldBack = false;
        var state = field.State();
        var step = ownership.Update(LineBreaks(transcript), state, committed: committed && field.AppendOnly);
        if (step is LiveStep.Nothing) Recorder.Detail("typing.none", new DiagField("words", DiagnosticRecorder.Words(transcript)));
        // Append-only: a write that would change pFlow's own typed words ends live typing instead; no key is sent.
        if (field.AppendOnly && step is LiveStep.Write revision && (revision.Range.Length > 0 || revision.Select != null)) step = ownership.Halt(LiveStop.Revised);
        return Perform(step, state, "live");
    }

    public (LiveFinal Result, LiveStop? Stop) Finalize(string text)
    {
        try { return Finish(text); } finally { field.EndTakeTracking(); }
    }
    (LiveFinal Result, LiveStop? Stop) Finish(string text)
    {
        if (field is IBlindLiveTextField blind) {
            if (!BlindLive.CanLand(blind.Uncertain, field.PersonActedDuringTake(), true)) return (LiveFinal.Left, LiveStop.Uncertain);
            if (blind.TypedText.Length == 0) return (LiveFinal.NotTyped, null);
            Selection = new OwnedWords(0, blind.TypedText) { PersonActed = field.PersonActedSinceSelect };
            return (LiveFinal.Replace, null);
        }
        if (ownership.Stopped != null && !ownership.Touched) return (LiveFinal.NotTyped, null);
        if (field.AppendOnly) {
            // Nothing typed: the finished text goes in the normal, checked way.
            if (!ownership.Touched) return (LiveFinal.NotTyped, null);
            var now = field.State();
            if (ownership.OwnSpan(now, field.PersonActedDuringTake()) is not TextSpan span) {
                if (ownership.Stopped == null && ownership.Owned.Length == 0 && ownership.Check(now) == null) return (LiveFinal.NotTyped, null);
                if (AlreadyFinished(text, now) is string done) return Done(done);
                var reason = ownership.Stopped is LiveStop s && s != LiveStop.Revised ? s : ownership.Check(now) ?? LiveStop.Uncertain;
                Recorder.Event("typing.final", new DiagField("result", "left"), new DiagField("stop", reason.ToString()), new DiagField("mode", "replace own words"));
                return (LiveFinal.Left, reason);
            }
            Respaced("final");
            if (ownership.Finished(text.Replace("\r\n", "\n").Replace('\r', '\n'))) { Recorder.Event("typing.final", new DiagField("result", "Applied"), new DiagField("mode", "typed words are the finished text")); return (LiveFinal.Applied, null); }
            // pFlow's own words, selected without a key and read back; the caller types or pastes the finished text over them.
            if (!field.Select(span, ownership.PageRewritten)) {
                field.Collapse();
                if (AlreadyFinished(text, field.State()) is string done) return Done(done);
                Recorder.Event("typing.final", new DiagField("result", "left"), new DiagField("stop", "selection not confirmed"), new DiagField("mode", "replace own words"));
                return (LiveFinal.Left, LiveStop.Uncertain);
            }
            selected = true; Selection = new OwnedWords(span.Start, now.Value!.Substring(span.Start, span.Length)) { PersonActed = field.PersonActedSinceSelect };
            Recorder.Event("typing.final", new DiagField("result", "Replace"), new DiagField("mode", "replace own words"), new DiagField("selected", span.Length), new DiagField("chars", text.Length));
            return (LiveFinal.Replace, null);
        }
        if (!field.ReadyToWrite) {
            if (!ownership.Touched) return (LiveFinal.NotTyped, null);
            Recorder.Event("typing.final", new DiagField("result", "kept"), new DiagField("why", "a key is held"));
            return (LiveFinal.Kept, LiveStop.Uncertain);
        }
        var state = field.State();
        var result = Perform(ownership.Finalize(LineBreaks(text), state), state, "final") is LiveStop failed ? (LiveFinal.Kept, failed) : (LiveFinal.Applied, (LiveStop?)null);
        Recorder.Event("typing.final", new DiagField("result", result.Item1.ToString()), new DiagField("stop", result.Item2?.ToString()), new DiagField("chars", text.Length));
        return result;
    }

    /// W9: words pFlow can no longer replace that already are the finished text end the take as done, so
    /// no card offers words the field already shows: the field read now shows it, or (when the field
    /// cannot be read now, say the person switched windows) pFlow's own words as last read back do.
    string? AlreadyFinished(string text, LiveFieldState now) =>
        ownership.Holds(text, now) ? "the field shows the finished text"
        : now.Value == null && ownership.TypedFinished(text) ? "typed words are the finished text; the field cannot be read now" : null;

    (LiveFinal, LiveStop?) Done(string why)
    {
        Recorder.Event("typing.final", new DiagField("result", "Applied"), new DiagField("mode", why));
        return (LiveFinal.Applied, null);
    }

    bool selected;
    /// After a Replace: pFlow's own words as it selected them, for the insert to check the selection against.
    public OwnedWords? Selection { get; private set; }
    /// After a Replace that did not go in: pFlow's selection is ended without a key.
    public bool Collapse() => !selected || field.Collapse();

    public (LiveCancel Result, LiveStop? Stop) Cancel()
    {
        field.EndTakeTracking();
        if (!ownership.Touched) return (LiveCancel.NothingTyped, null);
        // Append-only: what pFlow typed is never taken back out with keys; it stays and the person is told.
        if (field.AppendOnly) { Recorder.Event("typing.cancel", new DiagField("result", "left (append only)")); return (LiveCancel.Left, null); }
        var state = field.State();
        return Perform(ownership.Cancel(state), state, "cancel") is LiveStop stop ? (LiveCancel.Left, stop) : (LiveCancel.Removed, null);
    }

    /// Every line break in pFlow's words is the one the field itself stores,
    /// so what is read back can be compared exactly.
    string LineBreaks(string text) => LiveInlineText.LineBreaks(text, field.LineBreak);

    DiagField[] StopLine(LiveStop reason, LiveFieldState state, DiagField[] comparison) => reason != LiveStop.Text ? []
        : [new DiagField("lineStart", field.LineStart((int)comparison.First(x => x.Key == "firstDifferenceAt").Value!))];

    void Respaced(string stage)
    {
        if (ownership.RespacedGone > 0) Recorder.Event("typing.respaced", new DiagField("stage", stage == "cancel" ? "final" : stage), new DiagField("gone", ownership.RespacedGone),
            new DiagField("at", ownership.RespacedAt), new DiagField("lineStart", field.LineStart(ownership.RespacedAt)));
    }

    LiveStop? Perform(LiveStep step, LiveFieldState before, string stage)
    {
        Respaced(stage);
        switch (step) {
            case LiveStep.Stopped stopped:
                Recorder.Event("typing.stop", [new DiagField("reason", stopped.Reason.ToString()), new DiagField("stage", stage), .. ownership.Compare(before), .. StopLine(stopped.Reason, before, ownership.Compare(before))]);
                return stopped.Reason;
            case LiveStep.Write write:
                long started = Environment.TickCount64;
                bool accepted = field.Replace(write.Range, write.Text);
                if (accepted && write.Select is TextSpan select) accepted = field.Select(select);
                var after = field.State();
                var confirmed = ownership.Confirm(accepted, after, field.LastReplaceSentKeys, typedWithKeys: field.AppendOnly);
                bool matched = confirmed is not LiveStep.Stopped;
                if (matched) Respaced("confirm");
                Recorder.Detail("typing.write", new DiagField("stage", stage), new DiagField("method", field.Method), new DiagField("replaces", write.Range.Length), new DiagField("chars", write.Text.Length),
                    new DiagField("accepted", accepted), new DiagField("readBackMatches", matched), new DiagField("ms", Environment.TickCount64 - started));
                // W031: the page put its own line break in front of the words; typing goes on behind it (numbers only).
                if (matched && ownership.Moved > 0) Recorder.Event("typing.moved", new DiagField("stage", stage), new DiagField("by", ownership.Moved), new DiagField("shape", ownership.MovedShape),
                    new DiagField("front", LiveInlineOwnership.CharacterKind(after.Value, ownership.Original.Start - ownership.Moved)), new DiagField("insertAt", ownership.Original.Start), new DiagField("dropped", ownership.Dropped), new DiagField("droppedAt", ownership.DroppedAt),
                    new DiagField("readLength", after.Value?.Length ?? -1), new DiagField("caretRead", after.Selection is TextSpan moved ? moved.Start + "+" + moved.Length : "-"));
                if (confirmed is LiveStep.Stopped failed) {
                    Recorder.Event("typing.stop", [new DiagField("reason", failed.Reason.ToString()), new DiagField("stage", stage), new DiagField("writeAccepted", accepted), .. ownership.CompareWritten(after), .. StopLine(failed.Reason, after, ownership.CompareWritten(after))]);
                    return failed.Reason;
                }
                return null;
            default: return null;
        }
    }
}

/// Holds at most one take's live typing. A call for any other take is
/// ignored, and finalize or cancel ends the take, so a late or stale call can
/// never write.
public sealed class LiveInlineSlot
{
    LiveInlineSession? current;

    public bool Active => current != null;
    /// pFlow's words may be in the destination for the current take.
    public bool Typed(string session) => current is { } live && live.Id == session && live.Touched;

    /// Returns null when typing starts, or the reason the take uses Preview.
    public LiveStop? Begin(string id, ILiveTextField? field) => Begin(id, field, out _);

    /// As above; `detail` names the check that refused ("ok" when typing starts, "no field" without one).
    public LiveStop? Begin(string id, ILiveTextField? field, out string detail)
    {
        current?.EndTakeTracking(); current = null; detail = "no field";
        if (field == null) return LiveStop.Unsupported;
        current = LiveInlineSession.Begin(id, field, out var refused, out detail);
        return refused;
    }

    /// W10: the current take's typing waits because a key is held.
    public bool HeldBack(string session) => current is { } live && live.Id == session && live.HeldBack;
    /// Fix round 1: the same, asked of the field now (between updates): false once the key is up.
    public bool RecheckHeld(string session) => current is { } live && live.Id == session && live.RecheckHeld();

    public LiveStop? Reconcile(string session, string transcript) =>
        current is { } live && live.Id == session ? live.Update(transcript) : null;

    public LiveStop? ReconcileCommitted(string session, string transcript, string committed) =>
        current is { } live && live.Id == session ? live.UpdateCommitted(transcript, committed) : null;

    public (LiveFinal Result, LiveStop? Stop) Finalize(string session, string text)
    {
        if (current is not { } live || live.Id != session) return (LiveFinal.NotTyped, null);
        current = null; finished = live;
        return live.Finalize(text);
    }
    LiveInlineSession? finished;
    /// Ends the selection a Replace made, when the finished text did not go over it.
    public bool Collapse(string session) => finished is not { } live || live.Id != session || live.Collapse();
    /// pFlow's own words a Replace selected for this take, or null.
    public OwnedWords? Selection(string session) => finished is { } live && live.Id == session ? live.Selection : null;

    public (LiveCancel Result, LiveStop? Stop) Cancel(string session)
    {
        if (current is not { } live || live.Id != session) return (LiveCancel.NothingTyped, null);
        current = null;
        return live.Cancel();
    }

    /// Ends the take without writing anything more; typed words stay where they are.
    public void Abandon() { current?.EndTakeTracking(); current = null; }
}

/// The plain words shown for live typing. Short enough for one line of the preview.
public static class LiveInlineText
{
    public static string LineBreaks(string text, string lineBreak) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", lineBreak);

    /// Shown in the preview while pFlow types into the app, named the way the
    /// app names itself (its file description, then its product name), else by
    /// its program file name. Never the window title, which can name a document.
    public static string TypingNote(string? description, string? product, string program)
    {
        static string? Clean(string? name)
        {
            if (name == null) return null;
            string text = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
            return text.Length == 0 ? null : text.Length <= 60 ? text : text[..60].TrimEnd() + "…";
        }
        return "Typing in " + (Clean(description) ?? Clean(product) ?? Clean(program) ?? "this app");
    }

    /// Shown in the preview when typing could not start, so the take is Preview only.
    public static string PreviewNote(LiveStop stop) => stop switch {
        LiveStop.Permission => "Can't type in an admin app",
        LiveStop.Secure => "Password field",
        _ => "Can't type here live. Words go in when you stop"
    };

    /// Shown in the preview when typing stops partway through a take.
    public static string StoppedNote(LiveStop stop) => stop switch {
        LiveStop.Permission => "Stopped: no permission",
        LiveStop.App => "Stopped: app changed",
        LiveStop.Focus => "Stopped: field changed",
        LiveStop.Secure => "Stopped: password field",
        LiveStop.Text => "Stopped: text changed",
        LiveStop.Caret => "Stopped: cursor moved",
        LiveStop.Revised => "Stopped: words changed",
        _ => "Stopped: couldn't check"
    };

    /// The finished text could not be put in safely; it is in History.
    public static string Kept(LiveStop stop) => "Live typing stopped because " + stop switch {
        LiveStop.Permission => "pFlow can't type in that app",
        LiveStop.App => "you switched apps",
        LiveStop.Focus => "you switched fields",
        LiveStop.Secure => "a password field took over",
        LiveStop.Text => "the text changed",
        LiveStop.Caret => "the cursor moved",
        LiveStop.Revised => "the words changed after pFlow typed them",
        _ => "pFlow couldn't check what it typed"
    } + ". The finished text is in History.";

    /// The finished text could not replace pFlow's live words safely: they stay, and the card offers the finished text.
    public const string LiveLeft = "Your live words are still in the field; the finished text could not replace them safely. Copy it from the card.";
    public const string Left = "Canceled. The words pFlow already typed are still in your app, because the field changed.";
    public const string KeptTyped = "Kept in History. Recognition stopped before it finished; the words already typed stay in your app.";
    /// W10: the preview's note while a held key keeps the words out of the app (the Mac's "held back" note).
    public const string HeldBackNote = "Words show here while a key is held";
}
