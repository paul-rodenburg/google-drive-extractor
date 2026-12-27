import SwiftUI

extension Profile {
    static let keys = Set("""
    includeSubfolders previewMode outputFolder preserveDates openWhenDone theme group exclude restore workers parallel
    performance readBack keepAwake continueQueue waitDrives battery photoDates cleanupHours advanced language compact hideSources shortcuts
    """.split(whereSeparator: \.isWhitespace).map(String.init))

    static let cleanupChoices: [(hours: Int, title: String)] = [(0, "Never"), (1, "After 1 hour"), (24, "After 1 day"), (168, "After 7 days")]
    static let sections: [(title: String, keys: Set<String>)] = [
        ("All preferences", keys),
        ("Import and preview", ["includeSubfolders", "previewMode", "group", "exclude"]),
        ("Extraction", ["outputFolder", "preserveDates", "photoDates", "openWhenDone", "readBack"]),
        ("Appearance", ["theme", "language", "compact", "hideSources", "advanced"]),
        ("Advanced settings", ["workers", "parallel", "performance", "keepAwake", "continueQueue", "waitDrives", "battery", "cleanupHours", "restore"]),
        ("Keyboard shortcuts", ["shortcuts"])
    ]

    static var preferences: URL { directory.appendingPathComponent("Settings.plist") }

    static func backup(to url: URL, presets: [String: OutputOptions]? = nil) throws {
        var settings = UserDefaults.standard.dictionaryRepresentation().filter { keys.contains($0.key) }
        if let presets { settings["presets"] = try JSONEncoder().encode(presets) }
        try PropertyListSerialization.data(fromPropertyList: settings, format: .xml, options: 0).write(to: url, options: .atomic)
    }

    static func loadPreferences() {
        if UserDefaults.standard.bool(forKey: "portable") { _ = try? restore(from: preferences) }
    }

    @discardableResult
    static func restore(from url: URL) throws -> [String: OutputOptions]? {
        guard var data = try PropertyListSerialization.propertyList(from: Data(contentsOf: url), format: nil) as? [String: Any],
              Set(data.keys).isSubset(of: keys.union(["presets"])) else { throw DriveError("Invalid settings backup.") }
        var presets: [String: OutputOptions]?
        if let encoded = data.removeValue(forKey: "presets") as? Data {
            presets = try JSONDecoder().decode([String: OutputOptions].self, from: encoded)
            guard presets?.values.allSatisfy({ (1...8).contains($0.workers) && $0.parent?.isFileURL != false }) == true else {
                throw DriveError("Invalid settings backup.")
            }
        }
        for (key, value) in data {
            if key == "shortcuts" {
                guard Shortcuts.valid(value) else { throw DriveError("Invalid settings backup.") }
                continue
            }
            guard value is String || value is NSNumber else { throw DriveError("Invalid settings backup.") }
            if ["workers", "parallel"].contains(key), !(1...(key == "workers" ? 8 : 4)).contains(value as? Int ?? 0) {
                throw DriveError("Invalid performance setting.")
            }
            if key == "cleanupHours", !Profile.cleanupChoices.contains(where: { $0.hours == value as? Int }) {
                throw DriveError("Invalid settings backup.")
            }
        }
        for key in keys { UserDefaults.standard.set(data[key], forKey: key) }
        return presets
    }
}

struct DiagnosticsView: View {
    @ObservedObject var model: Workspace
    @State private var message = ""
    @State private var abandoned = [URL]()
    @State private var cleanup = false
    private var stats: [String: String] {
        let records = model.profile.history
        let seconds = records.reduce(0) { $0 + $1.duration }
        let bytes = records.reduce(0.0) { $0 + Double($1.bytes) }
        return ["Version": VersionNote.current, "macOS": ProcessInfo.processInfo.operatingSystemVersionString,
                "Jobs": "\(model.profile.jobs.count)", "History": "\(records.count)",
                "Saved jobs": "\(model.profile.jobs.filter { $0.checkpoint != nil }.count)",
                "Extracted": fileSize(UInt64(bytes)), "Average speed": fileSize(UInt64(bytes / max(0.001, seconds))) + "/s",
                "Profile size": fileSize(UInt64((try? Profile.location.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0))]
    }

    var body: some View {
        let values = stats
        Form {
            Section(tr("Diagnostics and storage")) {
                ForEach(values.keys.sorted(), id: \.self) { key in LabeledContent(tr(key), value: values[key]!) }
                Button(tr("Open folder")) { NSWorkspace.shared.open(Profile.directory) }
                Button(tr("Export diagnostics…")) {
                    guard let url = model.saveURL("Diagnostics.zip") else { return }
                    do {
                        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
                        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false)
                        defer { try? FileManager.default.removeItem(at: folder) }
                        try JSONEncoder().encode(values).write(to: folder.appendingPathComponent("Statistics.json"))
                        try Extraction.zip(folder, to: url, token: OperationCancellation())
                        message = tr("Done")
                    } catch { message = error.localizedDescription }
                }
            }
            Section(tr("Temporary files")) {
                Button(tr("Find abandoned temporary folders")) {
                    let parents = model.profile.jobs.compactMap { $0.options.parent ?? $0.urls.first?.deletingLastPathComponent() }
                    let locations = parents + model.profile.history.map { $0.target.deletingLastPathComponent() }
                    let saved = Set(model.profile.jobs.compactMap(\.stage).map(\.standardizedFileURL.path))
                    abandoned = Set(locations).flatMap {
                        (try? FileManager.default.contentsOfDirectory(at: $0, includingPropertiesForKeys: nil)) ?? []
                    }.filter { url in
                        let name = url.lastPathComponent
                        guard name.hasPrefix(".drive-"), UUID(uuidString: String(name.dropFirst(7))) != nil,
                              !saved.contains(url.standardizedFileURL.path),
                              let info = try? url.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey, .contentModificationDateKey]),
                              info.isSymbolicLink == false, info.isDirectory == true,
                              let date = info.contentModificationDate else { return false }
                        return date.timeIntervalSinceNow < -86400
                    }
                    message = abandoned.isEmpty ? tr("Nothing found.") : ""
                    cleanup = !abandoned.isEmpty
                }
                if !message.isEmpty { Text(message).foregroundStyle(.secondary) }
            }
        }
        .formStyle(.grouped)
        .alert(tr("Move to Trash") + "?", isPresented: $cleanup) {
            Button(tr("Move to Trash"), role: .destructive) {
                do {
                    for url in Set(abandoned) { try FileManager.default.trashItem(at: url, resultingItemURL: nil) }
                    message = tr("Done")
                } catch { message = error.localizedDescription }
            }
            Button(tr("Cancel"), role: .cancel) {}
        } message: { Text(abandoned.map(\.path).joined(separator: "\n")) }
    }
}
