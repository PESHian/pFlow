using PFlow.Core;

static class KeepMoveChecks
{
    public static void Run()
    {
        var span = new TextSpan(4, 6);
        Check(span.Start == 4 && span.Length == 6 && span.End == 10, "TextSpan end");

        Check(ClipboardReturn.AnswerMs == 2000, "AnswerMs moved to ClipboardReturn");

        Check(EditorPlaceholder.IsResidue('\n') && EditorPlaceholder.IsResidue('\u200B') && !EditorPlaceholder.IsResidue('a'), "EditorPlaceholder residue");
        Check(EditorPlaceholder.MarksEmpty("ProseMirror is-editor-empty") && EditorPlaceholder.MarksEmpty("ql-blank") && !EditorPlaceholder.MarksEmpty("plain"), "EditorPlaceholder classes");
        var start = EditorPlaceholder.AtStart("Write a message", "Write a message", () => false, webContent: true);
        Check(start != null && start.Text == "Write a message", "EditorPlaceholder AtStart web hint");
        Check(EditorPlaceholder.AtStart("Write a message", "Write a message", () => false, webContent: false) == null, "EditorPlaceholder native ignored");
        var view = EditorPlaceholder.Seen("\nHello\n", new TextSpan(3, 2), null);
        Check(view.Value == "Hello" && view.Leading == 1 && view.Selection == new TextSpan(2, 2), "EditorPlaceholder Seen trims residue");

        Check(WindowRules.NormalizeBaseClass("WindowsForms10.Edit.app.0.141b42a_r7_ad1") == "Edit", "BaseClass unwraps WinForms");
        Check(WindowRules.NormalizeBaseClass("RichEdit50W") == "RichEdit50W", "BaseClass keeps native class");

        Check(!WindowRules.IsElevated(0x2000, 0x2000), "Same integrity not elevated");
        Check(!WindowRules.IsElevated(0x3000, 0x2000), "Lower integrity not elevated");
        Check(WindowRules.IsElevated(0x2000, 0x3000), "Higher integrity elevated");
        Check(WindowRules.IsElevated(0x2000, null) && WindowRules.IsElevated(null, 0x2000), "Unknown integrity counts as elevated");

        Check(!WindowRules.HasOpenMenu(0, 0), "No menu flags means closed");
        Check(!WindowRules.HasOpenMenu(0x1, 0), "Caret blinking flag is not a menu");
        Check(WindowRules.HasOpenMenu(WindowRules.GuiInMenuMode, 0), "GUI_INMENUMODE means open menu");
        Check(WindowRules.HasOpenMenu(WindowRules.GuiSystemMenuMode, 0), "GUI_SYSTEMMENUMODE means open menu");
        Check(WindowRules.HasOpenMenu(WindowRules.GuiPopupMenuMode, 0), "GUI_POPUPMENUMODE means open menu");
        Check(WindowRules.HasOpenMenu(0, 12345), "MenuOwner handle means open menu");

        Check(WindowRules.IsMsaaProtected(WindowRules.MsaaStateProtected), "MSAA STATE_SYSTEM_PROTECTED");
        Check(!WindowRules.IsMsaaProtected(WeakFieldRule.StateFocused | WeakFieldRule.StateFocusable), "Normal MSAA state not protected");

        Check(InputPanels.Counts(true, true, false, 300, 200, 1920), "InputComposition panel detected");
        Check(!InputPanels.Counts(true, true, true, 300, 200, 1920), "Cloaked input panel ignored");

        Check(PersonInput.Counts(PersonInput.KeyDown, injected: false, activationKey: false), "SpacingWatch counts person key-down");
        Check(!PersonInput.Counts(PersonInput.KeyDown, injected: true, activationKey: false), "SpacingWatch ignores own injected input");
        Check(!PersonInput.Counts(PersonInput.KeyDown, injected: false, activationKey: true), "SpacingWatch ignores activation key");
        Check(PersonInput.Counts(PersonInput.LeftDown, injected: false, activationKey: false), "SpacingWatch counts mouse click");

        Console.WriteLine("PASS: keep-and-move helpers (22 checks)");
    }

    static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); }
}
