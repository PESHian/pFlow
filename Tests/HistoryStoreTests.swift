import Testing
import SwiftData
@testable import PFlow

@MainActor
@Suite(.serialized)
struct HistoryStoreTests {
    @Test func persistsUsageMetadata() throws {
        let store = makeStore()
        store.save(text: "Clean text", duration: 12, device: "Mic", spokenWordCount: 9,
                   applicationName: "Safari", applicationBundleID: "com.apple.Safari")
        let entry = try #require(store.recent().first)
        #expect(entry.spokenWordCount == 9)
        #expect(entry.applicationName == "Safari")
        #expect(entry.applicationBundleID == "com.apple.Safari")
        #expect(entry.durationSeconds == 12)
    }
    static let container = try! ModelContainer(for: Transcript.self,
        configurations: ModelConfiguration(isStoredInMemoryOnly: true))

    private func makeStore() -> HistoryStore {
        let archive = HistoryStore(context: Self.container.mainContext)
        archive.clearAll()
        return archive
    }

    @Test func aHistoryFileThatCannotOpenNeverStopsPFlow() throws {
        struct Damaged: Error {}
        var opened = 0
        let (container, unavailable) = HistoryContainer.make(open: { opened += 1; throw Damaged() })
        #expect(unavailable)
        #expect(opened == 1, "tried once, never again")
        let store = HistoryStore(context: container.mainContext)
        store.save(text: "kept until pFlow quits", duration: 1, device: "Mic")
        #expect(store.recent().map(\.text).contains("kept until pFlow quits"))
        #expect(HistoryContainer.unavailableNote.contains("left as it was"))
        let (_, fine) = HistoryContainer.make(open: { Self.container })
        #expect(!fine)
    }

    @Test func fetchingALimitDoesNotDeleteOtherTakes() {
        let store = makeStore()
        for word in ["first", "second", "third"] { store.save(text: word, duration: nil, device: nil) }
        #expect(store.recent(limit: 1).map(\.text) == ["third"])
        #expect(store.recent().count == 3)
        store.clearAll()
        #expect(store.recent().isEmpty)
    }

}

extension HistoryStoreTests {
    @Test func historyLifecycleKeepsOtherEntriesAndFetchLimitIsReadOnly() throws {
        let archive = makeStore()
        for message in ["oak", "elm", "ash", "birch"] {
            archive.save(text: message, duration: 3, device: nil)
        }
        #expect(archive.recent(limit: 2).map(\.text) == ["birch", "ash"])
        #expect(archive.recent().count == 4)
        let elm = try #require(archive.recent().first { $0.text == "elm" })
        archive.delete(elm)
        #expect(archive.recent().map(\.text) == ["birch", "ash", "oak"])
        archive.clearAll()
        #expect(archive.recent(limit: 1).count == 0)
    }
}
