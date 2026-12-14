import Cocoa
import InputMethodKit

/// Thin IMK controller. Reports activations/deactivations and clears marked text before
/// any user key, click, or app-ended composition can act. Never commits live words.
@objc(PFlowInputController)
final class PFlowInputController: IMKInputController {
    override func activateServer(_ sender: Any!) {
        super.activateServer(sender)
        Link.shared.activated(self, client: sender as? (IMKTextInput & NSObjectProtocol))
    }

    override func deactivateServer(_ sender: Any!) {
        Link.shared.deactivated(self)
        super.deactivateServer(sender)
    }

    override func recognizedEvents(_ sender: Any!) -> Int {
        Int(NSEvent.EventTypeMask([.keyDown, .flagsChanged, .leftMouseDown, .rightMouseDown, .otherMouseDown]).rawValue)
    }

    /// L5: Clear marked text BEFORE the user's key or click acts untouched.
    /// Modifier changes (held Right Command) are ignored.
    override func handle(_ event: NSEvent!, client sender: Any!) -> Bool {
        guard let event, event.type != .flagsChanged else { return false }
        Link.shared.personInput(event.type == .keyDown ? "key" : "click", controller: self)
        return false
    }

    /// L5: Clicks directly on marked text clear it before the click acts untouched.
    override func mouseDown(onCharacterIndex index: Int, coordinate point: NSPoint, withModifier flags: Int,
                            continueTracking keepTracking: UnsafeMutablePointer<ObjCBool>!, client sender: Any!) -> Bool {
        Link.shared.personInput("click", controller: self)
        keepTracking?.pointee = false
        return false
    }

    /// L1: Never commit live words. If the app asks to commit the composition, clear instead.
    override func commitComposition(_ sender: Any!) {
        Link.shared.appCommit(self)
    }
}
