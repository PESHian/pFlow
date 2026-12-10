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

@MainActor
struct ApplicationLaunchDeadlineTests {
    @Test func missingReplyFailsAndLateCopyIsRetired() async {
        var callback: (@Sendable (Result<Int, Error>) -> Void)?
        var retired: [Int] = []
        let opening = ApplicationLaunchDeadline<Int>(timeout: .milliseconds(5)) { retired.append($0) }
        do {
            _ = try await opening.wait { callback = $0 }
            Issue.record("A silent launch must reach its deadline")
        } catch { #expect(error is UpdateError) }
        callback?(.success(77))
        let deadline = ContinuousClock.now + .seconds(2)
        while retired.isEmpty && ContinuousClock.now < deadline { await Task.yield() }
        #expect(retired == [77])
    }

    @Test func timelyReplyReturnsTheLaunchedCopy() async throws {
        var retired: [Int] = []
        let opening = ApplicationLaunchDeadline<Int>(timeout: .seconds(1)) { retired.append($0) }
        let pid = try await opening.wait { $0(.success(81)) }
        #expect(pid == 81 && retired.isEmpty)
    }
}
