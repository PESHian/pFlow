import AppKit
import Carbon
import IOKit

enum SecureInput {
    static var isEnabled: Bool { IsSecureEventInputEnabled() }

    // Registry session records are hints: an old process can leave its PID in
    // them. The Carbon state is authoritative about whether input is secure.
    static func holderPID() -> pid_t? {
        if !isEnabled { return nil }
        let registry = IORegistryGetRootEntry(kIOMainPortDefault)
        if registry == 0 { return nil }
        defer { IOObjectRelease(registry) }
        let value = IORegistryEntryCreateCFProperty(registry, "IOConsoleUsers" as CFString,
                                                   kCFAllocatorDefault, 0)?.takeRetainedValue()
        return (value as? [[String: Any]]).flatMap(holder(in:))
    }

    static func holder(in sessions: [[String: Any]]) -> pid_t? {
        sessions.lazy.compactMap { row -> pid_t? in
            guard let number = row["kCGSSessionSecureInputPID"] as? Int,
                  number != 0, let pid = pid_t(exactly: number) else { return nil }
            return pid
        }.first
    }

    static func holderName() -> String? {
        holderPID().map { identifier in
            NSRunningApplication(processIdentifier: identifier)?.localizedName ?? "pid \(identifier)"
        }
    }
}
