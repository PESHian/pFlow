using System.Globalization;
using System.Text;

namespace PFlow.Core;

/// What pFlow does with words while the person is still speaking. The labels
/// and saved values match the Mac app (`LiveTextMode.swift`).
public static class LiveTextModes
{
    public const string Off = "off", TypeInApp = "type";
    /// "Preview in pFlow" was a third choice until 2026-10-22; Type mode shows
    /// the same card whenever it cannot type, so a saved preview loads as Type.
    const string RetiredPreview = "preview";
    /// A choice shows its label wherever it is displayed as text.
    public sealed record Choice(string Id, string Title) { public override string ToString() => Title; }
    public static readonly IReadOnlyList<Choice> All = [new(Off, "Off"), new(TypeInApp, "Type in the current app")];

    /// Missing or unknown saved values are Off, so existing installs keep
    /// today's behavior until the person picks something else.
    public static string Resolve(string? value) => value is TypeInApp or RetiredPreview ? TypeInApp : Off;

    /// Typing into the app also shows the card, which says when typing
    /// stopped or the app does not allow it.
    public static bool ShowsPreview(string? value) => Resolve(value) != Off;

    /// W10: how long the app path may wait (a field still getting ready, a key held) before the words
    /// show in pFlow's preview instead.
    public const int WaitMs = 1000;

    /// W10, the one rule for where a take's live words show while the person speaks (as on the Mac,
    /// where the coordinator shows the card whenever typing is not going on). Off shows nothing live.
    /// Type in the current app: while pFlow writes into the app the words are there, and only the small
    /// recording control shows; whenever the app path is not writing (never started, waiting longer
    /// than WaitMs, or stopped) the words show in the preview card, with its note. When live recognition
    /// itself stops (too slow, the worker failed), the card shows the plain line that says so.
    public static bool ShowsCard(string? value, LiveTypingState typing, long waitedMs, bool liveStopped) =>
        Resolve(value) != Off && (liveStopped || typing switch {
            LiveTypingState.Writing => false,
            LiveTypingState.Waiting => waitedMs >= WaitMs,
            _ => true
        });

    public static string Note(string? value) => Resolve(value) switch {
        TypeInApp => "Types your words into the app as you talk, a little behind, and puts in the finished text when you stop. If you move the cursor, type, or switch apps, typing stops and the finished text is saved in History. If the words cannot go in, a card with Copy shows them when you stop. Template styles such as bold arrive as plain text.",
        _ => "Words appear in your app after you stop talking."
    };
}

/// How a take's live typing stands while words come (W10, LiveTextModes.ShowsCard): writing into the
/// app; waiting (the field may still get ready, or a held key holds the words back); never started; or
/// stopped partway.
public enum LiveTypingState { Writing, Waiting, NotStarted, Stopped }

/// W10: one take's live words as the app tracks them, to decide where they show (the one rule:
/// LiveTextModes.ShowsCard) and what the card's note says. The app tells it what happens (typing refused,
/// the looks for the field over, a key held, typing or recognition stopped) and asks it on every change;
/// whether pFlow is typing now is the app's own (its typing slot), passed in. Times are milliseconds.
public sealed class LiveWordsPlace
{
    long started;
    long? heldSince;
    /// The field may still get ready: W4b looks, or Chromium placeholder looks, are still to come.
    public bool Looking { get; private set; }
    public LiveStop? Stopped { get; private set; }
    public string? LiveStopNote { get; private set; }
    public string? StartNote { get; private set; }

    public void Begin(long now) { started = now; heldSince = null; KeyUp = Looking = false; Stopped = null; LiveStopNote = StartNote = null; }
    /// Typing did not start; `looking` when the field gets more looks before the card takes over.
    public void Refused(LiveStop stop, bool looking) { StartNote = LiveInlineText.PreviewNote(stop); Looking = looking; }
    public void LooksOver() => Looking = false;
    /// A key holds the words back (or no longer does), as a transcript update found. True when that changed.
    public bool Held(bool held, long now)
    {
        KeyUp = false;
        if (held == (heldSince != null)) return false;
        heldSince = held ? now : null; return true;
    }
    /// Fix round 1: the held key was let go between updates (in silence no update comes). The words stay in the card
    /// until the next update types them, but the note no longer says a key is held.
    public bool KeyUp { get; private set; }
    public void Released() { if (heldSince != null) KeyUp = true; }
    /// A key holds the words back right now, as far as pFlow knows: worth re-checking on a short timer.
    public bool HeldDown => heldSince != null && !KeyUp;
    public void TypingStopped(LiveStop stop) { Stopped = stop; heldSince = null; KeyUp = false; }
    public void RecognitionStopped(string note) => LiveStopNote = note;

    /// Once the take stops recording nothing waits any more: the finished words go in now.
    public LiveTypingState State(bool recording, bool typing) =>
        Stopped != null ? LiveTypingState.Stopped
        : typing ? heldSince != null && recording ? LiveTypingState.Waiting : LiveTypingState.Writing
        : Looking && recording ? LiveTypingState.Waiting : LiveTypingState.NotStarted;
    public long Waited(long now) => now - (heldSince ?? started);
    public bool Shows(string? mode, bool recording, bool typing, long now) => LiveTextModes.ShowsCard(mode, State(recording, typing), Waited(now), LiveStopNote != null);

    /// The card's note while the person speaks; null for the app's own "Typing in …" note (the key was let go and
    /// the next words go into the app).
    public string? Note(bool recording, bool typing) => LiveStopNote ?? (Stopped is LiveStop stop ? LiveInlineText.StoppedNote(stop)
        : State(recording, typing) == LiveTypingState.Waiting && typing ? KeyUp ? null : LiveInlineText.HeldBackNote
        : StartNote ?? LiveInlineText.PreviewNote(LiveStop.Unsupported));

    /// Why the words show in the card, for the log (no words).
    public string Why(bool recording, bool typing) => LiveStopNote != null ? "live words stopped" : State(recording, typing) switch {
        LiveTypingState.Stopped => "typing stopped (" + Stopped + ")",
        LiveTypingState.Waiting => typing ? "a key is held" : "the field is not ready",
        _ => "typing did not start"
    };
}

/// W4b: one more try before the preview. When the field cannot take live words at the start for a
/// reason that can pass (the field went away, a COM error, the caret or the text could not be read,
/// focus still settling), pFlow looks again about 0.3 s and 0.8 s into the take, in the same window and
/// focused control (never another window), and starts live typing if it works then. Every other
/// refusal (a password field, an admin app, a kind of field pFlow cannot type into) goes to the preview
/// at once; the preview stays the last resort.
public static class LiveStartRetry
{
    public static readonly int[] LooksMs = [300, 800];
    /// The reasons that can pass, as the field checks word them.
    public const string WentAway = "field went away", CaretUnreadable = "caret unreadable", Settling = "focus still settling", TextUnreadable = "field text unreadable";
    static readonly string[] Passing = [WentAway, CaretUnreadable, Settling, TextUnreadable];
    /// Whether a refusal (one check's reason, or several joined) names a reason that can pass.
    public static bool CanPass(string? why) => why != null && Passing.Any(reason => why.Contains(reason, StringComparison.Ordinal));
    /// Fix round 1: the looks are held to the very element focused at key down (its UI Automation runtime id; in
    /// Chromium every field shares one window, so the window and control alone cannot tell two fields apart). No
    /// element id at key down: no looks, the preview at once.
    public static bool Looks(string? why, int[]? atKeyDown) => CanPass(why) && atKeyDown is { Length: > 0 };
    /// The same element as at key down: equal, non-empty runtime ids.
    public static bool SameElement(int[]? atKeyDown, int[]? now) => atKeyDown is { Length: > 0 } && now != null && now.AsSpan().SequenceEqual(atKeyDown);
    /// A look may start typing only at the same spot (InsertionTarget.SameSpot: same window, process and element,
    /// same text and caret when they were read) and only if the person has not clicked or typed since key down.
    public static bool Adopts(bool sameSpot, bool personActed) => sameSpot && !personActed;
}

/// One step of a take's transcript. `Text` is the whole transcript so far,
/// never an appended chunk. Same shape as the Mac app and the shared fixtures
/// in `fixtures/live-text/transcript-updates`.
public sealed record TranscriptUpdate(string Session, long Sequence, string Text, bool IsFinal)
{ public string Committed { get; init; } = ""; }

/// Decides which transcript updates count: drops updates from another take,
/// out of order or repeated updates, and anything after finish or cancel.
public sealed class LiveTranscriptReconciler
{
    public enum Phases { Idle, Open, Final, Cancelled }
    public string? Session { get; private set; }
    public Phases Phase { get; private set; } = Phases.Idle;
    public string Text { get; private set; } = "";
    long? lastSequence;
    /// The newest accepted update. A repeat of the same words still moves it,
    /// which is how the last words settle for live typing.
    public long? LastSequence => lastSequence;

    public void Begin(string session) { Session = session; Phase = Phases.Open; Text = ""; lastSequence = null; }

    /// Applies `update` if it belongs. Returns true when the visible text changed.
    public bool Apply(TranscriptUpdate update)
    {
        if (Phase != Phases.Open || update.Session != Session) return false;
        if (lastSequence is long last && update.Sequence <= last) return false;
        lastSequence = update.Sequence;
        if (update.IsFinal) Phase = Phases.Final;
        if (update.Text == Text) return false;
        Text = update.Text;
        return true;
    }

    public void Cancel() { if (Phase == Phases.Idle) return; Phase = Phases.Cancelled; Text = ""; }
}

public static class LivePreviewText
{
    /// The end of a long transcript, cut at a word so the preview never opens
    /// on half a word. History always keeps the full text; this is display only.
    public static string Tail(string text, int limit = 240)
    {
        string trimmed = text.Trim();
        var starts = StringInfo.ParseCombiningCharacters(trimmed);
        if (starts.Length <= limit) return trimmed;
        int start = starts[starts.Length - limit];
        string tail = trimmed[start..];
        if (!char.IsWhiteSpace(trimmed[start - 1])) {
            int space = tail.ToList().FindIndex(char.IsWhiteSpace);
            if (space >= 0) {
                string rest = tail[space..].Trim();
                if (rest.Length > 0) tail = rest;
            }
        }
        return "…" + tail.Trim();
    }
}

/// Where the live preview goes: centered above the recording control on the
/// display that holds most of the control (the nearest display when the control
/// is on none), below it when there is no room above, and always inside that
/// display's work area. Areas and the control are physical pixels; `width`,
/// `height` and `gap` are scaled by the chosen display's Scale (W10: a card sized
/// on one display grows on a display with a larger scale, so it is measured
/// there, or it could hang past the edge), so callers with Scale 1 pass pixels.
public static class LivePreviewPlacement
{
    public static (double X, double Y) Place(IReadOnlyList<WorkArea> areas, WorkArea control, double width, double height, double gap)
    {
        var area = Display(areas, control);
        double scale = Scale(area);
        width *= scale; height *= scale; gap *= scale;
        double x = Math.Clamp(control.X + (control.Width - width) / 2, area.X, Math.Max(area.X, area.X + area.Width - width));
        double y = control.Y - gap - height;
        if (y < area.Y) y = control.Y + control.Height + gap;
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Y + area.Height - height));
        return (x, y);
    }

    /// The display that holds most of the control; when it is on none (a display was unplugged, a saved
    /// position is off every screen), the display nearest to it, so the card always lands on a screen.
    public static WorkArea Display(IReadOnlyList<WorkArea> areas, WorkArea control)
    {
        if (areas.Count == 0) throw new ArgumentException("A display work area is required.");
        var area = areas[0]; double best = 0;
        foreach (var candidate in areas) {
            double overlap = Math.Max(0, Math.Min(control.X + control.Width, candidate.X + candidate.Width) - Math.Max(control.X, candidate.X))
                * Math.Max(0, Math.Min(control.Y + control.Height, candidate.Y + candidate.Height) - Math.Max(control.Y, candidate.Y));
            if (overlap > best) { best = overlap; area = candidate; }
        }
        if (best > 0) return area;
        double cx = control.X + control.Width / 2, cy = control.Y + control.Height / 2, nearest = double.MaxValue;
        foreach (var candidate in areas) {
            double dx = Math.Max(0, Math.Max(candidate.X - cx, cx - (candidate.X + candidate.Width))), dy = Math.Max(0, Math.Max(candidate.Y - cy, cy - (candidate.Y + candidate.Height)));
            if (dx * dx + dy * dy < nearest) { nearest = dx * dx + dy * dy; area = candidate; }
        }
        return area;
    }

    /// The widest the card may be on `area`, in its own units (the area's width over its scale, less a gap each side).
    public static double Room(WorkArea area, double gap) => area.Width / Scale(area) - 2 * gap;

    static double Scale(WorkArea area) => area.Scale > 0 ? area.Scale : 1;
}

/// One Whisper segment from a live window. Times are milliseconds from the
/// start of that window, as Whisper reports them.
public sealed record WhisperWindowSegment(int FromMs, int ToMs, string Text, double NoSpeechProbability);

/// One recognized window of a take, in milliseconds from the start of the
/// take counted in audio samples, never wall-clock time.
public sealed record WhisperWindow(int StartMs, int EndMs, IReadOnlyList<WhisperWindowSegment> Segments);

/// Turns overlapping Whisper windows into one live transcript. Pure logic, a
/// port of the Mac `WhisperLiveMerger`; `fixtures/live-text/whisper-windows/README.md`
/// is the specification both follow. Display only: the finished text of a take
/// always comes from the whole-recording pass.
public sealed class WhisperLiveMerger
{
    public const double NoSpeechLimit = 0.6;
    public const int SettleMs = 1_000;
    public const int OverlapUnits = 8;

    sealed record Piece(int FromMs, int ToMs, string Text);

    /// Words no later window revises.
    public string Committed { get; private set; } = "";
    /// Audio before this point is covered by `Committed`; the next window starts here.
    public int CommittedEndMs { get; private set; }
    List<Piece> tentative = [];
    int lastEndMs;

    public string Text => tentative.Aggregate(Committed, (text, piece) => LiveTextUnits.Join(text, piece.Text));

    /// Applies one window. Returns true when the visible text changed.
    public bool Apply(WhisperWindow window)
    {
        if (window.EndMs <= lastEndMs || window.EndMs <= CommittedEndMs || window.StartMs >= window.EndMs) return false;
        string before = Text;
        lastEndMs = window.EndMs;
        var pieces = new List<Piece>();
        foreach (var segment in window.Segments.Where(IsSpeech)) {
            int from = window.StartMs + Math.Max(0, segment.FromMs);
            int to = Math.Min(window.EndMs, window.StartMs + Math.Max(segment.FromMs, segment.ToMs));
            string text = segment.Text.Trim();
            if (text.Length > 0) pieces.Add(new Piece(Math.Min(from, to), to, text));
        }
        // No later window will hear the audio before this one starts, so the
        // words already shown for it are kept as they are.
        if (window.StartMs > CommittedEndMs) {
            foreach (var piece in tentative) Committed = LiveTextUnits.Join(Committed, Prefix(piece, window.StartMs));
            CommittedEndMs = window.StartMs;
        }
        tentative = [];
        pieces.RemoveAll(piece => piece.ToMs <= CommittedEndMs);
        pieces = DropRepeat(Committed, pieces);
        int index = 0;
        while (index < pieces.Count - 1 && pieces[index].ToMs <= window.EndMs - SettleMs) {
            Committed = LiveTextUnits.Join(Committed, pieces[index].Text);
            CommittedEndMs = Math.Max(CommittedEndMs, pieces[index].ToMs);
            index++;
        }
        tentative = pieces.Skip(index).ToList();
        return Text != before;
    }

    /// Silence and sound labels are not words.
    public static bool IsSpeech(WhisperWindowSegment segment)
    {
        if (!(segment.NoSpeechProbability < NoSpeechLimit)) return false;
        string text = segment.Text.Trim();
        if ((text.StartsWith('[') && text.EndsWith(']')) || (text.StartsWith('(') && text.EndsWith(')'))) return false;
        return text.EnumerateRunes().Any(LiveTextUnits.IsLetterOrNumber);
    }

    static string Prefix(Piece piece, int ms)
    {
        var scalars = piece.Text.EnumerateRunes().ToArray();
        long total = scalars.Length;
        if (total == 0) return "";
        long span = piece.ToMs - piece.FromMs;
        int end = 0;
        foreach (var unit in LiveTextUnits.Units(piece.Text)) {
            if (!(2L * piece.FromMs * total + span * (unit.Start + unit.End) < 2L * ms * total)) break;
            end = unit.End;
        }
        return LiveTextUnits.Slice(scalars, 0, end);
    }

    static List<Piece> DropRepeat(string kept, List<Piece> pieces)
    {
        var keptKeys = LiveTextUnits.Units(kept).Select(unit => unit.Key).Where(key => key.Length > 0).TakeLast(OverlapUnits).ToList();
        var leading = new List<(int Piece, LiveTextUnits.Unit Unit)>();
        for (int index = 0; index < pieces.Count && leading.Count < OverlapUnits; index++)
            foreach (var unit in LiveTextUnits.Units(pieces[index].Text))
                if (unit.Key.Length > 0 && leading.Count < OverlapUnits) leading.Add((index, unit));
        var newKeys = leading.Select(item => item.Unit.Key).ToList();
        int count = 0;
        for (int k = Math.Min(keptKeys.Count, newKeys.Count); k >= 1; k--)
            if (keptKeys.Skip(keptKeys.Count - k).SequenceEqual(newKeys.Take(k))) { count = k; break; }
        if (count == 0) return pieces;
        var cut = leading[count - 1];
        var piece = pieces[cut.Piece];
        var scalars = piece.Text.EnumerateRunes().ToArray();
        // Punctuation left at the cut belongs to the dropped word.
        var rest = LiveTextUnits.Units(piece.Text).FirstOrDefault(unit => unit.Start >= cut.Unit.End && unit.Key.Length > 0);
        string remaining = rest == null ? "" : LiveTextUnits.Slice(scalars, rest.Start, scalars.Length);
        var result = pieces.Skip(cut.Piece + 1).ToList();
        if (remaining.Length > 0) result.Insert(0, piece with { Text = remaining });
        return result;
    }
}

/// Word units used to compare live windows, in Unicode scalar positions so
/// Swift and C# agree. Each Chinese or Japanese character is its own unit.
public static class LiveTextUnits
{
    public sealed record Unit(int Start, int End, string Key);

    public static List<Unit> Units(string text)
    {
        var scalars = text.EnumerateRunes().ToArray();
        var result = new List<Unit>();
        int? start = null;
        void Close(int end) { if (start is int begin) result.Add(new Unit(begin, end, Key(scalars, begin, end))); start = null; }
        for (int index = 0; index < scalars.Length; index++) {
            var scalar = scalars[index];
            if (Rune.IsWhiteSpace(scalar)) Close(index);
            else if (IsIdeographic(scalar)) { Close(index); result.Add(new Unit(index, index + 1, Key(scalars, index, index + 1))); }
            else start ??= index;
        }
        Close(scalars.Length);
        return result;
    }

    /// Joins two pieces with one space, or none where the language or
    /// punctuation does not take one.
    public static string Join(string left, string right)
    {
        string a = left.Trim(), b = right.Trim();
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        var last = a.EnumerateRunes().Last();
        var first = Rune.GetRuneAt(b, 0);
        if (IsIdeographic(last) || IsIdeographic(first) || NoSpaceBefore.Contains(first.Value)) return a + b;
        return a + " " + b;
    }

    public static string Slice(Rune[] scalars, int from, int to)
    {
        var builder = new StringBuilder();
        for (int index = from; index < Math.Max(from, to); index++) builder.Append(scalars[index].ToString());
        return builder.ToString().Trim();
    }

    static readonly HashSet<int> NoSpaceBefore = ",.!?;:)]}%…、。，！？：；」』）".EnumerateRunes().Select(rune => rune.Value).ToHashSet();

    public static bool IsIdeographic(Rune scalar) => scalar.Value is (>= 0x3040 and <= 0x30FF) or (>= 0x3400 and <= 0x4DBF)
        or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x2FA1F);

    static string Key(Rune[] scalars, int from, int to)
    {
        var builder = new StringBuilder();
        for (int index = from; index < to; index++) if (!IsPunctuation(scalars[index])) builder.Append(scalars[index].ToString());
        return builder.ToString().ToLowerInvariant();
    }

    public static bool IsLetterOrNumber(Rune scalar) => Rune.GetUnicodeCategory(scalar) is UnicodeCategory.UppercaseLetter
        or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
        or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;

    static bool IsPunctuation(Rune scalar) => Rune.GetUnicodeCategory(scalar) is UnicodeCategory.ConnectorPunctuation
        or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
        or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
}
