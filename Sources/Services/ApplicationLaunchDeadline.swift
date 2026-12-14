import Foundation

// LaunchServices may reply after the caller has given up. Dispose of that late
// copy rather than letting it run alongside the app which reported the failure.
@MainActor
final class ApplicationLaunchDeadline<Value: Sendable> {
    private var reply: CheckedContinuation<Value, Error>?
    private var timer: Task<Void, Never>?
    private var finished = false
    private let timeout: Duration
    private let discard: (Value) -> Void

    init(timeout: Duration, discard: @escaping (Value) -> Void) {
        self.timeout = timeout
        self.discard = discard
    }

    func wait(begin: (@escaping @Sendable (Result<Value, Error>) -> Void) -> Void) async throws -> Value {
        try await withCheckedThrowingContinuation { continuation in
            reply = continuation
            timer = Task { @MainActor in
                do { try await Task.sleep(for: timeout) } catch { return }
                accept(.failure(UpdateError.failed))
            }
            begin { result in Task { @MainActor in self.accept(result) } }
        }
    }

    private func accept(_ result: Result<Value, Error>) {
        guard !finished else {
            if case .success(let lateCopy) = result { discard(lateCopy) }
            return
        }
        finished = true
        timer?.cancel()
        timer = nil
        let waiting = reply
        reply = nil
        waiting?.resume(with: result)
    }
}
