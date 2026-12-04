import SwiftUI

struct OnboardingView: View {
    @Environment(AppState.self) private var app

    var body: some View {
        VStack(alignment: .leading, spacing: Theme.pageInset, content: {
            introduction
            VStack(spacing: Theme.rowGap, content: {
                ForEach(permissions, id: \.title) { permission in
                    PermissionRow(permission: permission)
                }
                InputMethodSetupRow()
                if let hint = app.permissions.accessibilityHint {
                    Text(hint).font(.system(size: 11)).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            })
            Spacer(minLength: 0)
            continueButton
            Text(footnote).font(.system(size: 12)).foregroundStyle(.tertiary)
                .frame(maxWidth: .infinity).multilineTextAlignment(.center)
        })
        .padding(Theme.sectionGap).frame(width: 460, height: 650)
        .onAppear(perform: app.permissions.refresh)
    }

    private var introduction: some View {
        VStack(alignment: .leading, spacing: Theme.rowGap, content: {
            Text("💬").font(.system(size: 40))
            Text("Welcome to pFlow").font(.system(size: 22, weight: .bold))
            Text("Turn speech into text on this Mac. Hold your activation key and talk to type in the app you're using. Audio stays on your Mac. Cleanup is local unless you choose Apple cloud processing.")
                .font(.system(size: 13)).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        })
    }

    private var permissions: [PermissionChoice] {
        [PermissionChoice(icon: "mic.fill", title: "Microphone", detail: "To hear you.",
                          allowed: app.permissions.microphone == .granted,
                          grant: { Task { await app.permissions.grantMicrophone() } }),
         PermissionChoice(icon: "waveform", title: "Speech Recognition", detail: "To transcribe on-device.",
                          allowed: app.permissions.speech == .granted,
                          grant: { Task { await app.permissions.grantSpeech() } }),
         PermissionChoice(icon: "accessibility", title: "Accessibility", detail: "To insert text in the app you're using.",
                          allowed: app.permissions.accessibility,
                          grant: { Task { await app.permissions.grantAccessibility() } })]
    }

    private var continueButton: some View {
        Button(app.permissions.allGranted ? "Continue to Settings" : "Continue", action: {
            NSApp.keyWindow?.close()
            app.openMain(page: .settings)
        })
        .buttonStyle(PrimaryButtonStyle())
        .opacity(app.permissions.allGranted ? 1 : 0.5)
        .disabled(!app.permissions.allGranted)
    }

    private var footnote: String {
        if app.permissions.allGranted {
            return "You're ready. Hold \(app.activationKey.name) to dictate; release to insert."
        }
        return "Allow the required permissions to begin. No restart is needed."
    }
}

private struct PermissionChoice {
    var icon: String
    var title: String
    var detail: String
    var allowed: Bool
    var grant: () -> Void
}

private struct PermissionRow: View {
    var permission: PermissionChoice

    var body: some View {
        HStack(spacing: Theme.rowInset, content: {
            Image(systemName: permission.icon)
                .font(.system(size: 15, weight: .medium))
                .frame(width: 36, height: 36)
                .background(Theme.cardFill, in: RoundedRectangle(cornerRadius: Theme.controlCorner, style: .continuous))
            VStack(alignment: .leading, spacing: 1, content: {
                Text(permission.title).font(.system(size: 13, weight: .semibold))
                Text(permission.detail).font(.system(size: 12)).foregroundStyle(.secondary)
            })
            Spacer(minLength: 0)
            if permission.allowed {
                Image(systemName: "checkmark.circle.fill").font(.system(size: 18)).foregroundStyle(Theme.completionTint)
            } else {
                Button("Grant", action: permission.grant).controlSize(.small).buttonStyle(.borderedProminent)
            }
        })
        .padding(Theme.rowInset).modifier(PeshSurface())
    }
}
