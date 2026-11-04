import Foundation
import Testing
@testable import Yap

@MainActor
struct TemplateTests {
    @Test func fullNarrationSurvivesIncompleteGeneratedFieldsAndSummariesStaySummaries() {
        let source = "My name is Morgan Lee. My badge is 4321. No staff were injured."
        let template = DictationTemplate(name: "Report", sections: [
            ReportSection(title: "Synopsis", summarize: true),
            ReportSection(title: "Narrative", includeFullDictation: true)])
        let result = template.render(["No staff were injured.", "The model omitted the officer."], source: source)
        #expect(result == "Synopsis\nNo staff were injured.\n\nNarrative\n" + source)
        let summary = DictationTemplate(name: "Summary", sections: [ReportSection(title: "Synopsis", summarize: true)])
        #expect(summary.render(["No staff were injured."], source: source) == "Synopsis\nNo staff were injured.")
    }

    @Test func anUpdateKeepsEveryChangedTemplateExactlyAsSaved() throws {
        var legacy = DictationTemplate.policeReport
        legacy.sections[3].includeFullDictation = nil
        legacy.sections[0].instructions = "The reporting officer's name and role, only if stated."
        let encoded = try JSONEncoder().encode(legacy)
        #expect(try JSONDecoder().decode(DictationTemplate.self, from: encoded).sections[3].includeFullDictation == nil)
        let scratch = ScratchDefaults("pflow.fullsource.test")
        defer { withExtendedLifetime(scratch) {} }
        let defaults = scratch.defaults
        var custom = DictationTemplate.supplement
        custom.sections[3].includeFullDictation = false
        var summarized = DictationTemplate.followUp
        summarized.sections[3].includeFullDictation = nil
        summarized.sections[3].summarize = true
        var bulleted = DictationTemplate.policeReport
        bulleted.sections[3].includeFullDictation = nil
        bulleted.sections[3].bullets = true
        var oneWord = DictationTemplate.policeReport
        oneWord.instructions += " Use plain words."
        var bold = DictationTemplate.followUp
        bold.boldHeadings = true
        defaults.set(try JSONEncoder().encode([legacy, custom, summarized, bulleted, oneWord, bold]), forKey: "pflow.templates")
        defaults.set(custom.id.uuidString, forKey: "pflow.template.active")
        let store = TemplateStore(defaults: defaults)
        #expect(Array(store.templates.dropLast()) == [custom, summarized, bulleted, oneWord, bold], "only the untouched older example goes")
        #expect(store.templates.last?.name == "General notes")
        #expect(store.active == custom)
        #expect(TemplateStore(defaults: defaults).templates == store.templates)
    }
    @Test func anUpdateRemovesTheUntouchedReportExamplesAndAddsGeneralNotesOnce() throws {
        let scratch = ScratchDefaults("pflow.template.migration")
        defer { withExtendedLifetime(scratch) {} }
        let defaults = scratch.defaults
        let custom = DictationTemplate(name: "My report", sections: [ReportSection(title: "My facts")])
        var oldest = DictationTemplate.followUp
        oldest.voiceTriggers = nil
        oldest.sections[3].includeFullDictation = nil
        oldest.sections[0].instructions = "The reporting officer's name and role, only if stated."
        let police = DictationTemplate.policeReport
        defaults.set(try JSONEncoder().encode([police, custom, .supplement, oldest]), forKey: "pflow.templates")
        defaults.set(police.id.uuidString, forKey: "pflow.template.active")
        let updated = TemplateStore(defaults: defaults)
        #expect(updated.templates.map(\.name) == ["My report", "General notes"])
        #expect(updated.templates.first == custom)
        #expect(updated.active == nil, "the removed example was the one in use: back to plain dictation")
        #expect(defaults.string(forKey: "pflow.template.active") == nil)
        let general = try #require(updated.templates.last)
        #expect(TemplateStore(defaults: defaults).templates == [custom, general], "General notes keeps its ID")
        updated.remove(general.id)
        #expect(TemplateStore(defaults: defaults).templates == [custom], "removed once, never added back")
        // pFlow 0.3.20 adds its report examples while this is unset.
        #expect(defaults.integer(forKey: "pflow.templates.voiceCatalog") == 1)
    }
    @Test func anUpdateNeverAddsASecondGeneralNotes() throws {
        let scratch = ScratchDefaults("pflow.template.samename")
        defer { withExtendedLifetime(scratch) {} }
        let defaults = scratch.defaults
        let mine = DictationTemplate(name: "general notes", sections: [ReportSection(title: "Mine")])
        defaults.set(try JSONEncoder().encode([mine]), forKey: "pflow.templates")
        #expect(TemplateStore(defaults: defaults).templates == [mine])
    }
    @Test func theExampleUsesEveryTemplateOption() {
        let general = DictationTemplate.general
        #expect(!general.title.isEmpty && !general.instructions.isEmpty)
        #expect(general.headingStyle != .plain)
        #expect(general.boldHeadings == true)
        #expect(!general.missingText.isEmpty && general.missingText != DictationTemplate(name: "x", sections: []).missingText)
        #expect(!(general.voiceTriggers ?? []).isEmpty)
        #expect(general.sections.contains { $0.summarize })
        #expect(general.sections.contains { $0.bullets })
        #expect(general.sections.contains { $0.includeFullDictation == true })
        #expect(general.sections.allSatisfy { !$0.instructions.isEmpty })
        let report = general.render(["A roof leak.", "- Call Sam", "", ""], source: "Sam says the roof leaks. Call Sam.")
        #expect(report == "Notes\n\nSUMMARY\nA roof leak.\n\nKEY POINTS\n- Call Sam\n\nDETAILS\nSam says the roof leaks. Call Sam.\n\nNEXT STEPS\nNone mentioned.")
    }
    @Test func aNewInstallGetsOnlyTheGeneralTemplate() throws {
        let scratch = ScratchDefaults("pflow.template.fresh")
        defer { withExtendedLifetime(scratch) {} }
        let defaults = scratch.defaults
        let store = TemplateStore(defaults: defaults)
        #expect(store.templates.map(\.name) == ["General notes"])
        #expect(store.active == nil)
        let shipped = store.templates.map { template in
            ([template.name, template.title, template.instructions] + template.sections.flatMap { [$0.title, $0.instructions] })
                .joined(separator: " ")
        }.joined(separator: " ").lowercased()
        for word in ["police", "supplement", "follow", "incident", "officer", "evidence", "badge"] { #expect(!shipped.contains(word)) }
        #expect(defaults.integer(forKey: "pflow.templates.voiceCatalog") == 1)
        let general = try #require(store.templates.first)
        store.activeID = general.id
        let restarted = TemplateStore(defaults: defaults)
        #expect(restarted.templates == [general])
        #expect(restarted.active == general)
    }
    @Test func someoneWhoRemovedEveryTemplateGetsNoneBack() throws {
        let scratch = ScratchDefaults("pflow.template.none")
        defer { withExtendedLifetime(scratch) {} }
        let defaults = scratch.defaults
        let store = TemplateStore(defaults: defaults)
        store.remove(try #require(store.templates.first).id)
        #expect(TemplateStore(defaults: defaults).templates.isEmpty)
    }
    @Test func templatesPFlowCannotReadAreNeverWrittenOver() throws {
        let scratch = ScratchDefaults("pflow.template.unreadable")
        defer { withExtendedLifetime(scratch) {} }
        let defaults = scratch.defaults
        let unreadable = Data("not templates".utf8)
        defaults.set(unreadable, forKey: "pflow.templates")
        let store = TemplateStore(defaults: defaults)
        #expect(store.templates.isEmpty)
        #expect(defaults.data(forKey: "pflow.templates") == unreadable)
        #expect(defaults.data(forKey: "pflow.templates.unreadable") == unreadable)
        store.save(DictationTemplate(name: "Mine", sections: [ReportSection(title: "Facts")]))
        #expect(defaults.data(forKey: "pflow.templates.unreadable") == unreadable)
        #expect(TemplateStore(defaults: defaults).templates.map(\.name) == ["Mine"])
    }
    @Test func seededTemplateSelectionAndEditsSurviveRestart() throws {
        let scratch = ScratchDefaults("pflow.template.tests")
        defer { withExtendedLifetime(scratch) {} }
        let name = scratch.name
        let defaults = scratch.defaults
        let store = TemplateStore(defaults: defaults)
        var template = try #require(store.templates.first)
        store.activeID = template.id
        #expect(TemplateStore(defaults: defaults).active?.id == template.id)
        template.name = "My report"
        template.sections.swapAt(0, 2)
        template.headingStyle = .uppercase
        template.missingText = ""
        store.save(template)
        let restored = TemplateStore(defaults: defaults)
        #expect(restored.active == template)
        restored.remove(template.id)
        #expect(TemplateStore(defaults: defaults).active == nil)
    }

    @Test func rendersConfiguredOrderAndMissingFieldsWithoutInventingFacts() {
        var template = DictationTemplate(name: "Test", sections: [ReportSection(title: "Evidence"), ReportSection(title: "Officer")])
        template.headingStyle = .uppercase
        #expect(template.render(["A broken lock.", ""]) == "EVIDENCE\nA broken lock.\n\nOFFICER\nNot provided.")
        template.headingStyle = .markdown
        template.missingText = ""
        #expect(template.render(["One item", ""]).contains("## Officer\n"))
        #expect(TemplateFormatter.removeRepeatedHeading("Officer: Morgan Lee.", title: "Officer") == "Morgan Lee.")
        #expect(TemplateFormatter.removeRepeatedHeading("Officer Morgan Lee.", title: "Officer") == "Officer Morgan Lee.")
        let fields = [ReportSection(title: "Officer"), ReportSection(title: "Date")]
        #expect(TemplateFormatter.normalizeDrafts(["", "", ""], sections: fields) == ["", ""])
        #expect(TemplateFormatter.normalizeDrafts(["Morgan", "", ""], sections: fields) == nil)
    }

    @Test func reportGuardAllowsReorderedRepeatedDatesButRejectsNewNumbersAndUnrelatedAnswers() {
        let input = "Officer Morgan reported theft on October 15 at 14:30 near 12 Oak Street."
        #expect(TemplateFormatter.isGrounded(input: input, output: "October 15, 14:30. Officer Morgan reported theft near 12 Oak Street. At 14:30."))
        #expect(!TemplateFormatter.isGrounded(input: input, output: "Officer Morgan reported theft on October 16."))
        #expect(!TemplateFormatter.isGrounded(input: input, output: "Here is a joke about dancing elephants and flying bicycles."))
        #expect(!TemplateFormatter.isGrounded(input: "Speed was 45.6.", output: "Speed was 6.45."))
        #expect(!TemplateFormatter.isGrounded(input: "At 14:30.", output: "At 30:14."))
        #expect(!TemplateFormatter.isGrounded(input: "On 10/15/2026.", output: "On 15/10/2026."))
        #expect(!TemplateFormatter.isGrounded(input: "The value was -45.6.", output: "The value was 45.6."))
        #expect(TemplateFormatter.isGrounded(input: "Speed was 45.6 at 14:30.", output: "At 14:30, speed was 45.6. Speed was 45.6."))
        #expect(!TemplateFormatter.isGrounded(input: "Counts were 3, 500.", output: "Counts were 3,500."))
        #expect(!TemplateFormatter.isGrounded(input: "Value was 45,6.", output: "Value was 6,45."))
        #expect(!TemplateFormatter.isGrounded(input: "Value was .5.", output: "Value was 5."))
    }
}

@MainActor final class FakeFormatter: TemplateFormatting {
    var output: String? = "Narrative\nSenten was present."
    var receivedTemplates: [DictationTemplate] = []
    var receivedTexts: [String] = []
    func format(_ text: String, using template: DictationTemplate, vocabulary: [String]) async -> String? {
        receivedTemplates.append(template)
        receivedTexts.append(text)
        return output
    }
}

@MainActor
struct TemplateCoordinatorTests {
    @Test func naturalPoliceReportRequestFormatsOnlyTheNarration() async {
        let session = FakeSession()
        session.textToReturn = "This is a police report. So use the police report template. Officer Pesh arrived. No staff were injured."
        let template = DictationTemplate.policeReport
        let formatter = FakeFormatter()
        let injector = FakeInjector()
        let coordinator = makeCoordinator(session: session, injector: injector, formatter: formatter,
            availableTemplates: { [template] })
        await coordinator.toggle()
        await coordinator.finish()
        #expect(formatter.receivedTemplates == [template])
        #expect(formatter.receivedTexts == ["Officer Pesh arrived. No staff were injured."])
        #expect(injector.delivered == [formatter.output!])
    }
    @Test func spokenPrefixChoosesAReportAndDoesNotPasteTheCommand() async {
        let session = FakeSession()
        session.textToReturn = "Write this as a supplement. Officer Pesh arrived."
        let formatter = FakeFormatter()
        let injector = FakeInjector()
        let template = DictationTemplate.supplement
        let coordinator = makeCoordinator(session: session, injector: injector, formatter: formatter,
                                          availableTemplates: { [template] })
        await coordinator.toggle()
        await coordinator.finish()
        #expect(formatter.receivedTemplates == [template])
        #expect(injector.delivered == [formatter.output!])
    }

    @Test func commandAloneSelectsNextFormatWithoutPastingOrLosingIdleState() async {
        let session = FakeSession()
        session.textToReturn = "Write this as a follow up."
        let injector = FakeInjector()
        let template = DictationTemplate.followUp
        var selected: DictationTemplate?
        let coordinator = makeCoordinator(session: session, injector: injector,
            availableTemplates: { [template] }, selectTemplate: { selected = $0 })
        await coordinator.toggle()
        await coordinator.finish()
        #expect(selected == template)
        #expect(injector.delivered.isEmpty)
        #expect(coordinator.state == .idle)
    }
    @Test func capturesSelectedTemplateAtStartAndAppliesDictionaryAfterFormatting() async {
        let formatter = FakeFormatter()
        let injector = FakeInjector()
        let history = FakeHistory()
        let first = DictationTemplate.policeReport
        var selected: DictationTemplate? = first
        let coordinator = makeCoordinator(injector: injector, history: history,
            replacements: [.init(heard: "Senten", replacement: "Sinton")], formatter: formatter,
            activeTemplate: { selected })
        await coordinator.toggle()
        selected = nil
        await coordinator.finish()
        #expect(formatter.receivedTemplates == [first])
        #expect(injector.delivered == ["Narrative\nSinton was present."])
        #expect(history.saved == injector.delivered)
    }

    @Test func failedFormattingKeepsOriginalDictationAndPlainModeSkipsFormatter() async {
        let formatter = FakeFormatter()
        formatter.output = nil
        let injector = FakeInjector()
        var selected: DictationTemplate? = .policeReport
        let coordinator = makeCoordinator(injector: injector, formatter: formatter, activeTemplate: { selected })
        await coordinator.toggle()
        await coordinator.finish()
        #expect(injector.delivered == ["hello world"])
        #expect(formatter.receivedTemplates.count == 1)
        selected = nil
        await coordinator.toggle()
        await coordinator.finish()
        #expect(injector.delivered == ["hello world", "hello world"])
        #expect(formatter.receivedTemplates.count == 1)
    }
}

/// "Template notes" by voice (owner 2026-11-03): the capsule names the template while it formats,
/// a take that is only the command turns it on and says so, and the log says what happened (no words).
@MainActor
struct TemplateByVoiceCoordinatorTests {
    @Test func templateNotesFormatsTheRestAndTheCapsuleNamesIt() async {
        let session = FakeSession()
        session.textToReturn = "Template notes. Call Sam about the roof."
        let formatter = FakeFormatter()
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = makeCoordinator(session: session, injector: injector, hud: hud, formatter: formatter,
                                          availableTemplates: { [.general] })
        await coordinator.toggle()
        await coordinator.finish()
        #expect(formatter.receivedTemplates.map(\.name) == ["General notes"])
        #expect(formatter.receivedTexts == ["Call Sam about the roof."])
        #expect(injector.delivered == [formatter.output!])
        #expect(hud.templateNames == ["General notes"])
        #expect(hud.phases.contains(.cleaning))
        #expect(ReasonLog.recent.contains("spoken template command found"))
        #expect(ReasonLog.recent.contains("template take: chosen by voice"))
        #expect(ReasonLog.recent.contains("template formatting done"))
    }

    @Test func onlyTheCommandTurnsTheTemplateOnAndTheCapsuleSaysSoBriefly() async {
        let session = FakeSession()
        session.textToReturn = "Template: Notes."
        let injector = FakeInjector()
        let hud = FakeHUD()
        var selected: DictationTemplate?
        let coordinator = makeCoordinator(session: session, injector: injector, hud: hud,
                                          availableTemplates: { [.general] }, selectTemplate: { selected = $0 })
        await coordinator.toggle()
        await coordinator.finish()
        #expect(selected?.name == "General notes")
        #expect(injector.delivered.isEmpty)
        #expect(hud.templateNames == ["General notes"])
        #expect(hud.phases.last == .templateOn)
        #expect(hud.hideDelays.last == RecordingCoordinator.templateOnSeconds)
        #expect(coordinator.state == .idle)
    }

    @Test func theRoundButtonsTemplateIsNamedTooAndAFailedFormatIsLogged() async {
        let session = FakeSession()
        session.textToReturn = "Call Sam about the roof."
        let formatter = FakeFormatter()
        formatter.output = nil
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = makeCoordinator(session: session, injector: injector, hud: hud, formatter: formatter,
                                          activeTemplate: { .general }, availableTemplates: { [.general] })
        await coordinator.toggle()
        await coordinator.finish()
        #expect(hud.templateNames == ["General notes"])
        #expect(injector.delivered == ["Call Sam about the roof."])
        #expect(ReasonLog.recent.contains("no spoken template command"))
        #expect(ReasonLog.recent.contains("template take: the selected template"))
        #expect(ReasonLog.recent.contains("template formatting failed: the plain text goes in"))
    }

    @Test func anOrdinaryTakeNeverNamesATemplate() async {
        let session = FakeSession()
        session.textToReturn = "Templates are useful for reports."
        let formatter = FakeFormatter()
        let injector = FakeInjector()
        let hud = FakeHUD()
        let coordinator = makeCoordinator(session: session, injector: injector, hud: hud, formatter: formatter,
                                          availableTemplates: { [.general] })
        await coordinator.toggle()
        await coordinator.finish()
        #expect(formatter.receivedTemplates.isEmpty)
        #expect(hud.templateNames.isEmpty)
        #expect(injector.delivered == ["Templates are useful for reports."])
    }
}

