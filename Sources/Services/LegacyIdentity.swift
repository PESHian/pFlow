import Foundation

/// Compatibility for 0.3.23 and earlier. Remove after the carry-over release has reached users.
/// All retired identity lookups live here, including clipboard reads for a take across an update.
enum LegacyIdentity {
    static let releaseID = "com.pesh.Yap"
    static let clipboardType = "com.frigade.yap.session"
    static let oldFolderName = "Yap"
    static let marker = "pflow.identityCarryOver.v1"

    static func oldID(for current: String) -> String {
        releaseID + (current.hasSuffix(".debug") ? ".debug" : "")
    }

    static func hasPreviousInstall(currentID: String, defaults: UserDefaults = .standard) -> Bool {
        !(defaults.persistentDomain(forName: oldID(for: currentID)) ?? [:]).isEmpty
    }

    /// Copy missing values only. A failed copy never marks completion; retries preserve both sides.
    /// Existing pFlow/FluidAudio model folders and the shared SwiftData default.store stay in place.
    static func carryOver(defaults: UserDefaults, old: [String: Any], library: URL,
                          fileManager fm: FileManager = .default, currentID: String = "com.pesh.pflow") throws {
        guard !defaults.bool(forKey: marker) else { return }
        for key in old.keys where defaults.object(forKey: key) == nil { defaults.set(old[key], forKey: key) }
        for parent in ["Application Support", "Caches"] {
            for name in [oldID(for: currentID), oldFolderName] {
                let source = library.appendingPathComponent(parent).appendingPathComponent(name)
                let destination = parent == "Caches" && name == oldID(for: currentID) ? currentID : "pFlow"
                let target = library.appendingPathComponent(parent).appendingPathComponent(destination)
                try copyMissing(from: source, to: target, fileManager: fm)
            }
        }
        defaults.set(true, forKey: marker)
        guard defaults.synchronize() else {
            defaults.removeObject(forKey: marker)
            throw CocoaError(.fileWriteUnknown)
        }
    }

    private static func copyMissing(from source: URL, to target: URL, fileManager fm: FileManager) throws {
        var directory: ObjCBool = false
        guard fm.fileExists(atPath: source.path, isDirectory: &directory) else { return }
        if !fm.fileExists(atPath: target.path) {
            try fm.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
            let staging = target.deletingLastPathComponent().appendingPathComponent(".pflow-transfer-" + UUID().uuidString)
            defer { try? fm.removeItem(at: staging) }
            try fm.copyItem(at: source, to: staging)
            try fm.moveItem(at: staging, to: target)
        } else if directory.boolValue {
            for child in try fm.contentsOfDirectory(at: source, includingPropertiesForKeys: nil) {
                try copyMissing(from: child, to: target.appendingPathComponent(child.lastPathComponent), fileManager: fm)
            }
        }
    }

    static func run() throws {
        guard let current = Bundle.main.bundleIdentifier, current == "com.pesh.pflow" || current == "com.pesh.pflow.debug" else { return }
        let defaults = UserDefaults.standard
        let old = defaults.persistentDomain(forName: oldID(for: current)) ?? [:]
        try carryOver(defaults: defaults, old: old,
                      library: FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library"), currentID: current)
    }
}
