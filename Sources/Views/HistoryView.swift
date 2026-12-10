import SwiftUI
import SwiftData

struct HistoryView: View {
    @Environment(\.modelContext) private var context
    @Query(sort: \Transcript.createdAt, order: .reverse) private var transcripts: [Transcript]
    @State private var search = ""
    var onBack: (() -> Void)?
    var unavailableNote: String?

    private var matches: [Transcript] {
        transcripts.filter { search.isEmpty || $0.text.localizedCaseInsensitiveContains(search) }
    }

    var body: some View {
        VStack(spacing: 0, content: {
            if let goBack = onBack {
                PageHeader(title: "History", onBack: goBack)
                separator
            }
            if let note = unavailableNote { unavailable(note); separator }
            searchBar
            separator
            history
        })
    }

    private var separator: some View { Divider().overlay(Theme.cardOutline) }

    private func unavailable(_ note: String) -> some View {
        Label(note, systemImage: "exclamationmark.triangle")
            .foregroundStyle(.orange).font(.system(size: 12))
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(EdgeInsets(top: Theme.rowInset, leading: Theme.cardInset, bottom: Theme.rowInset, trailing: Theme.cardInset))
            .accessibilityIdentifier("historyUnavailable")
    }

    private var searchBar: some View {
        HStack(spacing: Theme.rowInset, content: {
            Image(systemName: "magnifyingglass").foregroundStyle(.tertiary)
            TextField("Search transcripts", text: $search).font(.system(size: 13)).textFieldStyle(.plain)
            Spacer(minLength: 0)
            if !transcripts.isEmpty {
                Button("Clear all", action: { remove(transcripts) })
                    .buttonStyle(.plain).foregroundStyle(.secondary)
            }
        })
        .font(.system(size: 12))
        .padding(.vertical, Theme.rowInset).padding(.horizontal, Theme.cardInset)
    }

    @ViewBuilder private var history: some View {
        if matches.isEmpty {
            VStack(spacing: Theme.rowInset, content: {
                Image(systemName: "text.bubble").font(.system(size: 30, weight: .light)).foregroundStyle(.tertiary)
                Text(search.isEmpty ? "Your history is empty" : "No matches")
                    .font(.system(size: 14, weight: .medium)).foregroundStyle(.secondary)
                if search.isEmpty {
                    Text("Hold your activation key, then speak.").font(.system(size: 12)).foregroundStyle(.tertiary)
                }
            }).frame(maxWidth: .infinity, maxHeight: .infinity)
        } else {
            ScrollView(content: {
                LazyVStack(spacing: Theme.rowGap, content: {
                    ForEach(matches) { transcript in
                        HistoryEntry(transcript: transcript, remove: { remove([transcript]) })
                    }
                }).padding(Theme.cardInset)
            })
        }
    }

    private func remove(_ entries: [Transcript]) {
        for entry in entries { context.delete(entry) }
        try? context.save()
    }
}

private struct HistoryEntry: View {
    var transcript: Transcript
    var remove: () -> Void
    @State private var isHovered = false
    @State private var copyAcknowledged = false

    var body: some View {
        VStack(alignment: .leading, spacing: Theme.rowGap, content: {
            Text(transcript.text).textSelection(.enabled)
                .font(.system(size: 13)).frame(maxWidth: .infinity, alignment: .leading)
            metadata
        })
        .padding(Theme.rowInset)
        .modifier(PeshSurface(fill: isHovered ? Theme.hoverFill : Theme.cardFill))
        .onHover { inside in withAnimation(.easeOut(duration: 0.12)) { isHovered = inside } }
        .task(id: copyAcknowledged) {
            guard copyAcknowledged else { return }
            try? await Task.sleep(for: .milliseconds(1200))
            guard !Task.isCancelled else { return }
            copyAcknowledged = false
        }
    }

    private var metadata: some View {
        HStack(spacing: Theme.rowGap, content: {
            Text(transcript.createdAt, format: .relative(presentation: .named))
                .foregroundStyle(.tertiary)
            if let input = transcript.inputDeviceName {
                Text("·").foregroundStyle(.tertiary)
                Text(input).foregroundStyle(.tertiary).lineLimit(1)
            }
            Spacer(minLength: 0)
            if isHovered || copyAcknowledged { actions }
        }).font(.system(size: 11))
    }

    private var actions: some View {
        Group {
            Button(action: copy, label: {
                Label(copyAcknowledged ? "Copied" : "Copy", systemImage: copyAcknowledged ? "checkmark" : "doc.on.doc")
                    .font(.system(size: 11, weight: .medium))
            }).foregroundStyle(copyAcknowledged ? Theme.completionTint : .secondary)
            Button(action: remove, label: { Image(systemName: "trash") }).foregroundStyle(.secondary)
        }.buttonStyle(.plain)
    }

    private func copy() {
        let clipboard = NSPasteboard.general
        clipboard.clearContents()
        copyAcknowledged = clipboard.setString(transcript.text, forType: .string)
    }
}
