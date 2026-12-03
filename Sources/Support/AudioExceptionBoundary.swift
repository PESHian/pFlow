import Foundation

// Keep the Objective-C exception boundary available to Swift callers and tests.
// Throwing audio APIs still use Swift errors; HAL exceptions use this adapter.
enum AudioExceptionBoundary {
    static func run(_ work: () -> Void) -> Error? {
        PFlowRunCatchingExceptions(work)
    }
}
