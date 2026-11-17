namespace PFlow.Core;

/// One look at a text field through UI Automation, as three separate answers: the field's whole text, how
/// much text stands before the selection, and how much is selected. In a web page the three do not always
/// agree: Chromium can change a text range that was asked an attribute, and the field's text read from it
/// afterwards is cut short (measured 2026-10-29 in VS Code: one letter of 99; the owner's Gmail, 2026-11-17:
/// 10 characters of 314, with pFlow's own 205 characters selected from 2).
///
/// 0.1.31 cut such a selection to fit the short text (2+205 became 2+8). The check that the selection is
/// still pFlow's own words then said "the selection moved" and the finished text was refused.
///
/// The rule: a selection that does not fit inside the text it came with was not read; nothing is cut to
/// fit. The field is read once more from ranges nothing was asked of (`again`), and that read is used when
/// it fits. When it does not either, the first read is kept cut, as before, and marked `Cut`: an ordinary
/// insert goes on as it did, but nothing goes over pFlow's own words on a cut read.
public readonly record struct FieldRead(string Text, int Before, int Selected)
{
    /// The selection lies inside the text that was read.
    public bool Fits => Before >= 0 && Selected >= 0 && Before <= Text.Length && Selected <= Text.Length - Before;
    /// Where the selection starts and how long it is, inside the text (cut to it when it does not fit).
    public int Start => Math.Clamp(Before, 0, Text.Length);
    public int Length => Math.Clamp(Selected, 0, Text.Length - Start);

    /// The read to go by. `Again`: the first read did not fit and the second one is used. `Cut`: neither
    /// fitted and the selection is cut to the first read's text. `again` is asked only when needed; a
    /// second read that fails (null) counts as one that does not fit.
    public static (FieldRead Read, bool Again, bool Cut) Settle(FieldRead first, Func<FieldRead?> again)
    {
        if (first.Fits) return (first, false, false);
        return again() is { Fits: true } second ? (second, true, false) : (first, false, true);
    }

    /// Why nothing may go over pFlow's own words on this read, or null (the log's reason; no text).
    public const string CutReason = "the field's text and its selection could not be read together";
}
