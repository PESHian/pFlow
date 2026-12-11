import AppKit
import Carbon
import Foundation

/// Launch-time input-method maintenance:
/// 1. Never disables or deletes the Release `pFlow Dictation` helper (`com.pesh.inputmethod.pFlow`).
/// 2. Restores the person's keyboard if pFlow's input source was left selected after a crash (Layer 4).
/// 3. Removes stale Debug or legacy non-release helper copies when requested.
enum InputMethodCleanup {
    static let sourceID = InputMethodWire.debugSourceID
    static let bundleName = InputMethodWire.debugBundleName
    static let restoreKey = InputMethodWire.restoreKey
    static let abcSourceID = KeyboardRestore.abcSourceID
    static let keyboardSettings = InputMethodInstall.keyboardSettings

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
        var enabledASCIISourceIDs: () -> [String] = { [] }
        var enableSource: (String) -> Bool
        var selectSource: (String) -> Bool
        var disableSource: (String) -> Bool
        var runningProcessCount: () -> Int
        var terminateProcesses: (Bool) -> Void
        var bundleExists: () -> Bool
        var deleteBundle: () throws -> Void
        var sleep: (Duration) async -> Void
        var defaults: UserDefaults

        static func live(
            targetSourceID: String = InputMethodCleanup.sourceID,
            targetBundleName: String = InputMethodCleanup.bundleName,
            defaults: UserDefaults = .standard
        ) -> Environment {
            let bundle = URL(fileURLWithPath: NSHomeDirectory())
                .appendingPathComponent("Library/Input Methods", isDirectory: true)
                .appendingPathComponent(targetBundleName, isDirectory: true)
            return Environment(
                sourceID: targetSourceID,
                restoreKey: InputMethodCleanup.restoreKey,
                abcSourceID: InputMethodCleanup.abcSourceID,
                currentSourceID: { KeyboardRestore.currentSourceID() },
                isEnabled: { KeyboardRestore.source(id: $0, enabledOnly: true) != nil },
                underlyingLayoutID: { KeyboardRestore.underlyingLayoutID() },
                enabledASCIISourceIDs: { KeyboardRestore.enabledASCIISourceIDs() },
                enableSource: { id in
                    guard let src = KeyboardRestore.source(id: id, enabledOnly: false) else { return false }
                    return TISEnableInputSource(src) == noErr
                },
                selectSource: { id in
                    KeyboardRestore.select(id)
                },
                disableSource: { id in
                    guard id != InputMethodWire.releaseSourceID else { return false }
                    let matches = InputMethodInstall.sources(id: id, enabledOnly: true)
                    if matches.isEmpty { return true }
                    var allOK = true
                    for src in matches {
                        if TISDisableInputSource(src) != noErr { allOK = false }
                    }
                    return allOK
                },
                runningProcessCount: { NSRunningApplication.runningApplications(withBundleIdentifier: targetSourceID).count },
                terminateProcesses: { force in
                    guard targetSourceID != InputMethodWire.releaseSourceID else { return }
                    for app in NSRunningApplication.runningApplications(withBundleIdentifier: targetSourceID) {
                        if force { _ = app.forceTerminate() } else { _ = app.terminate() }
                    }
                },
                bundleExists: { FileManager.default.fileExists(atPath: bundle.path) },
                deleteBundle: {
                    guard bundle.lastPathComponent != InputMethodWire.releaseBundleName else { return }
                    guard bundle.lastPathComponent == targetBundleName else { return }
                    try FileManager.default.removeItem(at: bundle)
                },
                sleep: { duration in try? await Task.sleep(for: duration) },
                defaults: defaults
            )
        }
    }

    /// Layer 4 launch restore: if our input source was left selected (e.g. after a crash),
    /// restore the person's keyboard immediately without disabling or deleting the helper.
    @MainActor
    @discardableResult
    static func restoreIfSelectedAtLaunch(duringTake: () -> Bool, environment: Environment = .live(targetSourceID: InputMethodWire.sourceID, targetBundleName: InputMethodWire.bundleName)) async -> Bool {
        guard !duringTake() else { return false }
        guard environment.currentSourceID() == environment.sourceID else {
            environment.defaults.removeObject(forKey: environment.restoreKey)
            return false
        }
        let restored = await restoreKeyboardSelection(environment: environment)
        if restored {
            environment.defaults.removeObject(forKey: environment.restoreKey)
            ReasonLog.note("launch restored keyboard from input method")
        }
        return restored
    }

    /// Removes only non-release (Debug or stale) input method copies.
    /// Explicitly refuses to disable or delete the Release `pFlow Dictation` helper.
    @MainActor
    static func run(duringTake: () -> Bool, environment: Environment = .live()) async -> Outcome {
        if environment.sourceID == InputMethodWire.releaseSourceID {
            _ = await restoreIfSelectedAtLaunch(duringTake: duringTake, environment: environment)
            return .alreadyClean
        }

        let needsSwitch = environment.currentSourceID() == environment.sourceID
        let needsDisable = environment.isEnabled(environment.sourceID)
        let needsStop = environment.runningProcessCount() > 0
        let needsDelete = environment.bundleExists()

        guard needsSwitch || needsDisable || needsStop || needsDelete else {
            environment.defaults.removeObject(forKey: environment.restoreKey)
            return .alreadyClean
        }
        guard !duringTake() else { return .deferred }

        if needsSwitch {
            let switched = await restoreKeyboardSelection(environment: environment)
            guard switched else {
                ReasonLog.note("input method clean-up stopped:", Step.selectFallback)
                return .needsManualRemoval(.selectFallback)
            }
            environment.defaults.removeObject(forKey: environment.restoreKey)
        } else {
            environment.defaults.removeObject(forKey: environment.restoreKey)
        }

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
    private static func restoreKeyboardSelection(environment: Environment) async -> Bool {
        let directCandidates = KeyboardRestore.candidates(
            preferred: nil,
            saved: environment.defaults.string(forKey: environment.restoreKey),
            underlying: environment.underlyingLayoutID(),
            asciiSources: environment.enabledASCIISourceIDs()
        ).filter { $0 != environment.sourceID }
        for candidate in directCandidates {
            if await selectAndConfirm(candidate, environment: environment) {
                return true
            }
        }
        if !environment.isEnabled(environment.abcSourceID) {
            _ = environment.enableSource(environment.abcSourceID)
        }
        return await selectAndConfirm(environment.abcSourceID, environment: environment)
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
}
