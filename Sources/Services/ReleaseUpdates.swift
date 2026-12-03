import Foundation
import CryptoKit
import AppKit
import SwiftUI

struct ReleaseOffer: Codable, Equatable {
    let version: String
    let url: String
    let bytes: Int64
    let sha256: String
}
enum ReleaseCatalog {
    static let feedURL = URL(string: "https://raw.githubusercontent.com/PESHian/pFlow/main/updates/feed.json")!
    static let publicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEDVaJOvypkrygYKjZvGPzgLbHLa/eB3jkV34eeROTV076LiQrRX7T8YD7JH0P15YXeZPaC998aq/1Vw7RV/aK1g=="
    static func version(_ value: String) throws -> [Int] {
        guard value.range(of: #"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$"#, options: .regularExpression) != nil else { throw UpdateError.invalid }
        let parts = value.split(separator: ".").compactMap { Int($0) }
        guard parts.count == 3, parts.allSatisfy({ $0 <= Int32.max }) else { throw UpdateError.invalid }
        return parts
    }
    static func read(_ data: Data, signature: String, current: String) throws -> ReleaseOffer? {
        guard data.count <= 65536, let der = Data(base64Encoded: signature.trimmingCharacters(in: .whitespacesAndNewlines)) else { throw UpdateError.invalid }
        let key = try P256.Signing.PublicKey(derRepresentation: Data(base64Encoded: publicKey)!)
        guard key.isValidSignature(try P256.Signing.ECDSASignature(derRepresentation: der), for: data) else { throw UpdateError.invalid }
        struct Feed: Decodable { let schema: Int; let targets: [String: ReleaseOffer] }
        let feed = try JSONDecoder().decode(Feed.self, from: data)
        guard feed.schema == 1 else { throw UpdateError.invalid }
        guard let offer = feed.targets["mac-arm64"] else { return nil }
        let next = try version(offer.version), previous = try version(current)
        guard let url = URL(string: offer.url), url.scheme == "https", url.host == "github.com", url.port == nil, url.user == nil, url.password == nil, url.query == nil, url.fragment == nil,
              url.path.range(of: #"^/PESHian/pFlow/releases/download/[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$"#, options: .regularExpression) != nil,
              url.lastPathComponent == "pFlow-Mac-\(offer.version)-testing.dmg", offer.bytes > 0, offer.bytes <= 536870912,
              offer.sha256.range(of: #"^[0-9a-f]{64}$"#, options: .regularExpression) != nil else { throw UpdateError.invalid }
        return previous.lexicographicallyPrecedes(next) ? offer : nil
    }
    static func hash(_ file: URL) throws -> String {
        let input = try FileHandle(forReadingFrom: file); defer { try? input.close() }
        var hash = SHA256()
        while let data = try input.read(upToCount: 131072), !data.isEmpty { hash.update(data: data) }
        return hash.finalize().map { String(format: "%02x", $0) }.joined()
    }
}
enum UpdateError: Error { case invalid, busy, location, failed }
final class UpdateNetwork: NSObject, URLSessionTaskDelegate, URLSessionDownloadDelegate, @unchecked Sendable {
    static func allowed(_ url: URL) -> Bool { url.scheme == "https" && url.port == nil && url.user == nil && ["github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com", "raw.githubusercontent.com"].contains(url.host ?? "") }
    lazy var session: URLSession = {
        let config = URLSessionConfiguration.ephemeral; config.timeoutIntervalForResource = 1800; config.timeoutIntervalForRequest = 30
        config.httpAdditionalHeaders = ["User-Agent": "pFlow-update/1", "Cache-Control": "no-cache"]
        return URLSession(configuration: config, delegate: self, delegateQueue: nil)
    }()
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) { completionHandler(request.url.map(Self.allowed) == true ? request : nil) }
    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) { }
    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData bytesWritten: Int64, totalBytesWritten: Int64, totalBytesExpectedToWrite: Int64) { if totalBytesWritten > 536870912 { downloadTask.cancel() } }
    func small(_ url: URL) async throws -> Data {
        let (bytes, response) = try await session.bytes(from: url)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw UpdateError.failed }
        var result = Data()
        for try await byte in bytes { guard result.count < 65536 else { throw UpdateError.invalid }; result.append(byte) }
        return result
    }
    func check(current: String) async throws -> ReleaseOffer? {
        let data = try await small(ReleaseCatalog.feedURL)
        let signature = try await small(URL(string: ReleaseCatalog.feedURL.absoluteString + ".sig")!)
        return try ReleaseCatalog.read(data, signature: String(decoding: signature, as: UTF8.self), current: current)
    }
    func download(_ offer: ReleaseOffer, to destination: URL) async throws {
        let (temp, response) = try await session.download(from: URL(string: offer.url)!)
        defer { try? FileManager.default.removeItem(at: temp) }
        guard (response as? HTTPURLResponse)?.statusCode == 200,
              (try temp.resourceValues(forKeys: [.fileSizeKey]).fileSize).map(Int64.init) == offer.bytes,
              try ReleaseCatalog.hash(temp) == offer.sha256 else { throw UpdateError.invalid }
        try FileManager.default.moveItem(at: temp, to: destination)
    }
    func close() { session.invalidateAndCancel() }
}

struct MacUpdatePlan: Codable {
    let source: URL; let destination: URL; let version: String; let pid: Int32; let started: TimeInterval
}
enum MacUpdateInstaller {
    // A release embeds its approved team before signing. Unsigned development
    // builds deliberately cannot install production updates.
    static var expectedTeam: String { Bundle.main.object(forInfoDictionaryKey: "PFLOWUpdateTeamID") as? String ?? "" }
    /// Only a build signed with the approved Developer ID team installs updates itself.
    /// Every other build (the ad-hoc ones) points the person to the release on GitHub.
    static var canInstallItself: Bool {
        guard (try? developerRequirement(team: expectedTeam)) != nil else { return false }
        return (try? verifyDeveloperID(Bundle.main.bundleURL, team: expectedTeam)) != nil
    }
    static func run(_ executable: String, _ args: [String]) throws {
        let process = Process(); process.executableURL = URL(fileURLWithPath: executable); process.arguments = args
        process.standardOutput = FileHandle.nullDevice; process.standardError = FileHandle.nullDevice
        try process.run(); process.waitUntilExit(); guard process.terminationStatus == 0 else { throw UpdateError.failed }
    }
    static func metadata(_ app: URL) throws -> [String: Any] {
        guard let info = try PropertyListSerialization.propertyList(from: Data(contentsOf: app.appendingPathComponent("Contents/Info.plist")), format: nil) as? [String: Any] else { throw UpdateError.invalid }
        return info
    }
    static func developerRequirement(team: String) throws -> String {
        guard team.range(of: #"^[A-Z0-9]{10}$"#, options: .regularExpression) != nil else { throw UpdateError.invalid }
        return "anchor apple generic and certificate 1[field.1.2.840.113635.100.6.2.6] exists and certificate leaf[field.1.2.840.113635.100.6.1.13] exists and certificate leaf[subject.OU] = \"\(team)\""
    }
    // Kept separate from pFlow metadata so a real third-party Developer ID app
    // can exercise the platform's team policy without failing on its bundle ID.
    static func verifyDeveloperID(_ app: URL, team: String) throws {
        try run("/usr/bin/codesign", ["--verify", "--deep", "--strict", "--all-architectures", "-R", "=" + (try developerRequirement(team: team)), app.path])
    }
    // Earlier builds, including public 0.3.5, used the internal name PFlow. Updates
    // only move forward, so every bundle this code accepts (its own helper copy
    // and the download) carries the current name.
    static let permittedExecutables: Set<String> = ["pFlow"]
    // The bundle's main program, accepted only under a permitted plain name and
    // only as a regular file that really lives in this bundle's Contents/MacOS.
    static func executable(_ app: URL) throws -> URL {
        guard let name = try metadata(app)["CFBundleExecutable"] as? String,
              name.range(of: #"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$"#, options: .regularExpression) != nil,
              permittedExecutables.contains(name) else { throw UpdateError.invalid }
        let file = app.appendingPathComponent("Contents/MacOS", isDirectory: true).appendingPathComponent(name, isDirectory: false)
        let inside = app.resolvingSymlinksInPath().appendingPathComponent("Contents/MacOS", isDirectory: true).appendingPathComponent(name, isDirectory: false)
        guard try FileManager.default.attributesOfItem(atPath: file.path)[.type] as? FileAttributeType == .typeRegular,
              file.resolvingSymlinksInPath().standardizedFileURL.path == inside.standardizedFileURL.path else { throw UpdateError.invalid }
        return file
    }
    static func verifyBundle(_ app: URL, version: String) throws {
        let info = try metadata(app)
        guard info["CFBundleIdentifier"] as? String == "com.pesh.pflow", info["CFBundleShortVersionString"] as? String == version else { throw UpdateError.invalid }
        try run("/usr/bin/lipo", ["-verify_arch", "arm64", try executable(app).path])
    }
    static func verify(_ app: URL, version: String) throws {
        try verifyDeveloperID(app, team: expectedTeam)
        try verifyBundle(app, version: version)
        guard try metadata(app)["PFLOWUpdateTeamID"] as? String == expectedTeam else { throw UpdateError.invalid }
        try run("/usr/sbin/spctl", ["--assess", "--type", "execute", app.path])
    }
    static var jobsFolder: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("pFlow Updates", isDirectory: true)
    }

    static func isUpdateHelper(_ url: URL) -> Bool {
        let path = url.standardizedFileURL.resolvingSymlinksInPath()
        return path.lastPathComponent == "helper.app"
            && UUID(uuidString: path.deletingLastPathComponent().lastPathComponent) != nil
            && path.deletingLastPathComponent().deletingLastPathComponent() == jobsFolder.standardizedFileURL.resolvingSymlinksInPath()
    }

    static func copyHelper(from app: URL, to helper: URL, version: String, validate: (URL, String) throws -> Void = verify) throws {
        try validate(app, version)
        try FileManager.default.copyItem(at: app, to: helper)
        try validate(helper, version)
    }
    // The helper has no app run loop yet. Pump it until LaunchServices finishes.
    private final class LaunchResult: @unchecked Sendable {
        private let lock = NSLock()
        private var value: Result<Void, Error>?
        func store(_ result: Result<Void, Error>) { lock.lock(); value = result; lock.unlock() }
        func read() -> Result<Void, Error>? { lock.lock(); defer { lock.unlock() }; return value }
    }
    static func launchAndVerify(_ app: URL) throws {
        let result = LaunchResult()
        Task { @MainActor in
            do { try await openCheckedApplication(app); result.store(.success(())) }
            catch { result.store(.failure(error)) }
        }
        let deadline = Date().addingTimeInterval(13)
        while result.read() == nil && Date() < deadline {
            RunLoop.current.run(until: Date().addingTimeInterval(0.05))
        }
        guard let completed = result.read() else { throw UpdateError.failed }
        try completed.get()
    }

    @MainActor static func openCheckedApplication(_ app: URL, retiringPID: Int32? = nil) async throws {
        _ = try executable(app)
        let checkedURL = app.standardizedFileURL.resolvingSymlinksInPath()
        let options = NSWorkspace.OpenConfiguration()
        options.createsNewApplicationInstance = true
        if let retiringPID {
            options.activates = false
            options.arguments = ["--pflow-restart-parent", String(retiringPID)]
        }
        let pending = ApplicationLaunchDeadline<NSRunningApplication>(timeout: .seconds(10)) { copy in
            retireFailedLaunch(copy)
        }
        let launched = try await pending.wait { reply in
            NSWorkspace.shared.openApplication(at: checkedURL, configuration: options) { application, error in
                if let error { reply(.failure(error)) }
                else if let application { reply(.success(application)) }
                else { reply(.failure(UpdateError.failed)) }
            }
        }
        guard launched.processIdentifier != ProcessInfo.processInfo.processIdentifier,
              launched.bundleURL?.standardizedFileURL.resolvingSymlinksInPath() == checkedURL else {
            retireFailedLaunch(launched)
            throw UpdateError.failed
        }
        // Keep this exact PID alive through startup before committing the handoff.
        do {
            for _ in 0..<20 {
                guard !launched.isTerminated, kill(launched.processIdentifier, 0) == 0 else { throw UpdateError.failed }
                try await Task.sleep(for: .milliseconds(100))
            }
            guard !launched.isTerminated else { throw UpdateError.failed }
        } catch {
            retireFailedLaunch(launched)
            throw error
        }
    }

    @MainActor private static func retireFailedLaunch(_ copy: NSRunningApplication) {
        guard copy.processIdentifier != ProcessInfo.processInfo.processIdentifier, !copy.isTerminated else { return }
        // A failed handoff must leave only the original app accepting the shortcut.
        if !copy.forceTerminate() { _ = copy.terminate() }
    }
    // The previous application is retained, including when launch fails.
    static func replace(source: URL, destination: URL, launch: () throws -> Void) throws {
        let fm = FileManager.default
        let backup = destination.deletingLastPathComponent().appendingPathComponent("pFlow.previous-\(UUID().uuidString).app")
        try fm.moveItem(at: destination, to: backup)
        do { try fm.moveItem(at: source, to: destination) }
        catch { try fm.moveItem(at: backup, to: destination); throw error }
        do { try launch() }
        catch {
            try fm.moveItem(at: destination, to: source)
            try fm.moveItem(at: backup, to: destination)
            throw error
        }
    }
    static func apply(_ file: URL, validate: (URL, String) throws -> Void = verify) -> Int32 {
        let fm = FileManager.default, job = file.deletingLastPathComponent()
        var restart: URL?
        do {
            let ownVersion = try metadata(Bundle.main.bundleURL)["CFBundleShortVersionString"] as? String ?? ""
            try validate(Bundle.main.bundleURL, ownVersion)
            let plan = try JSONDecoder().decode(MacUpdatePlan.self, from: Data(contentsOf: file))
            guard plan.source.lastPathComponent == "pFlow.app", plan.source.deletingLastPathComponent().lastPathComponent.hasPrefix(".pflow-update-"), plan.source.deletingLastPathComponent().deletingLastPathComponent() == plan.destination.deletingLastPathComponent(),
                  let old = NSRunningApplication(processIdentifier: plan.pid), old.bundleURL?.resolvingSymlinksInPath() == plan.destination,
                  let date = old.launchDate, abs(date.timeIntervalSince1970 - plan.started) < 0.01 else { throw UpdateError.invalid }
            let previous = try metadata(plan.destination)["CFBundleShortVersionString"] as? String ?? ""
            guard try ReleaseCatalog.version(previous).lexicographicallyPrecedes(ReleaseCatalog.version(plan.version)) else { throw UpdateError.invalid }
            try validate(plan.source, plan.version)
            try Data("ready".utf8).write(to: job.appendingPathComponent("ready"), options: .atomic)
            let deadline = Date().addingTimeInterval(120)
            while kill(plan.pid, 0) == 0 {
                guard Date() < deadline, !fm.fileExists(atPath: job.appendingPathComponent("cancel").path) else { throw UpdateError.failed }
                Thread.sleep(forTimeInterval: 0.1)
            }
            guard !fm.fileExists(atPath: job.appendingPathComponent("cancel").path), !NSRunningApplication.runningApplications(withBundleIdentifier: "com.pesh.pflow").contains(where: { $0.processIdentifier != getpid() && $0.bundleURL?.resolvingSymlinksInPath() == plan.destination }) else { throw UpdateError.busy }
            restart = plan.destination
            try validate(plan.source, plan.version)
            try replace(source: plan.source, destination: plan.destination) {
                try validate(plan.destination, plan.version)
                try launchAndVerify(plan.destination)
            }
            try Data("installed".utf8).write(to: job.appendingPathComponent("result"), options: .atomic)
            try? fm.removeItem(at: plan.source.deletingLastPathComponent())
            return 0
        } catch {
            if let destination = restart, !NSRunningApplication.runningApplications(withBundleIdentifier: "com.pesh.pflow").contains(where: { $0.processIdentifier != getpid() && $0.bundleURL?.resolvingSymlinksInPath() == destination }) { try? launchAndVerify(destination) }
            try? Data("Update failed. The previous application was kept.".utf8).write(to: job.appendingPathComponent("result"), options: .atomic)
            return 1
        }
    }
}

enum MacUpdateNotice {
    // A job becomes successful only after the new process survives its launch
    // check. The claim directory makes the notice once-only across processes.
    static func take(version: String, app: URL, jobs: URL = MacUpdateInstaller.jobsFolder) -> Bool {
        let fm = FileManager.default
        for job in (try? fm.contentsOfDirectory(at: jobs, includingPropertiesForKeys: nil)) ?? [] {
            guard UUID(uuidString: job.lastPathComponent) != nil,
                  (try? String(contentsOf: job.appendingPathComponent("result"), encoding: .utf8)) == "installed",
                  let data = try? Data(contentsOf: job.appendingPathComponent("plan.json")),
                  let plan = try? JSONDecoder().decode(MacUpdatePlan.self, from: data),
                  plan.version == version,
                  plan.destination.resolvingSymlinksInPath().path == app.resolvingSymlinksInPath().path else { continue }
            do {
                try fm.createDirectory(at: job.appendingPathComponent("notice-shown"), withIntermediateDirectories: false)
                return true
            } catch { continue }
        }
        return false
    }
}

@MainActor
final class MacUpdates: ObservableObject {
    static let shared = MacUpdates()
    @Published var message = "Check GitHub for a newer release. Checks run only when you ask."
    @Published var working = false
    @Published var offer: ReleaseOffer?
    private var window: NSWindow?
    private var task: Task<Void, Never>?
    static var current: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0.0" }
    private lazy var github = GitHubUpdates()
    func show() {
        if let window { window.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true); return }
        let selfInstall = MacUpdateInstaller.canInstallItself
        let view: AnyView = selfInstall ? AnyView(MacUpdateView(updates: self)) : AnyView(GitHubUpdateView(updates: github))
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 400, height: selfInstall ? 230 : 320), styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = "pFlow updates"; window.contentView = NSHostingView(rootView: view); window.isReleasedWhenClosed = false; window.center(); self.window = window
        window.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true)
    }
    func start() {
        guard !working else { return }; working = true
        task = Task {
            let network = UpdateNetwork(); defer { network.close(); working = false }
            do {
                if let offer { try await install(offer, network: network) }
                else { message = "Checking for updates…"; offer = try await network.check(current: Self.current); message = offer.map { "pFlow \($0.version) is ready. Your settings, history, and models stay on this Mac." } ?? "You have the latest published version." }
            } catch { message = "The update could not finish. Your installed app was kept. Check your connection and try again." }
        }
    }
    func cancel() { task?.cancel() }
    private func install(_ offer: ReleaseOffer, network: UpdateNetwork) async throws {
        let app = AppState.shared, fm = FileManager.default
        guard app.coordinator.state == .idle else { throw UpdateError.busy }
        let destination = Bundle.main.bundleURL.resolvingSymlinksInPath()
        guard fm.isWritableFile(atPath: destination.deletingLastPathComponent().path) else { message = "Move pFlow to a writable Applications folder before using in-app updates."; return }
        app.coordinator.updateInProgress = true; defer { app.coordinator.updateInProgress = false }
        let job = MacUpdateInstaller.jobsFolder.appendingPathComponent(UUID().uuidString)
        try fm.createDirectory(at: job, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let stage = destination.deletingLastPathComponent().appendingPathComponent(".pflow-update-\(UUID().uuidString)")
        var helper: Process?
        do {
            message = "Downloading and checking the update…"
            let disk = job.appendingPathComponent("update.dmg"); try await network.download(offer, to: disk); try Task.checkCancellation()
            let mount = job.appendingPathComponent("mount"); try fm.createDirectory(at: mount, withIntermediateDirectories: false)
            try MacUpdateInstaller.run("/usr/bin/hdiutil", ["attach", "-readonly", "-nobrowse", "-mountpoint", mount.path, disk.path])
            defer { try? MacUpdateInstaller.run("/usr/bin/hdiutil", ["detach", mount.path]) }
            let candidate = mount.appendingPathComponent("pFlow by Pesh.app"); try MacUpdateInstaller.verify(candidate, version: offer.version)
            try fm.createDirectory(at: stage, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
            let source = stage.appendingPathComponent("pFlow.app"); try fm.copyItem(at: candidate, to: source)
            try MacUpdateInstaller.run("/usr/bin/hdiutil", ["detach", mount.path])
            let plan = MacUpdatePlan(source: source, destination: destination, version: offer.version, pid: getpid(), started: NSRunningApplication.current.launchDate!.timeIntervalSince1970)
            let file = job.appendingPathComponent("plan.json"); try JSONEncoder().encode(plan).write(to: file, options: .atomic)
            let helperApp = job.appendingPathComponent("helper.app")
            try MacUpdateInstaller.copyHelper(from: Bundle.main.bundleURL, to: helperApp, version: Self.current)
            let process = Process(); process.executableURL = try MacUpdateInstaller.executable(helperApp); process.arguments = ["--apply-update", file.path]; try process.run(); helper = process
            let deadline = Date().addingTimeInterval(60)
            while !fm.fileExists(atPath: job.appendingPathComponent("ready").path) { guard process.isRunning, Date() < deadline else { throw UpdateError.failed }; try await Task.sleep(for: .milliseconds(100)) }
            try Task.checkCancellation(); NSApplication.shared.terminate(nil)
        } catch {
            try? Data("cancel".utf8).write(to: job.appendingPathComponent("cancel"))
            if helper == nil || helper?.isRunning == false { try? fm.removeItem(at: stage); try? fm.removeItem(at: job) }
            throw error
        }
    }
}
private struct MacUpdateView: View {
    @ObservedObject var updates: MacUpdates
    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("pFlow \(MacUpdates.current)").font(.title2.bold())
            Text(updates.message).fixedSize(horizontal: false, vertical: true)
            if updates.working { ProgressView().controlSize(.small) }
            HStack {
                Button(updates.offer == nil ? "Check for updates" : "Install and restart") { updates.start() }.disabled(updates.working)
                if updates.working { Button("Cancel") { updates.cancel() } }
            }
        }.padding(24).frame(width: 352).onDisappear { updates.cancel() }
    }
}
