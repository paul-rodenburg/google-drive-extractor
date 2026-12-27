import AppKit
import Sparkle
import SwiftUI

struct VersionNote: Identifiable {
    let version: String
    let markdown: String
    var id: String { version }

    static var current: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0"
    }

    static func history() -> [VersionNote] {
        let pattern = /(?m)^##[ \t]+([0-9]+\.[0-9]+(?:\.[0-9]+)?)[ \t]*\r?$/
        guard let url = Bundle.main.url(forResource: "versions", withExtension: "md"),
              let body = try? String(contentsOf: url, encoding: .utf8) else { return [] }
        let headings = body.matches(of: pattern)
        return headings.enumerated().compactMap { index, heading in
            let version = String(heading.1)
            guard version.compare(current, options: .numeric) != .orderedDescending else { return nil }
            let end = index + 1 < headings.count ? headings[index + 1].range.lowerBound : body.endIndex
            let markdown = body[heading.range.upperBound..<end].trimmingCharacters(in: .whitespacesAndNewlines)
            return VersionNote(version: version, markdown: markdown)
        }
    }
}

@MainActor
final class Updates: NSObject, ObservableObject, SPUUserDriver, SPUUpdaterDelegate {
    nonisolated static let project = URL(string: "https://github.com/paul-rodenburg/google-drive-extractor")!
    nonisolated static let api = "https://api.github.com/repos/paul-rodenburg/google-drive-extractor/releases"
    nonisolated static let releases = project.appendingPathComponent("releases")

    @Published private(set) var status = "Check GitHub Releases for a newer version."
    @Published private(set) var button = "Check for Updates"
    @Published private(set) var working = false
    @Published private(set) var fraction: Double?
    @Published private(set) var automatic = false
    @Published private(set) var note: VersionNote?
    @Published private(set) var supportsInstallation = false

    @Published var recovery = false
    weak var settingsWindow: NSWindow?
    private var updater: SPUUpdater?
    private var action: (() -> Void)? { didSet { found = action != nil } }
    @Published private(set) var found = false
    @Published private var cancelDownloadOrCheck: (() -> Void)?
    private var expected: UInt64 = 0
    private var received: UInt64 = 0
    private var pendingInstall = false
    private var startupCheck = false
    private var feed: String?

    var cancellable: Bool { cancelDownloadOrCheck != nil }
    func cancel() { cancelDownloadOrCheck?() }

    func start() {
        guard Bundle.main.object(forInfoDictionaryKey: "SUPublicEDKey") != nil else {
            status = "Development build. Check which macOS release is available on GitHub."
            return
        }
        let engine = SPUUpdater(hostBundle: .main, applicationBundle: .main, userDriver: self, delegate: self)
        updater = engine
        do {
            try engine.start()
            supportsInstallation = true
            automatic = engine.automaticallyChecksForUpdates
            if automatic, !engine.sessionInProgress {
                startupCheck = true
                begin("Checking GitHub Releases…")
                Task {
                    let available = await findFeed()
                    guard available, automatic, !engine.sessionInProgress else {
                        startupCheck = false
                        return ready("Check for Updates", available ? "Check GitHub Releases for a newer version." : "No stable macOS releases have been published on GitHub yet.")
                    }
                    engine.checkForUpdatesInBackground()
                }
            }
        } catch {
            status = error.localizedDescription
        }
    }

    func setAutomatic(_ enabled: Bool) {
        guard let updater else { return }
        updater.automaticallyChecksForUpdates = enabled
        updater.automaticallyDownloadsUpdates = enabled
        automatic = enabled
        if !enabled && startupCheck { cancelDownloadOrCheck?() }
        if !working && action == nil {
            status = enabled ? "Automatic updates are enabled." : "Automatic updates are off."
        }
    }

    func advance(_ workspace: Workspace) {
        guard !working, workspace.available, !workspace.extracting else { return }
        guard let updater else {
            checkDevelopmentBuild()
            return
        }
        guard supportsInstallation else { return }
        if let action {
            if pendingInstall && !workspace.profile.jobs.isEmpty {
                workspace.alert("Restart to Update?", "Open jobs will be saved before restarting.",
                                action: "Restart", parent: settingsWindow, onAction: action)
            } else {
                action()
            }
        } else if updater.canCheckForUpdates {
            begin("Checking GitHub Releases…")
            Task {
                guard await findFeed() else { return ready("Check for Updates", "No stable macOS releases have been published on GitHub yet.") }
                updater.checkForUpdates()
            }
        }
    }

    private func checkDevelopmentBuild() {
        begin("Checking GitHub Releases…")
        Task {
            do {
                if let latest = try await MacRelease.list().first, let build = latest.build {
                    if MacRelease.older(MacRelease.current, build) { note = VersionNote(version: build, markdown: latest.body ?? "") }
                    ready("Check for Updates", "Latest macOS release is \(build). Install the signed app to enable in-app updates.")
                } else {
                    ready("Check for Updates", "No stable macOS releases have been published on GitHub yet.")
                }
            } catch {
                ready("Check for Updates", "Could not check GitHub Releases. \(error.localizedDescription)")
            }
        }
    }

    // Each macOS release carries its own feed. Windows-only releases have none, so look for the newest that does.
    // The feed in Info.plist remains the fallback when the list cannot be read.
    private func findFeed() async -> Bool {
        guard let releases = try? await MacRelease.list() else { return true }
        feed = releases.first?.feed.absoluteString
        return feed != nil
    }

    func feedURLString(for updater: SPUUpdater) -> String? { feed }

    private func begin(_ message: String) {
        status = message
        working = true
        fraction = nil
        action = nil
    }

    private func ready(_ title: String, _ message: String, action: (() -> Void)? = nil) {
        status = message
        button = title
        working = false
        fraction = nil
        cancelDownloadOrCheck = nil
        self.action = action
    }

    private func saveNote(_ item: SUAppcastItem) {
        note = VersionNote(version: item.displayVersionString, markdown: item.itemDescription ?? "")
    }

    func show(_ request: SPUUpdatePermissionRequest,
                                     reply: @escaping (SUUpdatePermissionResponse) -> Void) {
        reply(SUUpdatePermissionResponse(automaticUpdateChecks: automatic,
                                         automaticUpdateDownloading: NSNumber(value: automatic),
                                         sendSystemProfile: false))
    }

    func showUserInitiatedUpdateCheck(cancellation: @escaping () -> Void) {
        startupCheck = false
        begin("Checking GitHub Releases…")
        cancelDownloadOrCheck = cancellation
    }

    func showUpdateFound(with item: SUAppcastItem, state: SPUUserUpdateState,
                         reply: @escaping (SPUUserUpdateChoice) -> Void) {
        saveNote(item)
        if item.isInformationOnlyUpdate {
            ready("Check for Updates", "Version \(item.displayVersionString) is available on GitHub Releases.")
            reply(.dismiss)
            return
        }
        pendingInstall = state.stage == .installing
        if pendingInstall {
            ready("Restart and Update", "Version \(item.displayVersionString) is ready to install.") { reply(.install) }
        } else if state.stage == .downloaded {
            ready("Prepare Update", "Version \(item.displayVersionString) has been downloaded.") { reply(.install) }
        } else {
            ready("Download Update", "Version \(item.displayVersionString) is available.") { reply(.install) }
        }
    }

    func showUpdateReleaseNotes(with downloadData: SPUDownloadData) {}
    func showUpdateReleaseNotesFailedToDownloadWithError(_ error: Error) {}

    func showUpdateNotFoundWithError(_ error: Error, acknowledgement: @escaping () -> Void) {
        note = nil
        ready("Check for Updates", error.localizedDescription)
        acknowledgement()
    }

    func showUpdaterError(_ error: Error, acknowledgement: @escaping () -> Void) {
        pendingInstall = false
        ready("Check for Updates", error.localizedDescription)
        acknowledgement()
    }

    func showDownloadInitiated(cancellation: @escaping () -> Void) {
        received = 0
        expected = 0
        begin("Downloading update…")
        cancelDownloadOrCheck = cancellation
    }

    func showDownloadDidReceiveExpectedContentLength(_ expectedContentLength: UInt64) {
        expected = expectedContentLength
    }

    func showDownloadDidReceiveData(ofLength length: UInt64) {
        received += min(length, UInt64.max - received)
        if expected > 0 { fraction = min(1, Double(received) / Double(expected)) }
    }

    func showDownloadDidStartExtractingUpdate() {
        cancelDownloadOrCheck = nil
        begin("Verifying and preparing update…")
    }

    func showExtractionReceivedProgress(_ progress: Double) { fraction = progress }

    func showReady(toInstallAndRelaunch reply: @escaping (SPUUserUpdateChoice) -> Void) {
        pendingInstall = true
        ready("Restart and Update", "Version \(note?.version ?? "") is ready to install.") { reply(.install) }
    }

    func showInstallingUpdate(withApplicationTerminated applicationTerminated: Bool,
                              retryTerminatingApplication: @escaping () -> Void) {
        begin("Installing update…")
    }

    func showUpdateInstalledAndRelaunched(_ relaunched: Bool, acknowledgement: @escaping () -> Void) {
        pendingInstall = false
        ready("Check for Updates", "The update was installed.")
        acknowledgement()
    }

    func dismissUpdateInstallation() {
        if working { ready("Check for Updates", status) }
    }

    func updater(_ updater: SPUUpdater, didFindValidUpdate item: SUAppcastItem) { saveNote(item) }

    func updater(_ updater: SPUUpdater, willInstallUpdateOnQuit item: SUAppcastItem,
                 immediateInstallationBlock install: @escaping () -> Void) -> Bool {
        saveNote(item)
        startupCheck = false
        pendingInstall = true
        ready("Restart and Update", "Version \(item.displayVersionString) will install when you quit.") { [weak self] in
            self?.begin("Installing update…")
            install()
        }
        return true
    }

    func updater(_ updater: SPUUpdater, didFinishUpdateCycleFor updateCheck: SPUUpdateCheck, error: Error?) {
        startupCheck = false
        if let error {
            pendingInstall = false
            ready("Check for Updates", error.localizedDescription)
        } else if !pendingInstall && action == nil {
            ready("Check for Updates", "Check GitHub Releases for a newer version.")
        }
    }
}
