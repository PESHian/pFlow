using PFlow.Core;

// W11: Writer's first dictation. LibreOffice's accessibility bridge knows no focus on first contact; in a LibreOffice
// window whose accFocus gives nothing, one breadth-first pass that never opens a menu finds the field: the first
// FOCUSED object, else the caret object inside the only document. Fake trees: the shapes the W029 probe measured
// (roles, states and caret offsets only) and the cases around them.
internal static class LibreOfficeFieldChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }

    const int Client = 0xa, Document = 0xf, Toolbar = 0x16, Combo = 0x2e, Text = 0x2a, List = 0x21, Dialog = 0x12, Table = 0x18, Button = 0x2b, Pane = 0x10;
    const int Focused = WeakFieldRule.StateFocused, Focusable = WeakFieldRule.StateFocusable;

    /// A fake window: children, role, state and caret offset per object; `cost` ms pass on the clock at each call into it.
    sealed class Tree
    {
        public readonly Dictionary<string, string[]> Kids = new();
        public readonly Dictionary<string, (int Role, int State)> Facts = new();
        public readonly Dictionary<string, int> Carets = new();
        public readonly HashSet<string> Opened = new();
        /// Objects gone while the pass runs: reading them fails (a fictional error the pass is told counts as gone).
        public readonly HashSet<string> Gone = new();
        public long Now; public int Cost;
        public Tree Add(string parent, string name, int role, int state = 0, int? caret = null)
        {
            Kids[parent] = Kids.TryGetValue(parent, out var k) ? [.. k, name] : [name];
            Facts[name] = (role, state); if (caret != null) Carets[name] = caret.Value; return this;
        }
        public LibreOfficeField.Pass<string> Find(int budget = LibreOfficeField.Budget, int deadlineMs = CallDeadline.Default) =>
            LibreOfficeField.Find("window", n => { Now += Cost; Opened.Add(n); return Kids.TryGetValue(n, out var k) ? k : []; },
                n => { Now += Cost; if (Gone.Contains(n)) throw new TimeoutException("fictional: gone"); return Facts.TryGetValue(n, out var f) ? f.Role : Client; },
                n => { Now += Cost; return Facts.TryGetValue(n, out var f) ? f.State : 0; },
                n => { Now += Cost; return Carets.TryGetValue(n, out int c) ? c : null; }, new CallDeadline(deadlineMs, () => Now).Start(), budget, error => error is TimeoutException);
    }

    /// Writer as the probe saw it at first contact (document focused): menu bar, two toolbars, the document with three
    /// paragraphs of which one holds the caret (state 0x1160000, no FOCUSED), and the sidebar. Nothing FOCUSED.
    static Tree Writer()
    {
        var t = new Tree();
        t.Add("window", "menubar", LibreOfficeField.RoleMenuBar).Add("window", "standard", Toolbar).Add("window", "formatting", Toolbar)
         .Add("window", "area", Pane).Add("window", "sidebar", Pane);
        for (int i = 0; i < 11; i++) t.Add("menubar", "menu" + i, LibreOfficeField.RoleMenuItem);
        for (int i = 0; i < 6; i++) { t.Add("standard", "button" + i, Button); t.Add("formatting", "format" + i, Button); t.Add("sidebar", "panel" + i, Pane); }
        t.Add("area", "document", Document, 0x1060000);
        t.Add("document", "para1", Client, 0x1060000, -1).Add("document", "caret-para", Client, 0x1160000, 0).Add("document", "para3", Client, 0x1060000, -1);
        return t;
    }

    public static void Run()
    {
        Check("LibreOffice: the program is soffice.bin, in any case; nothing else", LibreOfficeField.Applies("soffice.bin") && LibreOfficeField.Applies("SOFFICE.BIN")
            && !LibreOfficeField.Applies("soffice") && !LibreOfficeField.Applies("notepad++") && !LibreOfficeField.Applies(null));

        var writer = Writer().Find();
        Check("first contact, document focused: the caret paragraph is the field, found by its caret", writer is { Field: "caret-para", ByCaret: true, Stopped: false });

        // The find box focused, deeper in the window than the document's caret paragraph: the focused object wins.
        {
            var t = Writer(); t.Add("window", "findbar", Toolbar).Add("findbar", "findgroup", Pane).Add("findgroup", "findrow", Pane).Add("findrow", "findbox", Text, Focused | Focusable);
            var found = t.Find();
            Check("find box FOCUSED (deeper than the caret paragraph): the find box is the field, never the paragraph", found is { Field: "findbox", ByCaret: false });
        }
        // Writer's find bar as measured: a focused container, inside it a focused combo box, its focused text and its
        // focused (invisible) list. Breadth first, the container comes first; the field rules refuse it (not a text field).
        {
            var t = Writer(); t.Add("window", "findbar", Toolbar).Add("findbar", "findwindow", Client, Focused | Focusable).Add("findwindow", "combo", Combo, Focused)
                .Add("combo", "findtext", Text, Focused | Focusable).Add("combo", "findlist", List, Focused | Focusable | 0x8000);
            var found = t.Find();
            var decided = WeakFieldRule.Decide(new WeakFacts(false, false, true, false, Client, Focused | Focusable, false, false, false, false, 0));
            Check("Writer's find bar (focused container > focused combo > focused text): the container, refused by the field rules, nothing pasted",
                found is { Field: "findwindow", ByCaret: false } && decided.Kind == null && !decided.Password);
        }
        {
            var t = Writer(); t.Add("formatting", "stylebox", Combo, Focused).Add("stylebox", "styletext", Text, Focused | Focusable);
            Check("a FOCUSED object inside a toolbar (a style box): that object is the field", t.Find() is { Field: "stylebox", ByCaret: false });
        }
        {
            var t = Writer(); t.Carets["para3"] = 4;
            var found = t.Find();
            Check("two objects with a caret in the document: refused, with its own reason", found.Field == null && !found.Stopped && found.Why.StartsWith("2 objects with a caret", StringComparison.Ordinal));
        }
        {
            // A dialog-like window: a text box answers a caret, but there is no document and nothing is FOCUSED.
            var t = new Tree(); t.Add("window", "group", Pane).Add("group", "box", Text, Focusable, 0).Add("group", "ok", Button);
            var found = t.Find();
            Check("no document (a caret outside any document does not count): refused", found.Field == null && found.Why == LibreOfficeField.NoDocument);
        }
        {
            var t = Writer(); t.Add("area", "document2", Document).Add("document2", "other-para", Client, 0x1060000, -1);
            var found = t.Find();
            Check("two documents: refused, even with one caret", found.Field == null && found.Why == "2 documents and nothing focused");
        }
        {
            var t = Writer(); t.Carets["caret-para"] = -1;
            Check("one document with no caret in it: refused", t.Find() is { Field: null, Why: LibreOfficeField.NoCaret });
            var side = Writer(); side.Carets["caret-para"] = -1; side.Add("panel0", "sidebox", Text, Focusable, 0);
            Check("a caret outside the document (a sidebar box answering caret 0) is never the field: refused", side.Find() is { Field: null, Why: LibreOfficeField.NoCaret });
        }
        {
            var t = Writer(); for (int i = 0; i < 400; i++) t.Add("menubar", "item" + i, LibreOfficeField.RoleMenuItem);
            var menu = Writer(); menu.Add("window", "openmenu", LibreOfficeField.RoleMenu); for (int i = 0; i < 400; i++) menu.Add("openmenu", "entry" + i, LibreOfficeField.RoleMenuItem);
            var found = t.Find(budget: 100); var open = menu.Find(budget: 100);
            Check("a menu bar with 400 items and a menu with 400 items are never opened and do not use up a 100-object budget",
                found is { Field: "caret-para", ByCaret: true } && open is { Field: "caret-para", ByCaret: true } && !t.Opened.Contains("menubar") && !menu.Opened.Contains("openmenu")
                && found.Objects < 40 && open.Objects < 40);
        }
        {
            var t = Writer(); t.Facts["menubar"] = (LibreOfficeField.RoleMenuBar, Focused);
            Check("a FOCUSED menu bar (the person is in the menus) is still seen: it is the field, and the field rules refuse it",
                t.Find() is { Field: "menubar" } && WeakFieldRule.Decide(new WeakFacts(false, false, true, false, LibreOfficeField.RoleMenuBar, Focused, false, false, false, false, 0)).Kind == null);
        }
        {
            var t = Writer(); t.Cost = 5;
            var found = t.Find();
            Check("deadline over (5 ms a call, 300 ms): the pass stops, refused, unfinished, nothing claimed", found is { Field: null, Stopped: true, Unfinished: true, Why: WeakFieldRule.TooSlow } && t.Now <= 320);
            var quick = Writer(); quick.Cost = 0;
            Check("deadline: a quick app's pass is not stopped", quick.Find() is { Stopped: false, Field: "caret-para" });
        }
        {
            // LibreOffice rebuilding a window it has just opened (measured: E_FAIL from one object in 5 of 12 fresh starts).
            var t = Writer(); t.Gone.Add("panel3");
            var found = t.Find();
            Check("an object gone during the pass, nothing FOCUSED: no field, unfinished (the caret paragraph is never taken on a partial view)",
                found is { Field: null, Stopped: false, Unreadable: 1, Unfinished: true } && found.Why == "1 object could not be read and nothing focused");
            var focused = Writer(); focused.Gone.Add("panel3"); focused.Add("formatting", "stylebox", Combo, Focused);
            Check("an object gone during the pass, and a FOCUSED object elsewhere: that object is the field", focused.Find() is { Field: "stylebox", Unfinished: false });
            Check("a pass that saw the whole window is finished, with or without a field", !Writer().Find().Unfinished && !Writer().Find(budget: 20).Unfinished);
        }
        {
            var found = Writer().Find(budget: 20);
            Check("budget: a window with more objects than the budget is refused, with its own reason", found.Field == null && !found.Stopped && found.Why == "more than 20 objects" && found.Objects == 20);
        }
        {
            // The password prompt at first contact (measured): a dialog, its PROTECTED focused password box found at once.
            var t = new Tree(); t.Add("window", "group", Pane).Add("group", "label", 0x29).Add("group", "row", Pane).Add("row", "password", Text, Focused | Focusable | WeakFieldRule.StateProtected);
            t.Facts["window"] = (Dialog, 0x20000);
            var found = t.Find();
            var decided = WeakFieldRule.Decide(new WeakFacts(false, false, true, false, Text, Focused | Focusable | WeakFieldRule.StateProtected, false, false, true, false, 0));
            Check("LibreOffice's password prompt at first contact: its password box is the field, and refused as a password", found is { Field: "password" } && decided.Password && decided.Kind == null);
        }
        {
            // Calc with a cell selected (measured): the sheet's table is FOCUSED, no caret anywhere: the table, refused.
            var t = new Tree(); t.Add("window", "area", Pane).Add("area", "document", Document).Add("document", "sheet", Table, Focused | Focusable | 0x1200000);
            var found = t.Find();
            Check("Calc, a cell selected and not editing: the sheet is the field, and the field rules refuse it",
                found is { Field: "sheet", ByCaret: false } && WeakFieldRule.Decide(new WeakFacts(false, false, true, false, Table, Focused | Focusable | 0x1200000, false, false, false, false, 0)).Kind == null);
        }

        // The caret paragraph through the field rules: found by its caret it stands in for FOCUSED; every other check holds.
        var paragraph = new WeakFacts(false, false, true, false, Client, 0x1160000, false, false, true, false, 0, ByCaret: true);
        Check("field rules: the caret paragraph (state 0x1160000, no FOCUSED) found by its caret is read and checked (Accessible)", WeakFieldRule.Decide(paragraph).Kind == WeakKind.Accessible);
        Check("field rules: the same paragraph not found by its caret (no FOCUSED) is refused, as before", WeakFieldRule.Decide(paragraph with { ByCaret = false }).Kind == null);
        Check("field rules: found by its caret, a PROTECTED object is a password", WeakFieldRule.Decide(paragraph with { State = paragraph.State | WeakFieldRule.StateProtected }) is (null, true, _));
        Check("field rules: found by its caret, read-only or unavailable is refused", WeakFieldRule.Decide(paragraph with { State = paragraph.State | WeakFieldRule.StateReadOnly }).Kind == null
            && WeakFieldRule.Decide(paragraph with { State = paragraph.State | WeakFieldRule.StateUnavailable }).Kind == null);
        Check("field rules: found by its caret, more than one selection is refused", WeakFieldRule.Decide(paragraph with { Selections = 2 }).Kind == null);
        Check("field rules: found by its caret, an object without IAccessibleText is refused", WeakFieldRule.Decide(paragraph with { AccessibleText = false }).Kind == null);

        // The second look at the take's end.
        var spot = new LibreOfficeField.Spot(0x1001, 4321, 0x1001);
        Check("second look: the start could not finish in LibreOffice (out of time, or objects gone), same window, process and control: allowed", LibreOfficeField.LooksAgain(true, true, spot, spot));
        Check("second look: the start finished and was refused (two carets, no document): not allowed", !LibreOfficeField.LooksAgain(true, false, spot, spot));
        Check("second look: another app that ran out of time (Notepad++ busy): not allowed", !LibreOfficeField.LooksAgain(false, true, spot, spot));
        Check("second look: another window, process or focused control: not allowed", !LibreOfficeField.LooksAgain(true, true, spot, spot with { Window = 0x2002 })
            && !LibreOfficeField.LooksAgain(true, true, spot, spot with { Process = 99 }) && !LibreOfficeField.LooksAgain(true, true, spot, spot with { Control = 0x3003 }));
        Check("second look: no window or no focused control at the start: not allowed", !LibreOfficeField.LooksAgain(true, true, spot with { Window = 0 }, spot with { Window = 0 })
            && !LibreOfficeField.LooksAgain(true, true, spot with { Control = 0 }, spot with { Control = 0 }));

        // The take's end (W11 review): the spot before any read, and an error in the look keeps the start.
        var logged = new List<string>(); int looks = 0;
        string End(LibreOfficeField.Spot now, Func<string> look, bool unfinishedStart = true) => LibreOfficeField.AtTakeEnd(true, unfinishedStart, spot, "start", () => now,
            () => { looks++; return look(); }, t => t == "moved" ? spot with { Control = 0x3003 } : spot, logged.Add);
        Check("take end: same spot, the look answers: its answer is the target", End(spot, () => "again") == "again" && looks == 1);
        looks = 0;
        Check("take end: another window, process or focused control: the start, and the look never runs", End(spot with { Window = 0x2002 }, () => "again") == "start"
            && End(spot with { Process = 99 }, () => "again") == "start" && End(spot with { Control = 0x3003 }, () => "again") == "start" && looks == 0);
        Check("take end: any error in the look (a busy app's timeout, a bad argument, a COM error, an unknown one) keeps the start, never fails the take",
            End(spot, () => throw new TimeoutException(@"C:\Users\Someone\Documents\fiction.odt did not answer")) == "start" && End(spot, () => throw new ArgumentException()) == "start"
            && End(spot, () => throw new System.Runtime.InteropServices.COMException()) == "start" && End(spot, () => throw new NotImplementedException()) == "start");
        Check("take end: the look's answer is at another spot: the start", End(spot, () => "moved") == "start");
        looks = 0;
        Check("take end: a start that finished, or another app: no look at all", End(spot, () => "again", unfinishedStart: false) == "start"
            && LibreOfficeField.AtTakeEnd(false, true, spot, "start", () => spot, () => { looks++; return "again"; }, _ => spot, logged.Add) == "start" && looks == 0);
        Check("take end: the log has fixed words and the error's type only", logged.Count == 8 && logged.All(l => l.StartsWith("look again skipped:") || l.StartsWith("look again refused:") || l.StartsWith("looked again:"))
            && logged.Count(l => l.StartsWith("look again refused: TimeoutException")) == 1 && !logged.Any(l => l.Contains("fiction.odt") || l.Contains(@"C:\Users")));
        Console.WriteLine($"{passed} LibreOffice field checks passed.");
    }
}
