import AppKit
import Carbon
import Foundation

/// Removes the retired "pFlow Dictation" input method in five checked steps at launch
/// (never during a take). If disabling fails, keeps the bundle and tells Settings to show
/// a Keyboard settings link so the user can remove it cleanly; retried on each launch until done.
enum InputMethodCleanup {
    #if DEBUG
    static let sourceID = "com.pesh.inputmethod.pFlow.debug"
    static let bundleName = "pFlow Dictation Debug.app"
    #else
    static let sourceID = "com.pesh.inputmethod.pFlow"
    static let bundleName = "pFlow Dictation.app"
    #endif

    static let restoreKey = "inputMethodRestoreSource"
    static let abcSourceID = "com.apple.keylayout.ABC"
    static let keyboardSettings = URL(string: "x-apple.systempreferences:com.apple.Keyboard-Settings.extension")!

    static var installedBundleURL: URL {
        URL(fileURLWithPath: NSHomeDirectory())
            .appendingPathComponent("Library/Input Methods", isDirectory: true)
            .appendingPathComponent(bundleName, isDirectory: true)
    }

    enum Step: String, Equatable, LogReason {
        case selectFallback
        case disableSource
        case stopProcess
        case deleteBundle

        var logName: String { rawValue }
    }

    enum Outcome: Equatable {
        case alreadyClean
        case deferred
        case cleaned
        case needsManualRemoval(Step)
        case retryNextLaunch(Step)
    }

    struct Environment {
        var sourceID: String = InputMethodCleanup.sourceID
        var restoreKey: String = InputMethodCleanup.restoreKey
        var abcSourceID: String = InputMethodCleanup.abcSourceID
        var currentSourceID: () -> String?
        var isEnabled: (String) -> Bool
        var underlyingLayoutID: () -> String?
        var enableSource: (String) -> Bool
        var selectSource: (String) -> Bool
        var disableSource: (String) -> Bool
        var runningProcessCount: () -> Int
        var terminateProcesses: (Bool) -> Void
        var bundleExists: () -> Bool
        var deleteBundle: () throws -> Void
        var sleep: (Duration) async -> Void
        var defaults: UserDefaults

        static func live(defaults: UserDefaults = .standard) -> Environment {
            let sid = InputMethodCleanup.sourceID
            let bundle = InputMethodCleanup.installedBundleURL
            return Environment(
                sourceID: sid,
                restoreKey: InputMethodCleanup.restoreKey,
                abcSourceID: InputMethodCleanup.abcSourceID,
                currentSourceID: { InputMethodCleanup.currentSourceID() },
                isEnabled: { InputMethodCleanup.source(id: $0, enabledOnly: true) != nil },
                underlyingLayoutID: { InputMethodCleanup.underlyingLayoutID(excluding: sid) },
                enableSource: { id in
                    guard let src = InputMethodCleanup.source(id: id, enabledOnly: false) else { return false }
                    return TISEnableInputSource(src) == noErr
                },
                selectSource: { id in
                    guard let src = InputMethodCleanup.source(id: id, enabledOnly: true) else { return false }
                    return TISSelectInputSource(src) == noErr
                },
                disableSource: { id in
                    let matches = InputMethodCleanup.sources(id: id, enabledOnly: true)
                    if matches.isEmpty { return true }
                    var allOK = true
                    for src in matches {
                        if TISDisableInputSource(src) != noErr { allOK = false }
                    }
                    return allOK
                },
                runningProcessCount: { NSRunningApplication.runningApplications(withBundleIdentifier: sid).count },
                terminateProcesses: { force in
                    for app in NSRunningApplication.runningApplications(withBundleIdentifier: sid) {
                        if force { _ = app.forceTerminate() } else { _ = app.terminate() }
                    }
                },
                bundleExists: { FileManager.default.fileExists(atPath: bundle.path) },
                deleteBundle: {
                    guard bundle.lastPathComponent == InputMethodCleanup.bundleName else { return }
                    try FileManager.default.removeItem(at: bundle)
                },
                sleep: { duration in try? await Task.sleep(for: duration) },
                defaults: defaults
            )
        }
    }

    @MainActor
    static func run(duringTake: () -> Bool, environment: Environment = .live()) async -> Outcome {
        let needsSwitch = environment.currentSourceID() == environment.sourceID
        let needsDisable = environment.isEnabled(environment.sourceID)
        let needsStop = environment.runningProcessCount() > 0
        let needsDelete = environment.bundleExists()

        guard needsSwitch || needsDisable || needsStop || needsDelete else {
            environment.defaults.removeObject(forKey: environment.restoreKey)
            return .alreadyClean
        }
        guard !duringTake() else { return .deferred }

        // Steps 1 & 2: find a keyboard to go back to (saved restore source, else underlying layout, else enable ABC), select and confirm.
        if needsSwitch {
            var switched = false
            let saved = environment.defaults.string(forKey: environment.restoreKey)
            let underlying = environment.underlyingLayoutID()
            let directCandidates = [saved, underlying].compactMap { $0 }.filter { !$0.isEmpty && $0 != environment.sourceID }
            for candidate in directCandidates {
                if await selectAndConfirm(candidate, environment: environment) {
                    switched = true
                    break
                }
            }
            if !switched {
                if !environment.isEnabled(environment.abcSourceID) {
                    _ = environment.enableSource(environment.abcSourceID)
                }
                switched = await selectAndConfirm(environment.abcSourceID, environment: environment)
            }
            guard switched else {
                ReasonLog.note("input method clean-up stopped:", Step.selectFallback)
                return .needsManualRemoval(.selectFallback)
            }
            environment.defaults.removeObject(forKey: environment.restoreKey)
        } else {
            environment.defaults.removeObject(forKey: environment.restoreKey)
        }

        // Step 3: TISDisableInputSource and confirm. If this fails, keep the bundle and show Keyboard settings link.
        if environment.isEnabled(environment.sourceID) {
            guard !duringTake() else { return .deferred }
            let disabled = environment.disableSource(environment.sourceID)
            var confirmedOff = disabled && !environment.isEnabled(environment.sourceID)
            if !confirmedOff {
                for _ in 0..<10 {
                    await environment.sleep(.milliseconds(50))
                    if !environment.isEnabled(environment.sourceID) {
                        confirmedOff = true
                        break
                    }
                }
            }
            guard confirmedOff else {
                ReasonLog.note("input method clean-up stopped:", Step.disableSource)
                return .needsManualRemoval(.disableSource)
            }
        }

        // Step 4: stop its process and wait until gone.
        if environment.runningProcessCount() > 0 {
            environment.terminateProcesses(false)
            for attempt in 0..<20 {
                if environment.runningProcessCount() == 0 { break }
                if attempt == 10 { environment.terminateProcesses(true) }
                await environment.sleep(.milliseconds(100))
            }
            guard environment.runningProcessCount() == 0 else {
                ReasonLog.note("input method clean-up stopped:", Step.stopProcess)
                return .retryNextLaunch(.stopProcess)
            }
        }

        // Step 5: delete only pFlow's copy in ~/Library/Input Methods.
        if environment.bundleExists() {
            do {
                try environment.deleteBundle()
            } catch {
                ReasonLog.note("input method clean-up stopped:", Step.deleteBundle)
                return .retryNextLaunch(.deleteBundle)
            }
        }

        ReasonLog.note("input method clean-up complete")
        return .cleaned
    }

    @MainActor
    private static func selectAndConfirm(_ id: String, environment: Environment) async -> Bool {
        guard environment.selectSource(id) else { return false }
        if environment.currentSourceID() != environment.sourceID { return true }
        for _ in 0..<10 {
            await environment.sleep(.milliseconds(50))
            if environment.currentSourceID() != environment.sourceID { return true }
        }
        return false
    }

    // MARK: Kept TIS helpers

    static func sources(id: String, enabledOnly: Bool) -> [TISInputSource] {
        (TISCreateInputSourceList([kTISPropertyInputSourceID: id] as CFDictionary, !enabledOnly)?.takeRetainedValue() as? [TISInputSource]) ?? []
    }

    static func source(id: String, enabledOnly: Bool) -> TISInputSource? {
        sources(id: id, enabledOnly: enabledOnly).first
    }

    static func currentSourceID() -> String? {
        guard let source = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue(),
              let raw = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) else { return nil }
        return Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
    }

    static func underlyingLayoutID(excluding excludedID: String) -> String? {
        var candidates: [TISInputSource] = []
        if let layout = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue() {
            candidates.append(layout)
        }
        if let ascii = TISCreateASCIICapableInputSourceList()?.takeRetainedValue() as? [TISInputSource] {
            candidates.append(contentsOf: ascii)
        }
        for source in candidates {
            guard let raw = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) else { continue }
            let id = Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String
            if id != excludedID { return id }
        }
        return nil
    }
}
