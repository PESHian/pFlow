using PFlow.Core;
internal static class PasteRuleChecks
{
    public static void Run()
    {
        var start = new FieldState(1, 2, "mail", "hello signature", 0, 0);
        void Check(string name, FieldState current, bool allowed, FieldState? original = null) {
            bool ok = true; try { FieldState.RequirePaste(original ?? start, current); } catch (InvalidOperationException) { ok = false; }
            if (ok != allowed) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name);
        }
        Check("paste allows changed page at a caret", start with { Text = "new hello signature", Start = 4 }, true);
        Check("paste refuses new selection", start with { Length = 5 }, false);
        Check("paste refuses another element", start with { Element = "subject" }, false);
        Check("paste refuses another window", start with { Window = 3 }, false);
        Check("paste refuses another process", start with { Process = 3 }, false);
        Check("paste refuses password", start with { Secure = true }, false);
        var selected = start with { Length = 5 };
        Check("paste allows unchanged initial selection", selected, true, selected);
        Check("paste refuses changed selected words", selected with { Text = "other signature" }, false, selected);
        Check("paste refuses moved same-length selection", selected with { Text = "hello hello", Start = 6 }, false, selected);
    }
}
