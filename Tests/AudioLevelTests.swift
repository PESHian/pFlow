import Testing
import AVFoundation
@testable import PFlow

struct AudioLevelTests {
    @Test func waveformFollowsSyllablesWithoutHoldingPeaks() {
        #expect(AudioLevel.smoothWaveform(previous: 0, input: 0.8) > 0.65)
        let afterDip = AudioLevel.smoothWaveform(previous: 0.8, input: 0.2)
        #expect(afterDip < 0.45)
        #expect(afterDip >= 0.2)
    }

    @Test func subtleSpeechChangesHaveVisibleContrast() {
        let levels = AudioLevel.waveformLevels([0.28, 0.3, 0.34])
        #expect(levels[0] < levels[1] && levels[1] < levels[2])
        #expect(levels[2] - levels[0] > 0.15)
        #expect(levels[2] < 1)
    }

    @Test func waveformKeepsNoiseLowAndSilenceFlat() {
        #expect(AudioLevel.waveformLevels([0, 0, 0]) == [0, 0, 0])
        #expect(AudioLevel.waveformLevels([0, 0.01, 0.02]).allSatisfy { $0 < 0.1 })
    }

    @Test func louderMicrophonesRetainHeadroomAndDynamics() {
        let levels = [Float(0.32), 0.5, 0.8].map { AudioLevel.normalized(rms: $0) }
        #expect(levels[0] < levels[1])
        #expect(levels[1] < levels[2])
        #expect(levels[2] < 0.98)
        #expect(levels[2] - levels[0] > 0.2)
    }

    @Test func microphoneBuffersFollowSpeechAndReturnToSilence() throws {
        let format = try #require(AVAudioFormat(standardFormatWithSampleRate: 48_000, channels: 1))
        let buffer = try #require(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 1024))
        buffer.frameLength = 1024
        let samples = try #require(buffer.floatChannelData?[0])
        let levels = [Float(0.02), 0.45, 0.75, 0].map { amplitude in
            for i in 0..<1024 { samples[i] = i.isMultiple(of: 2) ? amplitude : -amplitude }
            return AudioLevel.normalized(from: buffer)
        }
        #expect(levels[0] < levels[1])
        #expect(levels[1] < levels[2])
        #expect(levels[2] < 1)
        #expect(levels[3] == 0)
    }

}

struct BufferConverterTests {
    @Test func identicalFormatReturnsTheOwnedBuffer() throws {
        let format = try #require(AVAudioFormat(standardFormatWithSampleRate: 16000, channels: 1))
        let input = try #require(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 128))
        input.frameLength = 128
        #expect(try BufferConverter().convertBuffer(input, to: format) === input)
    }

    @Test func resamplingPreservesDurationAndSoundAcrossInputFormatChanges() throws {
        let converter = BufferConverter()
        let outputFormat = try #require(AVAudioFormat(standardFormatWithSampleRate: 16000, channels: 1))
        for rate in [48000.0, 44100.0, 48000.0] {
            let format = try #require(AVAudioFormat(standardFormatWithSampleRate: rate, channels: 1))
            let frames = AVAudioFrameCount(rate / 10)
            let input = try #require(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: frames))
            input.frameLength = frames
            let samples = try #require(input.floatChannelData?[0])
            for i in 0..<Int(frames) { samples[i] = Float(sin(Double(i) * 2 * .pi * 440 / rate)) * 0.2 }
            let output = try converter.convertBuffer(input, to: outputFormat)
            #expect(output.format == outputFormat)
            #expect(abs(Int(output.frameLength) - 1600) < 50)
            let converted = try #require(output.floatChannelData?[0])
            #expect((0..<Int(output.frameLength)).contains { abs(converted[$0]) > 0.1 })
        }
    }
}

extension AudioLevelTests {
    @Test func gainCurveCoversSilenceSpeechAndClipping() {
        let amplitudes: [Float] = [0, 0.00001, 0.01, 0.04, 0.2, 0.7, 1, 4]
        let meter = amplitudes.map(AudioLevel.normalized(rms:))
        #expect(Array(meter.prefix(2)) == [0, 0])
        #expect(Array(meter.suffix(2)) == [1, 1])
        #expect(zip(meter, meter.dropFirst()).allSatisfy { $0 <= $1 })
        #expect(meter[4] - meter[3] > 0.25)
    }
}
