import SwiftUI

struct TemplatesView: View {
    @Environment(AppState.self) private var app
    var onBack: () -> Void

    var body: some View {
        TemplatesPage(store: app.templates, aboutYou: app.aboutYou, model: app.textModelAvailability, onBack: onBack)
    }
}

/// The Templates screen for a store (the app's, or a scratch one when its pictures are drawn).
struct TemplatesPage: View {
    let store: TemplateStore
    let aboutYou: AboutYouStore
    var model: TextModelAvailability = TextModelAvailability(supported: true, filesPresent: true, enabled: true)
    var onBack: () -> Void
    @State private var editing: DictationTemplate?
    @State private var editingAboutYou = false

    var body: some View {
        if editingAboutYou {
            AboutYouEditor(draft: aboutYou.profile, onSave: { aboutYou.save($0); editingAboutYou = false },
                           onCancel: { editingAboutYou = false })
        } else if let draft = editing {
            TemplateEditor(draft: draft, others: store.templates.filter { $0.id != draft.id }, aboutYouIsEmpty: !aboutYou.profile.hasDetails,
                           onSave: { store.save($0); editing = nil }, onCancel: { editing = nil })
                .id(draft.id)
        } else {
            VStack(spacing: 0) {
                PageHeader(title: "Templates", onBack: onBack)
                ScrollView {
                    VStack(alignment: .leading, spacing: Theme.cardInset) {
                        Text("In use: \(store.active?.name ?? "Plain dictation")")
                            .font(.system(size: 12, weight: .semibold))
                        Text("Choose how your next dictations are formatted. The selected template stays active until you change it.")
                            .font(.system(size: 12)).foregroundStyle(.secondary)
                        VoiceTip(example: store.templates.lazy
                            .compactMap { SpokenTemplateCommand.phrase(for: $0, among: store.templates) }.first ?? DictationTemplate.generalSpokenName)
                        AboutYouCard(profile: aboutYou.profile) { editingAboutYou = true }
                        Button { store.activeID = nil } label: {
                            Label("Plain dictation", systemImage: store.active == nil ? "checkmark.circle.fill" : "circle")
                        }.buttonStyle(.plain)
                        ForEach(store.templates) { template in
                            let choosable = TemplateAvailability.canChoose(template, model: model)
                            let reason = TemplateAvailability.unavailableReason(template, model: model)
                            Card {
                                VStack(alignment: .leading, spacing: 10) {
                                    HStack {
                                        Button {
                                            guard choosable else { return }
                                            store.activeID = template.id
                                        } label: {
                                            Label(template.name, systemImage: store.activeID == template.id ? "checkmark.circle.fill" : "circle")
                                        }
                                        .buttonStyle(.plain)
                                        .disabled(!choosable)
                                        .opacity(choosable ? 1 : 0.45)
                                        // Two templates a take cannot tell apart: saying it picks neither.
                                        let said = SpokenTemplateCommand.phrase(for: template, among: store.templates)
                                        Text(said.map(TemplateEditor.say) ?? TemplateEditor.sameWords)
                                            .font(.caption).foregroundStyle(said == nil ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.secondary))
                                            .lineLimit(1)
                                        Spacer()
                                        Button("Edit") { editing = template }
                                        Button { store.remove(template.id) } label: { Image(systemName: "trash") }
                                            .help("Delete template")
                                    }
                                    if let reason {
                                        Text(reason)
                                            .font(.caption)
                                            .foregroundStyle(.secondary)
                                    }
                                    Text(template.sections.map(\.title).joined(separator: " · "))
                                        .font(.caption).foregroundStyle(.secondary)
                                }
                            }
                        }
                        Button("New template", systemImage: "plus") {
                            editing = DictationTemplate(name: "New template", sections: [ReportSection(title: "Narrative")])
                        }
                        Text("Formatting uses your selected Apple Intelligence option; on-device is the default. If it cannot sort a section, that section says “Not sorted.” and all your words stay in the report. Reports paste into your current app; fonts, page layout, and printing are controlled there.")
                            .font(.caption).foregroundStyle(.secondary)
                    }.padding(Theme.pageInset)
                }
            }
            .onAppear {
                _ = TemplateAvailability.clearUnavailableSaved(store: store, model: model)
            }
        }
    }
}

/// How to pick a template by voice. It is the one thing to learn about templates, so it is the
/// first thing on the screen, in a box of its own.
struct VoiceTip: View {
    /// What to say after "Template" for one of the person's own templates ("notes").
    let example: String

    var body: some View {
        HStack(alignment: .top, spacing: Theme.rowInset) {
            Image(systemName: "mic.fill")
                .font(.system(size: 14, weight: .semibold))
                .foregroundStyle(Theme.accent)
                .frame(width: 30, height: 30)
                .background(Theme.accent.opacity(0.16), in: Circle())
            VStack(alignment: .leading, spacing: 6) {
                Text("Start with the word “Template”").peshText(14, .semibold)
                Text("Say “Template”, then a word or two from the template’s name, then talk. pFlow picks the closest one.")
                    .peshText(12)
                Text("“Template \(example). Sam called about the roof…”")
                    .peshText(12, .medium).italic()
                    .padding(.horizontal, 10).padding(.vertical, 6)
                    .background(Theme.accent.opacity(0.10), in: RoundedRectangle(cornerRadius: Theme.controlCorner, style: .continuous))
                Text("Say only “Template \(example)” to keep it on for your next dictations.")
                    .peshText(12).foregroundStyle(.secondary)
            }.fixedSize(horizontal: false, vertical: true)
        }
        .padding(Theme.cardInset)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Theme.accent.opacity(0.08), in: RoundedRectangle(cornerRadius: Theme.cardCorner, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: Theme.cardCorner, style: .continuous)
            .strokeBorder(Theme.accent.opacity(0.5), lineWidth: 1))
    }
}

struct TemplateEditor: View {
    @State var draft: DictationTemplate
    /// The other templates, to say when this one cannot be told apart from one of them.
    let others: [DictationTemplate]
    let onSave: (DictationTemplate) -> Void
    let onCancel: () -> Void

    /// Templates › About you has nothing in it yet, so a section filled from it would be empty.
    let aboutYouIsEmpty: Bool

    init(draft: DictationTemplate, others: [DictationTemplate] = [], aboutYouIsEmpty: Bool = false,
         onSave: @escaping (DictationTemplate) -> Void, onCancel: @escaping () -> Void) {
        _draft = State(initialValue: draft)
        self.others = others
        self.aboutYouIsEmpty = aboutYouIsEmpty
        self.onSave = onSave
        self.onCancel = onCancel
    }

    /// What to say to pick a template, as the Templates screen and the editor show it.
    static func say(_ spokenName: String) -> String { "Say: Template \(spokenName)" }
    static let sameWords = "Same words as another template"

    /// The spoken name box: the person's own, or, until they change it, the name it answers to.
    private var spokenName: Binding<String> {
        Binding(get: { draft.spokenName ?? draft.sayName }, set: { draft.spokenName = $0 })
    }

    /// What picks this template among the others, as it is now; nil when another one has the same words.
    private var said: String? { SpokenTemplateCommand.phrase(for: draft, among: others + [draft]) }

    var body: some View {
        VStack(spacing: 0) {
            PageHeader(title: "Edit template", onBack: onCancel)
            ScrollView {
                VStack(alignment: .leading, spacing: Theme.cardInset) {
                    LabeledBox("Name") { TextField("Template name", text: $draft.name) }
                    LabeledBox("Spoken name") {
                        TextField("What you say after “Template”", text: spokenName)
                        // Nothing to say yet while the template has no name.
                        if !SpokenTemplateCommand.words(draft.name + " " + draft.sayName).isEmpty {
                            let said = said
                            Text(said.map(Self.say) ?? "Another template answers to the same words. Give this one its own spoken name.")
                                .font(.caption).foregroundStyle(said == nil ? AnyShapeStyle(Color.orange) : AnyShapeStyle(.secondary))
                        }
                    }
                    LabeledBox("Report title") { TextField("Optional", text: $draft.title) }
                    LabeledBox("Instructions for the report") {
                        TextField("What Apple Intelligence should do with your words", text: $draft.instructions, axis: .vertical)
                            .lineLimit(2...5)
                    }
                    Picker("Headings", selection: $draft.headingStyle) {
                        ForEach(ReportHeadingStyle.allCases) { Text($0.title).tag($0) }
                    }
                    Toggle("Bold headings", isOn: Binding(
                        get: { draft.boldHeadings == true },
                        set: { draft.boldHeadings = $0 }))
                    if draft.boldHeadings == true {
                        Text("Bold headings work in apps that accept formatted text. Plain text fields keep the headings without bold.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    LabeledBox("When a section has nothing") {
                        TextField("Leave empty for a blank section", text: $draft.missingText)
                    }
                    Text("Headings are printed in your report. The instructions below each heading tell Apple Intelligence what to put in that section.")
                        .font(.caption).foregroundStyle(.secondary)
                    SectionLabel("Sections · in output order")
                    ForEach(Array(draft.sections.enumerated()), id: \.element.id) { index, section in
                        Card {
                            VStack(alignment: .leading, spacing: 10) {
                                HStack {
                                    Text("Section \(index + 1)").font(.caption).foregroundStyle(.secondary)
                                    Spacer()
                                    Button { draft.sections.swapAt(index, index - 1) } label: { Image(systemName: "arrow.up") }
                                        .disabled(index == 0).help("Move section up")
                                    Button { draft.sections.swapAt(index, index + 1) } label: { Image(systemName: "arrow.down") }
                                        .disabled(index + 1 == draft.sections.count).help("Move section down")
                                    Button { draft.sections.remove(at: index) } label: { Image(systemName: "trash") }
                                        .disabled(draft.sections.count == 1).help("Remove section")
                                }
                                LabeledBox("Heading") { TextField("Section heading", text: sectionBinding(section, \.title)) }
                                let source = sectionBinding(section, \.source)
                                Picker("What goes here", selection: source) {
                                    Text("Sorted from what you say").tag(ReportSection.Source.sorted)
                                    Text("Everything you said").tag(ReportSection.Source.everything)
                                    Text("About you").tag(ReportSection.Source.filled(.aboutYou))
                                    Text("Today’s date and time").tag(ReportSection.Source.filled(.today))
                                    Text("About you, then today’s date").tag(ReportSection.Source.filled(.aboutYouAndToday))
                                }.font(.caption)
                                switch source.wrappedValue {
                                case .sorted:
                                    LabeledBox("What goes in this section") {
                                        TextField("For example: the main points, one per line", text: sectionBinding(section, \.instructions),
                                                  axis: .vertical)
                                            .lineLimit(2...5)
                                    }
                                    HStack {
                                        Toggle("Bullet points", isOn: sectionBinding(section, \.bullets))
                                        Toggle("Summarize", isOn: sectionBinding(section, \.summarize))
                                    }.font(.caption)
                                case .everything:
                                    Text("Keeps the full account without summarizing. Adds paragraphs and uses light cleanup when Clean up transcripts is on.")
                                        .font(.caption).foregroundStyle(.secondary)
                                case .filled(let fill):
                                    Text(Self.fillNote(fill)).font(.caption).foregroundStyle(.secondary)
                                    if fill != .today, aboutYouIsEmpty {
                                        Text("About you is empty. Fill it in on the Templates page.")
                                            .font(.caption).foregroundStyle(Color.orange)
                                    }
                                }
                            }
                        }
                    }
                    Button("Add section", systemImage: "plus") { draft.sections.append(ReportSection(title: "New section")) }
                    Button("Save template") {
                        let spoken = draft.spokenName?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                        draft.spokenName = spoken.isEmpty ? nil : spoken
                        onSave(draft)
                    }
                        .buttonStyle(PrimaryButtonStyle())
                        .disabled(draft.name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                            || draft.sections.contains { $0.title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty })
                    Text("Only facts you dictate are filled in, plus your About you details and today’s date where a section asks for them. Review the generated report in your destination app.")
                        .font(.caption).foregroundStyle(.secondary)
                }.textFieldStyle(.roundedBorder).padding(Theme.pageInset)
            }
        }
    }

    static func fillNote(_ fill: SectionFill) -> String {
        switch fill {
        case .aboutYou: return "pFlow writes your About you details here, just as you typed them. Apple Intelligence is not asked."
        case .today: return "pFlow writes the date and time the report is made."
        case .aboutYouAndToday: return "pFlow writes your About you details, then the date and time the report is made."
        }
    }

    private func sectionBinding<Value>(_ section: ReportSection, _ keyPath: WritableKeyPath<ReportSection, Value>) -> Binding<Value> {
        Binding(get: { draft.sections.first { $0.id == section.id }?[keyPath: keyPath] ?? section[keyPath: keyPath] }, set: { value in
            if let index = draft.sections.firstIndex(where: { $0.id == section.id }) { draft.sections[index][keyPath: keyPath] = value }
        })
    }
}

/// A box's name above it, always visible: a placeholder alone is gone once the box is filled.
private struct LabeledBox<Content: View>: View {
    let label: String
    let content: Content
    init(_ label: String, @ViewBuilder content: () -> Content) {
        self.label = label
        self.content = content()
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(label).font(.caption.weight(.medium)).foregroundStyle(.secondary)
            content
        }
    }
}

/// Templates › About you, as one line on the Templates screen.
struct AboutYouCard: View {
    let profile: AboutYou
    let onEdit: () -> Void

    var body: some View {
        Card {
            HStack(alignment: .center, spacing: Theme.rowInset) {
                Image(systemName: "person.crop.circle")
                    .font(.system(size: 18, weight: .semibold))
                    .foregroundStyle(Theme.accent)
                VStack(alignment: .leading, spacing: 3) {
                    Text("About you").peshText(13, .semibold)
                    Text(profile.hasDetails ? profile.detailLines.joined(separator: " · ")
                         : "Your name, your work and your words, so reports fit you.")
                        .font(.caption).foregroundStyle(.secondary).lineLimit(2)
                }
                Spacer(minLength: Theme.rowGap)
                Button("Edit", action: onEdit)
            }
        }
    }
}

/// Templates › About you: the person and their world, in their own words. Every box is optional.
struct AboutYouEditor: View {
    @State private var draft: AboutYou
    let onSave: (AboutYou) -> Void
    let onCancel: () -> Void

    init(draft: AboutYou, onSave: @escaping (AboutYou) -> Void, onCancel: @escaping () -> Void) {
        _draft = State(initialValue: draft)
        self.onSave = onSave
        self.onCancel = onCancel
    }

    var body: some View {
        VStack(spacing: 0) {
            PageHeader(title: "About you", onBack: onCancel)
            ScrollView {
                VStack(alignment: .leading, spacing: Theme.cardInset) {
                    Self.note("Tell pFlow about you and your work. It listens for your names and words every time you dictate, and your reports use your details. Fill in only what helps. It is saved only on this Mac, and Apple Intelligence sees your details only while it sorts a report.")
                    SectionLabel("You")
                    LabeledBox("Name, as it goes on your reports") { TextField("Sam Rivera", text: $draft.name) }
                    LabeledBox("Job title") { TextField("Project manager", text: $draft.jobTitle) }
                    LabeledBox("Employee ID number") { TextField("Employee ID 4471", text: $draft.idNumber) }
                    LabeledBox("Where you work") { TextField("Bright Path Home Services", text: $draft.organization) }
                    LabeledBox("Team, department or shift") { TextField("North team, day shift", text: $draft.team) }
                    Self.note("Apple Intelligence uses these so “I” in your dictation means you, and it never names someone else as the writer. Type a number with its word, like Employee ID 4471. A section set to About you shows your details just as you typed them.")
                    SectionLabel("Your world")
                    LabeledBox("People you often mention") { Self.list("Lee Park, Dr. Amy Chen", $draft.people) }
                    Self.note("Your boss, coworkers, partners, and regular clients, customers or patients. Put commas between names.")
                    LabeledBox("Places you often mention") { Self.list("Elm Street, Harbor Mall, Pine Valley", $draft.places) }
                    Self.note("Streets, offices, job sites, towns and landmarks. The hard-to-spell ones help most.")
                    LabeledBox("Words of your work") { Self.list("CRM, HVAC, PO number, PRN", $draft.workWords) }
                    Self.note("Terms, codes, short forms, and product or brand names. pFlow listens for all of these every time you dictate, not only in reports.")
                    SectionLabel("How your reports should read")
                    TextField("Past tense. Short sentences. Plain words.", text: $draft.howReportsRead, axis: .vertical)
                        .lineLimit(2...5)
                    Self.note("Think about who reads them: your boss, a client, a patient’s chart, a court. Apple Intelligence follows this in the sections it sorts. Numbers, times and dates stay as you said them, and a section with everything you said keeps your own words.")
                    Button("Save") { onSave(draft) }
                        .buttonStyle(PrimaryButtonStyle())
                    Text("Check each report before you send it. Apple Intelligence can still get things wrong.")
                        .font(.caption).foregroundStyle(.secondary)
                }.textFieldStyle(.roundedBorder).padding(Theme.pageInset)
            }
        }
    }

    private static func list(_ example: String, _ text: Binding<String>) -> some View {
        TextField(example, text: text, axis: .vertical).lineLimit(1...4)
    }

    private static func note(_ text: String) -> some View {
        Text(text).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }
}
