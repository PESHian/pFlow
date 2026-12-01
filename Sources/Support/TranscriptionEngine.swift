import Foundation

enum TranscriptionEngine: String, CaseIterable, Identifiable {
    case parakeet, apple, whisper
    var id: String { rawValue }
    var title: String {
        switch self {
        case .parakeet: return "Parakeet (default)"
        case .apple: return "Apple"
        case .whisper: return "Whisper (local)"
        }
    }
    static let defaultsKey = "transcriptionEngine"
    static let pendingSwitchKey = "parakeetSwitchPending"
    static let noticeKey = "parakeetNoticeSeen"

    static func saved(in defaults: UserDefaults = .standard) -> Self {
        if let value = defaults.string(forKey: defaultsKey) {
            return Self(rawValue: value) ?? .apple
        }
        // Older Apple installs never had to save an engine choice.
        let updating = ["soundsEnabled", "cleanupEnabled", "showInDock", "dictationLanguage", "pflow.loginAttempted"]
            .contains { defaults.object(forKey: $0) != nil }
        let choice: Self = updating ? .apple : .parakeet
        choice.save(in: defaults)
        if !updating { defaults.set(true, forKey: noticeKey) }
        return choice
    }

    static func takeNotice(in defaults: UserDefaults = .standard) -> Bool {
        let engine = saved(in: defaults)
        guard engine != .parakeet, !defaults.bool(forKey: noticeKey) else { return false }
        defaults.set(true, forKey: noticeKey) // Closing the notice counts as seeing it.
        return true
    }

    static func requestSwitch(in defaults: UserDefaults = .standard) {
        defaults.set(true, forKey: pendingSwitchKey)
    }
    static func completeSwitch(in defaults: UserDefaults = .standard) -> Bool {
        guard defaults.bool(forKey: pendingSwitchKey) else { return false }
        Self.parakeet.save(in: defaults)
        return true
    }

    func save(in defaults: UserDefaults = .standard) {
        defaults.set(rawValue, forKey: Self.defaultsKey)
        defaults.removeObject(forKey: Self.pendingSwitchKey)
    }
}

enum ParakeetLanguages {
    static let supported = Set("bg hr cs da nl en et fi fr de el hu it lv lt mt pl pt ro sk sl es sv ru uk".split(separator: " ").map(String.init))
    static func supports(_ locale: Locale) -> Bool {
        supported.contains(locale.language.languageCode?.identifier ?? "")
    }
}
