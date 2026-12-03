import AppKit

protocol SoundPlaying {
    func playStart()
    func playStop()
}

final class SystemSoundPlayer: SoundPlaying {
    enum Cue: String { case start, stop }
    var enabled: () -> Bool = { true }
    private let play: (Cue) -> Void

    init(play: ((Cue) -> Void)? = nil) {
        if let play { self.play = play; return }
        let loaded: [Cue: NSSound] = [Cue.start, .stop].reduce(into: [:]) { sounds, cue in
            guard let url = Bundle.main.url(forResource: "dictation-" + cue.rawValue, withExtension: "wav"),
                  let sound = NSSound(contentsOf: url, byReference: false) else { return }
            sounds[cue] = sound
        }
        self.play = { cue in
            guard let sound = loaded[cue] else { return }
            sound.volume = 0.18
            sound.stop()
            sound.play()
        }
    }

    private func emit(_ cue: Cue) { if enabled() { play(cue) } }
    func playStart() { emit(.start) }
    func playStop() { emit(.stop) }
}
