import Foundation
import os

/// Reason lines, the same subsystem as pFlow's (fixed words, no text, no client
/// names), kept only while pFlow's Troubleshooting log is on (`TroubleshootingLog`).
struct ReasonLines {
    private let logger = Logger(subsystem: "com.pesh.pflow", category: "inputmethod")

    func notice(_ line: String) {
        guard TroubleshootingLog.isOn else { return }
        logger.notice("\(line, privacy: .public)")
        TroubleshootingLog.append(line, by: .inputMethod)
    }

    /// Only in the system log, and only on a test Mac.
    func debug(_ line: String) {
        #if DEBUG
        if TroubleshootingLog.isOn { logger.debug("\(line, privacy: .public)") }
        #endif
    }
}

