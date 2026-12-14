import Foundation

enum HUDPhase: Equatable {
    case failed
    case copied
    case savedToHistory
    case listening
    case transcribing
    case cleaning
    case restarting
    case liveTextKept
    case passwordField
    case templateOn
    case templateNotice

    var recordsSpeech: Bool { self == .listening }

    var processesSpeech: Bool {
        self == .transcribing || self == .cleaning
    }
}

@MainActor
protocol HUDControlling: AnyObject {
    /// `livePreview` shows pFlow's non-focusing live preview for this take; false shows the capsule only.
    func show(device: String?, livePreview: Bool)
    func setPhase(_ phase: HUDPhase)
    func setLevel(_ level: Float)
    func setPartial(_ text: String)
    func setLiveNote(_ note: String?)
    func setLivePreview(_ on: Bool)
    func hide(after seconds: Double)
    func setActions(onConfirm: @escaping () -> Void, onCancel: @escaping () -> Void)
    func offerCopy(_ text: String)
    func setReason(_ reason: String?)
    func setNeedsAccessibility(_ on: Bool)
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
