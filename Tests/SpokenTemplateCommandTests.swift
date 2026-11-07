import Testing
@testable import Yap

struct SpokenTemplateCommandTests {
    @Test func theGeneralTemplateIsPickedByItsNameAndPhrasesButNotByOrdinaryWords() throws {
        let general = DictationTemplate.general
        for opening in ["Use the general notes template.", "Write this as general notes.", "This is general notes.",
                        "Use the notes layout.", "Write this as the notes layout."] {
            let route = try #require(SpokenTemplateCommand.parse(opening + " Call Sam about the roof.", templates: [general]))
            #expect(route.template.id == general.id)
            #expect(route.text == "Call Sam about the roof.")
        }
        #expect(SpokenTemplateCommand.parse("These notes are for Sam. Use the general notes template.", templates: [general]) == nil)
        for ordinary in ["Use the notes from Tuesday's meeting to draft the reply.", "Write the notes up before Friday.",
                         "Write this as notes for Sam.", "This is notes from the call.",
                         "Write quick notes for the meeting and send them to Sam.", "Use quick notes when you call the client.",
                         "Format the notes template so it has three columns.", "Use notes to plan the trip."] {
            #expect(SpokenTemplateCommand.parse(ordinary, templates: [general]) == nil, "\(ordinary)")
        }
    }
    @Test func understandsNaturalReportRequestsAndKeepsTheNarration() throws {
        let template = DictationTemplate.policeReport
        for opening in ["This is a police report. So use the police report template.",
                        "This is a police report, so use the police report template.",
                        "This is an initial report, and use the police report template.",
                        "Use the police report template.", "Please use the initial report template.",
                        "This is a police report."] {
            let route = try #require(SpokenTemplateCommand.parse(opening + " Officer Pesh arrived. No staff were injured.", templates: [template]))
            #expect(route.template.id == template.id)
            #expect(route.text == "Officer Pesh arrived. No staff were injured.")
        }
        let route = try #require(SpokenTemplateCommand.parse("This is a police report. So use the police report template. -.5 grams were found.", templates: [template]))
        #expect(route.text == "-.5 grams were found.")
        #expect(SpokenTemplateCommand.parse("The witness said this is a police report. Use the police report template.", templates: [template]) == nil)
        #expect(SpokenTemplateCommand.parse("This is a police reporter speaking.", templates: [template]) == nil)
    }
    @Test func routesInitialSupplementFollowUpAndCustomNamesAndRemovesOnlyThePrefix() throws {
        let initial = DictationTemplate.policeReport
        let supplement = DictationTemplate.supplement
        let followup = DictationTemplate.followUp
        let custom = DictationTemplate(name: "Field notes", sections: [ReportSection(title: "Notes")])
        let all = [initial, supplement, followup, custom]
        for (phrase, expected) in [("Write this as an initial report. Officer Pesh arrived.", initial),
                                   ("Please write this as a supplement: Officer Pesh arrived.", supplement),
                                   ("Format this as a follow up, Officer Pesh arrived.", followup),
                                   ("Write this as field notes. Officer Pesh arrived.", custom)] {
            let route = try #require(SpokenTemplateCommand.parse(phrase, templates: all))
            #expect(route.template.id == expected.id)
            #expect(route.text == "Officer Pesh arrived.")
        }
        #expect(SpokenTemplateCommand.parse("Write this as a supplement.", templates: all)?.text == "")
        for body in ["-5 degrees was recorded.", ".5 grams were found.", "+5 degrees was recorded.", "- 5 degrees was recorded.",
                     "-.5 degrees was recorded.", "- .5 degrees was recorded.", "–.5 degrees was recorded.", "-,5 degrees was recorded.", ",5 grams were found."] {
            for separator in [". ", ": ", " "] {
                let route = try #require(SpokenTemplateCommand.parse("Write this as an initial report" + separator + body, templates: all))
                #expect(route.text == body)
            }
        }
    }

    @Test func doesNotInterpretMidNarrativeMentionsOrAmbiguousCommands() {
        let first = DictationTemplate.policeReport
        var duplicate = DictationTemplate.policeReport
        duplicate.name = "Another report"
        #expect(SpokenTemplateCommand.parse("I asked him to write this as an initial report.", templates: [first]) == nil)
        #expect(SpokenTemplateCommand.parse("Write this as an initial reporter arrived.", templates: [first]) == nil)
        #expect(SpokenTemplateCommand.parse("Write this as an initial report. Details.", templates: [first, duplicate]) == nil)
    }
}

/// "Template <spoken name>" at the start of a take, the way pFlow 0.3.22 shows it (owner 2026-11-03).
struct TemplateWordCommandTests {
    private let body = " Call Sam about the roof."

    @Test func templateAndTheSpokenNamePickItHoweverAppleSpeechWritesIt() throws {
        let general = DictationTemplate.general
        #expect(general.sayName == "notes")
        for opening in ["Template notes.", "Template notes", "template, notes,", "Template: Notes.", "Template: note.",
                        "Template note", "TEMPLATE NOTES:", "Template. Notes.", "  Template —notes."] {
            let route = try #require(SpokenTemplateCommand.parse(opening + body, templates: [general]), "\(opening)")
            #expect(route.template.id == general.id)
            #expect(route.text == "Call Sam about the roof.", "\(opening)")
        }
        // No pause after the name: the dictation still starts its own sentence.
        #expect(SpokenTemplateCommand.parse("Template notes call Sam about the roof.", templates: [general])?.text
                == "Call Sam about the roof.")
        // Never a word that has a capital in it already.
        #expect(SpokenTemplateCommand.parse("Template notes iPhone sales were flat.", templates: [general])?.text == "iPhone sales were flat.")
        #expect(SpokenTemplateCommand.parse("Template notes pH was 7.", templates: [general])?.text == "pH was 7.")
    }

    @Test func generalNotesSavedBy0321AnswersToNotesAndOtherTemplatesToTheirName() throws {
        var saved = DictationTemplate.general
        saved.spokenName = nil
        #expect(saved.sayName == "notes")
        let field = DictationTemplate(name: "Field notes", sections: [ReportSection(title: "Notes")])
        #expect(field.sayName == "field notes")
        var police = DictationTemplate.policeReport
        police.spokenName = "  "
        #expect(police.sayName == "police report")
        police.spokenName = "police"
        for (opening, expected) in [("Template field notes.", field), ("Template field note,", field), ("Template: Police.", police),
                                    ("Template notes.", saved)] {
            let route = try #require(SpokenTemplateCommand.parse(opening + body, templates: [saved, field, police]), "\(opening)")
            #expect(route.template.id == expected.id, "\(opening)")
            #expect(route.text == "Call Sam about the roof.")
        }
    }

    @Test func ordinarySentencesNeverSwitch() {
        let all = [DictationTemplate.general, DictationTemplate(name: "Field notes", sections: [ReportSection(title: "Notes")])]
        for ordinary in ["Templates are useful for reports.", "Template matching finds the logo.", "The template notes are in the drawer.",
                         "I said template notes yesterday.", "Template", "Template.", "Notes template.", "Template notebook for Sam.",
                         "Template notesy.", "Use the notes from Tuesday's meeting.", "These notes are for Sam. Template notes.",
                         "Call Sam about the roof.", "This is a note for Sam.", "This is notes from the call.",
                         "Templates. Note that the logo must be centered.", "Templates notes are in the drawer."] {
            #expect(SpokenTemplateCommand.parse(ordinary, templates: all) == nil, "\(ordinary)")
        }
    }

    @Test func theLogSaysWhatTheStartOfTheTakeWasWithoutTheWords() {
        let general = DictationTemplate.general
        var twin = DictationTemplate(name: "Meeting notes", sections: [ReportSection(title: "Notes")])
        twin.spokenName = "Notes"
        #expect(SpokenTemplateCommand.lookup("Template notes." + body, templates: [general]).finding == .found)
        #expect(SpokenTemplateCommand.lookup("Use the general notes template." + body, templates: [general]).finding == .found)
        #expect(SpokenTemplateCommand.lookup("Template banana." + body, templates: [general]).finding == .unknownName)
        #expect(SpokenTemplateCommand.lookup("Template notes." + body, templates: [general, twin]).finding == .twoTemplates)
        #expect(SpokenTemplateCommand.lookup("Template notes." + body, templates: [general, twin]).command == nil)
        #expect(SpokenTemplateCommand.lookup("Call Sam.", templates: [general]).finding == .none)
        for line in [SpokenTemplateCommand.Finding.found, .unknownName, .twoTemplates, .none].map({ $0.logLine.description }) {
            #expect(!line.contains("notes") && !line.contains("Sam"))
        }
    }

    @Test func onlyTheCommandLeavesNoTextAndTheLongestSpokenNameWins() throws {
        let general = DictationTemplate.general
        var summary = DictationTemplate(name: "Short summary", sections: [ReportSection(title: "Summary")])
        summary.spokenName = "notes summary"
        #expect(SpokenTemplateCommand.parse("Template notes.", templates: [general])?.text == "")
        #expect(SpokenTemplateCommand.parse("Template notes", templates: [general])?.text == "")
        let route = try #require(SpokenTemplateCommand.parse("Template notes summary." + body, templates: [general, summary]))
        #expect(route.template.id == summary.id)
        #expect(route.text == "Call Sam about the roof.")
    }

    @Test func theOldPhraseWorksWithNoteOrNotesButOnlyBeforeTheWordTemplate() throws {
        let general = DictationTemplate.general
        for opening in ["Use the general note template.", "Use the General Notes template.", "use general note template,"] {
            let route = try #require(SpokenTemplateCommand.parse(opening + body, templates: [general]), "\(opening)")
            #expect(route.text == "Call Sam about the roof.")
        }
        #expect(SpokenTemplateCommand.parse("Use the general note about parking.", templates: [general]) == nil)
        // The owner, 2026-11-07: "This is a general note", then the narration.
        for opening in ["This is a general note.", "This is a general note,", "This is general note.", "this is a General Note:",
                        "This is general notes.", "Write this as a general note."] {
            let route = try #require(SpokenTemplateCommand.parse(opening + body, templates: [general]), "\(opening)")
            #expect(route.template.id == general.id)
            #expect(route.text == "Call Sam about the roof.", "\(opening)")
        }
    }

    @Test func spokenNamesThatATakeCannotTellApart() {
        #expect(SpokenTemplateCommand.sameSpokenName("Notes", "note"))
        #expect(SpokenTemplateCommand.sameSpokenName("field  notes", "Field-note"))
        #expect(!SpokenTemplateCommand.sameSpokenName("notes", "field notes"))
        #expect(!SpokenTemplateCommand.sameSpokenName("", ""))
        #expect(SpokenTemplateCommand.sameSpokenName("box", "Boxes"), "a take says either, so it cannot tell them apart")
    }
}

/// Apple Speech's own output (SpeechTranscriber on the Mac host, 2026-11-03) for fictional recordings in
/// five voices (Samantha, Eddy, Flo, Reed, Daniel) of "Use the general notes template.", "Template notes.",
/// "Template: notes,", "Template note." and the command alone. Every one picks General notes.
struct RealAppleSpeechTemplateCommandTests {
    private let body = "Sam called about the roof leak on Tuesday. He wants a quote by Friday, and we should order shingles next week."

    @Test func everyCommandAsAppleSpeechWroteItPicksGeneralNotes() throws {
        let general = DictationTemplate.general
        for heard in ["Use the general notes template. ", "Use the general notes template ", "Template notes, ", "Template notes. ",
                      "Template, notes, ", "Template note, ", "Templar notes, "] {
            let route = try #require(SpokenTemplateCommand.parse(heard + body, templates: [general]), "\(heard)")
            #expect(route.template.id == general.id)
            #expect(route.text == body, "\(heard)")
        }
        #expect(SpokenTemplateCommand.parse("Template notes.", templates: [general])?.text == "")
        #expect(SpokenTemplateCommand.parse("Temple notes from Sunday's service.", templates: [general]) == nil)
    }
}
