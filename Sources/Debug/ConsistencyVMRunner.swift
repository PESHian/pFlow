#if DEBUG
import AppKit
import ApplicationServices
import Carbon
import CryptoKit
import Foundation

/// Minimal Debug VM runner for PF13 slice 2a real-app checks on m27 (fictional audio/text only).
/// Drives the real ActivationKeyMonitor, RecordingCoordinator, TextInjector, and HUDController.
@MainActor
enum ConsistencyVMRunner {
    static let flag = "--consistency-vm"

    private final class VMHistory: HistoryStoring {
        var count = 0
        var lastLength = 0
        var lastHash = ""
        func save(text: String, duration: Double?, device: String?, spokenWordCount: Int?,
                  applicationName: String?, applicationBundleID: String?) {
            count += 1
            lastLength = text.count
            lastHash = sha256(text)
        }
    }

    private final class VMSounds: SoundPlaying {
        var starts = 0
        var stops = 0
        func playStart() { starts += 1 }
        func playStop() { stops += 1 }
    }

    private final class OverrideCleaner: TranscriptCleaning {
        var overrideText: String?
        var delaySeconds: Double = 0
        var isAvailable: Bool { overrideText != nil }
        func process(_ input: String, cleanup: Bool, vocabulary: [String]) async -> String {
            if delaySeconds > 0 { try? await Task.sleep(for: .milliseconds(Int(delaySeconds * 1000))) }
            return overrideText ?? input
        }
    }

    static func sha256(_ text: String) -> String {
        SHA256.hash(data: Data(text.utf8)).prefix(8).map { String(format: "%02x", $0) }.joined()
    }

    static func start(arguments: [String]) {
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        DispatchQueue.main.async {
            Task { @MainActor in
                let code = await run(arguments: arguments)
                exit(code)
            }
        }
        app.run()
    }

    private static func arg(_ name: String, in args: [String]) -> String? {
        guard let idx = args.firstIndex(of: name), idx + 1 < args.count else { return nil }
        return args[idx + 1]
    }

    private static func postRightCommand(down: Bool) {
        let key = ActivationKey.rightCommand
        guard let source = CGEventSource(stateID: .hidSystemState),
              let event = CGEvent(keyboardEventSource: source, virtualKey: CGKeyCode(key.keyCode), keyDown: down),
              let flag = key.flag, let bit = ActivationKey.deviceBits[key.keyCode] else { return }
        event.type = .flagsChanged
        event.flags = down ? CGEventFlags(rawValue: flag.rawValue | bit) : []
        event.post(tap: .cghidEventTap)
    }

    private static func run(arguments: [String]) async -> Int32 {
        if arguments.contains("--cleanup-only") {
            let outcome = await InputMethodCleanup.run(duringTake: { false })
            let current = InputMethodCleanup.currentSourceID() ?? "nil"
            let enabled = InputMethodCleanup.source(id: InputMethodCleanup.sourceID, enabledOnly: true) != nil
            let running = NSRunningApplication.runningApplications(withBundleIdentifier: InputMethodCleanup.sourceID).count
            let bundleExists = FileManager.default.fileExists(atPath: InputMethodCleanup.installedBundleURL.path)
            print("CLEANUP outcome=\(outcome) current=\(current) enabled=\(enabled) running=\(running) bundleExists=\(bundleExists)")
            return (outcome == .cleaned || outcome == .alreadyClean) ? 0 : 1
        }

        guard let specPath = arg("--spec", in: arguments),
              let data = try? Data(contentsOf: URL(fileURLWithPath: specPath)),
              let spec = try? JSONDecoder().decode(RunSpec.self, from: data) else {
            print("ERROR: missing or unreadable --spec json")
            return 2
        }

        let tmpDir = FileManager.default.temporaryDirectory.appendingPathComponent("pflow-vm-\(UUID().uuidString)")
        try? FileManager.default.createDirectory(at: tmpDir, withIntermediateDirectories: true)
        let nextFile = tmpDir.appendingPathComponent("next-audio.txt")

        let locale = Locale(identifier: "en_US")
        DictationSession.assumeSupported(locale)
        let session = DictationSession(
            locale: locale,
            capture: QueuedFileCapture(next: nextFile),
            appleEngine: { ReplayTranscriber.forCurrentFile() },
            appleLiveEngine: { ReplayTranscriber.forCurrentFile(fast: true) }
        )
        session.selectedEngine = { .apple }

        let history = VMHistory()
        let injector = TextInjector()
        let hud = HUDController()
        let sounds = VMSounds()
        let cleaner = OverrideCleaner()
        var currentLive: LiveTextMode = .off
        var currentCopy = false
        injector.copyToClipboard = { currentCopy }

        let coordinator = RecordingCoordinator(
            session: session, injector: injector, history: history, hud: hud, sounds: sounds,
            cleaner: cleaner, cleanupEnabled: { cleaner.overrideText != nil },
            liveTextMode: { currentLive }
        )
        let monitor = ActivationKeyMonitor()
        monitor.key = .rightCommand
        monitor.recordingIsBusy = { coordinator.state != .idle }
        monitor.onActivation = { coordinator.handle($0) }
        monitor.start()
        hud.prepare()

        // Ensure event taps and workspace are settled.
        PersonInput.shared.start()
        FocusMoves.shared.start()
        try? await Task.sleep(for: .milliseconds(300))

        var results: [[String: Any]] = []
        for (idx, step) in spec.steps.enumerated() {
            currentLive = step.live ? .showWords : .off
            currentCopy = step.copyToClipboard ?? false
            cleaner.overrideText = step.overrideText
            cleaner.delaySeconds = step.delaySeconds ?? 0
            try? step.audioPath.write(to: nextFile, atomically: true, encoding: .utf8)

            let marker = "Fictional prior clipboard \(idx)-\(UUID().uuidString.prefix(6))"
            let board = NSPasteboard.general
            _ = PasteboardSnapshot.writeText(marker, to: board)

            if let bundleID = step.activateBundleID,
               let target = NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).first {
                target.activate()
                try? await Task.sleep(for: .milliseconds(450))
            }

            var previewFrames: [NSRect] = []
            var heldShift = false
            ReasonLog.recent.removeAll()

            if step.way == "double_tap" {
                postRightCommand(down: true)
                try? await Task.sleep(for: .milliseconds(90))
                postRightCommand(down: false)
                try? await Task.sleep(for: .milliseconds(100))
                postRightCommand(down: true)
                try? await Task.sleep(for: .milliseconds(90))
                postRightCommand(down: false)
            } else {
                postRightCommand(down: true)
            }

            let holdMs = step.holdMs ?? 1200
            let sampleStep = 120
            var waited = 0
            var didMidAction = false
            while waited < holdMs {
                try? await Task.sleep(for: .milliseconds(sampleStep))
                waited += sampleStep
                if let panel = hud.panelForTesting, panel.isVisible, hud.model.livePreview {
                    previewFrames.append(panel.frame)
                }
                if !didMidAction, waited >= holdMs / 2 {
                    didMidAction = true
                    if let switchID = step.switchToBundleIDMidTake,
                       let other = NSRunningApplication.runningApplications(withBundleIdentifier: switchID).first {
                        other.activate()
                    }
                    if step.holdModifierPastWait == true {
                        heldShift = true
                        injector.keysHeld = { true }
                    }
                }
            }

            if step.way == "double_tap" {
                postRightCommand(down: true)
                try? await Task.sleep(for: .milliseconds(80))
                postRightCommand(down: false)
            } else {
                postRightCommand(down: false)
            }

            // Wait for stop-wait + recognition + delivery to return to idle.
            var idleWait = 0
            while coordinator.state != .idle && idleWait < 12000 {
                try? await Task.sleep(for: .milliseconds(100))
                idleWait += 100
            }
            if heldShift {
                injector.keysHeld = { PersonInput.modifiersHeld() || PersonInput.somethingHeld() }
            }

            // Wait for Step A put-back (up to 3.6 s) so clipboard restore can be checked.
            if step.waitForPutBack ?? true {
                var putBackWait = 0
                while injector.clipboardHold.hasPending && putBackWait < 3800 {
                    try? await Task.sleep(for: .milliseconds(100))
                    putBackWait += 100
                }
            }

            let movedFrames = previewFrames.count > 1 && previewFrames.dropFirst().contains { $0.origin != previewFrames[0].origin }
            let clipboardRestored = (board.string(forType: .string) == marker)
            let cardVisible = (hud.panelForTesting?.isVisible == true && hud.model.copyOffer != nil)
            let spacingLines = ReasonLog.recent.filter { $0.hasPrefix("spacing:") }
            let outcomeStr: String
            if let o = coordinator.lastOutcome {
                outcomeStr = o.logName
            } else if coordinator.state == .idle && hud.model.phase == .passwordField {
                outcomeStr = "startRefused.password"
            } else {
                outcomeStr = "none"
            }
            results.append([
                "label": step.label,
                "outcome": outcomeStr,
                "historyCount": history.count,
                "historyLastLen": history.lastLength,
                "cardVisible": cardVisible,
                "previewSamples": previewFrames.count,
                "previewMoved": movedFrames,
                "clipboardRestored": clipboardRestored,
                "spacingLog": spacingLines.last ?? "",
                "frontApp": NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "unknown"
            ])
        }

        monitor.stop()
        if let outPath = arg("--out", in: arguments),
           let json = try? JSONSerialization.data(withJSONObject: ["results": results], options: [.prettyPrinted]) {
            try? json.write(to: URL(fileURLWithPath: outPath))
        }
        return 0
    }

    struct RunSpec: Codable {
        struct Step: Codable {
            let label: String
            let audioPath: String
            let way: String // "hold" or "double_tap"
            let live: Bool
            var copyToClipboard: Bool?
            var activateBundleID: String?
            var switchToBundleIDMidTake: String?
            var holdModifierPastWait: Bool?
            var overrideText: String?
            var delaySeconds: Double?
            var holdMs: Int?
            var waitForPutBack: Bool?
        }
        let steps: [Step]
    }
}
#endif
