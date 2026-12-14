import AppKit
import ApplicationServices

enum FocusedWindow {
    private static func attribute(_ name: String, on object: AXUIElement) -> CFTypeRef? {
        var result: CFTypeRef?
        let status = AXUIElementCopyAttributeValue(object, name as CFString, &result)
        return status == .success ? result : nil
    }
    private static func child(_ name: String, of parent: AXUIElement) -> AXUIElement? {
        guard let object = attribute(name, on: parent), CFGetTypeID(object) == AXUIElementGetTypeID() else { return nil }
        return (object as! AXUIElement)
    }
    private static func value<Value>(_ name: String, on object: AXUIElement,
                                     type: AXValueType, zero: Value) -> Value? {
        guard let raw = attribute(name, on: object), CFGetTypeID(raw) == AXValueGetTypeID() else { return nil }
        let boxed = raw as! AXValue
        var decoded = zero
        if AXValueGetType(boxed) != type { return nil }
        return AXValueGetValue(boxed, type, &decoded) ? decoded : nil
    }
    private static var flipHeight: CGFloat? {
        let primary = NSScreen.screens.first(where: { $0.frame.origin == CGPoint.zero })
        return (primary ?? NSScreen.main)?.frame.height
    }
    // Accessibility's origin is the primary display's upper left; AppKit's is
    // its lower left. Negative origins on secondary displays stay negative.
    static func appKitRect(_ rect: CGRect, primaryHeight: CGFloat) -> CGRect {
        CGRect(x: rect.minX, y: primaryHeight - rect.maxY, width: rect.width, height: rect.height)
    }
    static func screen() -> NSScreen? {
        guard let front = NSWorkspace.shared.frontmostApplication else { return nil }
        let application = AXUIElementCreateApplication(front.processIdentifier)
        let focused = child(kAXFocusedWindowAttribute, of: application) ?? child(kAXMainWindowAttribute, of: application)
        guard let window = focused,
              let origin = value(kAXPositionAttribute, on: window, type: .cgPoint, zero: CGPoint.zero),
              let size = value(kAXSizeAttribute, on: window, type: .cgSize, zero: CGSize.zero),
              size.width > 0 && size.height > 0, let height = flipHeight else { return nil }
        let frame = appKitRect(CGRect(origin: origin, size: size), primaryHeight: height)
        let middle = CGPoint(x: frame.midX, y: frame.midY)
        return NSScreen.screens.first(where: { $0.frame.contains(middle) })
    }
    static func caretRect() -> NSRect? {
        let system = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(system, 0.1)
        guard let field = child(kAXFocusedUIElementAttribute, of: system) else { return nil }
        AXUIElementSetMessagingTimeout(field, 0.1)
        guard let selected = attribute(kAXSelectedTextRangeAttribute, on: field),
              CFGetTypeID(selected) == AXValueGetTypeID() else { return nil }
        var raw: CFTypeRef?
        let status = AXUIElementCopyParameterizedAttributeValue(field, kAXBoundsForRangeParameterizedAttribute as CFString,
                                                                selected, &raw)
        guard status == .success, let raw, CFGetTypeID(raw) == AXValueGetTypeID() else { return nil }
        var bounds = CGRect.zero
        if !AXValueGetValue(raw as! AXValue, .cgRect, &bounds) { return nil }
        guard bounds.origin.x.isFinite && bounds.origin.y.isFinite, let height = flipHeight else { return nil }
        return appKitRect(bounds, primaryHeight: height)
    }
}
