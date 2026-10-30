namespace PFlow.Core;

/// W11: LibreOffice's first contact. Its accessibility bridge starts at the first accessibility request and then
/// knows no focus until LibreOffice reports a focus or caret event (the person clicks, types or switches windows):
/// accFocus is empty and no object says FOCUSED, so the first take in a fresh LibreOffice found no field and went
/// to History and the Copy card (W029 writer probe, LibreOffice 26.8). In a LibreOffice window whose accFocus gives
/// nothing, one breadth-first pass over the window's objects finds the field instead (Find); other apps keep
/// AccessibleWalk. When the pass at the take's start runs out of time, one more look at the take's end (LooksAgain).
public static class LibreOfficeField
{
    /// LibreOffice's program: Writer, Calc, Impress and their dialogs all run in it.
    public const string Program = "soffice.bin";
    /// MSAA roles the pass looks at but never opens: a menu bar, a menu, a menu item. Their items would use up the
    /// pass (the depth-first walk spent its whole budget in Writer's menu bar), and the field is never in one.
    public const int RoleMenuBar = 0x2, RoleMenu = 0xb, RoleMenuItem = 0xc;
    /// The most objects one pass looks at (a fresh Writer window has about 500 outside its menus).
    public const int Budget = 1500;

    public static bool Applies(string? program) => string.Equals(program, Program, StringComparison.OrdinalIgnoreCase);

    /// What a pass found: the field or null, whether the field was found by its caret (no object said FOCUSED),
    /// whether the deadline stopped the pass (then nothing is known), how many objects it looked at, and why.
    public readonly record struct Pass<T>(T? Field, bool ByCaret, bool Stopped, int Objects, string Why) where T : class;
    public const string Focused = "a focused object", CaretInDocument = "the caret in the only document", NoDocument = "no document and nothing focused",
        NoCaret = "no caret in the document and nothing focused";

    /// Breadth first from the window's own object, never opening a menu bar, menu or menu item, at most `budget`
    /// objects, stopping when the deadline is over:
    /// - the first object that says FOCUSED is the field. Breadth first, a focused container comes before what is
    ///   inside it (Writer's find bar and toolbar boxes are focused containers, so those boxes are refused by the
    ///   field rules), and a focused object anywhere wins over the document's caret, however deep it sits;
    /// - with no FOCUSED object in the whole window: exactly one document (MSAA role 0xf) and exactly one object
    ///   inside it whose caret offset is 0 or more (the caret paragraph) is the field, found by its caret;
    /// - anything else, or the pass cut short: no field, with the reason.
    /// `caret` is the object's IAccessibleText caret offset, or null when it has none; it is asked only inside a document.
    public static Pass<T> Find<T>(T window, Func<T, IReadOnlyList<T>?> children, Func<T, int> role, Func<T, int> state, Func<T, int?> caret,
        CallDeadline deadline, int budget = Budget) where T : class
    {
        var queue = new Queue<(T Node, bool InDocument)>(); queue.Enqueue((window, false));
        int objects = 0, documents = 0, carets = 0; T? caretObject = null;
        while (queue.Count > 0) {
            var (node, inDocument) = queue.Dequeue();
            if (deadline.Over) return new(null, false, true, objects, WeakFieldRule.TooSlow);
            if (objects == budget) return new(null, false, false, objects, "more than " + budget + " objects");
            objects++;
            int kind = role(node);
            if ((state(node) & WeakFieldRule.StateFocused) != 0) return new(node, false, false, objects, Focused);
            bool document = kind == WeakFieldRule.RoleDocument;
            if (document) documents++;
            if (inDocument && caret(node) is >= 0) { carets++; caretObject = node; }
            if (kind is RoleMenuBar or RoleMenu or RoleMenuItem) continue;
            if (deadline.Over) return new(null, false, true, objects, WeakFieldRule.TooSlow);
            if (children(node) is { } list) foreach (var child in list) queue.Enqueue((child, inDocument || document));
        }
        if (documents != 1) return new(null, false, false, objects, documents == 0 ? NoDocument : documents + " documents and nothing focused");
        if (carets != 1) return new(null, false, false, objects, carets == 0 ? NoCaret : carets + " objects with a caret in the document and nothing focused");
        return new(caretObject, true, false, objects, CaretInDocument);
    }

    /// Where a look found the person: the front window, its process and its focused control (window handles as numbers).
    public readonly record struct Spot(long Window, long Process, long Control);

    /// The look at the take's start ran out of time in a LibreOffice window (the pass is longest on first contact):
    /// one more look when the take ends, before delivery, stands in for it, and only at the very same window, process
    /// and focused control. Its answer becomes the target and delivery checks it as every target is checked. A start
    /// refused for any other reason, any other app, or anything moved: no second look (History and the card).
    public static bool LooksAgain(bool office, bool ranOutOfTime, Spot atStart, Spot now) =>
        office && ranOutOfTime && atStart.Window != 0 && atStart.Control != 0 && atStart == now;
}
