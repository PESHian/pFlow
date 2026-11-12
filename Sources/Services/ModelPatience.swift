import Foundation

/// Why pFlow ended a request to Apple Intelligence.
enum ModelStopped: Error, Equatable {
    case silent, tooLong
}

/// How long a request to Apple Intelligence may run. A report of a two-minute take needs 12 to 25
/// seconds on a fast Mac, so a fixed limit threw good work away. A stuck request must still end, or
/// the shortcut stays dead until it does. So the limit is on silence: while words keep coming the
/// request goes on, up to `longest`.
@MainActor
struct ModelPatience {
    var silence: Duration = .seconds(20)
    var longest: Duration = .seconds(150)
    var now: () -> ContinuousClock.Instant = { ContinuousClock.now }
    var pause: () async -> Void = { try? await Task.sleep(for: .milliseconds(250)) }

    /// `work` calls `wordsCame` for every part of the answer it receives.
    func run<Value: Sendable>(_ work: @escaping @MainActor (_ wordsCame: @escaping @MainActor () -> Void) async throws -> Value) async throws -> Value {
        let started = now()
        let watch = Watch(started)
        let job = Task { @MainActor in try await work { watch.lastWords = now() } }
        let watcher = Task { @MainActor in
            while !Task.isCancelled {
                await pause()
                let time = now()
                if time - started >= longest { watch.stopped = .tooLong }
                else if time - watch.lastWords >= silence { watch.stopped = .silent }
                if watch.stopped != nil { job.cancel(); return }
            }
        }
        defer { watcher.cancel() }
        return try await withTaskCancellationHandler {
            do { return try await job.value } catch { throw watch.stopped ?? error }
        } onCancel: { job.cancel() }
    }
}

@MainActor
private final class Watch {
    var lastWords: ContinuousClock.Instant
    var stopped: ModelStopped?
    init(_ start: ContinuousClock.Instant) { lastWords = start }
}

/// Runs `work` until it ends, `deadline` passes or `stop` says so, then cancels it: `work` must answer
/// a cancel with what it has (the cleanup gives back the words as they were). A report's wait, and a
/// cleanup's, then has an end the person can see coming, and Escape can end it sooner.
@MainActor
func untilDeadline<Value: Sendable>(_ deadline: ContinuousClock.Instant, now: @escaping () -> ContinuousClock.Instant = { ContinuousClock.now },
                                    stop: @escaping @MainActor () -> Bool = { false },
                                    _ work: @escaping @MainActor () async throws -> Value) async throws -> Value {
    let job = Task { @MainActor in try await work() }
    let watcher = Task { @MainActor in
        while !Task.isCancelled {
            if now() >= deadline || stop() { job.cancel(); return }
            try? await Task.sleep(for: .milliseconds(100))
        }
    }
    defer { watcher.cancel() }
    return try await withTaskCancellationHandler { try await job.value } onCancel: { job.cancel() }
}
