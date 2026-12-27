import AppKit
import SwiftUI
import UserNotifications
import IOKit.ps

extension Workspace {
    func persistSoon() {
        saveTask?.cancel()
        saveTask = Task {
            try? await Task.sleep(for: .milliseconds(300))
            if !Task.isCancelled { persist() }
        }
    }

    func persist() {
        do {
            try profile.save()
            if UserDefaults.standard.bool(forKey: "portable") { try Profile.backup(to: Profile.preferences) }
        }
        catch { status = error.localizedDescription }
    }

    func start() {
        if let data = try? Data(contentsOf: Profile.location) {
            do {
                profile = try JSONDecoder().decode(Profile.self, from: data)
                if !restore { profile.jobs.removeAll { $0.checkpoint == nil } }
                if let id = profile.active, profile.jobs.contains(where: { $0.id == id }) { openJob(id) }
                else if !profile.jobs.isEmpty { page = .queue }
                if page != .saved && profile.jobs.contains(where: isSaved) {
                    show(Notice(id: "saved", icon: "bookmark.fill", color: .indigo, text: tr("There are saved extractions you can resume."),
                                action: "Open saved jobs") { self.page = .saved })
                }
            } catch {
                let recovery = Profile.directory.appendingPathComponent("unreadable-\(UUID().uuidString).json")
                try? data.write(to: recovery, options: .withoutOverwriting)
                alert("Could not restore workspace", error.localizedDescription)
            }
        }
        initialized = true
        drainImports()
        automation = Timer.scheduledTimer(withTimeInterval: 8, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.tick() }
        }
    }

    func openJob(_ id: UUID) {
        guard available, let item = profile.jobs.first(where: { $0.id == id }) else { return }
        if isSaved(item) { page = .saved; return }
        func show(_ plan: MergePlan) {
            plans[id] = plan
            page = .job(id)
            profile.active = id
            previewRevision += 1
        }
        if let cached = plans[id] { show(cached) }
        else {
            run("Building Preview", initial: item.name, failure: "Could Not Build Preview") { token, _ in
                try item.reopen(token)
            } success: { show($0) }
        }
    }

    func importURLs(_ urls: [URL]) {
        guard !closing, !urls.isEmpty else { return }
        pendingImports.append(contentsOf: urls)
        drainImports()
    }

    func drainImports() {
        guard initialized, available, !pendingImports.isEmpty else { return }
        let paths = pendingImports
        pendingImports.removeAll()
        let recursive = includeSubfolders
        let separate = group
        let exclusions = exclude
        let rule = pendingRule
        pendingRule = nil
        let previous = activeID
        let existing = plan.archives
        // A job that is being extracted keeps its ZIPs. Later parts become a new job.
        let known = profile.jobs.filter { !locked.contains($0.id) }
        run("Building Preview", initial: "Checking ZIP files…", failure: "Could Not Build Preview") { token, report in
            let (scan, errors) = try Extraction.scan(paths, existing: [], recursive: recursive, cancellation: token) {
                report($0, nil, "")
            }
            let groups = Dictionary(grouping: scan.archives) { separate ? Downloads.group($0.name) ?? "" : "" }
            var batches = [(UUID?, MergePlan, [String: String])]()
            for key in groups.keys.sorted() {
                let added = groups[key]!
                let match = known.first { job in
                    guard job.checkpoint == nil, rule == nil else { return false }
                    if !separate { return previous == job.id }
                    if key.isEmpty { return job.id == previous && existing.allSatisfy { Downloads.group($0.name) == nil } }
                    return job.urls.contains { Downloads.group($0.lastPathComponent) == key }
                }
                let originals = try (match?.urls ?? []).map { try ZIPArchive.read($0, check: token.check) }
                let all = (originals + added.filter { !(match?.urls ?? []).contains($0.url) }).sorted { $0.name < $1.name }
                // Remap archive indices when a newly added part sorts before an edited part.
                var edits = [String: String]()
                if let match, !match.paths.isEmpty {
                    guard originals.map(Stamp.init) == match.sources else { throw DriveError("A source ZIP has changed. Import it again.") }
                    for (i, archive) in originals.enumerated() {
                        guard let j = all.firstIndex(where: { $0.url == archive.url }) else { continue }
                        for member in archive.members { edits["\(j):\(member.index)"] = match.paths["\(i):\(member.index)"] }
                    }
                }
                var merged = try MergePlan.build(all, paths: edits, check: token.check)
                if !exclusions.isEmpty {
                    edits = merged.mapping { node in
                        node.path.components(separatedBy: "/").contains { matchesPattern($0, exclusions) } ? nil : node.path
                    }
                    merged = try MergePlan.build(all, paths: edits, check: token.check)
                }
                batches.append((match?.id, merged, edits))
            }
            return (batches, errors, Downloads.nearby(scan.archives).filter { !Downloads.partial($0) })
        } success: { [self] result in
            var ids = [UUID]()
            for (id, merged, paths) in result.0 {
                guard let first = merged.archives.first else { continue }
                let title = Downloads.title(first.name)
                var options = OutputOptions()
                options.parent = rule?.destination ?? (defaultFolder.isEmpty ? nil : URL(fileURLWithPath: defaultFolder))
                options.name = safeName(title)
                options.dates = preserveDates
                options.photoDates = photoDates
                options.readBack = readBack
                options.workers = performance == "Quiet" ? 1 : performance == "Maximum" ? 8 : workers
                options.quiet = performance == "Quiet"
                var item = Job(name: title, sources: merged.archives.map(Stamp.init), options: options)
                if let i = profile.jobs.firstIndex(where: { $0.id == id }) {
                    if profile.jobs[i].sources == item.sources && profile.jobs[i].paths == paths {
                        ids.append(profile.jobs[i].id)
                        plans[profile.jobs[i].id] = merged
                        continue
                    }
                    item = profile.jobs[i]
                    item.sources = merged.archives.map(Stamp.init)
                    item.completed = nil
                    item.checked.formIntersection(merged.leaves.map(\.path))
                    item.filter = ReviewFilter()
                    item.options.choices = [:]
                    undoPaths[item.id] = nil
                    profile.jobs[i] = item
                } else { profile.jobs.append(item) }
                item.paths = paths
                job = item
                plans[item.id] = merged
                ids.append(item.id)
                profile.recent.removeAll { $0 == item.urls }
                profile.recent.insert(item.urls, at: 0)
                profile.recent = Array(profile.recent.prefix(12))
            }
            if let id = ids.first { openJob(id) }
            let missing = result.2.filter { url in !profile.jobs.contains { $0.urls.contains(url) } }
            if !result.1.isEmpty { alert("Some Items Could Not Be Added", result.1.joined(separator: "\n\n")) }
            else if rule?.destination != nil { extractJobs(ids) }
            else if rule == nil && !missing.isEmpty { offer(missing) }
        }
    }

    func offer(_ urls: [URL]) {
        guard !urls.isEmpty else { alert("Missing parts", "No ZIP files found in this selection."); return }
        alert("Add matching parts?", urls.map(\.lastPathComponent).joined(separator: "\n"), action: "Add ZIPs") { self.importURLs(urls) }
    }

    func remove(_ archive: ZIPArchive, confirmed: Bool = false) {
        guard editable else { return }
        let archives = plan.archives.filter { $0.url != archive.url }
        let id = job.id
        if archives.isEmpty { removeJob(id); return }
        if !confirmed && (!job.paths.isEmpty || !job.checked.isEmpty) {
            alert("Rebuild this job?", trf("Changing ZIPs resets the edits and selection in {0}. Other jobs stay unchanged.", job.name), action: "Continue") {
                self.remove(archive, confirmed: true)
            }
            return
        }
        run("Updating Preview", initial: archive.name, failure: "Could Not Build Preview") { token, _ in
            try MergePlan.build(archives, check: token.check)
        } success: { [self] next in
            var item = job
            item.paths = [:]
            item.checked = []
            item.sources = archives.map(Stamp.init)
            item.filter = ReviewFilter()
            item.options.choices = [:]
            item.completed = nil
            job = item
            undoPaths[id] = nil
            plans[id] = next
            previewRevision += 1
        }
    }

    func removeJob(_ id: UUID) {
        guard available, !locked.contains(id), let i = profile.jobs.firstIndex(where: { $0.id == id && $0.checkpoint == nil }) else { return }
        let item = profile.jobs.remove(at: i)
        let plan = plans.removeValue(forKey: id)
        let edits = undoPaths.removeValue(forKey: id)
        let opened = id == activeID
        if opened { page = profile.jobs.isEmpty ? .start : .queue; profile.active = nil }
        show(Notice(id: "removed", icon: "trash", color: .secondary, text: trf("{0} removed. Files are unchanged.", item.name), action: "Undo") { [self] in
            profile.jobs.insert(item, at: min(i, profile.jobs.count))
            plans[id] = plan
            undoPaths[id] = edits
            if opened { openJob(id) }
        }, seconds: 10)
    }

    func renameJob(_ item: Job) {
        guard !locked.contains(item.id), let name = prompt("Rename job", item.name), var job = profile.jobs.first(where: { $0.id == item.id }) else { return }
        // The output folder follows the job until someone chooses another name.
        if job.completed == nil && job.checkpoint == nil && job.options.name == safeName(job.name) { job.options.name = safeName(name) }
        job.name = name
        self.job = job
    }

    func moveJob(_ id: UUID, by step: Int) {
        guard let i = profile.jobs.firstIndex(where: { $0.id == id }), profile.jobs.indices.contains(i + step) else { return }
        profile.jobs.swapAt(i, i + step)
    }

    func duplicate(_ item: Job) {
        var copy = item
        copy.id = UUID()
        copy.name = trf("{0} (copy)", item.name)
        copy.completed = nil
        copy.finished = nil
        copy.error = nil
        copy.schedule = nil
        copy.target = nil
        copy.checkpoint = nil
        profile.jobs.append(copy)
        plans[copy.id] = plans[item.id]
    }

    func example() {
        run("Try an example", initial: "", failure: "Could Not Build Preview") { token, _ in
            let folder = Profile.directory.appendingPathComponent("Examples")
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            return try (1...2).map { part in
                let url = folder.appendingPathComponent("Trip-20250908T120000Z-00\(part).zip")
                if !Extraction.itemExists(url) {
                    let temp = folder.appendingPathComponent(UUID().uuidString)
                    let trip = temp.appendingPathComponent("Trip")
                    try FileManager.default.createDirectory(at: trip, withIntermediateDirectories: true)
                    defer { try? FileManager.default.removeItem(at: temp) }
                    try Data("Day \(part) in Amsterdam".utf8).write(to: trip.appendingPathComponent("Journal.txt"))
                    try Data("Museum,Canal,Station".utf8).write(to: trip.appendingPathComponent("Stops.csv"))
                    try Extraction.zip(temp, to: url, token: token)
                }
                return url
            }
        } success: { self.importURLs($0) }
    }

    func tick() {
        guard available, sheet == nil else { return }
        if cleanupHours > 0 {
            let limit = Date().addingTimeInterval(Double(-cleanupHours) * 3600)
            let old = Set(profile.jobs.filter { $0.completed != nil && ($0.finished ?? Date()) < limit && $0.id != activeID }.map(\.id))
            if !old.isEmpty {
                profile.jobs.removeAll { old.contains($0.id) }
                for id in old { plans[id] = nil; undoPaths[id] = nil }
            }
        }
        checkDownloads()
        guard !extracting else { return }
        let due = profile.jobs.filter { $0.schedule.map { $0 <= Date() } == true && $0.checkpoint == nil }
        if !due.isEmpty {
            if due.contains(where: { $0.options.rule != .new }) {
                for var item in due { item.schedule = nil; job = item }
                alert("Schedule", "Review the queue for existing folders or archive safety warnings.")
            } else {
                page = .queue
                extractJobs(due.sorted { $0.priority > $1.priority }.map(\.id), queued: true)
            }
            return
        }
        for i in profile.rules.indices {
            let rule = profile.rules[i]
            guard let files = try? FileManager.default.contentsOfDirectory(at: rule.folder, includingPropertiesForKeys: nil) else { continue }
            let fresh = files.filter { $0.pathExtension.lowercased() == "zip" && matchesPattern($0.lastPathComponent, rule.pattern) && !rule.known.contains($0.path) }
            if !fresh.isEmpty {
                profile.rules[i].known.formUnion(fresh.map(\.path))
                pendingRule = rule
                importURLs(fresh)
                return
            }
        }
    }

    private func checkDownloads() {
        guard watchDownloads,
              let files = try? FileManager.default.contentsOfDirectory(at: .downloadsDirectory, includingPropertiesForKeys: nil) else { return }
        let found = files.filter { Downloads.group($0.lastPathComponent) != nil }
        let fresh = found.filter { url in
            !(downloadBaseline?.contains(url.path) ?? true) && !profile.jobs.contains { $0.urls.contains(url) }
        }
        downloadBaseline = Set(found.map(\.path))
        guard !fresh.isEmpty else { return }
        show(Notice(id: "downloads", icon: "arrow.down.doc.fill", text: trf("New Drive ZIPs in Downloads: {0}", fresh.map(\.lastPathComponent).joined(separator: ", ")),
                    action: "Add to preview") { self.importURLs(fresh) })
    }
}
