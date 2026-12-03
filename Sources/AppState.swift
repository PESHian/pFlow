import AppKit
import Foundation
import Observation
import SwiftData
import UniformTypeIdentifiers

@MainActor
@Observable
final class AppState {
    static let shared = AppState()

    let modelContainer: ModelContainer
    /// The History file could not be opened this launch: takes are kept until pFlow quits only.
    let historyUnavailable: Bool
    let permissions = PermissionsManager()
    let launchAtLogin = LaunchAtLoginService()
    let vocabulary = VocabularyStore()
    let templates = TemplateStore()
    let aboutYou = AboutYouStore()
    let templateFormatter = TemplateFormatter()
    let clipboardSettings = ClipboardSettings()
    let whisperModel = WhisperModelStore.shared
    var transcriptionEngine: TranscriptionEngine {
        didSet {
            transcriptionEngine.save()
            if transcriptionEngine == .parakeet { ParakeetModelStore.shared.download() }
            permissions.requiresSpeechRecognition = transcriptionEngine != .whisper
            if transcriptionEngine != .whisper { applyDictationLocale() }
        }
    }

    /// Read at the start of each take; a change applies to the next one.
    var liveTextMode: LiveTextMode {
        didSet { liveTextMode.save() }
    }

    var currentInputName: String?
    var soundsEnabled: Bool {
        didSet { savePreference(soundsEnabled, "soundsEnabled") }
    }

    var cleanupEnabled: Bool {
        didSet {
            savePreference(cleanupEnabled, "cleanupEnabled")
            if cleanupEnabled { cleanup.prewarm() }
        }
    }

    var mainPage: MainPage = .settings

    /// Settings → Troubleshooting log, off until turned on. Off deletes what was kept.
    var troubleshootingLog: Bool {
        didSet {
            UserDefaults.standard.set(troubleshootingLog, forKey: TroubleshootingLog.defaultsKey)
            TroubleshootingLog.settingChanged()
            guard !troubleshootingLog else { return }
            TroubleshootingLog.clear()
            // pFlow Dictation reads the setting every few seconds: a line it wrote meanwhile goes too.
            DispatchQueue.main.asyncAfter(deadline: .now() + TroubleshootingLog.refreshSeconds + 1) { [weak self] in
                if self?.troubleshootingLog == false { TroubleshootingLog.clear() }
            }
        }
    }

    /// Hold it to dictate (Settings → Shortcut). Takes effect at once.
    var activationKey: ActivationKey {
        didSet {
            activationKey.save()
            activationKeys.key = activationKey
        }
    }

    /// Settings → Shortcut → Press a key, while it listens.
    let keyLearning = KeyLearning()

    var showInDock: Bool {
        didSet {
            savePreference(showInDock, "showInDock")
            applyDockVisibility()
        }
    }

    /// With this and `showInDock` both off, PFlow runs on the shortcut alone and puts
    /// nothing on screen. Opening it again from Spotlight or Finder is the way back:
    /// `applicationShouldHandleReopen` surfaces a window without launching a second copy.
    var showInMenuBar: Bool {
        didSet { savePreference(showInMenuBar, "showInMenuBar") }
    }

    /// "system" follows the OS locale; otherwise a BCP-47 identifier.
    var dictationLanguage: String {
        didSet {
            savePreference(dictationLanguage, "dictationLanguage")
            applyDictationLocale()
        }
    }

    private(set) var availableLocales: [Locale] = []

    var effectiveDictationLocale: Locale {
        Self.locale(for: dictationLanguage)
    }

    nonisolated static let systemLanguage = "system"

    private(set) var coordinator: RecordingCoordinator!

    private let hotkeys = HotkeyManager()
    private let activationKeys = ActivationKeyMonitor()
    private let escapeMonitor = EscapeMonitor()
    private let injector = TextInjector()
    private let hud = HUDController()
    /// The setup page is opened by itself once per launch for a missing Accessibility grant.
    private var accessibilityWarned = false
    private let sounds = SystemSoundPlayer()
    let cleanup = TranscriptCleanupService()
    private let deviceObserver = DefaultInputObserver()
    private var history: HistoryStore!
    private var windowCloseObserver: NSObjectProtocol?
    private let dictation: DictationSession

    private init() {
        let saved = AppStartupSettings(defaults: .standard)
        (modelContainer, historyUnavailable) = HistoryContainer.make()
        soundsEnabled = saved.sounds
        showInDock = saved.dock
        showInMenuBar = saved.menuBar
        cleanupEnabled = saved.cleanup
        dictationLanguage = saved.language
        troubleshootingLog = saved.log
        transcriptionEngine = TranscriptionEngine.saved()
        activationKey = ActivationKey.saved()
        liveTextMode = LiveTextMode.saved()
        currentInputName = AudioDevices.defaultInputName()
        dictation = DictationSession(locale: Self.locale(for: saved.language))
        history = HistoryStore(context: modelContainer.mainContext)
        connectRecording()
        if !saved.log { TroubleshootingLog.clear() }
        if transcriptionEngine == .parakeet { ParakeetModelStore.shared.download() }
    }

    private static func locale(for identifier: String) -> Locale {
        if identifier == systemLanguage { return Locale.current }
        return Locale(identifier: identifier)
    }

    private func savePreference(_ value: Any, _ key: String) {
        UserDefaults.standard.set(value, forKey: key)
    }

    private func connectRecording() {
        hud.model.historySaved = !historyUnavailable
        sounds.enabled = { [weak self] in self?.soundsEnabled ?? true }
        injector.copyToClipboard = { [weak self] in self?.clipboardSettings.copyDictation == true }
        let formatter = templateFormatter
        formatter.cleanupFullDictation = { [weak self] in self?.cleanupEnabled == true }
        formatter.aboutYou = { [weak self] in self?.aboutYou.profile ?? AboutYou() }
        formatter.today = { [weak self] in self?.coordinator?.takeStartedAt ?? Date() }
        coordinator = RecordingCoordinator(
            session: dictation, injector: injector, history: history, hud: hud,
            sounds: sounds, cleaner: cleanup,
            cleanupEnabled: { [weak self] in self?.cleanupEnabled == true },
            vocabulary: { [weak self] in self?.vocabulary.preservationTerms ?? [] },
            deviceName: { [weak self] in self?.currentInputName },
            replacements: { [weak self] in self?.vocabulary.replacements ?? [] },
            spellingLanguage: { [weak self] in self?.effectiveDictationLocale.identifier(.bcp47) ?? "" },
            spellingProtected: { [weak self] in self?.dictation.contextualStrings() ?? [] },
            formatter: formatter,
            activeTemplate: { [weak self] in self?.templates.active },
            availableTemplates: { [weak self] in self?.templates.templates ?? [] },
            selectTemplate: { [weak self] template in self?.templates.activeID = template.id },
            liveTextMode: { [weak self] in self?.liveTextMode ?? .off }
        )
        dictation.contextualStrings = { [weak self] in
            guard let owner = self else { return [] }
            return AboutYou.listenFor(dictionary: owner.vocabulary.recognitionTerms, aboutYou: owner.aboutYou.profile)
        }
        dictation.selectedEngine = { [weak self] in self?.transcriptionEngine ?? .apple }
        permissions.requiresSpeechRecognition = transcriptionEngine != .whisper
    }

    func requestParakeetSwitch() {
        TranscriptionEngine.requestSwitch()
        ParakeetModelStore.shared.download()
    }

    func bootstrap() {
        configureLaunch()
        configureControls()
        prepareListeners()
    }

    private func configureLaunch() {
        let models = ParakeetModelStore.shared
        models.didBecomeReady = { [weak self] in
            guard TranscriptionEngine.completeSwitch() else { return }
            self?.transcriptionEngine = .parakeet
        }
        if UserDefaults.standard.bool(forKey: TranscriptionEngine.pendingSwitchKey) { models.download() }
        applyDockVisibility()
        observeWindowClosesForDockVisibility()
        permissions.refresh()
        launchAtLogin.refresh()
        let defaults = UserDefaults.standard
        let attempted = "pflow.loginAttempted"
        if defaults.object(forKey: attempted) == nil {
            defaults.set(true, forKey: attempted)
            launchAtLogin.set(true)
        }
        permissions.startObserving()
        InputMethodInstall.ensure()
        InputMethodLink.shared.start()
    }

    private func configureControls() {
        hud.setGrantAccessibility { [weak self] in Task { await self?.permissions.grantAccessibility() } }
        coordinator.accessibilityMissing = { [weak self] in self?.showMissingAccessibilityOnce() }
        hotkeys.disable()
        let keys = activationKeys
        keys.key = activationKey
        keys.recordingIsBusy = { [weak self] in self?.coordinator.state != .idle }
        keys.onActivation = { [weak self] in self?.activate($0) }
        coordinator.onIdle = { [weak keys] in keys?.lastTakeDone(startHeld: $0) }
        keys.start()
        escapeMonitor.onEscape = { [weak self] in self?.coordinator.handleEscape() }
        escapeMonitor.start()
    }

    private func showMissingAccessibilityOnce() {
        if accessibilityWarned { return }
        accessibilityWarned = true
        openOnboarding()
    }

    private func activate(_ effect: RightCommandActivation.Effect) {
        if effect == .start {
            NSLog("pFlow: recording requested; microphone=\(permissions.microphone), speech=\(permissions.speech), accessibility=\(permissions.accessibility)")
        }
        coordinator.handle(effect)
    }

    private func prepareListeners() {
        hud.prepare()
        prewarmSelectedListener()
        Task { [weak self] in
            let supported = await TranscriptionService.availableLocales()
            self?.availableLocales = supported.sorted { lhs, rhs in
                Self.languageName(for: lhs).localizedCaseInsensitiveCompare(Self.languageName(for: rhs)) == .orderedAscending
            }
        }
        if cleanupEnabled { cleanup.prewarm() }
        deviceObserver.start { [weak self] in self?.currentInputName = $0 }
    }

    private func prewarmSelectedListener() {
        if transcriptionEngine == .whisper { return }
        let requested = effectiveDictationLocale
        Task.detached(priority: .utility) { await DictationSession.prewarm(locale: requested) }
    }

    private func applyDockVisibility() {
        let policy: NSApplication.ActivationPolicy = showInDock ? .regular : .accessory
        NSApp.setActivationPolicy(policy)
    }

    private func observeWindowClosesForDockVisibility() {
        let notifications = NotificationCenter.default
        windowCloseObserver = notifications.addObserver(forName: NSWindow.willCloseNotification, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in
                if self?.showInDock == false { self?.applyDockVisibility() }
            }
        }
    }

    private func applyDictationLocale() {
        dictation.setLocale(effectiveDictationLocale)
        prewarmSelectedListener()
    }

    static func languageName(for locale: Locale) -> String {
        Locale.current.localizedString(forIdentifier: locale.identifier(.bcp47))
            ?? locale.identifier(.bcp47)
    }

    /// Settings → Shortcut → Press a key: the activation key starts nothing
    /// until the new one is pressed, or listening stops.
    func learnActivationKey() {
        guard coordinator.state == .idle else { return }
        activationKeys.paused = true
        keyLearning.start(onLearned: { [weak self] key in self?.activationKey = key },
                          onEnd: { [weak self] in self?.activationKeys.paused = false })
    }

    /// Settings → Troubleshooting log → Save log…: every kept line in one file,
    /// in Downloads unless the person picks another place, then shown in Finder.
    func saveTroubleshootingLog() {
        let panel = NSSavePanel()
        let day = DateFormatter()
        day.locale = Locale(identifier: "en_US_POSIX")
        day.dateFormat = "yyyy-MM-dd HHmm"
        panel.nameFieldStringValue = "pFlow log \(day.string(from: Date())).txt"
        panel.directoryURL = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask).first
        panel.allowedContentTypes = [.plainText]
        panel.canCreateDirectories = true
        let build = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "?"
        let version = "\(MacUpdates.current) (\(build))"
        panel.begin { response in
            guard response == .OK, let url = panel.url else { return }
            let os = ProcessInfo.processInfo.operatingSystemVersion
            let text = TroubleshootingLog.report(lines: TroubleshootingLog.lines(), version: version,
                                                 system: "\(os.majorVersion).\(os.minorVersion).\(os.patchVersion)")
            do {
                try text.write(to: url, atomically: true, encoding: .utf8)
                NSWorkspace.shared.activateFileViewerSelecting([url])
            } catch {
                NSSound.beep()
            }
        }
    }

    func toggleRecording() {
        keyLearning.stop()
        Task { await coordinator.toggle() }
    }

    func restartApp() {
        if coordinator.state != .idle { return }
        hud.show(device: nil)
        hud.setPhase(.restarting)
        Task {
            try? await Task.sleep(for: .milliseconds(900))
            AppRelauncher.relaunch()
        }
    }

    func presentMainWindow() {
        guard permissions.allGranted else { openOnboarding(); return }
        openMain(page: mainPage)
    }

    func openMain(page: MainPage = .settings) {
        mainPage = page
        let windows = WindowManager.shared
        windows.show(id: "main", title: "pFlow · by Pesh", size: MainWindowView.defaultSize,
                     minSize: MainWindowView.minimumSize) {
            MainWindowView().environment(self).modelContainer(self.modelContainer)
        }
    }

    func openAbout() {
        WindowManager.shared.show(id: "about", title: "About pFlow", size: NSSize(width: 360, height: 440), resizable: false,
                                  content: { AboutView() })
    }

    func openOnboarding() {
        WindowManager.shared.show(id: "onboarding", title: "Welcome to pFlow", size: NSSize(width: 460, height: 650), resizable: false,
                                  content: { OnboardingView().environment(self) })
    }
}

// Read all startup defaults in one place. Explicit false values always win over
// first-launch defaults; changing a setting later uses the same persisted keys.
struct AppStartupSettings {
    let sounds: Bool
    let dock: Bool
    let menuBar: Bool
    let cleanup: Bool
    let log: Bool
    let language: String

    init(defaults: UserDefaults) {
        func flag(_ key: String, initial: Bool) -> Bool { defaults.object(forKey: key) as? Bool ?? initial }
        sounds = flag("soundsEnabled", initial: true)
        dock = flag("showInDock", initial: false)
        menuBar = flag("showInMenuBar", initial: true)
        cleanup = flag("cleanupEnabled", initial: true)
        log = flag(TroubleshootingLog.defaultsKey, initial: false)
        language = defaults.string(forKey: "dictationLanguage") ?? AppState.systemLanguage
    }
}
