import AppKit
import SwiftUI

final class HUDPanel: NSPanel, NSWindowDelegate {
    private var positioning = false
    private let model: HUDModel
    /// Where the saved spot lives (tests pass a scratch domain).
    private let defaults: UserDefaults
    /// The spot the person dragged the capsule to. Only their own drag writes it.
    static let spotX = "pflow.hud.spot.x"
    static let spotY = "pflow.hud.spot.y"
    /// Before 0.3.21 every move was saved, AppKit's own on a resize too, so a spot
    /// saved under these names may be one nobody chose; it is not used.
    static let oldSpotKeys = ["pflow.hud.x", "pflow.hud.y"]
    /// The window's frame when the person pressed on it to drag. A move counts as
    /// theirs only while it is set and the size is unchanged: AppKit's moves on a
    /// resize change the size, pFlow's own go through `reposition`, which clears it.
    private var dragStart: NSRect?

    init(model: HUDModel, defaults: UserDefaults = .standard) {
        self.model = model
        self.defaults = defaults
        super.init(
            contentRect: NSRect(x: 0, y: 0, width: 120, height: 32),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )

        isFloatingPanel = true
        level = .floating
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        hidesOnDeactivate = false
        isOpaque = false
        // Closed when replaced by a fresh panel; ARC owns it, not AppKit.
        isReleasedWhenClosed = false
        backgroundColor = .clear
        hasShadow = false // the capsule draws its own look; the card turns the window shadow on

        let hosting = DraggableHUDView(rootView: RecordingHUDView(model: model))
        hosting.autoresizingMask = [.width, .height]
        contentView = hosting
        delegate = self
        NotificationCenter.default.addObserver(self, selector: #selector(displaysChanged),
            name: NSApplication.didChangeScreenParametersNotification, object: nil)
    }

    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }

    /// The card floats on a real window shadow; the capsule has none. The
    /// shadow follows the rounded card because the window itself is clear.
    func showsCardShadow(_ on: Bool) {
        guard hasShadow != on else { return }
        hasShadow = on
        invalidateShadow()
    }

    func reposition(avoidingCaret: Bool = false) {
        positioning = true
        dragStart = nil
        defer { positioning = false }
        let candidates = [FocusedWindow.screen(),
                          NSScreen.screens.first { $0.frame.contains(NSEvent.mouseLocation) },
                          NSScreen.main]
        guard let placementScreen = candidates.compactMap({ $0 }).first else { return }
        let visible = placementScreen.visibleFrame
        if model.livePreview {
            // Narrow screens get a narrower card instead of one that runs off the edge.
            model.previewMaxWidth = max(160, min(HUDModel.previewWidth, visible.width - 2 * Theme.cardInset))
        }

        contentView?.layoutSubtreeIfNeeded()
        let size = contentView?.fittingSize ?? NSSize(width: 120, height: 32)
        guard size.width > 0, size.height > 0 else { return }
        setContentSize(size)
        invalidateShadow()

        for key in Self.oldSpotKeys where defaults.object(forKey: key) != nil { defaults.removeObject(forKey: key) }
        var origin = NSPoint(x: visible.midX - size.width / 2, y: visible.minY + 40)
        var bounds = visible
        if defaults.object(forKey: Self.spotX) != nil {
            let spot = NSPoint(x: defaults.double(forKey: Self.spotX), y: defaults.double(forKey: Self.spotY))
            let saved = NSRect(origin: spot, size: size)
            if let display = Self.display(showing: saved, among: NSScreen.screens.map(\.visibleFrame)),
               display.contains(saved) {
                origin = spot
                bounds = display
            }
        }
        origin.x = max(bounds.minX, min(origin.x, bounds.maxX - size.width))
        origin.y = max(bounds.minY, min(origin.y, bounds.maxY - size.height))
        if avoidingCaret {
            origin = HUDPlacement.origin(for: NSRect(origin: origin, size: size),
                                         avoiding: FocusedWindow.caretRect(), in: bounds)
        }
        setFrameOrigin(origin)
    }

    /// The capsule becoming the template name chip, or back: it grows or shrinks around its
    /// center and stays on its screen. Not a drag, so the saved spot is untouched.
    /// `center`: where its middle was before the change (the hosting view may already have resized
    /// the window from its corner while laying out).
    func resize(keepingCenter center: NSPoint) {
        positioning = true
        dragStart = nil
        defer { positioning = false }
        contentView?.layoutSubtreeIfNeeded()
        let size = contentView?.fittingSize ?? frame.size
        guard size.width > 0, size.height > 0 else { return }
        var origin = NSPoint(x: center.x - size.width / 2, y: center.y - size.height / 2)
        if let bounds = screen?.visibleFrame {
            origin.x = max(bounds.minX, min(origin.x, bounds.maxX - size.width))
            origin.y = max(bounds.minY, min(origin.y, bounds.maxY - size.height))
        }
        guard NSRect(origin: origin, size: size) != frame else { return }
        setFrame(NSRect(origin: origin, size: size), display: true)
        invalidateShadow()
    }

    /// The screen area that shows most of `frame`; nil when none shows any of it
    /// (or the spot is not a number).
    static func display(showing frame: NSRect, among screens: [NSRect]) -> NSRect? {
        guard frame.origin.x.isFinite, frame.origin.y.isFinite else { return nil }
        func area(_ screen: NSRect) -> CGFloat {
            let shared = screen.intersection(frame)
            return shared.isNull ? 0 : shared.width * shared.height
        }
        guard let best = screens.max(by: { area($0) < area($1) }), area(best) > 0 else { return nil }
        return best
    }

    @objc private func displaysChanged() { reposition() }

    /// The person pressed on the panel to drag it.
    func personBeganDrag() { dragStart = frame }

    func drag(to origin: NSPoint) {
        guard let dragStart, Self.moved(from: dragStart.origin, to: origin) else { return }
        setFrameOrigin(origin)
    }

    func personEndedDrag() { dragStart = nil }

    private static func moved(from start: NSPoint, to end: NSPoint) -> Bool {
        abs(end.x - start.x) >= 4 || abs(end.y - start.y) >= 4
    }

    func capsuleMenu() -> NSMenu? {
        // AppKit tracks the menu in a nested loop that can delay the stop shortcut.
        guard !model.phase.recordsSpeech, !model.phase.processesSpeech,
              !model.livePreview, model.copyOffer == nil else { return nil }
        let menu = NSMenu()
        func add(_ title: String, _ action: Selector) {
            menu.addItem(withTitle: title, action: action, keyEquivalent: "").target = self
        }
        add("Settings", #selector(showSettings))
        add("History", #selector(showHistory))
        add("Center at bottom", #selector(centerAtBottom))
        return menu
    }

    @objc private func showSettings() { AppState.shared.openMain(page: .settings) }
    @objc private func showHistory() { AppState.shared.openMain(page: .history) }

    @objc private func centerAtBottom() {
        defaults.removeObject(forKey: Self.spotX)
        defaults.removeObject(forKey: Self.spotY)
        reposition()
    }

    override func orderFrontRegardless() {
        super.orderFrontRegardless()
        NotificationCenter.default.post(name: NSWindow.didChangeOcclusionStateNotification, object: self)
    }

    /// Hidden: a drag that was going on is over.
    override func orderOut(_ sender: Any?) {
        dragStart = nil
        super.orderOut(sender)
        NotificationCenter.default.post(name: NSWindow.didChangeOcclusionStateNotification, object: self)
    }

    /// Saves the spot only for the person's own drag: never pFlow's moves, never AppKit's on a resize.
    func windowDidMove(_ notification: Notification) {
        guard !positioning, let dragStart, frame.size == dragStart.size,
              Self.moved(from: dragStart.origin, to: frame.origin) else { return }
        defaults.set(frame.origin.x, forKey: Self.spotX)
        defaults.set(frame.origin.y, forKey: Self.spotY)
    }
}

enum HUDPlacement {
    /// Moves a card that would cover the text caret: above the caret when it
    /// fits on screen, otherwise below it. Left alone when neither fits.
    static func origin(for frame: NSRect, avoiding caret: NSRect?, in bounds: NSRect,
                       gap: CGFloat = Theme.rowInset) -> NSPoint {
        guard let caret, frame.intersects(caret.insetBy(dx: -gap / 2, dy: -gap / 2)) else { return frame.origin }
        let above = caret.maxY + gap
        if above + frame.height <= bounds.maxY { return NSPoint(x: frame.minX, y: above) }
        let below = caret.minY - gap - frame.height
        if below >= bounds.minY { return NSPoint(x: frame.minX, y: below) }
        return frame.origin
    }
}

private final class DraggableHUDView: NSHostingView<RecordingHUDView> {
    private var grab = NSPoint.zero

    override func menu(for event: NSEvent) -> NSMenu? {
        (window as? HUDPanel)?.capsuleMenu()
    }

    override func rightMouseDown(with event: NSEvent) {
        guard let menu = menu(for: event) else { return }
        NSMenu.popUpContextMenu(menu, with: event, for: self)
    }

    override var mouseDownCanMoveWindow: Bool { false }
    override func mouseDown(with event: NSEvent) {
        (window as? HUDPanel)?.personBeganDrag()
        grab = event.locationInWindow
    }

    override func mouseDragged(with event: NSEvent) {
        let point = NSEvent.mouseLocation
        (window as? HUDPanel)?.drag(to: NSPoint(x: point.x - grab.x, y: point.y - grab.y))
    }

    override func mouseUp(with event: NSEvent) {
        (window as? HUDPanel)?.personEndedDrag()
    }
}
