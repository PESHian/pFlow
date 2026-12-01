import Foundation

/// VM runs point at a throwaway source copy; release paths stay stripped from the binary.
enum TestSources {
    static var root: URL {
        if let path = ProcessInfo.processInfo.environment["PFLOW_TEST_SOURCE_ROOT"] { return URL(fileURLWithPath: path) }
        return URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
    }
}
