using PFlow.Core;

/// W031: the owner's Gmail take of 2026-11-17 ended "replace refused: the selection moved". pFlow had selected its
/// own 205 characters from 2 in a field of 314; the delivery's look read the field as 10 characters and cut the
/// selection to 2+8 (log: "field 10 chars, selection at 2+8"). The one rule for such a look is FieldRead.Settle.
internal static class FieldReadChecks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }

    public static void Run()
    {
        // The field as it stood: one character, pFlow's space and 205 characters of words, then 107 more.
        string words = string.Concat(Enumerable.Repeat("harbor lights glow softly ", 8))[..205];
        string field = "." + " " + words + "\n" + new string('s', 106);
        var own = new OwnedWords(2, words);
        var shortRead = new FieldRead(field[..10], 2, 205);
        var wholeRead = new FieldRead(field, 2, 205);
        Check("the owner's field: 314 characters, pFlow's 205 from 2", field.Length == 314 && field.Substring(2, 205) == words);

        Check("a selection of 205 from 2 does not fit in 10 characters", !shortRead.Fits && wholeRead.Fits);
        int asked = 0;
        var (read, again, cut) = FieldRead.Settle(shortRead, () => { asked++; return wholeRead; });
        Check("a read that does not fit is read once more, and that read is used", asked == 1 && again && !cut && read == wholeRead);
        Check("the selection is then pFlow's own words, never cut to 2+8", read.Start == 2 && read.Length == 205 && own.Mismatch(read.Text, read.Start, read.Length) == null);

        // What 0.1.31 did with the same read, and what a look that stays short gives now.
        (read, again, cut) = FieldRead.Settle(shortRead, () => new FieldRead(field[..10], 2, 205));
        Check("a second read that does not fit either leaves the first, marked cut", cut && !again && read == shortRead && read.Start == 2 && read.Length == 8);
        Check("on the cut read the old check says the selection moved, which it had not", own.Mismatch(read.Text, read.Start, read.Length) == "the selection moved");
        (read, again, cut) = FieldRead.Settle(shortRead, () => null);
        Check("a second read that fails counts as one that does not fit", cut && !again && read == shortRead);

        // A read that fits is left exactly as it is (VS Code's editor reads one letter with a caret at 0; kept on purpose).
        asked = 0;
        (read, again, cut) = FieldRead.Settle(new FieldRead("T", 0, 0), () => { asked++; return new FieldRead("", 0, 0); });
        Check("a read that fits is never read again", asked == 0 && !again && !cut && read == new FieldRead("T", 0, 0));
        (read, again, cut) = FieldRead.Settle(new FieldRead(field[..10], 1, 0), () => { asked++; return wholeRead; });
        Check("a caret inside a short read fits and is kept", asked == 0 && read.Text.Length == 10 && read.Start == 1 && read.Length == 0);

        // A caret past the end of the text read is a read that does not fit too (take 2 began at 207).
        (read, again, cut) = FieldRead.Settle(new FieldRead(field[..10], 207, 0), () => new FieldRead(field, 207, 0));
        Check("a caret past the end of a short read is read again", again && read.Start == 207 && read.Length == 0 && read.Text.Length == 314);
        Check("the edges fit: a selection that ends with the text, an empty field", new FieldRead("abc", 1, 2).Fits && new FieldRead("", 0, 0).Fits
            && !new FieldRead("abc", 1, 3).Fits && !new FieldRead("abc", 4, 0).Fits && !new FieldRead("abc", -1, 0).Fits && !new FieldRead("abc", 0, -1).Fits);
        var beyond = new FieldRead("abc", 5, 9);
        Check("a cut selection always lies inside its text", beyond.Start == 3 && beyond.Length == 0 && new FieldRead("abc", 1, 9).Length == 2);
    }
}
