import AppKit
import SwiftUI

@MainActor
final class WindowManager {
    static let shared = WindowManager()
    private var controllers = [String: NSWindowController]()

    func updateAppearance() {
        let choice = AppearanceSettings.shared.mode
        let selected: NSAppearance?
        switch choice {
        case .system: selected = nil
        case .dark: selected = NSAppearance(named: .darkAqua)
        case .light: selected = NSAppearance(named: .aqua)
        }
        controllers.values.forEach { $0.window?.appearance = selected }
    }

    func show<Content: View>(id: String, title: String, size: NSSize,
                            minSize: NSSize? = nil, resizable: Bool = true,
                            @ViewBuilder content: () -> Content) {
        let controller: NSWindowController
        if let cached = controllers[id] {
            controller = cached
        } else {
            controller = NSWindowController(window: Self.makeWindow(
                title: title, size: size, minSize: minSize, resizable: resizable, content: content))
            controllers[id] = controller
        }
        updateAppearance()
        controller.showWindow(nil)
        controller.window?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    static func makeWindow<Content: View>(title: String, size: NSSize, minSize: NSSize?,
                                         resizable: Bool, @ViewBuilder content: () -> Content) -> NSWindow {
        let styles: NSWindow.StyleMask = resizable
            ? [.resizable, .miniaturizable, .closable, .titled]
            : [.miniaturizable, .closable, .titled]
        let result = NSWindow(contentRect: NSRect(origin: .zero, size: size),
                              styleMask: styles, backing: .buffered, defer: false)
        result.contentViewController = NSHostingController(rootView: content().modifier(PeshAppearance()))
        result.setContentSize(size)
        result.contentMinSize = minSize ?? (resizable ? NSSize.zero : size)
        result.title = title
        result.collectionBehavior = .fullScreenNone
        result.titlebarAppearsTransparent = true
        result.isReleasedWhenClosed = false
        result.center()
        return result
    }
}
