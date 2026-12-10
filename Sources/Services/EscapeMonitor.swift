import AppKit
import Carbon.HIToolbox

@MainActor
final class EscapeMonitor {
    var onEscape: (() -> Void)?
    private var registrations: [Any] = []
    private static weak var active: EscapeMonitor?

    private nonisolated static func inspect(_ event: NSEvent) {
        if event.keyCode == UInt16(kVK_Escape) {
            Task { @MainActor in active?.onEscape?() }
        }
    }

    func start() {
        stop()
        Self.active = self
        let outside = NSEvent.addGlobalMonitorForEvents(matching: .keyDown, handler: Self.inspect)
        let inside = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            Self.inspect(event)
            return event
        }
        registrations = [outside, inside].compactMap { $0 }
    }

    func stop() {
        registrations.forEach(NSEvent.removeMonitor)
        registrations = []
        if Self.active === self { Self.active = nil }
    }
}
