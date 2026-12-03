import AppKit

@MainActor
enum AppRelauncher {
    static func relaunch(onFailure: @escaping () -> Void) async {
        await restart(launch: {
            try await MacUpdateInstaller.openCheckedApplication(Bundle.main.bundleURL,
                retiringPID: ProcessInfo.processInfo.processIdentifier)
        }, quit: { NSApp.terminate(nil) }, reportFailure: { _ in
            onFailure()
            let notice = NSAlert()
            notice.messageText = "pFlow couldn't reopen"
            notice.informativeText = "Your current pFlow is still open. Quit and open pFlow again to finish."
            notice.addButton(withTitle: "OK")
            notice.runModal()
        })
    }

    static func restart(launch: () async throws -> Void, quit: () -> Void,
                        reportFailure: (Error) -> Void) async {
        do { try await launch(); quit() }
        catch { reportFailure(error) }
    }
}
