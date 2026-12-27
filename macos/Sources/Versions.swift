import AppKit
import CryptoKit
import SwiftUI

enum LaunchRecovery {
    static func begin() -> Bool {
        let defaults = UserDefaults.standard
        let version = VersionNote.current
        let count = defaults.string(forKey: "launching") == version ? defaults.integer(forKey: "attempts") : 0
        defaults.set(version, forKey: "launching")
        defaults.set(count + 1, forKey: "attempts")
        DispatchQueue.main.asyncAfter(deadline: .now() + 10) { finish() }
        return count >= 2 && defaults.string(forKey: "lastWorking") != nil && defaults.string(forKey: "lastWorking") != version
    }

    static func finish() {
        let defaults = UserDefaults.standard
        defaults.set(VersionNote.current, forKey: "lastWorking")
        defaults.removeObject(forKey: "attempts")
    }
}

// A GitHub release with the two macOS files: the disk image and the signed update feed.
struct MacRelease: Decodable, Identifiable {
    struct Asset: Decodable { let name: String }
    let tag_name: String
    let published_at: String?
    let body: String?
    let draft: Bool
    let prerelease: Bool
    let assets: [Asset]
    var id: String { tag_name }
    // Tags can be shorter than the build version, so the file name decides.
    var build: String? {
        assets.lazy.compactMap { $0.name.wholeMatch(of: /DriveExtractor-(\d+\.\d+\.\d+)-macOS\.dmg/).map { String($0.1) } }.first
    }
    var link: URL { Updates.releases.appendingPathComponent("tag/" + id) }
    var files: URL { Updates.releases.appendingPathComponent("download/" + id) }
    var feed: URL { files.appendingPathComponent("appcast.xml") }

    static var current: String { Bundle.main.infoDictionary?["CFBundleVersion"] as? String ?? "0.0.0" }
    static func older(_ first: String, _ second: String) -> Bool { first.compare(second, options: .numeric) == .orderedAscending }

    // Newest first. Releases that only contain Windows files are left out.
    static func parse(_ data: Data, prereleases: Bool) throws -> (releases: [MacRelease], count: Int) {
        let all = try JSONDecoder().decode([MacRelease].self, from: data)
        let usable = all.filter { release in
            !release.draft && (!release.prerelease || prereleases) && release.build != nil && release.assets.contains { $0.name == "appcast.xml" }
        }
        return (usable.sorted { older($1.build!, $0.build!) }, all.count)
    }

    static func list() async throws -> [MacRelease] {
        let beta = UserDefaults.standard.bool(forKey: "prereleases")
        var result = [MacRelease]()
        var page = 1
        while true {
            var request = URLRequest(url: URL(string: "\(Updates.api)?per_page=100&page=\(page)")!, timeoutInterval: 20)
            request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
            request.cachePolicy = .reloadIgnoringLocalCacheData
            let (data, response) = try await URLSession.shared.data(for: request)
            guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw DriveError("Could not read the public GitHub releases.") }
            let (releases, count) = try parse(data, prereleases: beta)
            result += releases
            if count < 100 { return result.sorted { older($1.build!, $0.build!) } }
            page += 1
        }
    }

    // Replaces the installed app. Only an image signed with this app's release key is opened.
    func install(over installed: URL) async throws {
        guard let build, let key = Bundle.main.infoDictionary?["SUPublicEDKey"] as? String, let keyData = Data(base64Encoded: key) else {
            throw DriveError("This version can’t be restored from the app. Download its installer from GitHub.")
        }
        // Outside Applications the app can run from the disk image or a temporary read-only copy.
        let manager = FileManager.default
        guard !installed.path.contains("/AppTranslocation/"), manager.isWritableFile(atPath: installed.deletingLastPathComponent().path) else {
            throw DriveError("Move Google Drive Extractor to the Applications folder first.")
        }
        func fetched(_ response: URLResponse) throws {
            guard (response as? HTTPURLResponse)?.statusCode == 200 else {
                throw DriveError("Couldn’t get this version from GitHub. Check your internet connection and try again.")
            }
        }
        let (xml, feedResponse) = try await URLSession.shared.data(from: feed)
        try fetched(feedResponse)
        let (download, response) = try await URLSession.shared.download(from: files.appendingPathComponent("DriveExtractor-\(build)-macOS.dmg"))
        defer { try? manager.removeItem(at: download) }
        try fetched(response)
        guard let match = String(decoding: xml, as: UTF8.self).firstMatch(of: /sparkle:edSignature="([A-Za-z0-9+\/=]+)"/),
              let signature = Data(base64Encoded: String(match.1)),
              try Curve25519.Signing.PublicKey(rawRepresentation: keyData).isValidSignature(signature, for: Data(contentsOf: download, options: .mappedIfSafe)) else {
            throw DriveError("Could not verify this version.")
        }
        let stage = try manager.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: installed, create: true)
        defer { try? manager.removeItem(at: stage) }
        let image = stage.appendingPathComponent("update.dmg"), volume = stage.appendingPathComponent("volume")
        let app = stage.appendingPathComponent(installed.lastPathComponent)
        try manager.moveItem(at: download, to: image)
        func tool(_ path: String, _ arguments: String...) throws {
            let process = Process()
            process.executableURL = URL(fileURLWithPath: path)
            process.arguments = arguments
            process.standardOutput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            try process.run()
            process.waitUntilExit()
            guard process.terminationStatus == 0 else { throw DriveError("Could not verify this version.") }
        }
        try tool("/usr/bin/hdiutil", "attach", image.path, "-readonly", "-nobrowse", "-noautoopen", "-mountpoint", volume.path)
        do {
            defer { try? tool("/usr/bin/hdiutil", "detach", volume.path, "-force") }
            try tool("/usr/bin/ditto", volume.appendingPathComponent("Google Drive Extractor.app").path, app.path)
        }
        try tool("/usr/bin/codesign", "--verify", "--deep", "--strict", app.path)
        // Read the property list directly. Bundle caches what it loaded from the same path.
        let info = NSDictionary(contentsOf: app.appendingPathComponent("Contents/Info.plist"))
        guard info?["CFBundleIdentifier"] as? String == Bundle.main.bundleIdentifier, info?["CFBundleVersion"] as? String == build else {
            throw DriveError("Could not verify this version.")
        }
        try Task.checkCancellation()
        _ = try manager.replaceItemAt(installed, withItemAt: app, options: .usingNewMetadataOnly)
    }

    // Opens the replaced app after this process has saved its jobs and quit.
    @MainActor static func relaunch(_ app: URL) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; /usr/bin/open \"$2\"", "sh",
                             String(ProcessInfo.processInfo.processIdentifier), app.path]
        try process.run()
        // The open sheet would block quitting.
        for window in NSApp.windows { window.preventsApplicationTerminationWhenModal = false }
        NSApp.terminate(nil)
    }
}

struct VersionBrowser: View {
    @ObservedObject var model: Workspace
    @ObservedObject var updates: Updates
    @Environment(\.dismiss) private var dismiss
    @State private var versions = [MacRelease]()
    @State private var selection: String?
    @State private var message = ""
    @State private var task: Task<Void, Never>?

    var body: some View {
        VStack(alignment: .leading) {
            Text(tr("Restore version")).font(.title2)
            if let current = versions.first(where: { $0.id == selection }) {
                Picker(tr("Version"), selection: $selection) {
                    ForEach(versions) { item in
                        Text((item.build ?? item.id) + (item.prerelease ? " · " + tr("Prerelease") : "") + " · " + (item.published_at.map { String($0.prefix(10)) } ?? "")).tag(Optional(item.id))
                    }
                }.disabled(task != nil)
                ScrollView { Text(current.body ?? "").frame(maxWidth: .infinity, alignment: .leading).textSelection(.enabled) }
                if updates.supportsInstallation {
                    Text(tr("Google Drive Extractor downloads this version and restarts. Automatic updates are turned off so it stays installed. Settings and features added later may be unavailable."))
                        .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    Button(tr("Restore version")) {
                        guard model.available, !model.extracting else { return }
                        message = ""
                        task = Task {
                            defer { task = nil }
                            do {
                                try await current.install(over: Bundle.main.bundleURL)
                                updates.setAutomatic(false)
                                try MacRelease.relaunch(Bundle.main.bundleURL)
                            } catch { message = trm(error.localizedDescription) }
                        }
                    }.disabled(task != nil || model.extracting).primaryAction()
                } else { Link(tr("Open release on GitHub"), destination: current.link) }
            }
            Text(message).foregroundStyle(.secondary)
            Spacer()
            HStack {
                if task != nil { ProgressView().controlSize(.small) }
                Spacer()
                Button(tr("Close")) { task?.cancel(); dismiss() }.keyboardShortcut(.cancelAction)
            }
        }
        .padding(22).frame(width: 520, height: 420)
        .task {
            do {
                versions = try await MacRelease.list().filter { MacRelease.older($0.build!, MacRelease.current) }
                selection = versions.first?.id
                if selection == nil { message = tr("No earlier versions were found on GitHub.") }
            } catch { message = error.localizedDescription }
        }
    }
}
