import AVFoundation
import Foundation

// Audio arrives before a recognizer is ready. Each take owns a bounded queue;
// delivery happens outside the state lock so sinks may call back into the relay.
final class AudioBufferRelay {
    private struct State {
        var backlog: [AVAudioPCMBuffer] = []
        var destination: ((AVAudioPCMBuffer) -> Void)?
        var discarded = 0
    }
    private let mutex = NSLock()
    private var state = State()
    private let limit: Int

    init(maximumPending: Int = 1500) { limit = maximumPending }
    var dropped: Int { mutex.withLock { state.discarded } }
    #if DEBUG
    var maximumPendingForTesting: Int { limit }
    #endif

    func receive(_ buffer: AVAudioPCMBuffer) {
        let delivery = mutex.withLock { () -> ((AVAudioPCMBuffer) -> Void)? in
            if let destination = state.destination { return destination }
            if state.backlog.count >= limit { state.discarded += 1 }
            else { state.backlog.append(buffer) }
            return nil
        }
        delivery?(buffer)
    }

    func attach(_ sink: @escaping (AVAudioPCMBuffer) -> Void) {
        let waiting = mutex.withLock { () -> [AVAudioPCMBuffer] in
            let waiting = state.backlog
            state.backlog = []
            state.destination = sink
            return waiting
        }
        waiting.forEach(sink)
    }

    func reset() { mutex.withLock { state = State() } }
}
