import AppKit

@MainActor
final class HUDController: HUDControlling {
    let model = HUDModel()
    private var panel: HUDPanel?
    private var hideTimer: Timer?
    /// Where Copy writes; tests pass a private pasteboard.
    private let pasteboard: NSPasteboard
    /// Where the capsule's saved spot lives; tests pass a scratch domain.
    private let defaults: UserDefaults
    /// Whether the panel is on the desktop the person is looking at (a test fakes "not").
    var isOnActiveSpace: (NSWindow) -> Bool = { $0.isOnActiveSpace }
    private var watchers: [(NotificationCenter, NSObjectProtocol)] = []
    /// Puts the card's words on the clipboard with .currentHostOnly; true when it took them.
    lazy var writeClipboard: (String) -> Bool = { [unowned self] words in
        PasteboardSnapshot.writeText(words, to: pasteboard)
    }

    init(pasteboard: NSPasteboard = .general, defaults: UserDefaults = .standard) {
        self.pasteboard = pasteboard
        self.defaults = defaults
        // Older builds saved incidental window moves and sub-threshold drags.
        for key in ["pflow.hud.x", "pflow.hud.y", "pflow.hud.spot.x", "pflow.hud.spot.y"]
            where defaults.object(forKey: key) != nil {
            defaults.removeObject(forKey: key)
        }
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

    private var smoothedLevel: Float = 0

    func setActions(onConfirm: @escaping () -> Void, onCancel: @escaping () -> Void) {
        model.onConfirm = onConfirm
        model.onCancel = onCancel
    }

    func offerCopy(_ text: String) {
        hideTimer?.invalidate()
        model.partial = text
        model.copyOffer = text
        model.copied = false
        model.onCopy = { [weak self] in
            guard let self, let words = model.copyOffer else { return }
            // Closes on Copy once the clipboard took the words; otherwise Copy stays to retry.
            let ok = writeClipboard(words)
            ReasonLog.noteLine("card: copyPressed=1 wrote=\(ok)")
            if ok {
                self.hideTimer?.invalidate()
                self.hideTimer = nil
                self.panel?.orderOut(nil)
                self.model.copied = true
            } else {
                self.model.copied = false
                ReasonLog.note("the card's Copy could not write the clipboard")
            }
        }
        model.onClose = { [weak self] in self?.hide(after: 0) }
        remeasure()
    }

    /// The card grew or shrank (whole text, reason line, Grant row): measure
    /// it again so the panel fits its content and stays on the screen.
    private func remeasure() {
        guard model.livePreview, let panel, panel.isVisible else { return }
        panel.reposition(avoidingCaret: false)
    }

    private func makePanel() -> HUDPanel {
        let created = HUDPanel(model: model, defaults: defaults)
        created.alphaValue = 0
        created.reposition()
        return created
    }

    func centerCapsule() {
        defaults.removeObject(forKey: HUDPanel.spotX)
        defaults.removeObject(forKey: HUDPanel.spotY)
        if !model.livePreview { panel?.reposition() }
    }

    func prepare() {
        if panel == nil { panel = makePanel() }
    }

    func show(device: String?, livePreview: Bool) {
        hideTimer?.invalidate()

        model.begin(device: device, preview: livePreview)
        model.onClose = { [weak self] in self?.hide(after: 0) }
        smoothedLevel = 0

        prepare()
        guard let panel else { return }

        panel.alphaValue = 0
        panel.showsCardShadow(livePreview)
        panel.reposition(avoidingCaret: false)
        panel.orderFrontRegardless()
        keepOnActiveSpace()
        if let activePanel = self.panel { reveal(activePanel) }
    }

    private func reveal(_ window: HUDPanel) {
        NSAnimationContext.runAnimationGroup({ animation in
            animation.duration = 0.12
            window.animator().alphaValue = 1
        }, completionHandler: nil)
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
        fresh.reposition(avoidingCaret: false)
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
        model.appendLevel(smoothedLevel)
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
        panel?.reposition(avoidingCaret: false)
    }

    func hide(after seconds: Double) {
        hideTimer?.invalidate()
        hideTimer = nil
        if seconds <= 0 {
            close()
        } else {
            let timer = Timer(timeInterval: seconds, repeats: false) { [weak self] _ in
                MainActor.assumeIsolated { self?.close() }
            }
            hideTimer = timer
            RunLoop.main.add(timer, forMode: .common)
        }
    }

    private func close() {
        panel?.orderOut(nil)
        model.clearTakeText()
    }

    var panelForTesting: HUDPanel? { panel }
}
