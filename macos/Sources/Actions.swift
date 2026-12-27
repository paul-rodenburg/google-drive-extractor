import SwiftUI
import AppKit

enum Tool: String, CaseIterable, Identifiable {
    case newJob = "New extraction", add = "Add ZIPs", folder = "Add folder", drive = "Google Drive…"
    case queuePage = "Queue", saved = "Saved jobs", history = "History"
    case extract = "Extract", queue = "Extract queue", retry = "Retry failed jobs"
    case pause = "Pause / Resume", saveLater = "Save for later", cancel = "Cancel extraction"
    case find = "Name or extension", filter = "Filter", reset = "Reset filters", sort = "Sort and select by type…"
    case select = "Select matching items", clear = "Clear selection"
    case rename = "Rename", move = "Move…", exclude = "Exclude checked items", undo = "Undo last edit", restore = "Restore excluded items"
    case strip = "Remove shared outer folders", flatten = "Flatten folders", repair = "Repair Windows filenames", albums = "Use Takeout album titles"
    case verify = "Verify", parts = "Check download set", nearby = "Find missing parts in Downloads"
    case duplicates = "Duplicates", thumbnails = "Thumbnails", compare = "Compare copies…", expand = "Expand or collapse"
    case sizes = "Folder sizes", paths = "Original and output paths", disk = "Check paths and disk space"
    case compareFolder = "Compare with a folder…", zip = "Create a single ZIP…"
    case options = "Job options and presets…", summary = "Extraction summary…"
    case renameJob = "Rename job", duplicateJob = "Duplicate job", removeJob = "Remove job"
    case watch = "Watch folders…", exportJobs = "Export jobs…", importJobs = "Import jobs…"
    case fullscreen = "Full-screen preview", settings = "Settings", diagnostics = "Diagnostics and storage"
    case updates = "Check for updates", notes = "View release notes", tour = "Take a tour"
    case shortcuts = "Commands", keyboard = "Keyboard shortcuts"

    var id: Self { self }
    @MainActor var key: String { Shortcuts.key(self) }
    var standardKey: String {
        switch self {
        case .newJob: "⌘N"
        case .add: "⌘O"
        case .folder: "⇧⌘O"
        case .queuePage: "⌘1"
        case .saved: "⌘2"
        case .history: "⌘3"
        case .extract: "⌘E"
        case .queue: "⇧⌘E"
        case .find: "⌘F"
        case .select: "⌘A"
        case .clear: "⇧⌘A"
        case .undo: "⌘Z"
        case .rename: "F2"
        case .exclude: "⌫"
        case .settings: "⌘,"
        case .shortcuts: "⇧⌘P"
        case .fullscreen: "⌃⌘F"
        case .keyboard: "⌘/"
        default: ""
        }
    }

    // The order of the menus. Every command is in one of them.
    static let groups: [(title: String, tools: [Tool])] = [
        ("Google Drive Extractor", [.settings, .updates]),
        ("File menu", [.newJob, .add, .folder, .drive, .options, .renameJob, .duplicateJob, .removeJob, .importJobs, .exportJobs, .watch]),
        ("Edit", [.undo, .select, .clear, .find, .shortcuts]),
        ("View", [.queuePage, .saved, .history, .expand, .fullscreen]),
        ("Review", [.rename, .move, .exclude, .restore, .filter, .sort, .reset, .verify, .parts, .duplicates, .compare, .thumbnails, .sizes, .summary] + folders + checks),
        ("Extraction", [.extract, .queue, .pause, .saveLater, .cancel, .retry]),
        ("Help", [.keyboard, .tour, .notes, .diagnostics])
    ]
    static let folders: [Tool] = [.strip, .flatten, .repair, .albums]
    static let checks: [Tool] = [.paths, .disk, .nearby, .compareFolder, .zip]
}

extension Workspace {
    func select(_ node: PreviewNode) {
        let paths = Set(node.leaves.map(\.path))
        if paths.isSubset(of: job.checked) { job.checked.subtract(paths) }
        else { job.checked.formUnion(paths) }
    }

    func edit(_ changes: [String: String], remember: Bool = true) {
        let original = job
        let archives = plan.archives
        run("Updating Preview", initial: original.name, failure: "Could Not Build Preview") { token, _ in
            try MergePlan.build(archives, paths: changes, check: token.check)
        } success: { [self] next in
            if remember { undoPaths[original.id, default: []].append(original.paths) }
            var updated = original
            updated.paths = changes
            updated.checked = []
            updated.options.choices = [:]
            updated.expanded = nil
            job = updated
            plans[original.id] = next
            previewRevision += 1
        }
    }

    func move(_ item: PreviewNode) {
        guard let path = prompt("Relative path, including the new name", item.path) else { return }
        move(item, to: path)
    }

    func move(_ item: PreviewNode, to path: String) {
        guard editable, path != item.path else { return }
        guard (try? validParts(path)) != nil, !path.lowercased().hasPrefix(item.path.lowercased() + "/") else {
            alert("Rename or move", "Choose a valid relative path outside this folder."); return
        }
        let included = Set(item.leaves.map(\.path))
        edit(plan.mapping { included.contains($0.path) ? path + $0.path.dropFirst(item.path.count) : $0.path })
    }

    func prompt(_ title: String, _ value: String) -> String? {
        let dialog = NSAlert()
        dialog.messageText = tr(title)
        let field = NSTextField(string: value)
        field.frame.size = NSSize(width: 380, height: 24)
        dialog.accessoryView = field
        dialog.addButton(withTitle: tr("Apply"))
        dialog.addButton(withTitle: tr("Cancel"))
        dialog.window.initialFirstResponder = field
        return dialog.runModal() == .alertFirstButtonReturn && !field.stringValue.isEmpty ? field.stringValue : nil
    }

    func chooseDirectory() -> URL? {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.canChooseFiles = false
        return panel.runModal() == .OK ? panel.url : nil
    }

    func saveURL(_ name: String) -> URL? {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = name
        return panel.runModal() == .OK ? panel.url : nil
    }

    func view(_ items: [PreviewNode]) {
        previewItems = items
        sheet = .viewer
    }

    // Menus, the command list and buttons share these rules.
    func enabled(_ tool: Tool) -> Bool {
        switch tool {
        case .pause, .saveLater, .cancel: return extracting && !stopping
        case .settings, .shortcuts, .keyboard, .fullscreen, .updates, .notes: return true
        case .newJob, .add, .folder, .drive, .queuePage, .saved, .history, .watch, .exportJobs, .importJobs, .diagnostics, .tour: return available
        case .queue: return available && !extracting && !pending.isEmpty
        case .retry: return available && !extracting && results?.failures.isEmpty == false
        default: break
        }
        guard available, activeID != nil else { return false }
        switch tool {
        case .find, .filter, .sort, .reset, .select, .clear, .expand, .thumbnails, .sizes, .paths, .disk, .summary, .duplicateJob, .verify, .parts, .zip, .compareFolder:
            if tool == .reset { return job.filter.active }
            if tool == .clear { return !job.checked.isEmpty && editable }
            if tool == .summary { return destination != nil }
            return tool == .select ? editable : true
        case .extract: return editable && !extracting && destination != nil && !plan.root.children.isEmpty
        case .undo: return editable && undoPaths[job.id]?.isEmpty == false
        case .restore: return editable && job.paths.values.contains("")
        case .rename, .move: return editable && previewItems.count == 1
        case .exclude: return editable && !(job.checked.isEmpty && previewItems.isEmpty)
        case .compare: return editable && comparable.count == 2
        default: return editable
        }
    }

    // Two checked files, or two selected rows when nothing is checked.
    var comparable: [PreviewNode] {
        let checked = job.checked
        guard checked.count <= 2 else { return [] }
        return checked.isEmpty ? previewItems.filter { !$0.folder } : plan.files.joined().filter { checked.contains($0.path) }
    }

    func perform(_ tool: Tool) {
        guard enabled(tool) else { return }
        switch tool {
        case .newJob: page = .start; profile.active = nil
        case .add: chooseZIPs()
        case .folder: chooseFolder()
        case .drive: sheet = .drive
        case .queuePage: page = .queue; profile.active = nil
        case .saved: page = .saved; profile.active = nil
        case .history: page = .history; profile.active = nil
        case .queue: startQueue()
        case .retry: retry()
        case .pause: pause()
        case .saveLater: saveForLater()
        case .cancel: cancelTransfer()
        case .updates, .notes, .keyboard: appCommand?(tool)
        case .watch: sheet = .watch
        case .settings: settings?()
        case .diagnostics: sheet = .diagnostics
        case .shortcuts: sheet = .commands
        case .tour: sheet = .tour
        case .fullscreen: window?.toggleFullScreen(nil)
        case .exportJobs:
            if let url = saveURL("Jobs.json") {
                do { try JSONEncoder().encode(profile.jobs).write(to: url, options: .atomic) }
                catch { alert(tool.rawValue, error.localizedDescription) }
            }
        case .importJobs:
            let panel = NSOpenPanel()
            panel.allowedContentTypes = [.json]
            guard panel.runModal() == .OK, let url = panel.url else { return }
            do {
                let jobs = try JSONDecoder().decode([Job].self, from: Data(contentsOf: url))
                let ask = NSAlert()
                ask.messageText = trf("Import {0} previews from a trusted file? Choose a folder with the matching original ZIPs. All jobs will use new output folders.", String(jobs.count))
                ask.addButton(withTitle: tr("Choose folder…"))
                ask.addButton(withTitle: tr("Cancel"))
                guard ask.runModal() == .alertFirstButtonReturn, let folder = chooseDirectory() else { return }
                var imported = [Job]()
                for var item in jobs where !item.sources.isEmpty && item.urls.allSatisfy(\.isFileURL) {
                    for i in item.sources.indices {
                        let stamp = item.sources[i]
                        let name = stamp.url.lastPathComponent
                        guard try validParts(name).count == 1, stamp.url.pathExtension.lowercased() == "zip" else { throw DriveError("Invalid ZIP name.") }
                        let archive = try ZIPArchive.read(folder.appendingPathComponent(name), check: {})
                        guard archive.size == stamp.size else { throw DriveError("A source ZIP has changed. Import it again.") }
                        item.sources[i] = Stamp(archive)
                    }
                    item.options.parent = nil
                    item.options.rule = .new
                    item.options.choices = [:]
                    item.id = UUID()
                    item.completed = nil
                    item.finished = nil
                    item.checkpoint = nil
                    item.schedule = nil
                    item.target = nil
                    item.error = nil
                    imported.append(item)
                }
                profile.jobs += imported
                page = .queue
            } catch { alert(tool.rawValue, error.localizedDescription) }
        default: review(tool)
        }
    }

    func show(_ title: String, _ rows: [String], note: String = "") {
        lines = (tr(title), rows, note)
        sheet = .lines
    }

    private func review(_ tool: Tool) {
        let plan = self.plan
        let job = self.job
        let checked = job.checked
        let title = tool.rawValue
        do {
            switch tool {
            case .filter: sheet = .filters
            case .sort: sheet = .sort
            case .reset: self.job.filter = ReviewFilter()
            case .expand: expandRequest += 1
            case .renameJob: renameJob(job)
            case .duplicateJob: duplicate(job)
            case .removeJob: removeJob(job.id)
            case .options: sheet = .options
            case .find: searchFocus.toggle()
            case .select: self.job.checked.formUnion(plan.leaves.filter(job.filter.matches).map(\.path))
            case .clear: self.job.checked = []
            case .rename: renaming = previewItems.first
            case .move: if let item = previewItems.first { move(item) }
            case .exclude:
                let paths = checked.isEmpty ? Set(previewItems.flatMap(\.leaves).map(\.path)) : checked
                if !paths.isEmpty { edit(plan.mapping { paths.contains($0.path) ? nil : $0.path }) }
            case .undo: if let last = undoPaths[job.id]?.popLast() { edit(last, remember: false) }
            case .restore:
                if job.paths.values.contains("") { sheet = .exclusions }
                else { alert(title, "No files are excluded.") }
            case .repair:
                edit(plan.mapping { $0.path.components(separatedBy: "/").map { safeName($0, portable: true) }.joined(separator: "/") })
            case .flatten: edit(plan.mapping { $0.folder ? nil : $0.name })
            case .strip:
                var node = plan.root
                while node.children.count == 1, let first = node.children.first, first.folder, !first.children.isEmpty { node = first }
                guard node !== plan.root else { throw DriveError("There is no shared outer folder to remove.") }
                edit(plan.mapping { String($0.path.dropFirst(node.path.count + 1)) })
            case .albums:
                run(title, initial: "", failure: title) { token, _ in try plan.albums(token) } success: { self.edit($0) }
            case .verify, .parts:
                run(title, initial: "", failure: title) { token, report in
                    if tool == .parts { return try Downloads.inspect(plan, token) }
                    for archive in plan.archives {
                        report(archive.name, nil, "")
                        try archive.verify(token)
                    }
                    return "Verified \(plan.archives.count) ZIPs."
                } success: { self.alert(title, $0) }
            case .nearby: offer(Downloads.nearby(plan.archives, downloads: true).filter { !Downloads.partial($0) })
            case .duplicates:
                run(title, initial: "", failure: title) { token, _ in try plan.duplicates(token) } success: { groups in
                    if groups.isEmpty { self.alert(title, "No identical files found.") }
                    else { self.duplicateGroups = groups; self.sheet = .duplicates }
                }
            case .thumbnails: sheet = .thumbnails
            case .compare: view(comparable)
            case .sizes: sheet = .sizes
            case .paths:
                show(title, plan.leaves.map { "\($0.member?.path ?? $0.path) → \($0.path)" })
            case .summary:
                summary = (job.id, false)
                sheet = .summary
            case .disk:
                let selected = try plan.selecting(checked)
                guard let target = destination else { throw DriveError("Choose a destination.") }
                let parent = job.options.rule == .new ? target.deletingLastPathComponent() : target
                let space = freeSpace(at: parent).map(fileSize) ?? "—"
                var issues = [String]()
                for node in selected.leaves {
                    let repaired = node.path.components(separatedBy: "/").map { safeName($0, portable: true) }.joined(separator: "/")
                    if repaired != node.path { issues.append("\(tr("Windows paths")) · \(node.path) → \(repaired)") }
                    if target.appendingPathComponent(node.path).path.utf8.count >= 260 { issues.append("\(tr("Long paths")) · \(node.path)") }
                }
                show("Paths and storage", issues, note: target.path + "\n" +
                     "\(amount(selected.fileCount, "file")) · \(fileSize(selected.root.bytes)) \(tr("required")) · \(space) \(tr("free"))")
            case .compareFolder:
                guard let folder = chooseDirectory() else { return }
                run(title, initial: folder.path, failure: title) { token, _ in
                    var lines = [String]()
                    for file in try plan.selecting(checked).files.joined() {
                        let url = folder.appendingPathComponent(file.path)
                        var result = "New   {0}"
                        if Extraction.itemExists(url) {
                            var directory: ObjCBool = false
                            _ = FileManager.default.fileExists(atPath: url.path, isDirectory: &directory)
                            if directory.boolValue { result = "Folder conflict   {0}" }
                            else if try Extraction.matches(url, file.member!, token) { result = "Same size and CRC   {0}" }
                            else {
                                let date = try url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate ?? .distantFuture
                                result = (file.member?.date ?? .distantPast) > date ? "Different · incoming newer   {0}" : "Different   {0}"
                            }
                        }
                        lines.append(trf(result, file.path))
                    }
                    return lines
                } success: { self.show("Output comparison", $0, note: folder.path) }
            case .zip:
                guard let target = saveURL(safeName(job.name) + ".zip") else { return }
                run(title, initial: "", failure: title) { token, report in
                    let temp = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
                    let selected = try plan.selecting(checked)
                    try Extraction.extract(selected, to: temp, preserveDates: job.options.dates, cancellation: token) { path, _, _ in report(path, nil, "") }
                    defer { try? FileManager.default.removeItem(at: temp) }
                    try Extraction.zip(temp, to: target, token: token)
                } success: { _ in NSWorkspace.shared.activateFileViewerSelecting([target]) }
            case .extract: extract()
            default: break
            }
        } catch { alert(title, error.localizedDescription) }
    }
}
