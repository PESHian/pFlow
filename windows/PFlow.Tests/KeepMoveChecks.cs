using PFlow.Core;

static class KeepMoveChecks
{
    public static void Run()
    {
        int checks = 0;
        void Verify(bool condition, string message) { Check(condition, message); checks++; }

        // TextSpan.End drives real placeholder-selection clamping in EditorPlaceholder.Seen.
        var trimmed = EditorPlaceholder.Seen("\nHello\n", new TextSpan(1, 5), null);
        Verify(trimmed.Value == "Hello" && trimmed.Selection is { Start: 0, End: 5 }, "EditorPlaceholder Seen maps TextSpan end");

        // ClipboardReturn.After and DeferredRestore drive real busy-app clipboard deferral.
        Verify(ClipboardReturn.After(keepCopy: false, appMayStillRead: true) == ClipboardReturn.Plan.WhenAppAnswers, "busy app defers restore");
        var deferred = new DeferredRestore(0);
        Verify(!deferred.Due(ClipboardReturn.AskEveryMs, () => false) && deferred.Due(ClipboardReturn.LimitMs, () => false), "DeferredRestore waits until limit");

        Verify(EditorPlaceholder.IsResidue('\n') && EditorPlaceholder.IsResidue('\u200B') && !EditorPlaceholder.IsResidue('a'), "EditorPlaceholder residue");
        Verify(EditorPlaceholder.MarksEmpty("ProseMirror is-editor-empty") && EditorPlaceholder.MarksEmpty("ql-blank") && !EditorPlaceholder.MarksEmpty("plain"), "EditorPlaceholder classes");
        var start = EditorPlaceholder.AtStart("Write a message", "Write a message", () => false, webContent: true);
        Verify(start != null && start.Text == "Write a message", "EditorPlaceholder AtStart web hint");
        Verify(EditorPlaceholder.AtStart("Write a message", "Write a message", () => false, webContent: false) == null, "EditorPlaceholder native ignored");
        var view = EditorPlaceholder.Seen("\nHello\n", new TextSpan(3, 2), null);
        Verify(view.Value == "Hello" && view.Leading == 1 && view.Selection == new TextSpan(2, 2), "EditorPlaceholder Seen trims residue");

        Verify(WindowRules.NormalizeBaseClass("WindowsForms10.Edit.app.0.141b42a_r7_ad1") == "Edit", "BaseClass unwraps WinForms");
        Verify(WindowRules.NormalizeBaseClass("RichEdit50W") == "RichEdit50W", "BaseClass keeps native class");

        Verify(!WindowRules.IsElevated(0x2000, 0x2000), "Same integrity not elevated");
        Verify(!WindowRules.IsElevated(0x3000, 0x2000), "Lower integrity not elevated");
        Verify(WindowRules.IsElevated(0x2000, 0x3000), "Higher integrity elevated");
        Verify(WindowRules.IsElevated(0x2000, null) && WindowRules.IsElevated(null, 0x2000), "Unknown integrity counts as elevated");

        Verify(!WindowRules.HasOpenMenu(0, 0), "No menu flags means closed");
        Verify(!WindowRules.HasOpenMenu(0x1, 0), "Caret blinking flag is not a menu");
        Verify(WindowRules.HasOpenMenu(WindowRules.GuiInMenuMode, 0), "GUI_INMENUMODE means open menu");
        Verify(WindowRules.HasOpenMenu(WindowRules.GuiSystemMenuMode, 0), "GUI_SYSTEMMENUMODE means open menu");
        Verify(WindowRules.HasOpenMenu(WindowRules.GuiPopupMenuMode, 0), "GUI_POPUPMENUMODE means open menu");
        Verify(WindowRules.HasOpenMenu(0, 12345), "MenuOwner handle means open menu");

        Verify(WindowRules.IsMsaaProtected(WindowRules.MsaaStateProtected), "MSAA STATE_SYSTEM_PROTECTED");
        Verify(!WindowRules.IsMsaaProtected(WeakFieldRule.StateFocused | WeakFieldRule.StateFocusable), "Normal MSAA state not protected");

        Verify(InputPanels.Counts(true, true, false, 300, 200, 1920), "InputComposition panel detected");
        Verify(!InputPanels.Counts(true, true, true, 300, 200, 1920), "Cloaked input panel ignored");

        Verify(PersonInput.Counts(PersonInput.KeyDown, injected: false, activationKey: false), "SpacingWatch counts person key-down");
        Verify(!PersonInput.Counts(PersonInput.KeyDown, injected: true, activationKey: false), "SpacingWatch ignores own injected input");
        Verify(!PersonInput.Counts(PersonInput.KeyDown, injected: false, activationKey: true), "SpacingWatch ignores activation key");
        Verify(PersonInput.Counts(PersonInput.LeftDown, injected: false, activationKey: false), "SpacingWatch counts mouse click");

        Console.WriteLine($"PASS: keep-and-move helpers ({checks} checks)");
    }

    static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); }
}
