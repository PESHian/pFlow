@preconcurrency import AVFoundation
import os

final class BufferConverter {
    enum ConversionError: Error {
        case failedToCreateConverter
        case failedToCreateBuffer
        case conversionFailed(NSError?)
    }

    private var converter: AVAudioConverter?

    func convertBuffer(_ buffer: AVAudioPCMBuffer, to format: AVAudioFormat) throws -> AVAudioPCMBuffer {
        if buffer.format == format { return buffer }
        let engine: AVAudioConverter
        if let cached = converter, cached.inputFormat == buffer.format, cached.outputFormat == format {
            engine = cached
        } else {
            guard let fresh = AVAudioConverter(from: buffer.format, to: format) else {
                throw ConversionError.failedToCreateConverter
            }
            fresh.primeMethod = .none
            converter = fresh
            engine = fresh
        }
        let frames = ceil(Double(buffer.frameLength) * format.sampleRate / buffer.format.sampleRate)
        guard frames.isFinite, frames >= 0, frames <= Double(UInt32.max),
              let converted = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(max(1, frames))) else {
            throw ConversionError.failedToCreateBuffer
        }
        // AVAudioConverter may ask for input more than once during one call.
        // Only the first request owns this buffer; later requests must wait.
        let pending = OSAllocatedUnfairLock<AVAudioPCMBuffer?>(initialState: buffer)
        var failure: NSError?
        let outcome = engine.convert(to: converted, error: &failure) { _, state in
            let next = pending.withLock { value -> AVAudioPCMBuffer? in
                defer { value = nil }
                return value
            }
            state.pointee = next == nil ? .noDataNow : .haveData
            return next
        }
        if outcome == .error { throw ConversionError.conversionFailed(failure) }
        return converted
    }
}
