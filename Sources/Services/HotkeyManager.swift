import KeyboardShortcuts

extension KeyboardShortcuts.Name {
    static let toggleRecording = Self("toggleRecording", default: .init(.d, modifiers: [.command, .shift]))
}

@MainActor
final class HotkeyManager {
    private var action: (() -> Void)?
    func disable() { KeyboardShortcuts.disable(.toggleRecording) }
    func onToggle(_ action: @escaping () -> Void) {
        self.action = action
        KeyboardShortcuts.onKeyDown(for: .toggleRecording) { [weak self] in
            guard let owner = self else { return }
            owner.action?()
        }
    }
}
