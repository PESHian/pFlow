import Testing
import AppKit
@testable import PFlow

@MainActor
struct PasteboardSnapshotTests {
    @Test func oldClipboardMarkerIsReadForOneRelease() {
        let board = NSPasteboard(name: .init("pflow.compatibility.test.\(UUID())"))
        defer { board.releaseGlobally() }
        board.clearContents()
        board.setString("old-session", forType: .init(LegacyIdentity.clipboardType))
        #expect(PasteboardSnapshot.isOwned(board, change: board.changeCount, session: "old-session"))
        #expect(!PasteboardSnapshot.isOwned(board, change: board.changeCount, session: "other-session"))
    }

    @Test func temporaryPasteRestoresImageAndEveryItemType() throws {
        let board = NSPasteboard(name: .init("pflow.snapshot.tests.\(UUID())"))
        defer { board.releaseGlobally() }
        let custom = NSPasteboard.PasteboardType("com.pesh.tests.metadata")
        let first = NSPasteboardItem(), second = NSPasteboardItem()
        let png = NSImage(size: NSSize(width: 2, height: 2), flipped: false) { rect in
            NSColor.red.setFill(); rect.fill(); return true
        }.tiffRepresentation!
        first.setData(png, forType: .tiff)
        first.setString("screenshot", forType: .string)
        second.setData(Data([1, 2, 3]), forType: custom)
        board.writeObjects([first, second])
        let saved = try #require(PasteboardSnapshot.capture(board))
        board.clearContents()
        board.setString("dictated report", forType: .string)
        board.setString("session", forType: PasteboardSnapshot.sessionType)
        #expect(PasteboardSnapshot.restoreIfOwned(saved, to: board, change: board.changeCount, session: "session"))
        #expect(PasteboardSnapshot.capture(board) == saved)
        #expect(board.pasteboardItems?.count == 2)
    }

    @Test func cleanupNeverRestoresOverANewerCopyOrAnotherSession() throws {
        let board = NSPasteboard(name: .init("pflow.snapshot.tests.\(UUID())"))
        defer { board.releaseGlobally() }
        board.clearContents(); board.setString("original", forType: .string)
        let saved = try #require(PasteboardSnapshot.capture(board))
        board.clearContents(); board.setString("dictated report", forType: .string)
        board.setString("ours", forType: PasteboardSnapshot.sessionType)
        let change = board.changeCount
        #expect(!PasteboardSnapshot.restoreIfOwned(saved, to: board, change: change, session: "other"))
        #expect(board.string(forType: .string) == "dictated report")
        board.clearContents(); board.setString("new screenshot", forType: .string)
        #expect(!PasteboardSnapshot.restoreIfOwned(saved, to: board, change: change, session: "ours"))
        #expect(board.string(forType: .string) == "new screenshot")
    }

    @Test func unavailablePromisedDataAbortsSnapshotInsteadOfDroppingIt() {
        final class EmptyProvider: NSObject, NSPasteboardItemDataProvider {
            func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem,
                            provideDataForType type: NSPasteboard.PasteboardType) {}
        }
        let board = NSPasteboard(name: .init("pflow.snapshot.tests.\(UUID())"))
        defer { board.releaseGlobally() }
        let provider = EmptyProvider(), item = NSPasteboardItem()
        item.setDataProvider(provider, forTypes: [.png])
        board.writeObjects([item])
        withExtendedLifetime(provider) { #expect(PasteboardSnapshot.capture(board) == nil) }
    }

    /// An Excel range or a promised attachment: one type gives no data. A partial copy would come
    /// back without it, so the clipboard is not used at all: no snapshot, the clipboard untouched
    /// (review Q2: back whole, or not touched; the text goes in another way or the card has it).
    @Test func aTypeThatGivesNoDataLeavesTheClipboardUntouched() throws {
        final class EmptyProvider: NSObject, NSPasteboardItemDataProvider {
            func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem,
                            provideDataForType type: NSPasteboard.PasteboardType) {}
        }
        let board = NSPasteboard(name: .init("pflow.snapshot.tests.\(UUID())"))
        defer { board.releaseGlobally() }
        let provider = EmptyProvider(), item = NSPasteboardItem()
        item.setString("Fictional cell A1", forType: .string)
        item.setDataProvider(provider, forTypes: [NSPasteboard.PasteboardType("com.example.lazy-format")])
        board.writeObjects([item])
        let count = board.changeCount
        withExtendedLifetime(provider) { #expect(PasteboardSnapshot.capture(board) == nil, "never a partial copy") }
        #expect(board.changeCount == count && board.string(forType: .string) == "Fictional cell A1")
        #expect(InsertionBlock.clipboardUnsaved.reason.contains("left it alone"))
    }
}

extension PasteboardSnapshotTests {
    @Test func privateClipboardRoundTripReplacesTemporaryText() throws {
        let isolated = NSPasteboard.withUniqueName()
        defer { isolated.releaseGlobally() }
        #expect(isolated.setString("saved before take", forType: .string))
        let original = try #require(PasteboardSnapshot.capture(isolated))
        isolated.clearContents()
        #expect(isolated.setString("take in progress", forType: .string))
        PasteboardSnapshot.restore(original, to: isolated)
        #expect(isolated.string(forType: .string) == "saved before take")
    }
}

extension PasteboardSnapshotTests {
    @Test func duplicateAdvertisedTypeDoesNotCrashSnapshot() throws {
        final class RepeatedRepresentation: NSPasteboardItem {
            override var types: [NSPasteboard.PasteboardType] { [.string, .string] }
            override func data(forType type: NSPasteboard.PasteboardType) -> Data? { Data("one representation".utf8) }
        }
        let captured = try PasteboardSnapshot.contents(RepeatedRepresentation())
        #expect(captured.count == 1)
        #expect(captured[.string] == Data("one representation".utf8))
    }
}
