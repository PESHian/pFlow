import Foundation
import Observation
import FluidAudio

/// The models run locally through Core ML, with the Neural Engine encoder.
actor ParakeetRecognition {
    static let shared = ParakeetRecognition()
    private var manager: AsrManager?
    func load(progress: @escaping @Sendable (Double) -> Void) async throws {
        guard manager == nil else { return }
        AppLogger.minimumLevel = .fault
        AppLogger.mirrorsToConsole = false
        let models = try await AsrModels.downloadAndLoad(version: .v3,
            progressHandler: { progress($0.fractionCompleted) })
        let loaded = AsrManager()
        try await loaded.loadModels(models)
        manager = loaded
    }
    func transcribe(_ samples: [Float]) async throws -> String {
        guard let manager else { throw TranscriptionError.modelNotReady }
        var state = TdtDecoderState.make()
        let result = try await manager.transcribe(samples, decoderState: &state)
        try Task.checkCancellation()
        let text = result.text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { throw TranscriptionError.setupFailed }
        return text
    }
}

@MainActor @Observable
final class ParakeetModelStore {
    static let shared = ParakeetModelStore()
    static var downloadedSize: String {
        let root = AsrModels.defaultCacheDirectory(for: .v3)
        let files = FileManager.default.enumerator(at: root, includingPropertiesForKeys: [.fileSizeKey, .isRegularFileKey])
        var bytes: Int64 = 0
        while let url = files?.nextObject() as? URL {
            if let values = try? url.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey]), values.isRegularFile == true {
                bytes += Int64(values.fileSize ?? 0)
            }
        }
        return bytes > 0 ? ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file) : "on this Mac"
    }
    private(set) var isReady = false
    private(set) var isDownloading = false
    private(set) var progress = 0.0
    private(set) var errorMessage: String?
    @ObservationIgnored var didBecomeReady: @MainActor () -> Void = {}
    @ObservationIgnored private var task: Task<Void, Never>?

    func cancel() { task?.cancel() }

    func download(whenReady: @escaping @MainActor () -> Void = {}) {
        guard !isDownloading else { return }
        if isReady { didBecomeReady(); whenReady(); return }
        isDownloading = true
        errorMessage = nil
        task = Task {
            defer { isDownloading = false; task = nil }
            do {
                try await ParakeetRecognition.shared.load { value in
                    Task { @MainActor in self.progress = min(1, max(0, value)) }
                }
                try Task.checkCancellation()
                isReady = true
                didBecomeReady()
                whenReady()
            } catch is CancellationError {
            } catch {
                errorMessage = "The new listener could not get ready. Your current listener still works. Try again."
            }
        }
    }
}
