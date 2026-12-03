import Testing
@testable import PFlow

@MainActor
struct AppRelauncherTests {
    @Test func oldAppQuitsOnlyAfterTheNewOneLaunches() async {
        var actions: [String] = []
        await AppRelauncher.restart(launch: { actions.append("new app opened") },
                             quit: { actions.append("old app quit") },
                             reportFailure: { _ in actions.append("failed") })
        #expect(actions == ["new app opened", "old app quit"])
    }

    @Test func failedRestartKeepsTheCurrentAppAndReportsFailure() async {
        var actions: [String] = []
        await AppRelauncher.restart(launch: { throw UpdateError.failed },
                             quit: { actions.append("old app quit") },
                             reportFailure: { _ in actions.append("failed") })
        #expect(actions == ["failed"])
    }
}

extension AppRelauncherTests {
    @Test func restartCanWaitForLaunchWithoutBlockingTheMainActor() async {
        var gate: CheckedContinuation<Void, Never>?
        var quit = false
        let restart = Task { @MainActor in
            await AppRelauncher.restart(launch: {
                await withCheckedContinuation { gate = $0 }
            }, quit: { quit = true }, reportFailure: { _ in Issue.record("Unexpected launch failure") })
        }
        while gate == nil { await Task.yield() }
        #expect(!quit)
        gate?.resume()
        await restart.value
        #expect(quit)
    }
}
