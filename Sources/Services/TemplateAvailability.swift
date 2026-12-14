import Foundation
import FoundationModels

struct TextModelAvailability: Equatable {
    let supported: Bool
    let filesPresent: Bool
    let enabled: Bool

    var ready: Bool { supported && filesPresent && enabled }

    @MainActor
    static func current(intelligence: IntelligenceSettings = .shared) -> TextModelAvailability {
        if intelligence.resolvedMode == .privateCloud {
            return TextModelAvailability(supported: true, filesPresent: true, enabled: true)
        }
        switch SystemLanguageModel.default.availability {
        case .available:
            return TextModelAvailability(supported: true, filesPresent: true, enabled: true)
        case .unavailable(let reason):
            switch reason {
            case .deviceNotEligible:
                return TextModelAvailability(supported: false, filesPresent: false, enabled: false)
            case .appleIntelligenceNotEnabled:
                return TextModelAvailability(supported: true, filesPresent: true, enabled: false)
            case .modelNotReady:
                return TextModelAvailability(supported: true, filesPresent: false, enabled: true)
            @unknown default:
                return TextModelAvailability(supported: false, filesPresent: false, enabled: false)
            }
        }
    }
}

enum TemplateTakeOutcome: Equatable {
    case none
    case succeeded
    case spokenDidNotRun
    case savedReadyFailed
    case savedUnavailable
}

/// One shared rule (plan Settings item 7) matching Windows PFlow.Core.TemplateAvailability:
/// whether a template can be chosen, clearing an unusable saved choice, deciding a take's
/// outcome, and gating the "template did not run" notice.
enum TemplateAvailability {
    static let didNotRunNotice = "The template did not run. Plain dictation was used instead."

    static func canChoose(_ template: DictationTemplate?, model: TextModelAvailability) -> Bool {
        guard let template else { return true }
        return !template.needsAI || model.ready
    }

    static func unavailableReason(_ template: DictationTemplate?, model: TextModelAvailability) -> String? {
        guard !canChoose(template, model: model) else { return nil }
        if !model.supported { return "Apple Intelligence is not supported on this Mac." }
        if !model.filesPresent { return "Apple Intelligence is still getting ready on this Mac." }
        return "Turn on Apple Intelligence in System Settings to use this template."
    }

    static func outcome(template: DictationTemplate?, model: TextModelAvailability, spoken: Bool, modelSucceeded: Bool) -> TemplateTakeOutcome {
        guard let template else { return .none }
        if !template.needsAI { return .succeeded }
        if !canChoose(template, model: model) {
            return spoken ? .spokenDidNotRun : .savedUnavailable
        }
        if modelSucceeded { return .succeeded }
        return spoken ? .spokenDidNotRun : .savedReadyFailed
    }

    @MainActor
    @discardableResult
    static func clearUnavailableSaved(store: TemplateStore, model: TextModelAvailability) -> Bool {
        guard let activeID = store.activeID else { return false }
        let saved = store.templates.first { $0.id == activeID }
        if let saved, canChoose(saved, model: model) { return false }
        store.activeID = nil
        return true
    }
}

/// Process-lifetime gate for Settings item 7c: a ready-model failure on a saved template
/// shows once, then stays quiet until a template take succeeds or pFlow restarts.
final class TemplateNoticeGate: @unchecked Sendable {
    private let lock = NSLock()
    private var savedFailureNotified = false

    func takeNotice(outcome: TemplateTakeOutcome, delivered: Bool) -> String? {
        lock.withLock {
            if outcome == .succeeded {
                savedFailureNotified = false
                return nil
            }
            guard delivered else { return nil }
            switch outcome {
            case .spokenDidNotRun:
                return TemplateAvailability.didNotRunNotice
            case .savedReadyFailed:
                guard !savedFailureNotified else { return nil }
                savedFailureNotified = true
                return TemplateAvailability.didNotRunNotice
            case .none, .succeeded, .savedUnavailable:
                return nil
            }
        }
    }
}
