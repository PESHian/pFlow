"""W031: run the actual field read of InsertionTarget.Capture against a fake UI Automation. No Windows runtime claim.

The text-pattern block of Capture, DocumentText and ShowsLabelOnly are cut out of PFlow.App/InsertionTarget.cs of
the tree given (--tree, default this checkout) and compiled against that tree's Core. The fake field cuts a text
range short once the range was asked an attribute, as Chromium does (measured 2026-10-29 in VS Code; the owner's
Gmail log of 2026-11-17: "field 10 chars, selection at 2+8" for 205 characters selected from 2 in 314).
On 148137a the Gmail lines FAIL; with the fix every line passes. Exit code 1 when any line fails.
"""
import argparse, re, subprocess
from pathlib import Path
p = argparse.ArgumentParser(); p.add_argument('--dotnet', required=True); p.add_argument('--out', required=True)
p.add_argument('--tree', default=str(Path(__file__).resolve().parents[1]), help='the windows folder of the tree to test')
a = p.parse_args()
r = Path(a.tree).resolve(); out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
s = (r / 'PFlow.App' / 'InsertionTarget.cs').read_text()

def method(signature):
    at = s.index(signature); start = s.index('{', at); depth = 1; end = start + 1
    while depth:
        if s[end] == '{': depth += 1
        if s[end] == '}': depth -= 1
        end += 1
    return s[at:end]

begin = s.index('var tp = (TextPattern)pattern; var selections = tp.GetSelection();')
last = re.compile(r'return new\(e, (?P<text>[^,]+), (?P<start>[^,]+), (?P<length>.+), true, null, hidden: hidden\)(?P<rest>[^;]*);').search(s, begin)
block = s[begin:last.end()]
fixed = 'FieldRead' in block
block = re.sub(r'return new\(e, "", 0, 0, false, ([^;]+)\);', r'return new Captured("", 0, 0, false) { Refusal = \1 };', block)
block = re.sub(r'return new\(e, (?P<text>[^,]+), (?P<start>[^,]+), (?P<length>.+), true, null, hidden: hidden\)(?P<rest>[^;]*);',
               r'return new Captured(\g<text>, \g<start>, \g<length>, hidden)\g<rest>;', block)
source = '''using PFlow.Core;
using System.Runtime.InteropServices;
enum TextPatternRangeEndpoint { Start, End }
/// What a field gives: its text, its selection, and how many characters a range still reads once it was asked an
/// attribute (-1: all of them). `CutAlways`: every range reads short, asked or not.
sealed class Page { public string Text = "", Name = "", Value = "x"; public int At, Selected, CutTo = -1; public bool CutAlways; public int Ranges; }
sealed class TextPatternRange(Page page, int from, int to) {
    int from = from, to = page.CutAlways && page.CutTo >= 0 ? Math.Min(to, from + page.CutTo) : to;
    public object GetAttributeValue(object attribute) { if (page.CutTo >= 0) to = Math.Min(to, from + page.CutTo); return false; }
    public string GetText(int most) => page.Text[from..to];
    public TextPatternRange Clone() => new(page, from, to);
    public void MoveEndpointByRange(TextPatternRangeEndpoint endpoint, TextPatternRange other, TextPatternRangeEndpoint otherEndpoint) {
        int at = otherEndpoint == TextPatternRangeEndpoint.Start ? other.from : other.to;
        if (endpoint == TextPatternRangeEndpoint.Start) { from = at; to = Math.Max(to, at); } else { to = at; from = Math.Min(from, at); }
    }
}
sealed class TextPattern(Page page) {
    public static readonly object Pattern = new(), IsReadOnlyAttribute = new();
    /// The selection as the page holds it: never cut (it was not asked an attribute).
    public TextPatternRange[] GetSelection() { var whole = new Page { Text = page.Text }; return [new(whole, page.At, page.At + page.Selected)]; }
    public TextPatternRange DocumentRange { get { page.Ranges++; return new(page, 0, page.Text.Length); } }
}
sealed class ValuePattern(Page page) { public static readonly object Pattern = new(); public (string Value, bool IsReadOnly) Current => (page.Value, false); }
sealed class AutomationElement(Page page) {
    public (string Name, int ProcessId) Current => (page.Name, 0);
    public bool TryGetCurrentPattern(object id, out object pattern) { pattern = ReferenceEquals(id, ValuePattern.Pattern) ? new ValuePattern(page) : new TextPattern(page); return true; }
}
sealed class ElementNotAvailableException : Exception { }
static class InsertionLog { public static readonly List<string> Lines = []; public static void Record(string line) => Lines.Add(line); }
sealed record Captured(string Text, int Start, int Length, bool Hidden) { public bool cut; public string? Refusal; }
static class Field {
    public static Captured Capture(Page page) { var e = new AutomationElement(page); e.TryGetCurrentPattern(TextPattern.Pattern, out var pattern); return Read(e, pattern); }
    static Captured Read(AutomationElement e, object pattern) {
        BLOCK
    }
    DOCUMENTTEXT
    SHOWSLABELONLY
}
static class Program {
    static int failed;
    static void Check(string name, bool ok) { if (!ok) failed++; Console.WriteLine((ok ? "PASS: " : "FAIL: ") + name); }
    static int Main() {
        const bool Fixed = FIXED;
        string words = string.Concat(Enumerable.Repeat("harbor lights glow softly ", 8))[..205];
        string gmail = "." + " " + words + "\\n" + new string('s', 106);
        var own = new OwnedWords(2, words);

        // The owner's take 1: pFlow's 205 characters selected from 2 in 314; an asked range reads 10.
        var page = new Page { Text = gmail, At = 2, Selected = 205, CutTo = 10 };
        var got = Field.Capture(page);
        Console.WriteLine("read: field " + got.Text.Length + " chars, selection at " + got.Start + "+" + got.Length);
        Check("Gmail, pFlow's words selected: the field is read whole (314 characters), not as 10", got.Text.Length == 314);
        Check("Gmail, pFlow's words selected: the selection is 2+205, not cut to 2+8", got.Start == 2 && got.Length == 205);
        Check("Gmail, pFlow's words selected: the selection is still pFlow's own words", own.Mismatch(got.Text, got.Start, got.Length) == null);
        Check("Gmail, pFlow's words selected: the read is not marked cut", !got.cut);
        if (Fixed) Check("the log says the field was read again, with lengths only", InsertionLog.Lines.Count == 1
            && InsertionLog.Lines[0] == "capture: the field read 10 chars with its selection at 2+205; read again: 314 chars, selection at 2+205");

        // The owner's take 2 began with a caret at 207 in the same field.
        got = Field.Capture(new Page { Text = gmail, At = 207, Selected = 0, CutTo = 10 });
        Check("Gmail, caret at 207: the caret is at 207 in 314 characters, not at 10 in 10", got.Text.Length == 314 && got.Start == 207 && got.Length == 0);

        // A page whose ranges read whole (the VM's fictional mail page: "field 335 chars, selection at 18+296").
        InsertionLog.Lines.Clear();
        string mail = new string('m', 18) + new string('w', 296) + " Fictional signature.";
        page = new Page { Text = mail, At = 18, Selected = 296 };
        got = Field.Capture(page);
        Check("a page that reads whole is read as before: 335 characters, 18+296", got.Text.Length == 335 && got.Start == 18 && got.Length == 296 && !got.cut);
        Check("and it is not read a second time: one document range, no log line", page.Ranges == 1 && InsertionLog.Lines.Count == 0);

        // VS Code's editor: its text is its label, its value empty, the caret at 0; an asked range reads one letter.
        // Kept exactly as it is (its spacing depends on it, 2026-10-29).
        string label = "The editor is not accessible at this time. To enable screen reader optimized mode, use Shift+Alt+F1";
        page = new Page { Text = label, Name = label, Value = "", At = 0, Selected = 0, CutTo = 1 };
        got = Field.Capture(page);
        Check("VS Code's editor is read as before: one letter, caret at 0, shown as label only", got.Text == "T" && got.Start == 0 && got.Length == 0 && got.Hidden && !got.cut && page.Ranges == 2);

        // A caret inside a short read fits, so it stays as it was (take 1 began with a caret at 1).
        got = Field.Capture(new Page { Text = gmail, At = 1, Selected = 0, CutTo = 10 });
        Check("Gmail, caret at 1: a read that fits is left as it is", got.Text.Length == 10 && got.Start == 1 && got.Length == 0 && !got.cut);

        if (Fixed) {
            // A field whose every range reads short: the selection is cut as before, and marked, so nothing goes over it.
            InsertionLog.Lines.Clear();
            got = Field.Capture(new Page { Text = gmail, At = 2, Selected = 205, CutTo = 10, CutAlways = true });
            Check("a field that reads short both times is marked cut, with the old cut selection", got.cut && got.Text.Length == 10 && got.Start == 2 && got.Length == 8);
            Check("and the log says so", InsertionLog.Lines.Count == 1 && InsertionLog.Lines[0].EndsWith("the second read did not fit either, selection cut to 2+8"));
        }
        Console.WriteLine(failed == 0 ? "capture checks passed" : failed + " capture checks FAILED");
        return failed == 0 ? 0 : 1;
    }
}
'''
for key, value in [('BLOCK', block), ('DOCUMENTTEXT', method('internal static string DocumentText(')), ('SHOWSLABELONLY', method('static bool ShowsLabelOnly(')), ('FIXED', 'true' if fixed else 'false')]:
    source = source.replace(key, value)
(out / 'Program.cs').write_text(source)
(out / 'CaptureChecks.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><NoWarn>CS0162;CS0649;CS8321;CS9113</NoWarn></PropertyGroup><ItemGroup><ProjectReference Include="{r}/PFlow.Core/PFlow.Core.csproj" /></ItemGroup></Project>')
proc = subprocess.run([a.dotnet, 'run', '--project', str(out / 'CaptureChecks.csproj'), '-c', 'Release'], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
print(proc.stdout, end=''); raise SystemExit(proc.returncode)
