"""W031: run the actual field read of InsertionTarget against a fake UI Automation. No Windows runtime claim.

The text-pattern block, DocumentText and ShowsLabelOnly are cut out of PFlow.App/InsertionTarget.cs of
the tree given (--tree, default this checkout) and compiled against that tree's Core. The fake field cuts a text
range short once the range was asked an attribute, as Chromium does (measured 2026-10-29 in VS Code; the owner's
Gmail log of 2026-11-17: "field 10 chars, selection at 2+8" for 205 characters selected from 2 in 314).
Exit code 1 when any line fails.
"""
import argparse, subprocess
from pathlib import Path
p = argparse.ArgumentParser(); p.add_argument('--dotnet', required=True); p.add_argument('--out', required=True)
p.add_argument('--tree', default=str(Path(__file__).resolve().parents[1]), help='the windows folder of the tree to test')
a = p.parse_args()
r = Path(a.tree).resolve(); out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
s = (r / 'PFlow.App' / 'InsertionTarget.cs').read_text()

def method(signature, s=s):
    at = s.index(signature); start = s.index('{', at); depth = 1; end = start + 1
    while depth:
        if s[end] == '{': depth += 1
        if s[end] == '}': depth -= 1
        end += 1
    return s[at:end]

delivery = (r / 'PFlow.App' / 'InsertionTarget.Delivery.cs').read_text()
begin = s.index('var tp = (TextPattern)pattern;')
block = s[begin:s.index('var emptyEditor =', begin)].replace('return (null, null);', 'return (null, 0, 0);')
source = '''using PFlow.Core;
using System.Runtime.InteropServices;
enum TextPatternRangeEndpoint { Start, End }
/// What a field gives: its text, its selection, and how many characters a range still reads once it was asked an
/// attribute (-1: all of them). `CutAlways`: every range reads short, asked or not.
sealed class Page { public string Text = "", Name = "", Value = "x"; public int At, Selected, CutTo = -1; public bool CutAlways; public int Ranges; }
sealed class TextPatternRange(Page page, int from, int to) {
    int from = from, to = page.CutAlways && page.CutTo >= 0 ? Math.Min(to, from + page.CutTo) : to;
    public object GetAttributeValue(object attribute) { if (page.CutTo >= 0) to = Math.Min(to, from + page.CutTo); return false; }
    public string GetText(int most) => page.Text[from..(most < 0 ? to : Math.Min(to, from + most))];
    public int CompareEndpoints(TextPatternRangeEndpoint _, TextPatternRange other, TextPatternRangeEndpoint __) => from.CompareTo(other.to);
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
static class Field {
    public static (string?, int, int) Capture(Page page, bool snapshot = false) {
        var focused = new AutomationElement(page);
        object pattern = new TextPattern(page);
        var deadline = new { Over = false };
        BLOCK
        return (text, caretStart, caretLength);
    }
    SNAPLIMIT
    SNAPTEXT
    DOCUMENTTEXT
    SHOWSLABELONLY
}
static class Program {
    static int failed;
    static void Check(string name, bool ok) { if (!ok) failed++; Console.WriteLine((ok ? "PASS: " : "FAIL: ") + name); }
    static int Main() {
        var labelled = new Page { Text = "Editor", Name = "Editor", Value = "", At = 6 };
        Check("snapshot ignores the label like release", Field.Capture(labelled, true) == ("", 0, 0));
        var emoji = new Page { Text = "A😀\\r\\nB next", At = 6 };
        Check("snapshot uses the same UTF-16 prefix as release",
            Field.Capture(emoji, true) == Field.Capture(emoji) && Field.Capture(emoji).Item2 == 6);
        Check("skip oversized snapshot", Field.Capture(new Page { Text = new string('x', 4097) }, true).Item1 == null);
        Check("skip selected snapshot", Field.Capture(new Page { Text = "abc", Selected = 1 }, true).Item1 == null);
        string gmail = new string('g', 314);
        foreach (var (at, selected) in new[] { (2, 205), (207, 0), (1, 0) }) {
            Check($"whole field with selection {at}+{selected}",
                Field.Capture(new Page { Text = gmail, At = at, Selected = selected, CutTo = 10 }) == (gmail, at, selected));
        }
        var mail = new Page { Text = new string('m', 335), At = 18, Selected = 296 };
        Check("one whole document range", Field.Capture(mail) == (mail.Text, 18, 296) && mail.Ranges == 1);
        Check("ignore a VS Code label", Field.Capture(new Page { Text = "Editor", Name = "Editor", Value = "" }) == ("", 0, 0));
        Check("reject a selection beyond the available text",
            Field.Capture(new Page { Text = gmail, At = 2, Selected = 205, CutTo = 10, CutAlways = true }).Item1 == null);
        Console.WriteLine(failed == 0 ? "capture checks passed" : failed + " capture checks FAILED");
        return failed == 0 ? 0 : 1;
    }
}
'''
for key, value in [('BLOCK', block), ('SNAPLIMIT', next(line for line in delivery.splitlines() if 'const int SnapshotLimit' in line)), ('SNAPTEXT', method('static string? SnapshotText(', delivery)), ('DOCUMENTTEXT', method('static string? DocumentText(')), ('SHOWSLABELONLY', method('static bool ShowsLabelOnly('))]:
    source = source.replace(key, value)
(out / 'Program.cs').write_text(source)
(out / 'CaptureChecks.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><NoWarn>CS0162;CS0649;CS8321;CS9113</NoWarn></PropertyGroup><ItemGroup><ProjectReference Include="{r}/PFlow.Core/PFlow.Core.csproj" /></ItemGroup></Project>')
proc = subprocess.run([a.dotnet, 'run', '--project', str(out / 'CaptureChecks.csproj'), '-c', 'Release'], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
print(proc.stdout, end=''); raise SystemExit(proc.returncode)
