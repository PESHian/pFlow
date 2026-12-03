import Testing
@testable import PFlow

@MainActor
struct AppRelauncherTests {
    @Test func oldAppQuitsOnlyAfterTheNewOneLaunches() {
        var actions: [String] = []
        AppRelauncher.restart(launch: { actions.append("new app opened") },
                             quit: { actions.append("old app quit") },
                             reportFailure: { _ in actions.append("failed") })
        #expect(actions == ["new app opened", "old app quit"])
    }

    @Test func failedRestartKeepsTheCurrentAppAndReportsFailure() {
        var actions: [String] = []
        AppRelauncher.restart(launch: { throw UpdateError.failed },
                             quit: { actions.append("old app quit") },
                             reportFailure: { _ in actions.append("failed") })
        #expect(actions == ["failed"])
    }
}
