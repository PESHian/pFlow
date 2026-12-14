import SwiftUI
import AppKit

/// Tests supply their own services; this entry point only hosts their run loop.
@main
enum PFlowMain {
    @MainActor
    static func main() {
        if CommandLine.arguments.count == 3, CommandLine.arguments[1] == "--apply-update" {
            exit(MacUpdateInstaller.apply(URL(fileURLWithPath: CommandLine.arguments[2])))
        }
        if CommandLine.arguments.contains("--check-setup") {
            let permissions = PermissionsManager()
            permissions.refresh()
            let login = LaunchAtLoginService()
            print("MICROPHONE=\(permissions.microphone) SPEECH=\(permissions.speech) ACCESSIBILITY=\(permissions.accessibility)")
            print("LOGIN_ENABLED=\(login.isEnabled) LOGIN_NEEDS_APPROVAL=\(login.needsApproval) APPLE_INTELLIGENCE=\(TranscriptCleanupService().isAvailable)")
            return
        }
        if RuntimeMode.isTesting {
            NSApplication.shared.setActivationPolicy(.prohibited)
            NSApplication.shared.run()
        } else {
            do { try LegacyIdentity.run() }
            catch {
                let alert = NSAlert()
                alert.messageText = "pFlow couldn't bring your settings over"
                alert.informativeText = "Your old settings and files are safe. Quit and try again before recording."
                alert.runModal()
                return
            }
            PFlowApp.main()
        }
    }
}

struct PFlowApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @State private var app = AppState.shared

    private var isRecording: Bool { app.coordinator.state != .idle }

    var body: some Scene {
        MenuBarExtra(isInserted: $app.menuIconOn) {
            Toggle("\(MenuBarMenu.launchAtLogin) · \(SwitchText.login.state(app.launchAtLogin.isEnabled))", isOn: Binding(
                get: { app.launchAtLogin.isEnabled },
                set: { app.launchAtLogin.set($0) }
            ))
            Text(SwitchText.login.line)
            if app.launchAtLogin.needsApproval {
                Button(MenuBarMenu.approveLogin) { app.launchAtLogin.openApproval() }
            }
            Divider()
            Button(MenuBarMenu.settings) { app.openMain(page: .settings) }
                .keyboardShortcut(",", modifiers: .command)
            Button(MenuBarMenu.history) { app.openMain(page: .history) }
            Button(MenuBarMenu.centerCapsule) { app.centerCapsule() }
            Menu(MenuBarMenu.formatPrefix + (app.templates.active?.name ?? "Plain dictation")) {
                Button("Plain dictation") { app.templates.activeID = nil }
                ForEach(app.templates.templates) { template in
                    Button(template.name) { app.templates.activeID = template.id }
                        .disabled(!TemplateAvailability.canChoose(template, model: app.textModelAvailability))
                }
                Divider()
                Button(MenuBarMenu.editTemplates) { app.openMain(page: .templates) }
            }
            if isRecording {
                Button("Cancel") { Task { await app.coordinator.cancel() } }
            }
            Divider()
            Button(MenuBarMenu.updates) { MacUpdates.shared.show() }
            Button(MenuBarMenu.about) { app.openAbout() }
            Button(MenuBarMenu.quit) { NSApplication.shared.terminate(nil) }
        } label: {
            Image(nsImage: MenuBarIcon.image(recording: isRecording))
        }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        // A relaunch briefly leaves the previous instance alive; an older copy
        // never quits a newer one, it steps aside.
        if InstalledCopies.retireOtherInstances() {
            NSApp.terminate(nil)
            return
        }

        let app = AppState.shared
        app.bootstrap()
        if InstalledCopies.actsForInstall(InstalledCopies.running), let id = Bundle.main.bundleIdentifier {
            let hadOldInstall = LegacyIdentity.hasPreviousInstall(currentID: id)
                || !InstalledCopies.installed(bundleID: LegacyIdentity.oldID(for: id)).isEmpty
            InstalledCopies.retireOlderCopies(login: app.launchAtLogin)
            if hadOldInstall && !UserDefaults.standard.bool(forKey: LaunchAtLoginService.noticeKey) {
                app.openMain(page: .settings)
            }
            app.launchAtLogin.carryOverOldInstall(hadOldInstall)
        }
        if TranscriptionEngine.takeNotice() {
            app.openMain(page: .settings)
            let notice = NSAlert()
            notice.messageText = "A new listener is here"
            notice.informativeText = "It can pick words by their meaning. Switch to it, or keep your current listener. You can change this in Settings any time."
            notice.addButton(withTitle: "Switch to the new listener")
            notice.addButton(withTitle: "Keep my current listener")
            if notice.runModal() == .alertFirstButtonReturn {
                app.requestParakeetSwitch()
            }
        }

        #if DEBUG
        let vmReplay = !(ProcessInfo.processInfo.environment["PFLOW_REPLAY_NEXT_AUDIO"] ?? "").isEmpty
        #else
        let vmReplay = false
        #endif
        if !app.permissions.allGranted && !vmReplay {
            app.openOnboarding()
        }
        Task { @MainActor in
            // The helper records success after checking this process stayed up.
            for _ in 0..<80 {
                if MacUpdateNotice.take(version: MacUpdates.current, app: Bundle.main.bundleURL) {
                    app.openMain(page: .settings)
                    NSApp.activate(ignoringOtherApps: true)
                    let notice = NSAlert()
                    notice.messageText = "Updated to pFlow \(MacUpdates.current)"
                    notice.informativeText = "Your update is ready. Your settings and words are still here."
                    notice.addButton(withTitle: "OK")
                    notice.runModal()
                    return
                }
                try? await Task.sleep(for: .milliseconds(250))
            }
        }
    }

    func applicationDidBecomeActive(_ notification: Notification) {
        // Login Items, Apple Intelligence, or Keyboard Settings can change while pFlow runs.
        AppState.shared.launchAtLogin.refresh()
        AppState.shared.refreshTemplateAvailability()
        AppState.shared.refreshInputMethodStatus()
    }

    /// Finder and Dock reopen requests show the appropriate pFlow window.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        AppState.shared.presentMainWindow()
        return true
    }

    /// Quitting during a put-back wait: restore the person's saved clipboard immediately if still owned.
    func applicationWillTerminate(_ notification: Notification) {
        AppState.shared.coordinator?.prepareForTermination()
        AppState.shared.flushPendingClipboardRestore()
    }

    // Settings may close while the shortcut listener stays available.
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false
    }
}
