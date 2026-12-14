import Foundation

/// What pFlow does with words while the person is still speaking.
/// Labels and saved values match the Windows app (`LiveTextModes`).
enum LiveTextMode: String, CaseIterable, Identifiable {
    case off
    case showWords = "type"

    var id: String { rawValue }
    static let defaultsKey = "liveTextMode"

    var title: String { SwitchText.live.state(self == .showWords) }

    var showsPreview: Bool { self != .off }

    static let whisperNote = "With Whisper, words show about a second behind, and the finished text can differ slightly from the preview."

    /// Only an absent preference defaults to Show. Malformed values stay Off.
    static func saved(in defaults: UserDefaults = .standard) -> Self {
        guard let value = defaults.object(forKey: defaultsKey) else { return .showWords }
        guard let raw = value as? String else { return .off }
        if raw == "preview" || raw == "show" || raw == "type" { return .showWords }
        return Self(rawValue: raw) ?? .off
    }

    func save(in defaults: UserDefaults = .standard) {
        defaults.set(rawValue, forKey: Self.defaultsKey)
    }
}
