import ApplicationServices
import Foundation
import os

/// Why a take's words went in, or did not, kept only while Settings →
/// Troubleshooting log is on (`TroubleshootingLog`): fixed sentences and
/// reason names only. Never dictated text, field contents, app names or window titles.
enum ReasonLog {
    static let subsystem = "com.pesh.pflow"
    private static let logger = Logger(subsystem: subsystem, category: "insertion")

    #if DEBUG
    static var recent: [String] = []
    #endif

    static func note(_ line: StaticString) {
        write(line.description)
    }

    static func note(_ line: StaticString, _ reason: some LogReason) {
        write("\(line.description) \(reason.logName)")
    }

    /// Writes a pre-validated word-free diagnostic line (e.g. DeliverySpacing.logSummary()).
    static func noteLine(_ text: String) {
        write(text)
    }

    private static func write(_ text: String) {
        let on = TroubleshootingLog.isOn
        #if DEBUG
        recent.append(text)
        if recent.count > 200 { recent.removeFirst(recent.count - 200) }
        #endif
        guard on else { return }
        logger.notice("\(text, privacy: .public)")
        TroubleshootingLog.append(text, by: .app)
    }
}

protocol LogReason {
    var logName: String { get }
}

extension GitHubReleases.Problem: LogReason {
    var logName: String { "\(self)" }
}

extension InjectionOutcome: LogReason {
    var logName: String {
        switch self {
        case .pasted: return "pasted"
        case .cancelled: return "cancelled"
        case .refused(let decision): return "refused.\(decision.refusal?.rawValue ?? "unknown")"
        }
    }
}

extension NoTypePlace: LogReason {
    var logName: String { "\(self)" }
}

struct AXErrorName: LogReason {
    let logName: String
    init(_ error: AXError) { logName = "AXError.\(error.rawValue)" }
}

struct LogCount: LogReason {
    let logName: String
    init(_ count: Int) { logName = "\(count)" }
}
