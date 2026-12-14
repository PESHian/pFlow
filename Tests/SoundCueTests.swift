import AppKit
import Testing
@testable import PFlow

@MainActor
struct SoundCueTests {
    @Test func listExactlyMatchesPlayableFiles() throws {
        let choices = SoundChoice.all
        #expect(choices.map(\.name) == ["Classic", "Soft chime", "Pop", "Tick", "Bell"])
        #expect(Set(choices.map(\.id)).count == 5)
        let files = choices.flatMap { [$0.start, $0.end] }
        #expect(Set(files).count == 10)
        let folder = try #require(Bundle.main.resourceURL)
        let actual = try FileManager.default.contentsOfDirectory(atPath: folder.path).filter { $0.hasSuffix(".wav") }
        #expect(actual.sorted() == files.sorted())
        for file in files {
            let url = try #require(Bundle.main.url(forResource: file, withExtension: nil))
            let sound = try #require(NSSound(contentsOf: url, byReference: false))
            #expect(sound.duration >= 0.05 && sound.duration < 0.25)
            if file.hasSuffix("-start.wav") { #expect(sound.duration <= 0.09) }
        }
    }

    @Test func pickPreviewsOnceAndNextTakeUsesTheSavedPair() async throws {
        let scratch = ScratchDefaults("sound-choice")
        var heard = [String]()
        let spy: (String, SystemSoundPlayer.Cue) -> Void = { heard.append("\($0)-\($1)") }
        let player = SystemSoundPlayer(defaults: scratch.defaults, play: spy)
        #expect(player.selection == "classic")
        player.choose("soft-chime")
        #expect(heard == ["soft-chime-start"])
        try await Task.sleep(for: .milliseconds(450))
        #expect(heard == ["soft-chime-start", "soft-chime-stop"])
        heard = []
        let reopened = SystemSoundPlayer(defaults: try #require(UserDefaults(suiteName: scratch.name)), play: spy)
        #expect(heard.isEmpty)
        reopened.playStart()
        reopened.playStop()
        #expect(heard == ["soft-chime-start", "soft-chime-stop"])
        scratch.defaults.set("obsolete", forKey: "recordingSound")
        #expect(SystemSoundPlayer(defaults: scratch.defaults).selection == "classic")
    }

    @Test func offAndRecordingBothInterruptThePreview() async throws {
        let scratch = ScratchDefaults("sound-off")
        var heard = [String]()
        let player = SystemSoundPlayer(defaults: scratch.defaults) { heard.append("\($0)-\($1)") }
        for choice in SoundChoice.all {
            scratch.defaults.set(choice.id, forKey: "recordingSound")
            let muted = SystemSoundPlayer(defaults: scratch.defaults) { heard.append("\($0)-\($1)") }
            muted.enabled = { false }
            muted.choose(choice.id)
            muted.playStart()
            muted.playStop()
        }
        #expect(heard.isEmpty)
        player.choose("bell")
        player.enabled = { false }
        player.silence()
        player.enabled = { true }
        player.choose("pop")
        player.playStart()
        try await Task.sleep(for: .milliseconds(450))
        #expect(heard == ["bell-start", "pop-start", "pop-start"])
    }
}
