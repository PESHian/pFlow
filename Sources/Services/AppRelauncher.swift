import AppKit

@MainActor
enum AppRelauncher {
    // Permissions changes use the same checked executable launch as updates.
    // A failed restart leaves the current app alive so its words stay available.
    static func relaunch() {
        restart(launch: { try MacUpdateInstaller.launchAndVerify(Bundle.main.bundleURL) },
                quit: { NSApp.terminate(nil) },
                reportFailure: { _ in
            let notice = NSAlert()
            notice.messageText = "pFlow couldn't reopen"
            notice.informativeText = "Your current pFlow is still open. Quit and open pFlow again to finish."
            notice.addButton(withTitle: "OK")
            notice.runModal()
        })
    }

    static func restart(launch: () throws -> Void, quit: () -> Void, reportFailure: (Error) -> Void) {
        do {
            try launch()
            quit()
        } catch {
            reportFailure(error)
        }
    }
}
