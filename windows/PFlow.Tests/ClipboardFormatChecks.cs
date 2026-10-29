using PFlow.Core;
using static PFlow.Core.ClipboardFormats;

// W029 IMG (S5a's open finding, since a6daedf): with a picture on the clipboard every paste ended in History and the
// Copy card. pFlow saved the CF_BITMAP Windows renders from the picture's DIB, and CopyImage refused it (error 6).
// ClipboardFormats.ToSave is the app's rule (ClipboardLease saves exactly those formats); these checks run it on the
// format lists Windows gives, and against Microsoft's table of the formats Windows makes from others.
internal static class ClipboardFormatChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }
    static bool Saves(uint[] listed, params uint[] expected) => ToSave(listed).SequenceEqual(expected);
    /// Registered formats get their ids per session, from 0xC000 up; CF_HDROP, CF_LOCALE and a private format are fixed.
    const uint Html = 0xC0F1, Png = 0xC0F2, Rtf = 0xC0F3, Files = 15, Locale = 16, PrivateFormat = 0x0200, OwnerDisplay = 0x0080;
    /// Microsoft's "Synthesized Clipboard Formats" table: (a format on the clipboard, a format Windows makes from it).
    static readonly (uint From, uint Made)[] Table = [
        (Bitmap, Dib), (Bitmap, DibV5), (Dib, Bitmap), (Dib, Palette), (Dib, DibV5), (DibV5, Bitmap), (DibV5, Dib), (DibV5, Palette),
        (EnhancedMetafile, MetafilePicture), (MetafilePicture, EnhancedMetafile),
        (OemText, Text), (OemText, UnicodeText), (Text, OemText), (Text, UnicodeText), (UnicodeText, OemText), (UnicodeText, Text)];
    /// What each kind's copy needs one of: a picture, text, a drawing.
    static readonly uint[][] Kinds = [[Bitmap, Dib, DibV5], [Text, OemText, UnicodeText], [MetafilePicture, EnhancedMetafile]];

    public static int Run()
    {
        passed = 0;
        Lists(); Mixes();
        Console.WriteLine($"{passed} clipboard format checks passed.");
        return passed;
    }

    /// The lists Windows gives for the copies people make.
    static void Lists()
    {
        Check("the S5a clipboard (a DIB, with the CF_BITMAP and CF_DIBV5 Windows makes from it) saves both DIBs, not the bitmap", Saves([Dib, Bitmap, DibV5], Dib, DibV5));
        Check("a screenshot tool's CF_DIBV5 is saved with the CF_DIB Windows makes from it, without the bitmap", Saves([DibV5, Bitmap, Dib], DibV5, Dib));
        Check("a copied bitmap keeps the DIBs Windows renders from it as the clipboard closes", Saves([Bitmap, Dib, DibV5], Dib, DibV5));
        Check("a palette beside a DIB is kept: Windows listed none for an 8-bit DIB, so an app's own may not come back", Saves([Dib, Bitmap, Palette, DibV5], Dib, Palette, DibV5));
        Check("a browser's image copy keeps its HTML, PNG and both DIBs", Saves([Html, Bitmap, Png, Dib, DibV5], Html, Png, Dib, DibV5));
        Check("text keeps its Unicode text and locale, not the ANSI and OEM text Windows makes", Saves([UnicodeText, Locale, Text, OemText], UnicodeText, Locale));
        Check("an old app's ANSI text keeps its locale and the Unicode text Windows makes from it", Saves([Text, Locale, UnicodeText, OemText], Locale, UnicodeText));
        Check("an Office drawing keeps its RTF, HTML, text and enhanced metafile, not the old metafile", Saves([Rtf, Html, UnicodeText, EnhancedMetafile, Locale, Text, OemText, MetafilePicture], Rtf, Html, UnicodeText, EnhancedMetafile, Locale));
        // A format Windows does not make from another listed one is saved (or ClipboardLease refuses the paste), never dropped.
        Check("a bitmap with no DIB listed is kept", Saves([Bitmap], Bitmap));
        Check("a palette with no DIB and an old metafile with no enhanced one are kept", Saves([Palette, MetafilePicture], Palette, MetafilePicture));
        Check("ANSI and OEM text with no Unicode text are kept", Saves([Text, OemText], Text, OemText));
        Check("files, registered, private and owner-display formats are kept in order", Saves([Files, Html, PrivateFormat, OwnerDisplay, Png], Files, Html, PrivateFormat, OwnerDisplay, Png));
        Check("an empty clipboard saves nothing", ToSave([]).Count == 0);
    }

    /// Every mix of the table's formats, listed in either order and among other formats: the saved ones keep the
    /// clipboard's order, each kind of copy keeps at least one of its formats, and only a format Windows makes from a
    /// saved one is left out.
    static void Mixes()
    {
        uint[] all = [.. Table.SelectMany(x => new[] { x.From, x.Made }).Distinct().OrderBy(x => x)];
        int mixes = 0, orderKept = 0, onlyMade = 0, kindKept = 0;
        for (int mask = 1; mask < 1 << all.Length; mask++) {
            uint[] mix = [.. all.Where((_, i) => (mask & 1 << i) != 0)];
            foreach (uint[] listed in new uint[][] { mix, [.. Enumerable.Reverse(mix)], [Html, .. mix, Files] }) {
                var saved = ToSave(listed); mixes++;
                if (saved.SequenceEqual(listed.Where(saved.Contains))) orderKept++;
                if (listed.Except(saved).All(left => saved.Any(source => Table.Contains((source, left))))) onlyMade++;
                if (Kinds.All(kind => !kind.Any(format => listed.Contains(format)) || kind.Any(saved.Contains))) kindKept++;
            }
        }
        Check($"every mix keeps the clipboard's order ({orderKept} of {mixes})", orderKept == mixes);
        Check($"every mix keeps at least one picture, text and drawing format it had ({kindKept} of {mixes})", kindKept == mixes);
        Check($"every mix leaves out only formats Windows makes from a saved one ({onlyMade} of {mixes})", onlyMade == mixes);
    }
}
