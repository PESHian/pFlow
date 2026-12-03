import Foundation
import SwiftData

/// Behind a protocol so the coordinator can be unit-tested with a fake.
@MainActor
protocol HistoryStoring: AnyObject {
    func save(text: String, duration: Double?, device: String?, spokenWordCount: Int?, applicationName: String?, applicationBundleID: String?)
}

@MainActor
final class HistoryStore: HistoryStoring {
    private let context: ModelContext

    init(context: ModelContext) {
        self.context = context
    }

    private func commit(_ mutation: () -> Void) {
        mutation()
        try? context.save()
    }

    func save(text: String, duration: Double?, device: String?, spokenWordCount: Int? = nil,
              applicationName: String? = nil, applicationBundleID: String? = nil) {
        commit {
            context.insert(Transcript(text: text, durationSeconds: duration, inputDeviceName: device,
                                      spokenWordCount: spokenWordCount, applicationName: applicationName,
                                      applicationBundleID: applicationBundleID))
        }
    }

    func recent(limit: Int? = nil) -> [Transcript] {
        let order = SortDescriptor<Transcript>(\.createdAt, order: .reverse)
        var request = FetchDescriptor<Transcript>(sortBy: [order])
        request.fetchLimit = limit
        do { return try context.fetch(request) } catch { return [] }
    }

    func delete(_ transcript: Transcript) { commit { context.delete(transcript) } }
    func clearAll() { commit { recent().forEach(context.delete) } }

}

/// Where History lives. The file SwiftData opens by default is never moved, copied or changed
/// here; when it cannot be opened (a damaged file, another app's schema in the same default file),
/// pFlow still starts, with History kept in memory for this launch only.
enum HistoryContainer {
    static let unavailableNote = "pFlow couldn't open your History file this time, so new takes are kept only until pFlow quits. Your earlier History file is left as it was."

    static func make(open: () throws -> ModelContainer = { try ModelContainer(for: Transcript.self) })
        -> (container: ModelContainer, unavailable: Bool) {
        do {
            return (try open(), false)
        } catch {
            NSLog("pFlow: History file could not be opened, History is in memory for this launch: \(error)")
            // An in-memory store cannot fail for want of a file.
            let memory = try! ModelContainer(for: Transcript.self, configurations: ModelConfiguration(isStoredInMemoryOnly: true))
            return (memory, true)
        }
    }
}
