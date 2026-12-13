using PFlow.Core;

static class SettingsChecks
{
    static int checks;

    public static void Run()
    {
        checks = 0;
        SoundChoices().GetAwaiter().GetResult();
        var prefs = new Preferences();
        Check(SoundPreference.Label == "Play a sound when recording starts and ends", "Sounds label matches contract");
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

        TemplateItem7Checks();

        Console.WriteLine($"PASS: settings 1-7 checks ({checks} checks)");
    }

    static void TemplateItem7Checks()
    {
        var aiTemplate = DictationTemplate.GeneralNotes();
        var plainTemplate = new DictationTemplate {
            Name = "Full narrative",
            Sections = [new() { Title = "Narrative", IncludeFullDictation = true }]
        };
        var missing = new TextModelAvailability(Supported: true, FilesPresent: false, Enabled: true);
        var disabled = new TextModelAvailability(Supported: true, FilesPresent: true, Enabled: false);
        var unsupported = new TextModelAvailability(Supported: false, FilesPresent: false, Enabled: true);
        var ready = new TextModelAvailability(Supported: true, FilesPresent: true, Enabled: true);

        // 7a: templates needing AI cannot be chosen when missing/off/unsupported, with one short line; plain + no-model stay choosable.
        Check(TemplateAvailability.CanChoose(null, missing) && TemplateAvailability.CanChoose(null, unsupported), "Plain dictation always choosable");
        Check(TemplateAvailability.CanChoose(plainTemplate, missing) && TemplateAvailability.CanChoose(plainTemplate, disabled) && TemplateAvailability.CanChoose(plainTemplate, unsupported),
            "template needing no model stays choosable");
        string? missingReason = TemplateAvailability.UnavailableReason(aiTemplate, missing);
        string? disabledReason = TemplateAvailability.UnavailableReason(aiTemplate, disabled);
        string? unsupportedReason = TemplateAvailability.UnavailableReason(aiTemplate, unsupported);
        Check(!TemplateAvailability.CanChoose(aiTemplate, missing) && missingReason != null && missingReason.Contains("Download", StringComparison.OrdinalIgnoreCase) && !missingReason.Contains('\n') && missingReason.Length < 100,
            "AI template disabled with one-line download reason when model missing");
        Check(!TemplateAvailability.CanChoose(aiTemplate, disabled) && disabledReason != null && disabledReason.Contains("Use AI on this PC to sort reports and fix spellings", StringComparison.Ordinal) && !disabledReason.Contains('\n') && disabledReason.Length < 100,
            "AI template disabled with one-line real switch label reason when switch off");
        Check(!TemplateAvailability.CanChoose(aiTemplate, unsupported) && unsupportedReason != null && !unsupportedReason.Contains('\n') && unsupportedReason.Count(c => c == '.') == 1 && unsupportedReason.Length < 80,
            "AI template disabled with one short line when unsupported");
        Check(TemplateAvailability.CanChoose(aiTemplate, ready) && TemplateAvailability.UnavailableReason(aiTemplate, ready) == null,
            "AI template choosable with no reason when model ready");

        // 7b: saved choice that cannot run is cleared to Plain dictation on load and when switch goes off; no-model template stays.
        var p = new Preferences { Templates = [aiTemplate, plainTemplate], ActiveTemplateId = aiTemplate.Id, UseLocalAI = true };
        Check(TemplateAvailability.ClearUnavailableSaved(p, missing) && p.ActiveTemplateId == null, "saved AI template cleared on load when model missing");

        p.ActiveTemplateId = aiTemplate.Id; p.UseLocalAI = false;
        Check(TemplateAvailability.ClearUnavailableSaved(p, disabled) && p.ActiveTemplateId == null, "saved AI template cleared when model switch turns off");

        p.ActiveTemplateId = plainTemplate.Id; p.UseLocalAI = false;
        Check(!TemplateAvailability.ClearUnavailableSaved(p, missing) && p.ActiveTemplateId == plainTemplate.Id, "saved no-model template kept when model missing");

        // 7c: pure Outcome mapping in Core + notice gate rules.
        Check(TemplateAvailability.Outcome(null, missing, spoken: false, modelSucceeded: false) == TemplateTakeOutcome.None, "no template maps to None");
        Check(TemplateAvailability.Outcome(plainTemplate, missing, spoken: false, modelSucceeded: false) == TemplateTakeOutcome.Succeeded, "no-model template maps to Succeeded when model missing");
        foreach (var notReady in new[] { missing, disabled, unsupported }) {
            var savedNotReady = TemplateAvailability.Outcome(aiTemplate, notReady, spoken: false, modelSucceeded: false);
            Check(savedNotReady == TemplateTakeOutcome.SavedUnavailable, "model not ready on saved template is SavedUnavailable, never SavedReadyFailed");
            Check(new TemplateNoticeGate().TakeNotice(savedNotReady, delivered: true) == null, "model not ready on saved template never shows notice");
            Check(TemplateAvailability.Outcome(aiTemplate, notReady, spoken: true, modelSucceeded: false) == TemplateTakeOutcome.SpokenDidNotRun, "model not ready on spoken template is SpokenDidNotRun");
        }
        Check(TemplateAvailability.Outcome(aiTemplate, ready, spoken: false, modelSucceeded: true) == TemplateTakeOutcome.Succeeded, "ready model success on saved template maps to Succeeded");
        Check(TemplateAvailability.Outcome(aiTemplate, ready, spoken: false, modelSucceeded: false) == TemplateTakeOutcome.SavedReadyFailed, "ready model failure on saved template maps to SavedReadyFailed");
        Check(TemplateAvailability.Outcome(aiTemplate, ready, spoken: true, modelSucceeded: false) == TemplateTakeOutcome.SpokenDidNotRun, "ready model failure on spoken template maps to SpokenDidNotRun");

        var gate = new TemplateNoticeGate();
        Check(gate.TakeNotice(TemplateTakeOutcome.SavedUnavailable, delivered: true) == null, "saved unavailable template never shows notice");
        Check(gate.TakeNotice(TemplateTakeOutcome.SpokenDidNotRun, delivered: false) == null, "refused spoken template never shows notice");
        Check(gate.TakeNotice(TemplateTakeOutcome.SpokenDidNotRun, delivered: true) == TemplateAvailability.DidNotRunNotice, "delivered spoken template failure shows notice");
        Check(gate.TakeNotice(TemplateTakeOutcome.SavedReadyFailed, delivered: false) == null, "refused saved ready failure never shows notice or burns one-shot");
        Check(gate.TakeNotice(TemplateTakeOutcome.SavedReadyFailed, delivered: true) == TemplateAvailability.DidNotRunNotice, "first delivered saved ready failure shows notice");
        Check(gate.TakeNotice(TemplateTakeOutcome.SavedReadyFailed, delivered: true) == null, "second consecutive saved ready failure stays quiet");
        Check(gate.TakeNotice(TemplateTakeOutcome.Succeeded, delivered: true) == null, "working template take resets gate quietly");
        Check(gate.TakeNotice(TemplateTakeOutcome.SavedReadyFailed, delivered: true) == TemplateAvailability.DidNotRunNotice, "saved ready failure after working template shows notice again");
    }

    static async Task SoundChoices()
    {
        var choices = PFlow.Windows.RecordingSound.All;
        Check(choices.Select(c => c.Name).SequenceEqual(["Classic", "Soft chime", "Pop", "Tick", "Bell"]), "sound order");
        Check(choices.SelectMany(c => new[] { c.Start, c.End }).Order().SequenceEqual(
            Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "sounds"), "*.wav").Select(Path.GetFileName).Order()), "sound files match list");
        string folder = Directory.CreateTempSubdirectory().FullName;
        try {
            var store = new StateStore(folder);
            foreach (var choice in choices) {
                store.Preferences.RecordingSound = choice.Id; store.SavePreferences();
                Check(new StateStore(folder).Preferences.RecordingSound == choice.Id, "saved sound survives reopening");
                foreach (bool start in new[] { true, false }) {
                    var wave = PFlow.Windows.RecordingSound.Wave(choice.Id, start);
                    Check(wave.Length > 44 && wave.AsSpan(0, 4).SequenceEqual("RIFF"u8) && wave.Skip(44).Any(x => x != 0), "cue loads");
                }
            }
            Check(PFlow.Windows.RecordingSound.Resolve(null) == choices[0] && PFlow.Windows.RecordingSound.Resolve("unknown") == choices[0], "Classic fallback");
            foreach (bool start in new[] { true, false }) {
                var classic = PFlow.Windows.RecordingSound.Wave("classic", start);
                Check(PFlow.Windows.RecordingSound.Wave(null, start).SequenceEqual(classic)
                    && PFlow.Windows.RecordingSound.Wave("unknown", start).SequenceEqual(classic), "one Classic for all profiles");
            }
            var calls = new List<bool>();
            bool busy = false;
            var preview = new PFlow.Windows.SoundPreview(store.Preferences, () => busy, calls.Add);
            await preview.Play();
            Check(calls.SequenceEqual([true, false]), "one preview pair");
            calls.Clear(); store.Preferences.Sounds = false; await preview.Play();
            store.Preferences.Sounds = true; busy = true; await preview.Play();
            Check(calls.Count == 0, "no preview while off or busy");
            busy = false;
            var play = preview.Play(); preview.Cancel(); await play;
            Check(calls.SequenceEqual([true]), "recording cancels pending end");
            calls.Clear(); play = preview.Play(); store.Preferences.Sounds = false; await play;
            Check(calls.SequenceEqual([true]), "Off suppresses pending end");
        } finally { Directory.Delete(folder, true); }
    }

    static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); checks++; }
}
