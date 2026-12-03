import AVFoundation

enum AudioLevel {
    static func smoothWaveform(previous: Float, input: Float) -> Float {
        let coefficient: Float = input > previous ? 0.9 : 0.65
        return previous + (input - previous) * coefficient
    }

    /// Emphasize syllables against the recent speech peak without boosting room
    /// noise to full height. All points still come from actual microphone input.
    static func waveformLevels(_ levels: [Float]) -> [Float] {
        let peak = max(0.25, levels.max() ?? 0)
        return levels.map { pow(max(0, min(1, $0 / peak)), 1.6) * 0.9 }
    }

    static func normalized(from buffer: AVAudioPCMBuffer) -> Float {
        let count = Int(buffer.frameLength)
        if count == 0 { return 0 }
        guard let first = buffer.floatChannelData?.pointee else { return 0 }
        let samples = UnsafeBufferPointer(start: first, count: count)
        let energy = samples.reduce(Float.zero) { total, value in total + value * value }
        return normalized(rms: sqrt(energy / Float(count)))
    }

    /// Keep headroom through digital full scale. Capping at -10 dB flattens
    /// louder microphone input into identical full-height bars. A gentle curve
    /// keeps room noise low while preserving differences between syllables.
    static func normalized(rms: Float) -> Float {
        guard rms > pow(10, -45.0 / 20) else { return 0 }
        guard rms < 1 else { return 1 }
        return pow(max(0, 1 + log10(rms) / 2.25), 1.5)
    }
}
