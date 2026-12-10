import AVFoundation

final class AudioCaptureService {
    var onBuffer: ((AVAudioPCMBuffer) -> Void)?
    var onLevel: ((Float) -> Void)?
    var onLost: (() -> Void)?
    static let silenceAfterChange: TimeInterval = 2
    private(set) var isRunning = false
    private var paused = false
    private var rebuilding = false
    private var engine = AVAudioEngine()
    private var observation: NSObjectProtocol?
    private let counts = NSLock()
    private var received = 0

    func start() throws {
        try buildGraph()
        isRunning = true
    }
    func pause() {
        paused = true
        if isRunning { engine.pause() }
    }
    func resume() throws {
        paused = false
        if isRunning { try engine.start() }
    }
    func stop() {
        discardObservation()
        if isRunning { stopGraph() }
        isRunning = false
        // Releasing the HAL input unit also frees a Bluetooth mic's call mode.
        engine = AVAudioEngine()
    }

    private func stopGraph() {
        engine.inputNode.removeTap(onBus: 0)
        engine.stop()
    }
    private func discardObservation() {
        if let token = observation { NotificationCenter.default.removeObserver(token) }
        observation = nil
    }
    private func buildGraph() throws {
        discardObservation()
        engine.stop()
        engine = AVAudioEngine()
        observeGraph()
        var swiftFailure: Error?
        let exception = AudioExceptionBoundary.run { [self] in
            let input = engine.inputNode
            input.removeTap(onBus: 0)
            let current = input.outputFormat(forBus: 0)
            if current.sampleRate > 0 && current.channelCount > 0 {
                input.installTap(onBus: 0, bufferSize: 2048, format: nil) { [weak self] buffer, _ in
                    self?.accept(buffer)
                }
            }
            engine.prepare()
            do { try engine.start() } catch { swiftFailure = error }
        }
        if let failure = exception ?? swiftFailure {
            discardObservation()
            engine.inputNode.removeTap(onBus: 0)
            throw failure
        }
    }
    private func accept(_ buffer: AVAudioPCMBuffer) {
        counts.withLock { received += 1 }
        onBuffer?(buffer)
        onLevel?(AudioLevel.normalized(from: buffer))
    }
    private func observeGraph() {
        observation = NotificationCenter.default.addObserver(forName: .AVAudioEngineConfigurationChange,
                                                            object: engine, queue: .main) { [weak self] _ in
            self?.deviceChanged()
        }
    }
    private func deviceChanged() {
        if !isRunning || rebuilding { return }
        rebuilding = true
        defer { rebuilding = false }
        do {
            try buildGraph()
            if paused { engine.pause() }
            requireResumedAudio()
        } catch {
            NSLog("pFlow: recording could not resume on the new audio device (error type: %@)", String(reflecting: type(of: error)))
            stopGraph()
            isRunning = false
            onLost?()
        }
    }
    private func requireResumedAudio() {
        let checkpoint = counts.withLock { received }
        DispatchQueue.main.asyncAfter(deadline: DispatchTime.now() + Self.silenceAfterChange) { [weak self] in
            guard let owner = self else { return }
            let after = owner.counts.withLock { owner.received }
            if Self.shouldReportLoss(running: owner.isRunning, paused: owner.paused, rebuilding: owner.rebuilding,
                                     before: checkpoint, after: after) {
                NSLog("pFlow: no audio after a device change")
                owner.onLost?()
            }
        }
    }
    static func shouldReportLoss(running: Bool, paused: Bool, rebuilding: Bool, before: Int, after: Int) -> Bool {
        running && !paused && !rebuilding && before == after
    }

}
