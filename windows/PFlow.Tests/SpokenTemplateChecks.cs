using PFlow.Core;

static class SpokenTemplateChecks
{
    public static void Run()
    {
        void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
        DictationTemplate Make(string name, params string[] triggers) => new() { Name = name, VoiceTriggers = triggers.ToList(), Sections = [new() { Title = "Notes" }] };
        var general = DictationTemplate.GeneralNotes();
        var detailed = Make("Detailed notes"); var tuning = Make("Fine tuning note");
        var force = Make("Use of force report", "force");
        var all = new[] { general, detailed, tuning, force };
        const string body = "Call Sam about the roof.";
        foreach (string opening in new[] { "Template notes.", "Template notes", "template, notes,", "Template: Notes.", "Template: note.", "Template note", "TEMPLATE NOTES:", "Template. Notes.", "  Template —notes.", "Template general.", "Template general notes.", "Template General Note,", "Template the general notes.", "Template general-notes.", "Templar notes.", "Templet notes." })
            Check("Mac opening " + opening, TemplateCommand.Parse(opening + " " + body, [general]) is { } c && c.Template.Id == general.Id && c.Text == body);
        foreach (var (opening, expected) in new[] { ("Template note.", general), ("Template notes.", general), ("Template general.", general), ("Template general notes.", general), ("Template detailed.", detailed), ("Template detailed notes.", detailed), ("Template tuning note.", tuning), ("Template tuning.", tuning), ("Template fine tuning note.", tuning), ("Template fine-tuning notes,", tuning), ("Template, the tuning note:", tuning) })
            foreach (var order in new[] { all, all.Reverse().ToArray() })
                Check("closest template " + opening, TemplateCommand.Parse(opening + " " + body, order) is { } c && c.Template.Id == expected.Id && c.Text == body);
        foreach (var (source, expected, rest) in new[] {
            ("Template notes detailed inspection of the roof.", general, "Detailed inspection of the roof."),
            ("Template notes fine weather today.", general, "Fine weather today."),
            ("Template general notes detailed plans.", general, "Detailed plans."),
            ("Template tuning note general update.", tuning, "General update."),
            ("Template notes general update.", general, "General update."),
            ("Template notes General Motors called about the recall.", general, "General Motors called about the recall."),
            ("Template notes general Smith arrived at noon.", general, "General Smith arrived at noon."),
            ("Template force report the suspect ran.", force, "The suspect ran."),
            ("Template force report use of force was necessary.", force, "Use of force was necessary."),
            ("Template detailed notes fine.", detailed, "Fine."),
            ("Template notes the roof leaks again.", general, "The roof leaks again."),
            ("Template notes the layout is wrong.", general, "The layout is wrong."),
            ("Template notes a template for the roof is ready.", general, "A template for the roof is ready."),
            ("Template notes layout of the yard is done.", general, "Of the yard is done."),
            ("Template notes the general is here.", general, "The general is here."),
            ("Template notes roof general inspection.", general, "Roof general inspection."),
            
            ("Template notes iPhone sales were flat.", general, "iPhone sales were flat."),
            ("Template notes pH was 7.", general, "pH was 7."),
            ("Template notes template is ready.", general, "Template is ready.") })
            Check("narrative boundary " + source, TemplateCommand.Parse(source, all) is { } c && c.Template.Id == expected.Id && c.Text == rest);
        var summary = Make("Short summary", "notes summary");
        Check("explicit voice phrase selects template", TemplateCommand.Parse("Template notes summary. " + body, [general, summary]) is { } trigger && trigger.Template.Id == summary.Id && trigger.Text == body);
        Check("trigger does not extend out of order", TemplateCommand.Parse("Template notes short. " + body, [general, summary])?.Template.Id == general.Id);
        Check("another name middle stays narrative", TemplateCommand.Parse("Template notes summary of the call was short.", [general, Make("Meeting notes summary")]) is { } middle && middle.Template.Id == general.Id && middle.Text == "Summary of the call was short.");
        var notes = Make("Notes");
        Check("whole name wins", TemplateCommand.Parse("Template notes. " + body, [general, notes]) is { } whole && whole.Template.Id == notes.Id && whole.Text == body);
        var twin = Make("Meeting notes");
        Check("equal candidates do not switch", TemplateCommand.Parse("Template notes. " + body, [Make("Field notes"), twin]) == null);
        Check("specific name resolves tie", TemplateCommand.Parse("Template meeting. " + body, [general, twin])?.Template.Id == twin.Id);
        foreach (string ordinary in new[] { "Templates are useful for reports.", "Template matching finds the logo.", "The template notes are in the drawer.", "I said template notes yesterday.", "Template", "Template.", "Notes template.", "Template notebook for Sam.", "Template notesy.", "These notes are for Sam. Template notes.", "Call Sam about the roof.", "Templates. Note that the logo must be centered.", "Templates notes are in the drawer.", "Temple notes from Sunday's service.", "Template the.", "Template banana." })
            Check("ordinary speech kept " + ordinary, TemplateCommand.Parse(ordinary + " " + body, [general, Make("Field notes")]) == null);
        foreach (string opening in new[] { "Template notes.", "Template notes", "Template tuning note." })
            Check("command alone has no body " + opening, TemplateCommand.Parse(opening, all)?.Text == "");
        foreach (string after in new[] { "-5 degrees was recorded.", ".5 grams were found.", "-.5 degrees was recorded.", ",5 grams were found." })
            foreach (string separator in new[] { ". ", ": ", " " })
                Check("number retained " + separator + after, TemplateCommand.Parse("Template notes" + separator + after, [general])?.Text == after);
        var level = Make("Level 5");
        foreach (string number in new[] { "-5", "−5", "–5", "+5", "-.5", ".5", ",5" })
            Check("numeric name narrative boundary " + number, TemplateCommand.Parse("Template level 5. " + number + " degrees was recorded.", [level]) is { } measurement && measurement.Template.Id == level.Id && measurement.Text == number + " degrees was recorded.");
        foreach (string phrase in new[] { "Template General notes.", "Template notes." })
            Check("page example or existing opening " + phrase, TemplateCommand.Parse(phrase + " " + body, [general]) is { } c && c.Template.Id == general.Id && c.Text == body);
        foreach (string narration in new[] { "This is a report. It covers Monday.", "Use the notes. They are on my desk.", "This is General notes.", "Write as General notes.", "Format as General notes.", "Use the notes from Monday to call Sam.", "This is a report on the roof.", "Write this as an email to Sam about the roof.", "Use notes from the meeting.", "Please format this as a report about rain.", "This is an email from Sam.", "Use notes, then call Sam.", "Use notes .5 liters." })
            Check("ordinary opening retains every word " + narration, TemplateCommand.Parse(narration, [general, Make("Notes"), Make("Report"), Make("Email")]) == null);
        foreach (string opening in new[] { "Use General notes", "Use General notes!", "Use General notes?", "Use General notes…" })
            Check("retired Use stays narration " + opening, TemplateCommand.Parse(opening, [general]) == null);
        Check("Use full name stays narration", TemplateCommand.Parse("Use General notes. Call Sam about the roof.", [general]) == null);
        Check("Use voice phrase stays narration", TemplateCommand.Parse("Use force. Call Sam about the roof.", [force]) == null);
        Check("Use punctuation stays narration", TemplateCommand.Parse("Use General notes... Call Sam about the roof.", [general]) == null);
        Check("Template of stays narration", TemplateCommand.Parse("Template of the month goes to Sam.", [force]) == null);
        foreach (string apostrophe in new[] { "'", "’" })
            Check("Template possessive stays narration " + apostrophe, TemplateCommand.Parse("Template" + apostrophe + "s notes are in the drawer.", [Make("Sam's notes")]) == null);
        var follow = Make("Follow-up report"); var from = Make("Notes from site"); var about = Make("Notes about weather");
        var regressionCatalog = new[] { general, follow, from, about, force, tuning };
        foreach (string narration in new[] { "Template up on the wall needs updating.", "Template report is late again.", "Template from Monday is fine.", "Template about the roof is done.", "Template from last week is outdated.", "Template of the month goes to Sam.", "Template up.", "Template general.", "Template layout. Call Sam about the roof.", "Template general call Sam about the roof.", "Template tuning roof note inspection.", "Template-general settings apply.", "Template-notes are in the drawer.", "Template‑general settings apply.", "Template‑notes are in the drawer." })
            Check("structural narration " + narration, TemplateCommand.Parse(narration, regressionCatalog) == null);
        foreach (string opening in new[] { "Template general.", "Template General notes.", "Template notes.", "Template notes layout.", "Template general notes template." })
            Check("clear name or paused partial " + opening, TemplateCommand.Parse(opening + " " + body, regressionCatalog) is { } c && c.Template.Id == general.Id && c.Text == body);
        foreach (string opening in new[] { "Template follow up", "Template follow up.", "Template Follow-up report", "Template force" })
            Check("majority or voice alone " + opening, TemplateCommand.Parse(opening, regressionCatalog)?.Text == "");
        Check("partial pause with body", TemplateCommand.Parse("Template up. " + body, regressionCatalog)?.Template.Id == follow.Id);
        Check("article competing catalog", TemplateCommand.Parse("Template the general notes. " + body, [general, Make("End of the day")])?.Template.Id == general.Id);
        Check("possessive competing catalog", TemplateCommand.Parse("Template my notes. " + body, [general, Make("My daily log")])?.Template.Id == general.Id);
        Check("extended voice command alone", TemplateCommand.Parse("Template force report.", [force])?.Text == "");
        foreach (string narration in new[] { "Template level .5 degrees was recorded.", "Template level ,5 degrees was recorded.", "Template level -5 degrees was recorded.", "Template general.json is corrupt.", "Template report.pdf is late.", "Template report .5 liters is wrong." })
            Check("dot is not pause " + narration, TemplateCommand.Parse(narration, [general, level, follow]) == null);
        foreach (string dash in new[] { "—", "–" })
            Check("dash pause " + dash, TemplateCommand.Parse("Template general " + dash + " " + body, [general])?.Text == body);
        foreach (var (opening, name) in new[] { ("layout plan", "Site layout plan"), ("template review", "Daily template review") }) {
            var target = Make(name);
            Check("voice fragment cannot block majority " + opening, TemplateCommand.Parse("Template " + opening + ". " + body, [general, target]) is { } c && c.Template.Id == target.Id && c.Text == body);
        }
        foreach (string punctuation in new[] { ",", ":" })
            Check("punctuated competing article " + punctuation, TemplateCommand.Parse("Template" + punctuation + " the tuning note: " + body, [tuning, Make("End of the day")]) is { } c && c.Template.Id == tuning.Id && c.Text == body);
        foreach (string apostrophe in new[] { "'", "’" })
            Check("possessive is one word " + apostrophe, TemplateCommand.Parse("Template Sam" + apostrophe + "s are in the drawer.", [Make("Sam's notes")]) == null);
        Check("curly possessive full name", TemplateCommand.Parse("Template Sam’s notes. " + body, [Make("Sam's notes")])?.Text == body);
        Check("paused partial allows numeric dictation", TemplateCommand.Parse("Template general. 5 calls were made.", [general])?.Text == "5 calls were made.");
        Check("repeated name words count once", TemplateCommand.Parse("Template one is enough.", [Make("One on one")]) == null);
        string directory = Path.Combine(Path.GetTempPath(), "pflow-template-choice-" + Guid.NewGuid());
        try {
            var fresh = new StateStore(directory); var example = fresh.Preferences.Templates.Single();
            Check("fresh visible example and plain default", example.Name == "General notes" && fresh.Preferences.ActiveTemplateId == null);
            fresh.Preferences.ActiveTemplateId = example.Id; fresh.SavePreferences();
            var update = new StateStore(directory);
            Check("0.1.38 selected template persists", update.Preferences.ActiveTemplateId == example.Id && update.Preferences.Templates.Single().Id == example.Id);
            update.Preferences.ActiveTemplateId = null; update.SavePreferences();
            Check("plain choice persists", new StateStore(directory).Preferences.ActiveTemplateId == null);
        } finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
