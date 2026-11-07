import SwiftUI

struct TemplatesView: View {
    @Environment(AppState.self) private var app
    var onBack: () -> Void

    var body: some View { TemplatesPage(store: app.templates, onBack: onBack) }
}

/// The Templates screen for a store (the app's, or a scratch one when its pictures are drawn).
struct TemplatesPage: View {
    let store: TemplateStore
    var onBack: () -> Void
    @State private var editing: DictationTemplate?

    var body: some View {
        if let draft = editing {
            TemplateEditor(draft: draft, others: store.templates.filter { $0.id != draft.id },
                           onSave: { store.save($0); editing = nil }, onCancel: { editing = nil })
                .id(draft.id)
        } else {
            VStack(spacing: 0) {
                PageHeader(title: "Templates", onBack: onBack)
                ScrollView {
                    VStack(alignment: .leading, spacing: Theme.s4) {
                        Text("Choose how your next dictations are formatted. The selected template stays active until you change it.")
                            .font(.system(size: 12)).foregroundStyle(.secondary)
                        VoiceTip(example: store.templates.lazy
                            .compactMap { SpokenTemplateCommand.phrase(for: $0, among: store.templates) }.first ?? DictationTemplate.generalSpokenName)
                        Button { store.activeID = nil } label: {
                            Label("Plain dictation", systemImage: store.active == nil ? "checkmark.circle.fill" : "circle")
                        }.buttonStyle(.plain)
                        ForEach(store.templates) { template in
                            Card {
                                VStack(alignment: .leading, spacing: 10) {
                                    HStack {
                                        Button { store.activeID = template.id } label: {
                                            Label(template.name, systemImage: store.activeID == template.id ? "checkmark.circle.fill" : "circle")
                                        }.buttonStyle(.plain)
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
                                    Text(template.sections.map(\.title).joined(separator: " · "))
                                        .font(.caption).foregroundStyle(.secondary)
                                }
                            }
                        }
                        Button("New template", systemImage: "plus") {
                            editing = DictationTemplate(name: "New template", sections: [ReportSection(title: "Narrative")])
                        }
                        Text("Formatting uses your selected Apple Intelligence option; on-device is the default. If it cannot format a report, your dictation is pasted as plain text. Reports paste into your current app; fonts, page layout, and printing are controlled there.")
                            .font(.caption).foregroundStyle(.secondary)
                    }.padding(Theme.s5)
                }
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
        HStack(alignment: .top, spacing: Theme.s3) {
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
                    .background(Theme.accent.opacity(0.10), in: RoundedRectangle(cornerRadius: Theme.radiusSmall, style: .continuous))
                Text("Say only “Template \(example)” to keep it on for your next dictations.")
                    .peshText(12).foregroundStyle(.secondary)
            }.fixedSize(horizontal: false, vertical: true)
        }
        .padding(Theme.s4)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Theme.accent.opacity(0.08), in: RoundedRectangle(cornerRadius: Theme.radius, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: Theme.radius, style: .continuous)
            .strokeBorder(Theme.accent.opacity(0.5), lineWidth: 1))
    }
}

struct TemplateEditor: View {
    @State var draft: DictationTemplate
    /// The other templates, to say when this one cannot be told apart from one of them.
    let others: [DictationTemplate]
    let onSave: (DictationTemplate) -> Void
    let onCancel: () -> Void

    init(draft: DictationTemplate, others: [DictationTemplate] = [], onSave: @escaping (DictationTemplate) -> Void,
         onCancel: @escaping () -> Void) {
        _draft = State(initialValue: draft)
        self.others = others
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
                VStack(alignment: .leading, spacing: Theme.s4) {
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
                                LabeledBox("What goes in this section") {
                                    TextField("For example: the main points, one per line", text: sectionBinding(section, \.instructions),
                                              axis: .vertical)
                                        .lineLimit(2...5)
                                }
                                HStack {
                                    Toggle("Bullet points", isOn: sectionBinding(section, \.bullets))
                                    Toggle("Summarize", isOn: sectionBinding(section, \.summarize))
                                }.font(.caption).disabled(section.includeFullDictation == true)
                                Toggle("Include full dictation", isOn: Binding(
                                    get: { sectionBinding(section, \.includeFullDictation).wrappedValue == true },
                                    set: { sectionBinding(section, \.includeFullDictation).wrappedValue = $0 }))
                                    .font(.caption)
                                if section.includeFullDictation == true {
                                    Text("Keeps the full account without summarizing. Adds paragraphs and uses light cleanup when Clean up transcripts is on.")
                                        .font(.caption).foregroundStyle(.secondary)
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
                    Text("Only facts you dictate will be filled in. Review the generated report in your destination app.")
                        .font(.caption).foregroundStyle(.secondary)
                }.textFieldStyle(.roundedBorder).padding(Theme.s5)
            }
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

    private func sectionBinding<Value>(_ section: ReportSection, _ keyPath: WritableKeyPath<ReportSection, Value>) -> Binding<Value> {
        Binding(get: { draft.sections.first { $0.id == section.id }?[keyPath: keyPath] ?? section[keyPath: keyPath] }, set: { value in
            if let index = draft.sections.firstIndex(where: { $0.id == section.id }) { draft.sections[index][keyPath: keyPath] = value }
        })
    }
}
