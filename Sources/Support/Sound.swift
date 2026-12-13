import AppKit
import Observation

protocol SoundPlaying {
    func playStart()
    func playStop()
}

struct SoundChoice: Decodable, Identifiable {
    let id, name, start, end: String

    static let all: [Self] = {
        guard let url = Bundle.main.url(forResource: "sounds", withExtension: "json"),
              let data = try? Data(contentsOf: url) else { return [] }
        return (try? JSONDecoder().decode([Self].self, from: data)) ?? []
    }()
}

@Observable
final class SystemSoundPlayer: SoundPlaying {
    enum Cue { case start, stop }
    var enabled: () -> Bool = { true }
    private(set) var selection: String
    private let defaults: UserDefaults
    private let loaded: [String: NSSound]
    private let play: (String, Cue) -> Void
    private var preview: Task<Void, Never>?

    init(defaults: UserDefaults = .standard, play: ((String, Cue) -> Void)? = nil) {
        self.defaults = defaults
        let saved = defaults.string(forKey: "recordingSound")
        selection = SoundChoice.all.first { $0.id == saved }?.id ?? "classic"
        var sounds = [String: NSSound]()
        for choice in SoundChoice.all {
            for file in [choice.start, choice.end] {
                if let url = Bundle.main.url(forResource: file, withExtension: nil) {
                    sounds[file] = NSSound(contentsOf: url, byReference: false)
                }
            }
        }
        loaded = sounds
        self.play = play ?? { id, cue in
            guard let choice = SoundChoice.all.first(where: { $0.id == id }),
                  let sound = sounds[cue == .start ? choice.start : choice.end] else { return }
            sound.volume = 0.18
            sound.stop()
            sound.play()
        }
    }

    func choose(_ id: String) {
        guard enabled(), SoundChoice.all.contains(where: { $0.id == id }) else { return }
        silence()
        selection = id
        defaults.set(id, forKey: "recordingSound")
        play(id, .start)
        preview = Task { @MainActor [weak self] in
            do { try await Task.sleep(for: .milliseconds(300)) } catch { return }
            self?.playStop()
        }
    }

    func silence() {
        preview?.cancel()
        preview = nil
        for sound in loaded.values where sound.isPlaying { sound.stop() }
    }

    func playStart() {
        silence()
        if enabled() { play(selection, .start) }
    }
    func playStop() { if enabled() { play(selection, .stop) } }
}
