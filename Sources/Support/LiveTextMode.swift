import Foundation

/// What pFlow does with words while the person is still speaking.
/// Labels and saved values match the Windows app (`LiveTextModes`).
enum LiveTextMode: String, CaseIterable, Identifiable {
    case off
    case showWords = "type"

    var id: String { rawValue }
    static let defaultsKey = "liveTextMode"

    var title: String {
        switch self {
        case .off: return "Off"
        case .showWords: return "Show words while I talk"
        }
    }

    var showsPreview: Bool { self != .off }

    static func note(for mode: LiveTextMode, engine: TranscriptionEngine = .parakeet) -> String {
        switch mode {
        case .off:
            return "Words appear in your app after you stop talking."
        case .showWords:
            var text = "Shows your words at the cursor while you talk, with pFlow's preview as a backup, and pastes the finished text when you stop."
            if engine == .whisper {
                text += " With Whisper, words show about a second behind, and the finished text can differ slightly from the preview."
            }
            return text
        }
    }

    /// Missing or unknown saved values are Off. Both saved `type` and `preview` read as Show.
    static func saved(in defaults: UserDefaults = .standard) -> Self {
        let raw = defaults.string(forKey: defaultsKey) ?? ""
        if raw == "preview" || raw == "show" || raw == "type" { return .showWords }
        return Self(rawValue: raw) ?? .off
    }

    func save(in defaults: UserDefaults = .standard) {
        defaults.set(rawValue, forKey: Self.defaultsKey)
    }
}
