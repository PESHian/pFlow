import Testing
@testable import PFlow

/// "Template" first, then a word or two of the template's name (owner 2026-11-07): the closest template wins.
struct SpokenTemplateCommandTests {
    private let body = " Call Sam about the roof."
    private func template(_ name: String, spoken: String? = nil) -> DictationTemplate {
        var made = DictationTemplate(name: name, sections: [ReportSection(title: "Notes")])
        made.spokenName = spoken
        return made
    }

    @Test func templateAndAWordOfTheNamePicksItHoweverAppleSpeechWritesIt() throws {
        let general = DictationTemplate.general
        #expect(general.sayName == "notes")
        for opening in ["Template notes.", "Template notes", "template, notes,", "Template: Notes.", "Template: note.",
                        "Template note", "TEMPLATE NOTES:", "Template. Notes.", "  Template —notes.", "Template general.",
                        "Template general notes.", "Template General Note,", "Template the general notes.", "Template general-notes."] {
            let route = try #require(SpokenTemplateCommand.parse(opening + body, templates: [general]), "\(opening)")
            #expect(route.template.id == general.id)
            #expect(route.text == "Call Sam about the roof.", "\(opening)")
        }
        // No pause after the name: the dictation still starts its own sentence.
        #expect(SpokenTemplateCommand.parse("Template notes call Sam about the roof.", templates: [general])?.text
                == "Call Sam about the roof.")
        #expect(SpokenTemplateCommand.parse("Template notes the roof leaks again.", templates: [general])?.text
                == "The roof leaks again.", "a small word after the name is the dictation's")
        // Never a word that has a capital in it already.
        #expect(SpokenTemplateCommand.parse("Template notes iPhone sales were flat.", templates: [general])?.text == "iPhone sales were flat.")
        #expect(SpokenTemplateCommand.parse("Template notes pH was 7.", templates: [general])?.text == "pH was 7.")
    }

    /// After a whole name, words that sit in the middle of another template's name are the dictation's.
    @Test func anotherNamesMiddleDoesNotTakeTheCommand() throws {
        let general = DictationTemplate.general
        let meeting = template("Meeting notes summary")
        let route = try #require(SpokenTemplateCommand.parse("Template notes summary of the call was short.", templates: [general, meeting]))
        #expect(route.template.id == general.id)
        #expect(route.text == "Summary of the call was short.")
    }

    @Test func theClosestTemplateWinsTheOwnersExamples() throws {
        let general = DictationTemplate.general
        let detailed = template("Detailed notes")
        let tuning = template("Fine tuning note")
        var force = template("Use of force report")
        force.spokenName = "force"
        let all = [general, detailed, tuning, force]
        for (said, expected) in [("Template note.", general), ("Template notes.", general), ("Template general.", general),
                                 ("Template general notes.", general), ("Template detailed.", detailed),
                                 ("Template detailed notes.", detailed), ("Template tuning note.", tuning),
                                 ("Template tuning.", tuning), ("Template fine tuning note.", tuning),
                                 ("Template fine-tuning notes,", tuning), ("Template, the tuning note:", tuning)] {
            let route = try #require(SpokenTemplateCommand.parse(said + body, templates: all), "\(said)")
            #expect(route.template.id == expected.id, "\(said)")
            #expect(route.text == "Call Sam about the roof.", "\(said)")
        }
        // No pause after a whole name: a next word of another template's name is the dictation's (review 2026-11-07).
        for (said, expected, rest) in [("Template notes detailed inspection of the roof.", general, "Detailed inspection of the roof."),
                                       ("Template notes fine weather today.", general, "Fine weather today."),
                                       ("Template general notes detailed plans.", general, "Detailed plans."),
                                       ("Template tuning note general update.", tuning, "General update."),
                                       // Named whole by "notes": a word of its name after that is the dictation's (review 2026-11-11).
                                       ("Template notes general update.", general, "General update."),
                                       ("Template notes General Motors called about the recall.", general, "General Motors called about the recall."),
                                       ("Template notes general Smith arrived at noon.", general, "General Smith arrived at noon."),
                                       // A spoken name inside the name: the words after it in the name's order still name it.
                                       ("Template force report the suspect ran.", force, "The suspect ran."),
                                       ("Template force report use of force was necessary.", force, "Use of force was necessary."),
                                       ("Template detailed notes fine.", detailed, "Fine.")] {
            let route = try #require(SpokenTemplateCommand.parse(said, templates: all), "\(said)")
            #expect(route.template.id == expected.id, "\(said)")
            #expect(route.text == rest, "\(said)")
        }
        // The order they are listed in never decides.
        #expect(SpokenTemplateCommand.parse("Template tuning note." + body, templates: all.reversed())?.template.id == tuning.id)
        #expect(SpokenTemplateCommand.parse("Template note." + body, templates: all.reversed())?.template.id == general.id)
    }

    @Test func aSpokenNameThatStartsWithAnotherOnesNameStillPicksIt() throws {
        let general = DictationTemplate.general
        let summary = template("Short summary", spoken: "notes summary")
        let route = try #require(SpokenTemplateCommand.parse("Template notes summary." + body, templates: [general, summary]))
        #expect(route.template.id == summary.id)
        #expect(route.text == "Call Sam about the roof.")
        #expect(SpokenTemplateCommand.phrase(for: summary, among: [general, summary]) == "notes summary")
        #expect(SpokenTemplateCommand.parse("Template notes short." + body, templates: [general, summary])?.template.id == general.id,
                "not in its order: the dictation's")
    }

    @Test func aSpokenNameOfItsOwnPicksItAndAWholeNameBeatsPartOfOne() throws {
        let general = DictationTemplate.general
        let scrum = template("Daily scrum", spoken: "standup")
        let notes = template("Notes")
        for (said, expected) in [("Template standup.", scrum), ("Template daily.", scrum), ("Template scrum.", scrum),
                                 ("Template notes.", notes), ("Template general notes.", general), ("Template general.", general)] {
            #expect(SpokenTemplateCommand.parse(said + body, templates: [general, scrum, notes])?.template.id == expected.id, "\(said)")
        }
    }

    @Test func ordinarySentencesNeverSwitch() {
        let all = [DictationTemplate.general, template("Field notes")]
        for ordinary in ["Templates are useful for reports.", "Template matching finds the logo.", "The template notes are in the drawer.",
                         "I said template notes yesterday.", "Template", "Template.", "Notes template.", "Template notebook for Sam.",
                         "Template notesy.", "Use the notes from Tuesday's meeting.", "These notes are for Sam. Template notes.",
                         "Call Sam about the roof.", "This is a note for Sam.", "This is notes from the call.",
                         "Templates. Note that the logo must be centered.", "Templates notes are in the drawer.",
                         "Temple notes from Sunday's service.", "Template the.",
                         // Only "Template" picks one now (owner 2026-11-07): the older phrases are plain dictation.
                         "This is a general note.", "Use the general notes template.", "Write this as general notes."] {
            #expect(SpokenTemplateCommand.parse(ordinary + body, templates: all) == nil, "\(ordinary)")
        }
    }

    @Test func theLogSaysWhatTheStartOfTheTakeWasWithoutTheWords() {
        let general = DictationTemplate.general
        let twin = template("Meeting notes", spoken: "Notes")
        #expect(SpokenTemplateCommand.lookup("Template notes." + body, templates: [general]).finding == .found)
        #expect(SpokenTemplateCommand.lookup("Template banana." + body, templates: [general]).finding == .unknownName)
        #expect(SpokenTemplateCommand.lookup("Template notes." + body, templates: [general, twin]).finding == .twoTemplates)
        #expect(SpokenTemplateCommand.lookup("Template notes." + body, templates: [general, twin]).command == nil)
        #expect(SpokenTemplateCommand.lookup("Template meeting." + body, templates: [general, twin]).command?.template.id == twin.id)
        #expect(SpokenTemplateCommand.lookup("Call Sam.", templates: [general]).finding == .none)
        #expect(SpokenTemplateCommand.lookup("Use the general notes template." + body, templates: [general]).finding == .none)
        for line in [SpokenTemplateCommand.Finding.found, .unknownName, .twoTemplates, .none].map({ $0.logLine.description }) {
            #expect(!line.contains("notes") && !line.contains("Sam"))
        }
    }

    @Test func onlyTheCommandLeavesNoTextAndNumbersAfterItStay() throws {
        let general = DictationTemplate.general
        #expect(SpokenTemplateCommand.parse("Template notes.", templates: [general])?.text == "")
        #expect(SpokenTemplateCommand.parse("Template notes", templates: [general])?.text == "")
        #expect(SpokenTemplateCommand.parse("Template tuning note.", templates: [general, template("Fine tuning note")])?.text == "")
        for after in ["-5 degrees was recorded.", ".5 grams were found.", "-.5 degrees was recorded.", ",5 grams were found."] {
            for separator in [". ", ": ", " "] {
                #expect(SpokenTemplateCommand.parse("Template notes" + separator + after, templates: [general])?.text == after,
                        "\(separator)\(after)")
            }
        }
    }

    @Test func whatTheTemplatesScreenSaysToSay() {
        let general = DictationTemplate.general
        let detailed = template("Detailed notes")
        let notes = template("Notes")
        #expect(SpokenTemplateCommand.phrase(for: general, among: [general, detailed]) == "notes")
        #expect(SpokenTemplateCommand.phrase(for: detailed, among: [general, detailed]) == "detailed notes")
        // "Template notes" picks the template called Notes: General notes is still said by its whole name.
        #expect(SpokenTemplateCommand.phrase(for: notes, among: [general, notes]) == "notes")
        #expect(SpokenTemplateCommand.phrase(for: general, among: [general, notes]) == "general notes")
        // Two with the same words: neither can be picked, and the screen says so.
        let copy = template("General notes")
        #expect(SpokenTemplateCommand.phrase(for: general, among: [general, copy]) == nil)
        #expect(SpokenTemplateCommand.phrase(for: copy, among: [general, copy]) == nil)
        #expect(SpokenTemplateCommand.phrase(for: template(" "), among: []) == nil)
    }

    @Test func generalNotesSavedBy0321AnswersToNotesAndOthersToTheirName() {
        var saved = DictationTemplate.general
        saved.spokenName = nil
        #expect(saved.sayName == "notes")
        #expect(template("Field notes").sayName == "field notes")
        #expect(template("Police report", spoken: "  ").sayName == "police report")
    }

    @Test func noteOrNotesBoxOrBoxesButNeverAnotherWord() {
        #expect(SpokenTemplateCommand.sameWord("note", "notes"))
        #expect(SpokenTemplateCommand.sameWord("box", "boxes"))
        #expect(SpokenTemplateCommand.sameWord("bus", "buses"))
        #expect(!SpokenTemplateCommand.sameWord("notes", "notesy"))
        #expect(!SpokenTemplateCommand.sameWord("note", "notebook"))
        #expect(!SpokenTemplateCommand.sameWord("is", "i"))
    }
}

/// Apple Speech's own output (SpeechTranscriber on the Mac host) for fictional recordings in five
/// voices (Samantha, Eddy, Flo, Reed, Daniel) of "Template notes.", "Template: notes,", "Template
/// note." and the command alone (2026-11-03). Every one picks General notes.
struct RealAppleSpeechTemplateCommandTests {
    private let body = "Sam called about the roof leak on Tuesday. He wants a quote by Friday, and we should order shingles next week."

    @Test func everyCommandAsAppleSpeechWroteItPicksGeneralNotes() throws {
        let general = DictationTemplate.general
        for heard in ["Template notes, ", "Template notes. ", "Template, notes, ", "Template note, ", "Templar notes, "] {
            let route = try #require(SpokenTemplateCommand.parse(heard + body, templates: [general]), "\(heard)")
            #expect(route.template.id == general.id)
            #expect(route.text == body, "\(heard)")
        }
        #expect(SpokenTemplateCommand.parse("Template notes.", templates: [general])?.text == "")
    }
}
