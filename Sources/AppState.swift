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

    var mainPage: MainPage = .settings
    var currentInputName: String?

    var transcriptCleanupOn: Bool {
        didSet {
            savePreference(transcriptCleanupOn, "cleanupEnabled")
            if transcriptCleanupOn { cleanup.prewarm() }
        }
    }
    var recordingCuesOn: Bool {
        didSet {
            savePreference(recordingCuesOn, "soundsEnabled")
            if !recordingCuesOn { recordingSounds.silence() }
        }
    }

    /// Settings → Troubleshooting log, off until turned on. Off deletes what was kept.
    var troubleshootingLog: Bool {
        didSet {
            UserDefaults.standard.set(troubleshootingLog, forKey: TroubleshootingLog.defaultsKey)
            TroubleshootingLog.settingChanged()
            if !troubleshootingLog { TroubleshootingLog.clear() }
        }
    }

    /// Whether `pFlow Dictation` is enabled in Keyboard settings (refreshed on launch and activation).
    private(set) var inputMethodEnabled = InputMethodInstall.enabled

    var textModelAvailability: TextModelAvailability {
        TextModelAvailability.current()
    }

    /// Hold it to dictate (Settings → Shortcut). Takes effect at once.
    var activationKey: ActivationKey {
        didSet {
            activationKey.save()
            holdKeyEvents.key = activationKey
            InputMethodLink.shared.setActivationKey(activationKey)
        }
    }

    /// Settings → Shortcut → Press a key, while it listens.
    let keyLearning = KeyLearning()

    nonisolated static let systemLanguage = "system"
    private(set) var availableLocales: [Locale] = []
    var effectiveDictationLocale: Locale { Self.locale(for: preferredSpeechLanguage) }
    var preferredSpeechLanguage: String {
        didSet {
            savePreference(preferredSpeechLanguage, "dictationLanguage")
            applyDictationLocale()
        }
    }

    var menuIconOn: Bool {
        didSet { savePreference(menuIconOn, "showInMenuBar") }
    }
    var dockIconOn: Bool {
        didSet {
            savePreference(dockIconOn, "showInDock")
            applyDockVisibility()
        }
    }

    private(set) var coordinator: RecordingCoordinator!

    // A take owns capture, cleanup, delivery and its saved record.
    private let speechSession: DictationSession
    let cleanup = TranscriptCleanupService()
    private let textDelivery = TextInjector()
    private var savedTakes: HistoryStore!

    // Recording feedback has the same lifetime as the app.
    private let recordingCard = HUDController()
    func centerCapsule() { recordingCard.centerCapsule() }
    let recordingSounds = SystemSoundPlayer()
    private let inputDeviceEvents = DefaultInputObserver()

    // Input subscriptions stay alive between takes.
    private let holdKeyEvents = ActivationKeyMonitor()
    private let shortcutEvents = HotkeyManager()
    private var closedWindowSubscription: NSObjectProtocol?
    private var didOfferAccessSetup = false

    var recordingSoundsEnabled: Bool { recordingSounds.enabled() }
    var deliveryKeysHeldForTesting: Bool { textDelivery.keysHeld() }
    var activationMonitorForTesting: ActivationKeyMonitor { holdKeyEvents }

    private init() {
        let saved = AppStartupSettings(defaults: .standard)
        (modelContainer, historyUnavailable) = HistoryContainer.make()
        recordingCuesOn = saved.sounds
        dockIconOn = saved.dock
        menuIconOn = saved.menuBar
        transcriptCleanupOn = saved.cleanup
        preferredSpeechLanguage = saved.language
        troubleshootingLog = saved.log
        transcriptionEngine = TranscriptionEngine.saved()
        activationKey = ActivationKey.saved()
        liveTextMode = LiveTextMode.saved()
        currentInputName = AudioDevices.defaultInputName()
        let locale = Self.locale(for: saved.language)
        #if DEBUG
        if let replayPath = ProcessInfo.processInfo.environment["PFLOW_REPLAY_NEXT_AUDIO"], !replayPath.isEmpty {
            DictationSession.assumeSupported(locale)
            speechSession = DictationSession(
                locale: locale,
                capture: QueuedFileCapture(next: URL(fileURLWithPath: replayPath)),
                appleEngine: { ReplayTranscriber.forCurrentFile() },
                appleLiveEngine: nil
            )
        } else {
            speechSession = DictationSession(locale: locale)
        }
        #else
        speechSession = DictationSession(locale: locale)
        #endif
        savedTakes = HistoryStore(context: modelContainer.mainContext)
        refreshTemplateAvailability()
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
        recordingCard.model.historySaved = !historyUnavailable
        recordingSounds.enabled = { [weak self] in self?.recordingCuesOn ?? true }
        textDelivery.copyToClipboard = { [weak self] in self?.clipboardSettings.copyDictation == true }
        textDelivery.keysHeld = { [weak self] in
            PersonInput.blockingKeysHeld(
                triggerKey: self?.activationKey,
                triggerDown: self?.holdKeyEvents.isTriggerKeyHeld == true
            )
        }
        let formatter = templateFormatter
        formatter.cleanupFullDictation = { [weak self] in self?.transcriptCleanupOn == true }
        formatter.aboutYou = { [weak self] in self?.aboutYou.profile ?? AboutYou() }
        formatter.today = { [weak self] in self?.coordinator?.takeStartedAt ?? Date() }
        coordinator = RecordingCoordinator(
            session: speechSession, injector: textDelivery, history: savedTakes, hud: recordingCard,
            sounds: recordingSounds, cleaner: cleanup,
            cleanupEnabled: { [weak self] in self?.transcriptCleanupOn == true },
            vocabulary: { [weak self] in self?.vocabulary.preservationTerms ?? [] },
            deviceName: { [weak self] in self?.currentInputName },
            replacements: { [weak self] in self?.vocabulary.replacements ?? [] },
            spellingLanguage: { [weak self] in self?.effectiveDictationLocale.identifier(.bcp47) ?? "" },
            spellingProtected: { [weak self] in self?.speechSession.contextualStrings() ?? [] },
            formatter: formatter,
            activeTemplate: { [weak self] in self?.templates.active },
            availableTemplates: { [weak self] in self?.templates.templates ?? [] },
            selectTemplate: { [weak self] template in self?.templates.activeID = template.id },
            liveTextMode: { [weak self] in self?.liveTextMode ?? .off },
            liveCursor: InputMethodLink.shared
        )
        speechSession.contextualStrings = { [weak self] in
            guard let owner = self else { return [] }
            return AboutYou.listenFor(dictionary: owner.vocabulary.recognitionTerms, aboutYou: owner.aboutYou.profile)
        }
        speechSession.selectedEngine = { [weak self] in self?.transcriptionEngine ?? .apple }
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
        #if DEBUG
        startVMReplayMonitorIfRequested()
        #endif
    }

    #if DEBUG
    private var vmMonitorTask: Task<Void, Never>?

    private func startVMReplayMonitorIfRequested() {
        let env = ProcessInfo.processInfo.environment
        guard let statusPath = env["PFLOW_VM_STATUS_FILE"], !statusPath.isEmpty else { return }
        let liveFile = env["PFLOW_VM_LIVE_MODE_FILE"]
        let copyFile = env["PFLOW_VM_COPY_MODE_FILE"]
        let cancelFile = env["PFLOW_VM_CANCEL_FILE"]
        var previewOrigins: [[Double]] = []
        var recordingPreviewSamples = 0
        var lastRecordedState = ""
        vmMonitorTask?.cancel()
        vmMonitorTask = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                guard let self else { return }
                if let liveFile, let raw = try? String(contentsOfFile: liveFile, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines),
                   let mode = LiveTextMode(rawValue: raw), self.liveTextMode != mode {
                    self.liveTextMode = mode
                }
                if let copyFile, let raw = try? String(contentsOfFile: copyFile, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines) {
                    let on = (raw == "1" || raw == "true")
                    if self.clipboardSettings.copyDictation != on { self.clipboardSettings.copyDictation = on }
                }
                if let cancelFile, FileManager.default.fileExists(atPath: cancelFile) {
                    try? FileManager.default.removeItem(atPath: cancelFile)
                    await self.coordinator.cancel()
                }
                let stateStr = "\(self.coordinator.state)"
                if stateStr == "recording" && lastRecordedState == "idle" {
                    previewOrigins.removeAll()
                    recordingPreviewSamples = 0
                }
                if let panel = self.recordingCard.panelForTesting, panel.isVisible, self.recordingCard.model.livePreview {
                    previewOrigins.append([Double(panel.frame.origin.x), Double(panel.frame.origin.y)])
                    if stateStr == "recording" { recordingPreviewSamples += 1 }
                }
                lastRecordedState = stateStr
                let historyCount = (try? self.modelContainer.mainContext.fetchCount(FetchDescriptor<Transcript>())) ?? -1
                let spacingLine = ReasonLog.recent.last(where: { $0.hasPrefix("spacing:") }) ?? ""
                let outcomeStr: String
                if let o = self.coordinator.lastOutcome {
                    outcomeStr = o.logName
                } else if self.coordinator.state == .idle && self.recordingCard.model.phase == .passwordField {
                    outcomeStr = "startRefused.password"
                } else {
                    outcomeStr = "none"
                }
                let cardVisible = (self.recordingCard.panelForTesting?.isVisible == true && self.recordingCard.model.copyOffer != nil)
                let moved = previewOrigins.count > 1 && previewOrigins.dropFirst().contains { $0 != previewOrigins[0] }
                let im = InputMethodLink.shared.metrics
                let payload: [String: Any] = [
                    "state": stateStr,
                    "outcome": outcomeStr,
                    "historyCount": historyCount,
                    "cardVisible": cardVisible,
                    "previewSamples": previewOrigins.count,
                    "recordingPreviewSamples": recordingPreviewSamples,
                    "previewMoved": moved,
                    "putBackReport": self.textDelivery.clipboardHold.putBackReport,
                    "clipboardHoldPending": self.textDelivery.clipboardHold.hasPending,
                    "spacingLog": spacingLine,
                    "liveTextMode": self.liveTextMode.rawValue,
                    "copyDictation": self.clipboardSettings.copyDictation,
                    "imEnabled": InputMethodLink.shared.isInputMethodEnabled,
                    "imConnected": InputMethodLink.shared.connected,
                    "imPhase": im.phase.rawValue,
                    "imAttached": im.attached,
                    "imUpdateCount": im.updateCount,
                    "imAckCount": im.ackCount,
                    "imMaxMarkedLength": im.maxMarkedLength,
                    "imClearConfirmed": im.clearConfirmed as Any,
                    "imKeyboardRestoredMs": im.keyboardRestoredMs as Any,
                    "imInterruptedReason": im.interruptedReason ?? "",
                    "imLeftoverCount": im.leftoverCount,
                    "imAttachBounces": im.attachBounces,
                    "tapLatency": {
                        let t = PersonInput.shared.tapLatencySummaryUs()
                        return [
                            "idleCount": t.idleCount, "idleMedianUs": round(t.idleMedianUs * 10) / 10, "idleMaxUs": round(t.idleMaxUs * 10) / 10,
                            "clickMaxUs": round(t.clickMaxUs * 10) / 10,
                            "liveCount": t.liveCount, "liveMedianUs": round(t.liveMedianUs * 10) / 10, "liveMaxUs": round(t.liveMaxUs * 10) / 10,
                        ]
                    }(),
                    "currentInputSource": InputMethodInstall.currentSourceID() ?? "",
                ]
                if let data = try? JSONSerialization.data(withJSONObject: payload) {
                    try? data.write(to: URL(fileURLWithPath: statusPath), options: .atomic)
                }
                try? await Task.sleep(for: .milliseconds(40))
            }
        }
    }
    #endif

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
        setupInputMethod()
    }

    func setupInputMethod() {
        InputMethodLink.shared.setActivationKey(activationKey)
        PersonInput.shared.isLiveWordsShowing = {
            InputMethodLink.shared.isShowingMarkedForTap
        }
        PersonInput.shared.beforeUserInput = { kind, keyCode in
            InputMethodLink.shared.clearBeforeUserInputSync(kind: kind, keyCode: keyCode)
        }
        PersonInput.shared.onUserInput = { [weak self] kind, keyCode in
            Task { @MainActor in
                guard let self else { return }
                InputMethodLink.shared.userInputObserved(kind: kind, keyCode: keyCode, activationKey: self.activationKey)
            }
        }
        InputMethodLink.shared.start()
        InputMethodInstall.ensure()
        refreshInputMethodStatus()
        Task { @MainActor [weak self] in
            guard let self else { return }
            _ = await InputMethodCleanup.restoreIfSelectedAtLaunch(duringTake: { self.coordinator.state != .idle })
            #if !DEBUG
            _ = await InputMethodCleanup.run(duringTake: { self.coordinator.state != .idle })
            #endif
            self.refreshInputMethodStatus()
        }
    }

    func refreshInputMethodStatus() {
        inputMethodEnabled = InputMethodInstall.enabled
        if inputMethodEnabled { InputMethodInstall.launch() }
    }

    func endLiveCursorOnTerminate() {
        InputMethodLink.shared.endTake(clearMarked: true)
    }

    func refreshTemplateAvailability() {
        _ = TemplateAvailability.clearUnavailableSaved(store: templates, model: textModelAvailability)
    }

    func flushPendingClipboardRestore() {
        textDelivery.flushPendingClipboardRestore()
    }

    private func configureControls() {
        recordingCard.setGrantAccessibility { [weak self] in Task { await self?.permissions.grantAccessibility() } }
        coordinator.accessibilityMissing = { [weak self] in self?.showMissingAccessibilityOnce() }
        shortcutEvents.disable()
        let keys = holdKeyEvents
        keys.key = activationKey
        keys.recordingIsBusy = { [weak self] in self?.coordinator.state != .idle }
        keys.onActivation = { [weak self] in self?.activate($0) }
        keys.start()
    }

    private func showMissingAccessibilityOnce() {
        if didOfferAccessSetup { return }
        didOfferAccessSetup = true
        openOnboarding()
    }

    private func activate(_ effect: RightCommandActivation.Effect) {
        if effect == .start {
            NSLog("pFlow: recording requested; microphone=\(permissions.microphone), speech=\(permissions.speech), accessibility=\(permissions.accessibility)")
        }
        coordinator.handle(effect)
    }

    private func prepareListeners() {
        recordingCard.prepare()
        prewarmSelectedListener()
        Task { [weak self] in
            let supported = await TranscriptionService.availableLocales()
            self?.availableLocales = supported.sorted { lhs, rhs in
                Self.languageName(for: lhs).localizedCaseInsensitiveCompare(Self.languageName(for: rhs)) == .orderedAscending
            }
        }
        if transcriptCleanupOn { cleanup.prewarm() }
        inputDeviceEvents.start { [weak self] in self?.currentInputName = $0 }
    }

    private func prewarmSelectedListener() {
        #if DEBUG
        if let replay = ProcessInfo.processInfo.environment["PFLOW_REPLAY_NEXT_AUDIO"], !replay.isEmpty { return }
        #endif
        if transcriptionEngine == .whisper { return }
        let requested = effectiveDictationLocale
        Task.detached(priority: .utility) { await DictationSession.prewarm(locale: requested) }
    }

    static func dockPolicy(_ visible: Bool) -> NSApplication.ActivationPolicy {
        visible ? .regular : .accessory
    }

    private func applyDockVisibility() {
        NSApp.setActivationPolicy(Self.dockPolicy(dockIconOn))
    }

    private func observeWindowClosesForDockVisibility() {
        let notifications = NotificationCenter.default
        closedWindowSubscription = notifications.addObserver(forName: NSWindow.willCloseNotification, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in
                if self?.dockIconOn == false { self?.applyDockVisibility() }
            }
        }
    }

    private func applyDictationLocale() {
        speechSession.setLocale(effectiveDictationLocale)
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
        holdKeyEvents.paused = true
        keyLearning.start(onLearned: { [weak self] key in self?.activationKey = key },
                          onEnd: { [weak self] in self?.holdKeyEvents.paused = false })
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
        recordingCard.show(device: nil)
        recordingCard.setPhase(.restarting)
        Task {
            try? await Task.sleep(for: .milliseconds(900))
            await AppRelauncher.relaunch { [weak self] in self?.recordingCard.hide(after: 0) }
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
