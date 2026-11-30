import Foundation

enum ParakeetFinalText {
    static func choose(primary: () async throws -> String, backup: () throws -> String,
                       failed: () -> Void) async throws -> String {
        try Task.checkCancellation()
        do {
            let text = try await primary()
            try Task.checkCancellation()
            guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                throw ParakeetFinalError.empty
            }
            return text
        } catch is CancellationError { throw CancellationError() }
        catch {
            try Task.checkCancellation()
            failed()
            return try backup()
        }
    }
}
private enum ParakeetFinalError: Error { case empty }
