import AppKit
import ServiceManagement
import Observation
import Foundation

@MainActor
@Observable
final class LaunchAtLoginService {
    var isEnabled: Bool = false
    var needsApproval: Bool { SMAppService.mainApp.status == .requiresApproval }
    func openApproval() { SMAppService.openSystemSettingsLoginItems() }

    init() {
        refresh()
    }

    func refresh() {
        let current = SMAppService.mainApp.status
        isEnabled = current == .enabled
        let label: String
        switch current {
        case .enabled: label = "enabled"
        case .requiresApproval: label = "requires approval"
        default: label = "disabled"
        }
        NSLog("pFlow: launch-at-login status: \(label)")
    }

    static let carryOverKey = "pflow.loginCarryOver.v1"
    static let noticeKey = "pflow.oldLoginNotice.v1"

    /// The old app saved no on/off preference. A carried-over install starts
    /// with login on once; later choices, including off, belong to the user.
    static func carryOver(defaults: UserDefaults, hadOldInstall: Bool,
                          status: () -> SMAppService.Status, register: () throws -> Void) throws {
        guard hadOldInstall, !defaults.bool(forKey: carryOverKey) else { return }
        if status() != .enabled && status() != .requiresApproval { try register() }
        if status() == .enabled || status() == .requiresApproval {
            defaults.set(true, forKey: carryOverKey)
        }
    }

    static func takeOldLoginNotice(defaults: UserDefaults, hadOldInstall: Bool) -> Bool {
        guard hadOldInstall, !defaults.bool(forKey: noticeKey) else { return false }
        defaults.set(true, forKey: noticeKey)
        return true
    }

    func carryOverOldInstall(_ hadOldInstall: Bool, defaults: UserDefaults = .standard) {
        do {
            try Self.carryOver(defaults: defaults, hadOldInstall: hadOldInstall,
                               status: { SMAppService.mainApp.status },
                               register: { try SMAppService.mainApp.register() })
        } catch {
            NSLog("pFlow: launch-at-login carry-over failed")
        }
        refresh()
        // SMAppService.mainApp can only unregister this bundle's own item.
        // The supported route for a lingering retired-ID item is Login Items.
        if Self.takeOldLoginNotice(defaults: defaults, hadOldInstall: hadOldInstall) {
            let notice = NSAlert()
            notice.messageText = "Remove all pFlow entries in Login Items, then turn on “\(SwitchText.login.title)” in pFlow."
            notice.addButton(withTitle: "Login Items")
            notice.addButton(withTitle: "Later")
            NSApp.activate()
            if notice.runModal() == .alertFirstButtonReturn { openApproval() }
        }
    }

    static func apply(_ enabled: Bool, status: SMAppService.Status,
                      register: () throws -> Void, unregister: () throws -> Void) throws {
        if !enabled { try unregister() }
        else if status != .enabled { try register() }
    }

    func set(_ enabled: Bool) {
        let service = SMAppService.mainApp
        do {
            try Self.apply(enabled, status: service.status, register: { try service.register() },
                           unregister: { try service.unregister() })
        } catch {
            NSLog("pFlow: the log in startup setting could not be changed")
        }
        refresh()
    }
}
