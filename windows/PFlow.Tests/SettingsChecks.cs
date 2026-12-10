using PFlow.Core;

static class SettingsChecks
{
    public static void Run()
    {
        var prefs = new Preferences();
        Check(SoundPreference.Label == "Start and stop sounds", "Sounds label matches contract");
        SoundPreference.Apply(prefs, ticked: true);
        Check(prefs.Sounds && SoundPreference.ShouldPlay(prefs), "ticking Sounds turns sound on");
        SoundPreference.Apply(prefs, ticked: false);
        Check(!prefs.Sounds && !SoundPreference.ShouldPlay(prefs), "unticking Sounds turns sound off");

        Check(LiveTextModes.All.Count == 2, "Live text has two choices");
        Check(LiveTextModes.All[0].Title == "Off" && LiveTextModes.All[1].Title == "Show words while I talk", "Live text labels match contract");
        Check(LiveTextModes.Resolve("type") == LiveTextModes.Show && LiveTextModes.ShowsPreview("type"), "saved type reads as Show");
        Check(LiveTextModes.Resolve("preview") == LiveTextModes.Show && LiveTextModes.ShowsPreview("preview"), "saved preview reads as Show");
        Check(LiveTextModes.Resolve("show") == LiveTextModes.Show && LiveTextModes.ShowsPreview("show"), "saved show reads as Show");
        Check(LiveTextModes.Resolve("off") == LiveTextModes.Off && !LiveTextModes.ShowsPreview("off"), "off reads as Off");
        Check(LiveTextModes.Note(LiveTextModes.Show).Contains("preview", StringComparison.OrdinalIgnoreCase), "Live text note describes preview");

        Check(!TakeControls.CanCancel(Phase.Idle) && !TakeControls.CanCancel(Phase.Inserted) && !TakeControls.CanCancel(Phase.Saved)
            && !TakeControls.CanCancel(Phase.Canceled) && !TakeControls.CanCancel(Phase.Failed), "Cancel hidden when idle");
        Check(TakeControls.CanCancel(Phase.Recording) && TakeControls.CanCancel(Phase.Continuous)
            && TakeControls.CanCancel(Phase.Processing) && TakeControls.CanCancel(Phase.Inserting), "Cancel visible while take runs");

        var router = new ActivationRouter("rightControl");
        bool NoneHeld(uint _) => false;
        Check(router.Process(0xA3, true, false, 1000, NoneHeld).Action == TriggerAction.Start, "hold starts");
        Check(router.Process(0x1B, true, false, 1050, NoneHeld) == default, "Esc does not cancel held dictation");
        Check(router.Process(0xA3, false, false, 1200, NoneHeld).Action == TriggerAction.Stop, "release still finishes after Esc");

        router.Process(0xA3, true, false, 2000, NoneHeld);
        router.Process(0xA3, false, false, 2050, NoneHeld);
        Check(router.Process(0xA3, true, false, 2150, NoneHeld).Action == TriggerAction.Continuous, "double-tap starts continuous");
        router.Process(0xA3, false, false, 2200, NoneHeld);
        Check(router.Process(0x1B, true, false, 2300, NoneHeld) == default, "Esc does not cancel continuous dictation");
        router.Process(0xA3, true, false, 2500, NoneHeld);
        Check(router.Process(0xA3, false, false, 2550, NoneHeld).Action == TriggerAction.Stop, "tap still finishes continuous dictation after Esc");

        Console.WriteLine("PASS: settings 1-6 checks (17 checks)");
    }

    static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); }
}
