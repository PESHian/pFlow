import AppKit
import Carbon
import Testing
@testable import PFlow

@MainActor
struct InsertionGuardTests {
    @Test func terminalsAndRemoteViewersAreNoTypePlaces() {
        #expect(NoTypePlaces.place(bundleID: "com.apple.Terminal", elementClasses: []) == .terminal)
        #expect(NoTypePlaces.place(bundleID: "com.googlecode.iterm2", elementClasses: []) == .terminal)
        #expect(NoTypePlaces.place(bundleID: "dev.warp.Warp-Stable", elementClasses: []) == .terminal)
        #expect(NoTypePlaces.place(bundleID: "com.utmapp.UTM", elementClasses: []) == .remote)
        #expect(NoTypePlaces.place(bundleID: "com.microsoft.rdc.macos", elementClasses: []) == .remote)
        #expect(NoTypePlaces.place(bundleID: "com.apple.TextEdit", elementClasses: []) == nil)
    }

    @Test func vsCodesTerminalPaneIsATerminalButItsEditorIsNot() {
        #expect(NoTypePlaces.place(bundleID: "com.microsoft.VSCode", elementClasses: ["xterm-helper-textarea"]) == .terminal)
        #expect(NoTypePlaces.place(bundleID: "com.microsoft.VSCode", elementClasses: ["native-edit-context"]) == nil)
    }

    // MARK: Input methods

    @Test func onlyAnUnfinishedCompositionCountsAsComposing() {
        #expect(InputComposition.composing(markedLength: 6, tracked: false), "AppKit says marked text: composing")
        #expect(!InputComposition.composing(markedLength: 0, tracked: true), "AppKit says nothing marked: committed")
        #expect(InputComposition.composing(markedLength: nil, tracked: true))
        #expect(!InputComposition.composing(markedLength: nil, tracked: false))
    }

    @Test func inputMethodFamiliesComeFromTheSourceID() {
        #expect(InputMethodFamily.of(sourceID: "com.apple.inputmethod.Kotoeri.RomajiTyping.Japanese") == .japanese)
        #expect(InputMethodFamily.of(sourceID: "com.apple.inputmethod.SCIM.ITABC") == .chinese)
        #expect(InputMethodFamily.of(sourceID: "com.apple.inputmethod.TCIM.Zhuyin") == .chinese)
        #expect(InputMethodFamily.of(sourceID: "com.apple.inputmethod.Korean.2SetKorean") == .korean)
        #expect(InputMethodFamily.of(sourceID: "com.example.inputmethod.Unknown") == .other)
    }

    private static let s: UInt64 = 1_000_000_000
    private static let K = "com.apple.inputmethod.Kotoeri.RomajiTyping.Japanese", P = "com.apple.inputmethod.SCIM.ITABC"
    private static let KO = "com.apple.inputmethod.Korean.2SetKorean", U = "com.apple.inputmethod.Unknown"
    private static let kyouha: [Int64] = [40, 16, 31, 32, 4, 0]
    private static let space: Int64 = 49, returnKey: Int64 = 36, escape: Int64 = 53, backspace: Int64 = 51

    private func typed(_ keys: [Int64], from start: UInt64 = 0) -> CompositionTracker {
        var tracker = CompositionTracker()
        for (n, key) in keys.enumerated() { tracker.key(key, shortcut: false, at: start + UInt64(n) * 1_000_000) }
        return tracker
    }

    @Test func kotoeriSpaceConvertsAndDigitsAndPunctuationKeepComposing() {
        var tracker = typed(Self.kyouha + [Self.space])
        #expect(tracker.snapshot(at: 2 * Self.s, sourceID: Self.K))
        tracker.key(18, shortcut: false, at: 2 * Self.s)
        tracker.key(47, shortcut: false, at: 2 * Self.s)
        #expect(tracker.snapshot(at: 3 * Self.s, sourceID: Self.K))
        tracker.key(Self.returnKey, shortcut: false, at: 4 * Self.s)
        #expect(!tracker.snapshot(at: 5 * Self.s, sourceID: Self.K))
        var cancelled = typed(Self.kyouha)
        cancelled.key(Self.escape, shortcut: false, at: Self.s)
        #expect(!cancelled.snapshot(at: 2 * Self.s, sourceID: Self.K))
    }

    @Test func chineseCommitsOnSpaceDigitsReturnEscape() {
        for commit: Int64 in [Self.space, 18, 25, Self.returnKey, Self.escape] {
            var tracker = typed([45, 34, 4, 0, 31])
            #expect(tracker.snapshot(at: Self.s, sourceID: Self.P))
            tracker.key(commit, shortcut: false, at: Self.s)
            #expect(!tracker.snapshot(at: 2 * Self.s, sourceID: Self.P))
        }
    }

    @Test func koreanEndsASyllableOnSpacePunctuationArrowsReturnEscape() {
        for commit: Int64 in [Self.space, 43, 123, 124, 125, 126, Self.returnKey, Self.escape] {
            var tracker = typed([4, 0])
            tracker.key(commit, shortcut: false, at: Self.s)
            #expect(!tracker.snapshot(at: 2 * Self.s, sourceID: Self.KO))
        }
    }

    @Test func vietnameseAndHindiEndAWordOnSpaceOnly() {
        for id in ["com.apple.inputmethod.VietnameseIM.VietnameseTelex", "com.apple.inputmethod.VietnameseIM.VietnameseVNI",
                   "com.example.inputmethod.VietnameseVIQR", "com.apple.inputmethod.TransliterationIM.Hindi"] {
            #expect(InputMethodFamily.of(sourceID: id) == .phonetic)
            for commit: Int64 in [Self.space, Self.returnKey, Self.escape] {
                var tracker = typed([4, 0])
                tracker.key(commit, shortcut: false, at: Self.s)
                #expect(!tracker.snapshot(at: 2 * Self.s, sourceID: id))
            }
        }
        #expect(InputMethodFamily.of(sourceID: "im.rime.inputmethod.Squirrel.Hans") == .chinese)
        #expect(InputMethodFamily.of(sourceID: "com.apple.inputmethod.TYIM.Cantonese") == .chinese)
    }

    @Test func toneMarksAndPagingKeysKeepTheWordOpen() {
        let cases: [(String, [Int64])] = [
            ("com.example.inputmethod.VietnameseVIQR", [8, 31, 39]),
            ("com.apple.inputmethod.VietnameseIM.VietnameseTelex", [45, 4, 32, 33]),
            ("im.rime.inputmethod.Squirrel.Hans", [45, 34, 4, 0, 31, 24]),
            (Self.P, [45, 34, 4, 0, 31, 24]),
            (Self.P, [45, 34, 4, 0, 31, 27]),
        ]
        for (id, keys) in cases {
            let tracker = typed(keys)
            let start = tracker.snapshot(at: Self.s, sourceID: id)
            #expect(start)
            #expect(tracker.composing(snapshot: start, takeStart: Self.s, sourceID: id))
        }
    }

    @Test func anUnknownInputMethodCommitsOnlyOnReturnOrEscape() {
        for keep: Int64 in [Self.space, 18, 43, 123] {
            var tracker = typed([4, 0])
            tracker.key(keep, shortcut: false, at: Self.s)
            #expect(tracker.snapshot(at: 2 * Self.s, sourceID: Self.U))
        }
        var tracker = typed([4, 0])
        tracker.key(Self.returnKey, shortcut: false, at: Self.s)
        #expect(!tracker.snapshot(at: 2 * Self.s, sourceID: Self.U))
    }

    @Test func editingKeysNeverStartACompositionOnlyContinueOne() {
        for key: Int64 in [Self.backspace, 117, 123, 124, 125, 126, 115, 119, 116, 121] {
            var committed = typed([45, 34, Self.space])
            committed.key(key, shortcut: false, at: Self.s)
            #expect(!committed.snapshot(at: 2 * Self.s, sourceID: Self.P))
        }
        var open = typed(Self.kyouha)
        open.key(Self.backspace, shortcut: false, at: 70 * Self.s)
        #expect(open.snapshot(at: 71 * Self.s, sourceID: Self.K))
    }

    @Test func shortcutsAndThePflowHotkeyAreNeverPartOfAComposition() {
        let watch = PersonInput(isTrusted: { false })
        watch.record(keyCode: 8, flags: .maskCommand, at: 0)
        watch.record(keyCode: 2, flags: [.maskCommand, .maskShift], at: 0)
        watch.record(keyCode: 8, flags: .maskControl, at: 0)
        #expect(!watch.trackerForTesting.snapshot(at: Self.s, sourceID: Self.P))
        watch.record(keyCode: 8, flags: .maskShift, at: 0)
        #expect(watch.trackerForTesting.snapshot(at: Self.s, sourceID: Self.P))
    }

    @Test func thePlainLayoutSelectedNowMeansNoComposition() {
        let tracker = typed(Self.kyouha)
        #expect(!tracker.snapshot(at: Self.s, sourceID: nil))
        #expect(!tracker.composing(snapshot: true, takeStart: Self.s, sourceID: nil))
    }

    @Test func aCandidateWindowClickKeepsComposingAnyOtherClickCommits() {
        var tracker = typed(Self.kyouha + [Self.space, Self.space])
        tracker.click(commits: false, at: Self.s)
        #expect(tracker.snapshot(at: 2 * Self.s, sourceID: Self.K))
        tracker.click(commits: true, at: 3 * Self.s)
        #expect(!tracker.snapshot(at: 4 * Self.s, sourceID: Self.K))
    }

    @Test func theTakeKeepsItsStartStateWithNoTimeLimitUntilARealCommit() {
        var tracker = typed(Self.kyouha)
        let start = 2 * Self.s
        let snapshot = tracker.snapshot(at: start, sourceID: Self.K)
        #expect(snapshot)
        #expect(tracker.composing(snapshot: snapshot, takeStart: start, sourceID: Self.K))
        tracker.key(Self.space, shortcut: false, at: start + 6 * Self.s)
        #expect(tracker.composing(snapshot: snapshot, takeStart: start, sourceID: Self.K))
        tracker.key(Self.returnKey, shortcut: false, at: start + 7 * Self.s)
        #expect(!tracker.composing(snapshot: snapshot, takeStart: start, sourceID: Self.K))
        tracker.key(4, shortcut: false, at: start + 8 * Self.s)
        #expect(tracker.composing(snapshot: snapshot, takeStart: start, sourceID: Self.K))
    }

    @Test func beforeATakeACompositionLeftAloneForAMinuteNoLongerCounts() {
        let tracker = typed(Self.kyouha)
        #expect(tracker.snapshot(at: 59 * Self.s, sourceID: Self.K))
        #expect(!tracker.snapshot(at: 61 * Self.s, sourceID: Self.K))
        #expect(CompositionTracker.preTakeExpiry == 60 * Self.s)
    }

    @Test func englishTypingLeavesNothingStoredAndAClickLooksNothingUp() {
        let watch = PersonInput(isTrusted: { false })
        let now = PersonInput.now()
        for (n, key) in [4, 14, 37, 37, 31].enumerated() {
            watch.record(keyCode: Int64(key), at: now + UInt64(n))
            watch.stampSource(at: now + UInt64(n), source: "")
        }
        #expect(watch.trackerForTesting.keys.isEmpty)
        #expect(watch.clickCommits(at: CGPoint(x: 10, y: 10)))
        #expect(watch.windowLookups == 0)
        watch.record(keyCode: 4, at: now + 10)
        _ = watch.clickCommits(at: CGPoint(x: 10, y: 10))
        #expect(watch.windowLookups == 1)
    }

    @Test func aStampReachesTheKeyItWasReadFor() {
        var tracker = CompositionTracker()
        tracker.key(4, shortcut: false, at: 1)
        tracker.key(0, shortcut: false, at: 2)
        tracker.stamp(at: 1, source: "")
        tracker.stamp(at: 2, source: Self.K)
        #expect(tracker.keys.map(\.source) == [Self.K])
        #expect(tracker.snapshot(at: Self.s, sourceID: Self.K))
    }

    @Test func thePasteWriteIsMarkedOnlyWhenTemporary() throws {
        let temporary = try #require(TextInjector.pasteItem(text: "fictional", formatted: nil, sessionID: "a", keepCopy: false))
        #expect(temporary.types.contains(TextInjector.transientType) && temporary.types.contains(TextInjector.concealedType))
        let kept = try #require(TextInjector.pasteItem(text: "fictional", formatted: nil, sessionID: "b", keepCopy: true))
        #expect(!kept.types.contains(TextInjector.transientType) && !kept.types.contains(TextInjector.concealedType))
    }

    @Test func aShutDownTapIsStoppedAndBuiltAgain() {
        let watch = PersonInput(isTrusted: { true })
        var launches = 0, healthy = true
        watch.launcherForTesting = { launches += 1; $0.markRunningForTesting() }
        watch.healthForTesting = { healthy }
        watch.start()
        #expect(launches == 1 && watch.watching)
        watch.start()
        #expect(launches == 1)
        healthy = false
        #expect(!watch.watching)
        watch.start()
        #expect(watch.stops == 1 && launches == 2)
        healthy = true
        #expect(watch.watching)
    }

    @Test func aTrustChangeRebuildsTheWatchThroughTheRefresh() {
        let permissions = PermissionsManager()
        let watch = PersonInput(isTrusted: { false })
        permissions.watch = watch
        permissions.trustCheck = { true }
        permissions.refresh()
        #expect(watch.followsTrust == true)
        permissions.trustCheck = { false }
        permissions.refresh()
        #expect(watch.followsTrust == false && !watch.watching)
    }
}
