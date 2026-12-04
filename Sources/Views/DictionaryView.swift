import SwiftUI

struct DictionaryView: View {
    @Environment(AppState.self) private var app
    let onBack: () -> Void

    @State private var newTerm = ""
    @State private var heard = ""
    @State private var replacement = ""
    @State private var editingID: UUID?

    private var canAddTerm: Bool { !newTerm.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    var body: some View {
        VStack(spacing: 0, content: {
            PageHeader(title: "Dictionary", onBack: onBack)
            ScrollView(content: {
                VStack(alignment: .leading, spacing: Theme.cardInset, content: {
                    replacementsSection
                    learnedWords
                }).padding(Theme.pageInset)
            })
        })
    }

    private var learnedWords: some View {
        VStack(alignment: .leading, spacing: Theme.cardInset, content: {
            SectionLabel("Learned words")
            Text("Help pFlow learn words and names it misses. These words guide recognition. A first-letter mistake such as \u{201C}nora\u{201D} instead of \u{201C}Mora\u{201D} is corrected on your Mac. Use Heard → Write above for exact spelling changes. pFlow also listens for the names and words in Templates › About you.")
                .font(.system(size: 12)).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            termEntry
            terms
        })
    }

    private var termEntry: some View {
        HStack(spacing: Theme.rowGap, content: {
            TextField("Word or name to learn", text: $newTerm)
                .font(.system(size: 13)).textFieldStyle(.plain)
                .padding(.vertical, Theme.rowGap + 2).padding(.horizontal, Theme.rowInset)
                .modifier(PeshSurface(radius: Theme.controlCorner))
                .onSubmit(addTerm)
            Button("Add", action: addTerm).disabled(!canAddTerm)
        })
    }

    @ViewBuilder private var terms: some View {
        if app.vocabulary.terms.isEmpty {
            Text("Your word list is empty. Enter a word or name above.")
                .foregroundStyle(.tertiary).font(.system(size: 12)).padding(.top, Theme.rowGap)
        } else {
            Card(padding: Theme.rowGap, content: {
                VStack(spacing: 0, content: {
                    ForEach(app.vocabulary.terms, id: \.self) { term in
                        if term != app.vocabulary.terms.first {
                            Divider().overlay(Theme.cardOutline).padding(.horizontal, Theme.rowInset)
                        }
                        termRow(term)
                    }
                })
            })
        }
    }

    private func termRow(_ term: String) -> some View {
        HStack(spacing: Theme.rowInset, content: {
            Text(term).font(.system(size: 13))
            Spacer(minLength: 0)
            Button(action: { app.vocabulary.remove(term) }, label: {
                Image(systemName: "xmark").font(.system(size: 10, weight: .bold)).foregroundStyle(.secondary)
            }).help("Remove").buttonStyle(.plain)
        }).padding(.vertical, Theme.rowGap + 2).padding(.horizontal, Theme.rowInset)
    }

    private func addTerm() {
        let term = newTerm
        newTerm.removeAll(keepingCapacity: true)
        app.vocabulary.add(term)
    }

    private var replacementsSection: some View {
        VStack(alignment: .leading, spacing: Theme.rowInset) {
            SectionLabel("Exact replacements")
            Text("Choose the spelling pFlow should use. Replacements apply after cleanup, even when Apple Intelligence is off.")
                .font(.system(size: 12)).foregroundStyle(.secondary)
            Card {
                VStack(alignment: .leading, spacing: Theme.rowInset) {
                    TextField("Heard as · Senten", text: $heard)
                    TextField("Write instead · Sinton", text: $replacement)
                        .onSubmit(saveReplacement)
                    Button("Save replacement", action: saveReplacement)
                        .disabled(heard.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                            || replacement.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                    ForEach(app.vocabulary.replacements) { rule in
                        Divider()
                        HStack(spacing: 8) {
                            Text(rule.heard).foregroundStyle(.secondary)
                            Image(systemName: "arrow.right").foregroundStyle(Theme.accent)
                            Text(rule.replacement)
                            Spacer()
                            Button {
                                heard = rule.heard; replacement = rule.replacement; editingID = rule.id
                            } label: { Image(systemName: "pencil") }
                                .buttonStyle(.plain).help("Edit replacement")
                            Button { app.vocabulary.removeReplacement(rule.id) } label: { Image(systemName: "xmark") }
                                .buttonStyle(.plain).help("Remove replacement")
                        }.font(.system(size: 12))
                    }
                }.textFieldStyle(.roundedBorder)
            }
        }
    }

    private func saveReplacement() {
        app.vocabulary.addReplacement(heard: heard, replacement: replacement, id: editingID)
        heard = ""; replacement = ""; editingID = nil
    }
}
