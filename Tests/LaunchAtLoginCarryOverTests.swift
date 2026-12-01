import Foundation
import ServiceManagement
import Testing
@testable import PFlow

struct LaunchAtLoginCarryOverTests {
    @Test @MainActor func carriedInstallEnablesOnceAndHonorsLaterOff() throws {
        let scratch = ScratchDefaults("pflow.login.carryover")
        var status: SMAppService.Status = .notFound
        var registered = 0
        func run(_ old: Bool) throws {
            try LaunchAtLoginService.carryOver(defaults: scratch.defaults, hadOldInstall: old,
                status: { status }, register: { registered += 1; status = .enabled })
        }
        try run(false)
        #expect(registered == 0)
        try run(true)
        #expect(registered == 1 && scratch.defaults.bool(forKey: LaunchAtLoginService.carryOverKey))
        status = .notRegistered
        try run(true)
        #expect(registered == 1, "Later off is kept")
    }

    @Test @MainActor func failureRetriesAndApprovalIsNotClaimedAsEnabled() throws {
        struct Failure: Error {}
        let scratch = ScratchDefaults("pflow.login.failure")
        var status: SMAppService.Status = .notRegistered
        #expect(throws: Failure.self) {
            try LaunchAtLoginService.carryOver(defaults: scratch.defaults, hadOldInstall: true,
                status: { status }, register: { throw Failure() })
        }
        #expect(!scratch.defaults.bool(forKey: LaunchAtLoginService.carryOverKey))
        try LaunchAtLoginService.carryOver(defaults: scratch.defaults, hadOldInstall: true,
            status: { status }, register: { status = .requiresApproval })
        #expect(status == .requiresApproval && scratch.defaults.bool(forKey: LaunchAtLoginService.carryOverKey))
    }

    @Test @MainActor func oldEntryHelpIsShownOnceOnlyForCarryOver() {
        let scratch = ScratchDefaults("pflow.login.notice")
        #expect(!LaunchAtLoginService.takeOldLoginNotice(defaults: scratch.defaults, hadOldInstall: false))
        #expect(LaunchAtLoginService.takeOldLoginNotice(defaults: scratch.defaults, hadOldInstall: true))
        #expect(!LaunchAtLoginService.takeOldLoginNotice(defaults: scratch.defaults, hadOldInstall: true))
    }
}
