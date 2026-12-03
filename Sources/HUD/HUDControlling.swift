import Foundation

enum HUDPhase: Equatable {
    case failed
    case pasteUnconfirmed
    case copied
    case savedToHistory
    case listening
    case confirmCancel
    // Escape once while Apple Intelligence works on a take: a second press stops the wait.
    case confirmStop
    case transcribing
    // Running the transcript through the on-device cleanup model.
    case cleaning
    // Relaunching to pick up newly granted Accessibility rights.
    case restarting
    // Recognition stopped partway; the words so far went to History.
    case liveTextKept
    // The same after live typing put words in the app; those words stay there.
    case liveTextKeptTyped
    // Dictation does not start in a password field.
    case passwordField
    // A take that was only "Template <name>": that template is on for the next takes.
    case templateOn
    // Live typing stopped during the take, so the finished text went to History only.
    case typingStopped
    // Cancelled, but the app changed, so words pFlow typed were left in place.
    case typedTextLeft

    var recordsSpeech: Bool {
        switch self {
        case .listening, .confirmCancel: return true
        default: return false
        }
    }

    var processesSpeech: Bool {
        switch self {
        case .transcribing, .cleaning, .confirmStop: return true
        default: return false
        }
    }

}

// Behind a protocol so the coordinator can be tested without a real window.
@MainActor
protocol HUDControlling: AnyObject {
    /// `livePreview` swaps the small waveform for a text preview for this take.
    func show(device: String?, livePreview: Bool)
    func setPhase(_ phase: HUDPhase)
    func setLevel(_ level: Float)
    func setPartial(_ text: String)
    /// A short status under the live words, or nil. Cleared by `show` and hide.
    func setLiveNote(_ note: String?)
    /// Swaps the capsule for the text card mid-take (Type mode after typing
    /// stopped). The card keeps the words shown so far.
    func setLivePreview(_ on: Bool)
    func hide(after seconds: Double)
    func setActions(onConfirm: @escaping () -> Void, onCancel: @escaping () -> Void)
    /// Keeps the card up with the finished words and a Copy button, because
    /// pFlow could not put them in. Nothing touches the clipboard until Copy.
    func offerCopy(_ text: String)
    /// The one plain line naming why the words did not go in. Cleared by `show`.
    func setReason(_ reason: String?)
    /// Says this build is not trusted for Accessibility and offers Grant on
    /// the card, for the whole take. Cleared by `show`.
    func setNeedsAccessibility(_ on: Bool)
    /// The template formatting this take, or the one a take turned on: the capsule names it.
    /// Cleared by `show` and hide.
    func setTemplateName(_ name: String?)
}

extension HUDControlling {
    func show(device: String?) { show(device: device, livePreview: false) }
    func setLiveNote(_ note: String?) {}
    func setLivePreview(_ on: Bool) {}
    func setReason(_ reason: String?) {}
    func setNeedsAccessibility(_ on: Bool) {}
    func setTemplateName(_ name: String?) {}
}
