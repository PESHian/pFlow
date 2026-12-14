import SwiftUI

struct AboutView: View {
    private let source = URL(string: "https://github.com/PESHian/pFlow")!
    private var release: String {
        Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "1.0"
    }

    var body: some View {
        VStack(spacing: Theme.cardInset, content: {
            PeshMark(size: 88)
            identity
            description
            Divider().overlay(Theme.cardOutline)
            Link("View source on GitHub", destination: source).font(.system(size: 12, weight: .medium))
            Spacer(minLength: 0)
            Text("pFlow by Pesh").font(.system(size: 11)).foregroundStyle(.tertiary)
        })
        .padding(Theme.sectionGap).frame(width: 360, height: 440)
    }

    private var identity: some View {
        VStack(spacing: Theme.tightGap, content: {
            Text("pFlow").font(.system(size: 20, weight: .bold))
            Text("By Pesh · Voice typing on your Mac").font(.system(size: 13)).foregroundStyle(.secondary)
            Text("Version \(release)").font(.system(size: 11)).foregroundStyle(.tertiary)
        })
    }

    private var description: some View {
        VStack(spacing: Theme.cardInset, content: {
            Text("pFlow turns speech into text on your Mac with Apple Speech or optional local Whisper. Audio stays on your Mac. You need no account or API key, and there is no subscription.")
                .font(.system(size: 12))
                .padding(.horizontal, Theme.rowGap)
            Text("Cleanup and templates stay on this Mac by default. Optional Apple Private Cloud Compute sends text and formatting instructions to Apple only when selected.")
                .font(.caption)
        })
        .foregroundStyle(.secondary)
        .multilineTextAlignment(.center)
        .fixedSize(horizontal: false, vertical: true)
    }
}
