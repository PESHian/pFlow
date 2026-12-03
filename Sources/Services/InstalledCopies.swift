import AppKit
import ServiceManagement

/// Older installed copies of pFlow, found at launch. Finder's "Replace" can
/// leave an older copy in ~/Applications or elsewhere, and Launch Services
/// may keep opening that one. The running app quits other instances,
/// moves older copies to the Trash, and points
/// launch-at-login at itself. Settings and models are never removed.
enum InstalledCopies {
    struct Copy: Equatable {
        let url: URL
        let version: String
        var launchDate: Date = .distantPast
        var processID: Int32 = 0
    }

    /// Which of `installed` are older copies of the running app: a lower
    /// version at another path that is a real install, not a build, backup,
    /// cache or trash. A copy whose version cannot be read is never offered.
    /// Pure, so it is tested with fixture bundles.
    static func older(than running: Copy, among installed: [Copy]) -> [Copy] {
        let me = running.url.standardizedFileURL.resolvingSymlinksInPath().path
        return installed.filter { copy in
            copy.url.standardizedFileURL.resolvingSymlinksInPath().path != me
                && !isScratch(copy.url)
                && compare(copy.version, running.version) == .orderedAscending
        }
    }

    /// A copy running from a build folder, a cache, the Trash or a mounted
    /// volume is a developer or test run: it must not quit, retire or re-point
    /// anything that belongs to the real install.
    static func actsForInstall(_ running: Copy) -> Bool { !isScratch(running.url) }

    /// What a freshly launched copy does about other running instances of the
    /// same bundle ID: quit older ones (and a relaunch's previous instance of
    /// the same version), step aside when a newer one is already running,
    /// leave unknown versions alone. A scratch copy only quits its own earlier
    /// instance at the same path.
    struct InstancePlan: Equatable {
        var quit: [Copy] = []
        var stepAside = false
    }

    static func instancePlan(running: Copy, others: [Copy]) -> InstancePlan {
        var plan = InstancePlan()
        let me = running.url.standardizedFileURL.resolvingSymlinksInPath().path
        for other in others {
            let samePath = other.url.standardizedFileURL.resolvingSymlinksInPath().path == me
            if !actsForInstall(running) {
                if samePath { resolveEqualVersion(running, other, plan: &plan) }
                continue
            }
            // Let the updater finish checking this launch. Other old copies,
            // including one just moved to the Trash, must still be retired.
            if MacUpdateInstaller.isUpdateHelper(other.url) { continue }
            switch compare(other.version, running.version) {
            case .orderedAscending?: plan.quit.append(other)
            case .orderedSame?: resolveEqualVersion(running, other, plan: &plan)
            case .orderedDescending?: plan.stepAside = true
            case nil: continue
            }
        }
        if plan.stepAside { plan.quit = [] }
        return plan
    }

    /// Both processes make the same decision, including simultaneous launches.
    private static func resolveEqualVersion(_ running: Copy, _ other: Copy, plan: inout InstancePlan) {
        let later = running.launchDate != other.launchDate
            ? running.launchDate > other.launchDate
            : running.processID > other.processID
        if later { plan.quit.append(other) } else { plan.stepAside = true }
    }

    /// Paths that hold builds, backups or trash rather than installs.
    static func isScratch(_ url: URL) -> Bool {
        let parts = url.standardizedFileURL.pathComponents
        if parts.contains(where: { [".Trash", "DerivedData", "build", "Caches"].contains($0) }) { return true }
        return parts.count > 1 && parts[1] == "Volumes"
    }

    /// Numeric components only; nil for anything else ("0.3.10-beta", "").
    static func parse(_ version: String) -> [Int]? {
        let parts = version.split(separator: ".", omittingEmptySubsequences: false)
        let numbers = parts.compactMap { Int($0) }
        return numbers.count == parts.count && !numbers.isEmpty ? numbers : nil
    }

    /// Numeric per component: "0.3.10" is newer than "0.3.9"; "0.3" equals
    /// "0.3.0". Nil when either version cannot be read.
    static func compare(_ a: String, _ b: String) -> ComparisonResult? {
        guard let x = parse(a), let y = parse(b) else { return nil }
        for index in 0..<max(x.count, y.count) {
            let l = index < x.count ? x[index] : 0
            let r = index < y.count ? y[index] : 0
            if l != r { return l < r ? .orderedAscending : .orderedDescending }
        }
        return .orderedSame
    }

    /// The copy at `url`, from its Info.plist; nil when it is not an app bundle.
    static func copy(at url: URL) -> Copy? {
        let plist = url.appendingPathComponent("Contents/Info.plist")
        guard let data = try? Data(contentsOf: plist),
              let info = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any]
        else { return nil }
        return Copy(url: url, version: info["CFBundleShortVersionString"] as? String ?? "0")
    }

    @MainActor static var running: Copy {
        Copy(url: Bundle.main.bundleURL,
             version: Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0")
    }

    /// Every copy Launch Services knows under this bundle ID.
    @MainActor static func installed(bundleID: String) -> [Copy] {
        NSWorkspace.shared.urlsForApplications(withBundleIdentifier: bundleID).compactMap(copy(at:))
    }

    /// Run first at launch. Returns true when a newer copy is already running
    /// and this one should quit instead of starting up.
    @MainActor static func retireOtherInstances() -> Bool {
        guard let bundleID = Bundle.main.bundleIdentifier else { return false }
        let me = ProcessInfo.processInfo.processIdentifier
        let others = [bundleID, LegacyIdentity.oldID(for: bundleID)].flatMap { NSRunningApplication.runningApplications(withBundleIdentifier: $0) }
            .filter { $0.processIdentifier != me }
        let copies = others.map { app in
            app.bundleURL.flatMap(copy(at:)) ?? Copy(url: app.bundleURL ?? URL(fileURLWithPath: "/"), version: "")
        }
        var current = running
        current.launchDate = NSRunningApplication.current.launchDate ?? .distantPast
        current.processID = me
        let timedCopies = zip(others, copies).map { app, copy in
            var timed = copy
            timed.launchDate = app.launchDate ?? .distantPast
            timed.processID = app.processIdentifier
            return timed
        }
        let plan = instancePlan(running: current, others: timedCopies)
        if plan.stepAside {
            NSLog("pFlow: a newer copy is already running; this one quits")
            return true
        }
        for (app, copy) in zip(others, timedCopies) where plan.quit.contains(copy) {
            // The new permission-restart instance must let its parent finish the handoff.
            if isRestartParent(pid: app.processIdentifier, bundle: app.bundleURL,
                currentBundle: Bundle.main.bundleURL, arguments: ProcessInfo.processInfo.arguments) { continue }
            app.terminate()
            // An old first-run modal can ignore the normal quit request.
            // Finish retiring that exact process even while our help is modal.
            let timer = Timer(timeInterval: 2, repeats: false) { _ in
                if !app.isTerminated { app.forceTerminate() }
            }
            RunLoop.main.add(timer, forMode: .common)
            RunLoop.main.add(timer, forMode: .modalPanel)
        }
        return false
    }

    static func isRestartParent(pid: Int32, bundle: URL?, currentBundle: URL, arguments: [String]) -> Bool {
        guard let flag = arguments.firstIndex(of: "--pflow-restart-parent"),
              arguments.indices.contains(flag + 1), Int32(arguments[flag + 1]) == pid,
              let bundle else { return false }
        return bundle.standardizedFileURL.resolvingSymlinksInPath() == currentBundle.standardizedFileURL.resolvingSymlinksInPath()
    }

    /// Run once at launch, after other instances were asked to quit. A scratch
    /// copy does nothing at all.
    @MainActor static func retireOlderCopies(login: LaunchAtLoginService, defaults: UserDefaults = .standard) {
        guard let bundleID = Bundle.main.bundleIdentifier, actsForInstall(running) else { return }
        let found = older(than: running, among: installed(bundleID: bundleID) + installed(bundleID: LegacyIdentity.oldID(for: bundleID)))
        guard !found.isEmpty else { return }
        ReasonLog.note("older copies installed:", LogCount(found.count))
        _ = pointLoginItemAtThisCopy(status: SMAppService.mainApp.status,
                                     register: { try SMAppService.mainApp.register() },
                                     refresh: { login.refresh() })

        // The owner chose to retire all older installs. Recycle only bundles
        // found by their app IDs; settings and speech models stay untouched.
        NSWorkspace.shared.recycle(found.map(\.url)) { _, error in
            guard error != nil else { return }
            Task { @MainActor in
                guard takeRetirementFailureNotice(found.map(\.url), defaults: defaults) else { return }
                let alert = NSAlert()
                alert.messageText = "An older pFlow could not be moved to the Trash."
                alert.informativeText = "Quit the old copy and move it to the Trash in Finder. Your data stays safe."
                alert.runModal()
            }
        }
    }

    static func takeRetirementFailureNotice(_ urls: [URL], defaults: UserDefaults) -> Bool {
        let key = "pflow.retirementFailureNotices.v1"
        let seen = Set(defaults.stringArray(forKey: key) ?? [])
        let paths = Set(urls.map(\.path))
        guard !paths.isSubset(of: seen) else { return false }
        defaults.set(Array(seen.union(paths)), forKey: key)
        return true
    }

    /// Launch-at-login follows the bundle ID, so after a "Replace" it may still
    /// point at the older copy. Registering again (never unregistering first,
    /// so a failure cannot lose the login item) asks the system to use this
    /// bundle. Whatever happens, the service state is refreshed so Settings
    /// shows the truth. Returns true when the item is enabled afterwards.
    static func pointLoginItemAtThisCopy(status: SMAppService.Status, register: () throws -> Void,
                                         refresh: () -> Void) -> Bool {
        guard status == .enabled else { return false }
        defer { refresh() }
        do {
            try register()
            return true
        } catch {
            NSLog("pFlow: could not re-point launch at login: \(error.localizedDescription)")
            return false
        }
    }

}
