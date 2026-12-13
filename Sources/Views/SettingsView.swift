import SwiftUI
import KeyboardShortcuts

struct SettingsView: View {
    @Environment(AppState.self) private var app
    @State private var intelligence = IntelligenceSettings.shared
    var onOpenHistory: (() -> Void)?
    var onOpenDictionary: (() -> Void)?
    var onOpenStatistics: (() -> Void)?
    var onOpenTemplates: (() -> Void)?

    var body: some View {
        ScrollView {
            SettingsContent(model: model)
        }
        .onAppear {
            app.permissions.refresh()
            app.launchAtLogin.refresh()
            app.refreshTemplateAvailability()
            app.refreshInputMethodStatus()
        }
        // A take started while a key was being learned: stop listening, the key stays.
        .onChange(of: app.coordinator.state == .idle) { _, idle in
            if !idle { app.keyLearning.stop() }
        }
    }

    /// Everything the page shows, read from the app once per draw. The page
    /// itself (`SettingsContent`) never touches `AppState`, so the layout check
    /// can draw it with fictional values.
    private var model: SettingsPageModel {
        Self.makeModel(
            app: app,
            intelligence: intelligence,
            onOpenHistory: onOpenHistory,
            onOpenDictionary: onOpenDictionary,
            onOpenStatistics: onOpenStatistics,
            onOpenTemplates: onOpenTemplates
        )
    }

    static func makeModel(
        app: AppState,
        intelligence: IntelligenceSettings = .shared,
        onOpenHistory: (() -> Void)? = nil,
        onOpenDictionary: (() -> Void)? = nil,
        onOpenStatistics: (() -> Void)? = nil,
        onOpenTemplates: (() -> Void)? = nil
    ) -> SettingsPageModel {
        @Bindable var app = app
        @Bindable var clipboard = app.clipboardSettings
        @Bindable var intelligence = intelligence
        let whisper = app.whisperModel
        return SettingsPageModel(
            activeTemplate: app.templates.active?.name,
            openTemplates: { onOpenTemplates?() },
            openStatistics: { onOpenStatistics?() },
            openHistory: { onOpenHistory?() },
            openDictionary: { onOpenDictionary?() },
            activationKey: $app.activationKey,
            learningKey: app.keyLearning.listening,
            learningNote: app.keyLearning.note,
            learnKey: { app.learnActivationKey() },
            cancelLearning: { app.keyLearning.stop() },
            liveTextMode: $app.liveTextMode,
            engine: $app.transcriptionEngine,
            idle: app.coordinator.state == .idle,
            whisper: whisper.isReady ? .ready : whisper.isDownloading ? .downloading : .missing,
            whisperReceivedBytes: whisper.receivedBytes,
            whisperError: whisper.errorMessage,
            downloadWhisper: { whisper.download() },
            cancelWhisperDownload: { whisper.cancelDownload() },
            intelligenceMode: $intelligence.mode,
            cloudUnavailableReason: intelligence.cloudUnavailableReason,
            language: $app.preferredSpeechLanguage,
            locales: app.availableLocales,
            launchAtLogin: Binding(get: { app.launchAtLogin.isEnabled }, set: { app.launchAtLogin.set($0) }),
            showInDock: $app.dockIconOn,
            showInMenuBar: $app.menuIconOn,
            sounds: $app.recordingCuesOn,
            soundChoice: Binding(get: { app.recordingSounds.selection }, set: { id in
                if app.coordinator.state == .idle { app.recordingSounds.choose(id) }
            }),
            copyDictation: $clipboard.copyDictation,
            cleanup: $app.transcriptCleanupOn,
            cleanupAvailable: app.cleanup.isAvailable,
            inputName: app.currentInputName,
            permissionsMissing: !app.permissions.allGranted,
            reviewPermissions: { app.openOnboarding() },
            inputMethodEnabled: app.inputMethodEnabled,
            openKeyboardSettings: { NSWorkspace.shared.open(InputMethodInstall.keyboardSettings) },
            troubleshootingLog: $app.troubleshootingLog,
            saveLog: { app.saveTroubleshootingLog() },
            checkForUpdates: { MacUpdates.shared.show() }
        )
    }
}

/// Plain values and bindings for one draw of the Settings page.
struct SettingsPageModel {
    enum WhisperState { case ready, downloading, missing }

    var activeTemplate: String?
    var openTemplates: () -> Void = {}
    var openStatistics: () -> Void = {}
    var openHistory: () -> Void = {}
    var openDictionary: () -> Void = {}
    var activationKey: Binding<ActivationKey> = .constant(.rightCommand)
    /// Settings → Shortcut → Press a key is listening.
    var learningKey = false
    /// Why the last key pressed can't be used.
    var learningNote: String?
    var learnKey: () -> Void = {}
    var cancelLearning: () -> Void = {}
    var liveTextMode: Binding<LiveTextMode>
    var engine: Binding<TranscriptionEngine>
    var idle = true
    var whisper: WhisperState = .missing
    /// Bytes downloaded so far, for the progress line while `.downloading`.
    var whisperReceivedBytes: Int64 = 0
    var whisperError: String?
    var downloadWhisper: () -> Void = {}
    var cancelWhisperDownload: () -> Void = {}
    var intelligenceMode: Binding<IntelligenceMode>
    var cloudUnavailableReason: String?
    var language: Binding<String>
    var locales: [Locale] = []
    var launchAtLogin: Binding<Bool>
    var showInDock: Binding<Bool>
    var showInMenuBar: Binding<Bool>
    var sounds: Binding<Bool>
    var soundChoice: Binding<String> = .constant("classic")
    var copyDictation: Binding<Bool>
    var cleanup: Binding<Bool>
    var cleanupAvailable = true
    var inputName: String?
    var permissionsMissing = false
    var reviewPermissions: () -> Void = {}
    var inputMethodEnabled = true
    var openKeyboardSettings: () -> Void = {}
    var troubleshootingLog: Binding<Bool> = .constant(false)
    var saveLog: () -> Void = {}
    var checkForUpdates: () -> Void = {}
}

/// The one rule for every download control in Settings: what the Speech
/// recognition card shows for the Whisper model in each state. Before the
/// download, one "Download (488 MB)" button; while it runs, the bar and the
/// plain byte count directly under it and one "Cancel"; once it is here, a
/// "Downloaded" line and no button. Nothing is shown that cannot be acted on
/// right now: the person may be tired or in a hurry.
struct DownloadControls: Equatable {
    enum Button: Equatable {
        case download, cancel
        var title: String {
            switch self {
            case .download: return "Download (\(DownloadControls.size))"
            case .cancel: return "Cancel"
            }
        }
    }

    let line: String
    let button: Button?
    /// The progress bar is drawn above the line.
    let bar: Bool
    let done: Bool

    static let total = WhisperModelStore.expectedBytes
    static var size: String { megabytes(total) }

    static func megabytes(_ bytes: Int64) -> String {
        "\(Int((Double(bytes) / 1_000_000).rounded())) MB"
    }

    static func describe(_ state: SettingsPageModel.WhisperState, received: Int64) -> DownloadControls {
        switch state {
        case .missing:
            return DownloadControls(line: "Whisper Small supports multiple languages. Download it once; recordings stay on this Mac.",
                                    button: .download, bar: false, done: false)
        case .downloading:
            return DownloadControls(line: "Downloading… \(megabytes(received)) of \(size)", button: .cancel, bar: true, done: false)
        case .ready:
            return DownloadControls(line: "Downloaded · \(size) · works offline", button: nil, bar: false, done: true)
        }
    }
}

/// The Settings page content, in order. Each section must fit the window at
/// its minimum width (`MainWindowView.minimumSize`): the vertical scroll view
/// takes the widest section's own width, and anything wider than the window
/// is centred and cut off on both sides.
struct SettingsContent: View {
    @State private var parakeet = ParakeetModelStore.shared
    let model: SettingsPageModel

    var body: some View {
        VStack(alignment: .leading, spacing: Theme.pageInset) {
            ForEach(Array(sections.enumerated()), id: \.offset) { $0.element.view }
        }
        .padding(Theme.pageInset)
    }

    /// Every section the page draws, by name, in page order. The layout check
    /// draws each one on its own and all of them together.
    var sections: [(name: String, view: AnyView)] {
        var sections: [(name: String, view: AnyView)] = [
            ("Header", AnyView(PeshHeader())),
            ("Make it yours", AnyView(AppearanceView())),
            ("Templates", AnyView(SettingsLinkRow(
                icon: "doc.text", title: "Templates",
                subtitle: "In use: " + (model.activeTemplate ?? "Plain dictation"),
                action: model.openTemplates))),
            ("Usage statistics", AnyView(SettingsLinkRow(
                icon: "chart.bar.fill", title: "Usage statistics",
                subtitle: "Daily words, speaking pace, and activity by app.",
                action: model.openStatistics))),
            ("View history", AnyView(SettingsLinkRow(
                icon: "clock.arrow.circlepath", title: "View history",
                subtitle: "Find a past dictation and copy it.",
                action: model.openHistory))),
            ("Dictionary", AnyView(SettingsLinkRow(
                icon: "character.book.closed", title: "Dictionary",
                subtitle: "Help pFlow learn words and names it misses.",
                action: model.openDictionary))),
            ("Shortcut", AnyView(shortcutSection)),
            ("Live words", AnyView(liveTextSection)),
            ("Speech recognition", AnyView(transcriptionSection)),
            ("Apple Intelligence", AnyView(intelligenceSection)),
            ("Language", AnyView(languageSection)),
            ("General", AnyView(generalSection)),
            ("Microphone", AnyView(inputSection)),
            ("Troubleshooting", AnyView(troubleshootingSection)),
        ]
        if model.permissionsMissing {
            sections.append(("Permissions", AnyView(permissionsBanner)))
        }
        sections.append(("Updates", AnyView(Button("Check for updates…", action: model.checkForUpdates))))
        sections.append(("About", AnyView(aboutSection)))
        return sections
    }

    /// The list, with a learned key in it while that key is chosen.
    private var keyChoices: [ActivationKey] {
        let key = model.activationKey.wrappedValue
        return ActivationKey.presets.contains(key) ? ActivationKey.presets : ActivationKey.presets + [key]
    }

    private var shortcutSection: some View {
        SettingsGroup(title: "Shortcut", padding: Theme.rowGap) {
            VStack(spacing: 0, content: {
                SettingsDetailRow(title: "Activation key",
                    detail: "Hold \(model.activationKey.wrappedValue.name) to dictate. Release to insert. Double-tap it for continuous recording; tap again to finish.") {
                    Picker("", selection: model.activationKey, content: {
                        ForEach(keyChoices) { key in Text(key.name).tag(key) }
                    }).labelsHidden().frame(width: 168).disabled(!model.idle || model.learningKey)
                }
                Divider().overlay(Theme.cardOutline).padding(.horizontal, Theme.rowInset)
                SettingsDetailRow(title: model.learningKey ? "Press the key you want to use" : "Use another key",
                    detail: model.learningKey
                        ? model.learningNote ?? "Press it and let go. On a laptop, hold fn for an F key. Escape cancels."
                        : "Press a key that doesn't type, like an F key, and pFlow learns it.",
                    emphasizeDetail: model.learningNote != nil) {
                    if model.learningKey {
                        Button("Cancel", action: model.cancelLearning)
                    } else {
                        Button("Press a key…", action: model.learnKey).disabled(!model.idle)
                    }
                }
            })
        }
    }

    private var liveTextSection: some View {
        VStack(alignment: .leading, spacing: Theme.rowInset) {
            SectionLabel("Live words")
            Card {
                VStack(alignment: .leading, spacing: Theme.rowInset) {
                    LiveTextSwitch(mode: model.liveTextMode, engine: model.engine.wrappedValue)
                    if !model.inputMethodEnabled {
                        Divider().overlay(Theme.cardOutline)
                        VStack(alignment: .leading, spacing: Theme.rowGap) {
                            Text("Enable pFlow Dictation in Keyboard settings to show words at the cursor. Until then, pFlow uses its preview.")
                                .peshText(12).foregroundStyle(.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                            Button("Open Keyboard Settings", action: model.openKeyboardSettings)
                                .controlSize(.small)
                        }
                    }
                }
            }
        }
    }

    private var languageSection: some View {
        SettingsGroup(title: "Language", padding: Theme.rowGap) {
            SettingsDetailRow(title: "Dictation language", detail: "Choose a different language for dictation.") {
                Picker("", selection: model.language, content: {
                    Text("System default").tag(AppState.systemLanguage)
                    if !model.locales.isEmpty {
                        Divider()
                        ForEach(model.locales, id: \.identifier) { locale in
                            Text(AppState.languageName(for: locale)).tag(locale.identifier(.bcp47))
                        }
                    }
                }).frame(width: 168).labelsHidden()
            }
        }
    }

    private var generalSection: some View {
        SettingsGroup(title: "General", padding: Theme.rowGap) {
            VStack(spacing: 0) {
                SettingsToggleRow(setting: .login, isOn: model.launchAtLogin)
                Divider().overlay(Theme.cardOutline).padding(.horizontal, Theme.rowInset)
                SettingsToggleRow(setting: .dock, isOn: model.showInDock)
                Divider().overlay(Theme.cardOutline).padding(.horizontal, Theme.rowInset)
                SettingsToggleRow(setting: .menuBar, isOn: model.showInMenuBar)
                if !model.showInDock.wrappedValue || !model.showInMenuBar.wrappedValue {
                    Text("If both icons are hidden, use Spotlight to reopen pFlow.")
                        .peshText(12).foregroundStyle(.secondary).padding(.horizontal, Theme.rowInset)
                        .padding(.bottom, Theme.rowGap)
                }
                Divider().overlay(Theme.cardOutline).padding(.horizontal, Theme.rowInset)
                SettingsToggleRow(setting: .sounds, isOn: model.sounds)
                if model.sounds.wrappedValue {
                    HStack {
                        Text("Choose the sound").peshText(13, .medium)
                        Spacer()
                        Picker("Choose the sound", selection: model.soundChoice) {
                            ForEach(SoundChoice.all) { choice in
                                Text(choice.name).tag(choice.id)
                            }
                        }
                        .labelsHidden()
                        .pickerStyle(.menu)
                        .fixedSize()
                    }
                    .disabled(!model.idle)
                    .padding(.horizontal, Theme.rowInset)
                    .padding(.bottom, Theme.rowGap)
                }
                Divider().overlay(Theme.cardOutline).padding(.horizontal, Theme.rowInset)
                SettingsToggleRow(setting: .clipboard, isOn: model.copyDictation)
                Divider().overlay(Theme.cardOutline).padding(.horizontal, Theme.rowInset)
                SettingsToggleRow(setting: .cleanup, isOn: model.cleanup)
                    .disabled(!model.cleanupAvailable)
                if !model.cleanupAvailable {
                    Text("Turn on Apple Intelligence in System Settings to use this.")
                        .peshText(12).foregroundStyle(.secondary).padding(.horizontal, Theme.rowInset)
                        .padding(.bottom, Theme.rowGap)
                }
            }
        }
    }

    private var intelligenceSection: some View {
        VStack(alignment: .leading, spacing: Theme.rowInset) {
            SectionLabel("Apple Intelligence")
            Card {
                VStack(alignment: .leading, spacing: Theme.rowInset) {
                    Picker("Cleanup and templates", selection: model.intelligenceMode) {
                        Text(IntelligenceMode.onDevice.title).tag(IntelligenceMode.onDevice)
                        Text(IntelligenceMode.privateCloud.title).tag(IntelligenceMode.privateCloud)
                            .disabled(model.cloudUnavailableReason != nil)
                    }
                    .disabled(!model.idle)
                    Text("On this Mac is the default. Apple Private Cloud Compute sends transcripts, template instructions, and dictionary terms to Apple. Audio stays on this Mac. Cloud processing needs internet access and has Apple usage limits.")
                        .peshText(12).foregroundStyle(.secondary)
                    if let reason = model.cloudUnavailableReason {
                        Text(reason + (model.intelligenceMode.wrappedValue == .privateCloud ? " Using on-device processing instead." : ""))
                            .peshText(12).foregroundStyle(.secondary)
                        Link("Apple cloud access requirements", destination: URL(string: "https://developer.apple.com/private-cloud-compute/")!)
                            .peshText(12)
                    }
                }.padding(Theme.rowInset)
            }
        }
    }

    private var transcriptionSection: some View {
        VStack(alignment: .leading, spacing: Theme.rowInset) {
            SectionLabel("Speech recognition")
            Card {
                VStack(alignment: .leading, spacing: Theme.rowInset) {
                    Picker("Transcription engine", selection: model.engine) {
                        ForEach(TranscriptionEngine.allCases) { engine in Text(engine.title).tag(engine) }
                    }
                    .disabled(!model.idle)
                    Text("All run on this Mac. Apple Intelligence handles cleanup with any listener.")
                        .peshText(12).foregroundStyle(.secondary)
                    if model.engine.wrappedValue == .parakeet || parakeet.isDownloading || parakeet.errorMessage != nil {
                        if parakeet.isReady {
                            Label("Downloaded · \(ParakeetModelStore.downloadedSize) · works offline", systemImage: "checkmark.circle")
                                .peshText(12).foregroundStyle(.secondary)
                        } else {
                            if parakeet.isDownloading {
                                Button("Cancel") { parakeet.cancel() }
                                ProgressView(value: parakeet.progress)
                                Text("Downloading… \(Int(parakeet.progress * 100))%").peshText(12)
                            } else {
                                Button("Download") { parakeet.download() }
                            }
                        }
                        if let message = parakeet.errorMessage { Text(message).peshText(12).foregroundStyle(.red) }
                    }
                    if model.engine.wrappedValue == .apple {
                        Label("Included · managed by macOS · works offline", systemImage: "checkmark.circle")
                            .peshText(12).foregroundStyle(.secondary)
                    }
                    if model.engine.wrappedValue == .whisper {
                        // One state, one set of controls: nothing is shown
                        // that cannot be acted on right now (no Cancel unless
                        // a download is running, no Download once it is here).
                        let controls = DownloadControls.describe(model.whisper, received: model.whisperReceivedBytes)
                        if controls.bar {
                            ProgressView(value: Double(min(model.whisperReceivedBytes, DownloadControls.total)),
                                         total: Double(DownloadControls.total))
                                .progressViewStyle(.linear)
                                .tint(Theme.accent)
                        }
                        HStack {
                            if controls.done {
                                Label(controls.line, systemImage: "checkmark.circle").peshText(12).foregroundStyle(.secondary)
                            } else {
                                Text(controls.line).peshText(12).foregroundStyle(controls.bar ? .primary : .secondary)
                            }
                            Spacer()
                            if let button = controls.button {
                                Button(button.title, action: button == .cancel ? model.cancelWhisperDownload : model.downloadWhisper)
                            }
                        }
                        if let message = model.whisperError {
                            Text(message).peshText(12).foregroundStyle(.red)
                        }
                    }
                }
            }
        }
    }

    private var inputSection: some View {
        SettingsGroup(title: "Microphone") {
            HStack(spacing: Theme.rowInset, content: {
                Image(systemName: "waveform").foregroundStyle(.secondary)
                SettingsDetailRow(title: model.inputName ?? "Default microphone",
                                  detail: "Your Mac's selected input is used for each recording.", inset: false) {
                    EmptyView()
                }
            })
        }
    }

    private var troubleshootingSection: some View {
        VStack(alignment: .leading, spacing: Theme.rowInset) {
            SectionLabel("Troubleshooting")
            Card(padding: Theme.rowGap) {
                VStack(spacing: 0) {
                    SettingsToggleRow(setting: .log, isOn: model.troubleshootingLog)
                    if model.troubleshootingLog.wrappedValue {
                        Divider().overlay(Theme.cardOutline).padding(.horizontal, Theme.rowInset)
                        HStack(spacing: Theme.rowInset) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Save the log").peshText(13, .medium)
                                Text("Saves it as a file you can send to whoever is helping you.")
                                    .peshText(12).foregroundStyle(.secondary)
                            }
                            Spacer(minLength: Theme.rowInset)
                            Button("Save log…", action: model.saveLog)
                        }
                        .padding(.horizontal, Theme.rowInset)
                        .padding(.vertical, Theme.rowGap + 2)
                    }
                }
            }
        }
    }

    private var permissionsBanner: some View {
        Button(action: model.reviewPermissions) {
            HStack(alignment: .top, spacing: Theme.rowInset) {
                Image(systemName: "exclamationmark.triangle.fill")
                    .peshText(15).foregroundStyle(Self.warning)
                SettingsDetailRow(title: "Allow access to use pFlow",
                    detail: "Check access so pFlow can record your voice and insert text in other apps.") {
                    Image(systemName: "chevron.right").peshText(12).foregroundStyle(.tertiary)
                }
            }
            .padding(Theme.cardInset)
            .modifier(PeshSurface(fill: Self.warning.opacity(0.08), border: Self.warning.opacity(0.35)))
            .contentShape(Rectangle())
        }.buttonStyle(.plain)
    }

    private static let warning = Color(red: 0.95, green: 0.64, blue: 0.16)

    private var aboutSection: some View {
        HStack {
            Text("pFlow · by Pesh")
                .peshText(11).foregroundStyle(.tertiary)
            Spacer()
            Text("MIT licensed. Parakeet TDT v3 by NVIDIA: CC-BY-4.0. Core ML conversion and FluidAudio by Fluid Inference: MIT. Model and runtime licenses are included with pFlow.")
                .peshText(11).foregroundStyle(.tertiary)
        }
    }
}

/// One row that opens another page: Templates, Usage statistics, View history,
/// Dictionary. One look, and a fixed icon column so the titles line up.
struct SettingsLinkRow: View {
    let icon: String
    let title: String
    let subtitle: String
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: Theme.rowInset) {
                Image(systemName: icon)
                    .peshText(15)
                    .foregroundStyle(Theme.gradient)
                    .frame(minWidth: 22)
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).peshText(13, .medium)
                    Text(subtitle).peshText(12).foregroundStyle(.secondary)
                }
                Spacer()
                Image(systemName: "chevron.right")
                    .peshText(11, .semibold)
                    .foregroundStyle(.tertiary)
            }
            .padding(Theme.cardInset)
            .frame(maxWidth: .infinity, alignment: .leading)
            .modifier(PeshSurface())
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

struct SettingsToggleRow: View {
    let setting: SwitchText
    @Binding var isOn: Bool

    var body: some View {
        SettingsDetailRow(title: setting.title, detail: setting.line) {
            HStack(spacing: Theme.rowGap) {
                Text(setting.state(isOn)).peshText(13, .medium).fixedSize().accessibilityHidden(true)
                Toggle(setting.title, isOn: $isOn)
                    .labelsHidden()
                    .toggleStyle(PeshSwitchStyle(title: setting.title))
                    .accessibilityLabel(setting.title)
                    .accessibilityHint(setting.line)
            }
        }
    }
}

struct LiveTextSwitch: View {
    @Binding var mode: LiveTextMode
    let engine: TranscriptionEngine

    var body: some View {
        SettingsToggleRow(setting: .live, isOn: Binding(
            get: { mode.showsPreview }, set: { mode = $0 ? .showWords : .off }))
        if mode == .showWords && engine == .whisper {
            Text(LiveTextMode.whisperNote)
                .peshText(12).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }
}

/// The same title, explanation and right-side control geometry on every settings row.
private struct SettingsDetailRow<Accessory: View>: View {
    var title: String
    var detail: String
    var emphasizeDetail = false
    var inset = true
    @ViewBuilder var accessory: Accessory

    var body: some View {
        HStack(spacing: Theme.rowInset, content: {
            VStack(alignment: .leading, spacing: 2, content: {
                Text(title).peshText(13, .medium)
                Text(detail).peshText(12).foregroundStyle(emphasizeDetail ? .primary : .secondary)
            })
            Spacer(minLength: Theme.rowInset)
            accessory
        })
        .padding(.horizontal, inset ? Theme.rowInset : 0)
        .padding(.vertical, inset ? Theme.rowGap + 2 : 0)
    }
}

private struct SettingsGroup<Contents: View>: View {
    var title: String
    var padding: CGFloat = Theme.cardInset
    @ViewBuilder var contents: Contents

    var body: some View {
        VStack(alignment: .leading, spacing: Theme.rowInset, content: {
            SectionLabel(title)
            Card(padding: padding, content: { contents })
        })
    }
}
