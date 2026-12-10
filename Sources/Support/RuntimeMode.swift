import Foundation

enum RuntimeMode {
    static var isTesting: Bool {
        testHarness(environment: ProcessInfo.processInfo.environment,
                    hasTestClass: NSClassFromString("XCTestCase") != nil)
    }

    // An injected predicate lets tests prove the app stays idle for either
    // harness signal without creating a second shared History container.
    static func testHarness(environment: [String: String], hasTestClass: Bool) -> Bool {
        if hasTestClass { return true }
        return environment.keys.contains("XCTestConfigurationFilePath")
    }
}
