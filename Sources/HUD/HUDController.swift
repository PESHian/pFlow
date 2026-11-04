import AppKit

@MainActor
final class HUDController: HUDControlling {
    let model = HUDModel()
    private var panel: HUDPanel?
    private var hideTask: Task<Void, Never>?
    /// Where Copy writes; tests pass a private pasteboard.
    private let pasteboard: NSPasteboard
    /// Where the capsule's saved spot lives; tests pass a scratch domain.
    private let defaults: UserDefaults
    /// Whether the panel is on the desktop the person is looking at (a test fakes "not").
    var isOnActiveSpace: (NSWindow) -> Bool = { $0.isOnActiveSpace }
    private var watchers: [(NotificationCenter, NSObjectProtocol)] = []
    /// Puts the card's words on the clipboard; true when it took them (a test fakes a refusal).
    lazy var writeClipboard: (String) -> Bool = { [unowned self] words in
        pasteboard.clearContents()
        return pasteboard.setString(words, forType: .string)
    }

    init(pasteboard: NSPasteboard = .general, defaults: UserDefaults = .standard) {
        self.pasteboard = pasteboard
        self.defaults = defaults
        // While a take shows, a desktop switch or a display change checks the panel is still where the person is.
        for (center, name) in [(NSWorkspace.shared.notificationCenter, NSWorkspace.activeSpaceDidChangeNotification),
                               (NotificationCenter.default, NSApplication.didChangeScreenParametersNotification)] {
            let token = center.addObserver(forName: name, object: nil, queue: nil) { [weak self] _ in
                MainActor.assumeIsolated { self?.keepOnActiveSpace() }
            }
            watchers.append((center, token))
        }
    }

    deinit {
        for (center, token) in watchers { center.removeObserver(token) }
    }

    /// The one-press Accessibility Grant, run from the card's button.
    func setGrantAccessibility(_ action: @escaping () -> Void) {
        model.onGrantAccessibility = action
    }

    // Fast attack so speech registers immediately, slower release so bars glide back instead of snapping to zero between words.
    private var smoothedLevel: Float = 0

    func setActions(onConfirm: @escaping () -> Void, onCancel: @escaping () -> Void) {
        model.onConfirm = onConfirm
        model.onCancel = onCancel
    }

    func offerCopy(_ text: String) {
        hideTask?.cancel()
        model.partial = text
        model.copyOffer = text
        model.copied = false
        model.onCopy = { [weak self] in
            guard let self, let words = model.copyOffer else { return }
            // "Copied" only when the clipboard took the words; otherwise Copy stays, to press again.
            model.copied = writeClipboard(words)
            if !model.copied { ReasonLog.note("the card's Copy could not write the clipboard") }
        }
        model.onClose = { [weak self] in self?.hide(after: 0) }
        remeasure()
    }

    /// The card grew or shrank (whole text, reason line, Grant row): measure
    /// it again so the panel fits its content and stays on the screen.
    private func remeasure() {
        guard model.livePreview, let panel, panel.isVisible else { return }
        panel.reposition(avoidingCaret: true)
    }

    // Built ahead of time: creating it on first use rendered an unlaid-out window for a frame — a flicker before "Listening" appeared.
    func prepare() {
        guard panel == nil else { return }
        let panel = HUDPanel(model: model, defaults: defaults)
        panel.alphaValue = 0
        panel.reposition()
        self.panel = panel
    }

    func show(device: String?, livePreview: Bool) {
        hideTask?.cancel()

        // Reset state BEFORE the panel is on screen, so no stale frame from the previous session is ever visible.
        model.device = device
        // Every card can be closed, the reason-only ones included.
        model.onClose = { [weak self] in self?.hide(after: 0) }
        model.partial = ""
        model.liveNote = nil
        model.copyOffer = nil
        model.copied = false
        model.reason = nil
        model.needsAccessibility = false
        model.templateName = nil
        model.livePreview = livePreview
        model.colorScheme = AppearanceSettings.shared.mode.colorScheme
        model.waveformStyle = AppearanceSettings.shared.waveformStyle
        model.palette = AppearanceSettings.shared.palette
        model.level = 0
        model.levels = Array(repeating: 0, count: HUDModel.waveformSampleCount)
        model.phase = .listening
        smoothedLevel = 0

        prepare()
        guard let panel else { return }

        panel.alphaValue = 0
        panel.showsCardShadow(livePreview)
        panel.reposition(avoidingCaret: livePreview)
        panel.orderFrontRegardless()
        keepOnActiveSpace()
        guard let shown = self.panel else { return }

        // Short fade covers any residual first-frame layout settling.
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.12
            shown.animator().alphaValue = 1
        }
    }

    /// The panel is built once and reused for days. macOS can stop keeping it on
    /// every desktop (seen on a Mac with a second display: the panel stayed on one
    /// Space while the person worked on another, so no capsule showed). A shown
    /// panel that is not on the active desktop is dropped, and a fresh one is shown
    /// in its place.
    private func keepOnActiveSpace() {
        guard let stuck = panel, stuck.isVisible, !isOnActiveSpace(stuck) else { return }
        ReasonLog.note("capsule not on the active desktop: shown in a fresh panel")
        let alpha = stuck.alphaValue
        stuck.orderOut(nil)
        stuck.close()
        panel = nil
        prepare()
        guard let fresh = panel else { return }
        fresh.showsCardShadow(model.livePreview)
        fresh.reposition(avoidingCaret: model.livePreview)
        fresh.alphaValue = alpha
        fresh.orderFrontRegardless()
    }

    func setPhase(_ phase: HUDPhase) {
        let chip = showsTemplateChip, center = panelCenter
        model.phase = phase
        // The capsule turns into the template name chip (or back) with the phase: new size, same center.
        if chip != showsTemplateChip, !model.livePreview, let panel, panel.isVisible, let center { panel.resize(keepingCenter: center) }
    }

    /// The capsule shows the template's name: while it formats, or just after a take turned it on.
    private var showsTemplateChip: Bool {
        model.templateName != nil && (model.phase == .cleaning || model.phase == .templateOn)
    }

    func setLevel(_ level: Float) {
        // Follow consonants and pauses instead of holding each peak over them.
        smoothedLevel = AudioLevel.smoothWaveform(previous: smoothedLevel, input: level)
        model.level = smoothedLevel

        var samples = model.levels
        samples.removeFirst()
        samples.append(smoothedLevel)
        model.levels = samples
    }

    func setPartial(_ text: String) {
        guard model.livePreview else { return }
        let shown = LivePreviewText.tail(of: text)
        if model.partial != shown { model.partial = shown }
    }

    func setLiveNote(_ note: String?) {
        guard model.livePreview else { return }
        model.liveNote = note
    }

    func setReason(_ reason: String?) {
        guard model.reason != reason else { return }
        model.reason = reason
        remeasure()
    }

    func setNeedsAccessibility(_ on: Bool) {
        guard model.needsAccessibility != on else { return }
        model.needsAccessibility = on
        remeasure()
    }

    func setTemplateName(_ name: String?) {
        guard model.templateName != name else { return }
        let center = panelCenter
        model.templateName = name
        guard let panel, panel.isVisible else { return }
        // The card names it in its header; the capsule grows into the name chip around its center
        // (now, or when the phase that shows it comes).
        if model.livePreview { remeasure() } else if showsTemplateChip, let center { panel.resize(keepingCenter: center) }
    }

    private var panelCenter: NSPoint? { panel.map { NSPoint(x: $0.frame.midX, y: $0.frame.midY) } }

    func setLivePreview(_ on: Bool) {
        guard model.livePreview != on else { return }
        model.livePreview = on
        if !on { model.partial = ""; model.liveNote = nil }
        panel?.showsCardShadow(on)
        panel?.reposition(avoidingCaret: on)
    }

    func hide(after seconds: Double) {
        hideTask?.cancel()
        guard seconds > 0 else {
            close()
            return
        }
        hideTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
            guard !Task.isCancelled else { return }
            self?.close()
        }
    }

    // Dictated words do not stay on screen or in memory after the take.
    private func close() {
        panel?.orderOut(nil)
        model.partial = ""
        model.copyOffer = nil
        model.copied = false
        model.liveNote = nil
        model.reason = nil
        model.needsAccessibility = false
        model.templateName = nil
    }

    var panelForTesting: HUDPanel? { panel }
}
