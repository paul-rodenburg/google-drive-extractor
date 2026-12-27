import AppKit
import UserNotifications
import IOKit.ps

private struct Outcome: Sendable {
    let id: UUID
    let report: TransferRecord?
    let error: String?
    let saved: Bool
}

extension Workspace {
    // Asks first when the output deserves a second look. Merges always show what happens to each file.
    func extract() {
        guard editable, !extracting, let id = activeID else { return }
        let item = job
        if item.options.rule != .new {
            guard item.options.parent != nil else { alert("Extract", "Choose an existing folder to merge into."); return }
            summary = (id, true)
            sheet = .summary
            return
        }
        let bytes = planned(item)
        var lines = attention(id)
        if item.options.nested { lines.append(tr("Embedded ZIPs will expand one level.")) }
        guard !lines.isEmpty || bytes > 1 << 30 else { extractJobs([id]); return }
        lines.insert("\(amount(item.checked.isEmpty ? plan.fileCount : item.checked.count, "file")) · \(fileSize(bytes))", at: 0)
        if let destination { lines.insert(destination.path, at: 1) }
        alert("Review extraction", lines.joined(separator: "\n\n"), action: "Extract") { self.extractJobs([id], confirmed: true) }
    }

    func startQueue() {
        guard available, !extracting else { return }
        page = .queue
        let items = pending
        guard !items.isEmpty else { alert("Queue", "There are no items to extract."); return }
        var lines = items.prefix(12).map { "\($0.name) · \(fileSize(planned($0)))" }
        if items.count > 12 { lines.append("+\(items.count - 12)") }
        lines.append("")
        lines += concerns(items)
        lines.append(tr(continueQueue ? "The queue continues after errors." : "The queue stops on an error."))
        alert("Extract queue?", lines.joined(separator: "\n"), action: "Extract queue") {
            self.extractJobs(items.map(\.id), confirmed: true, queued: true)
        }
    }

    func queue() { extractJobs(pending.map(\.id), queued: true) }

    func retry() {
        let ids = (results?.failures ?? []).map(\.id).filter { id in profile.jobs.contains { $0.id == id } }
        if !ids.isEmpty { extractJobs(ids) }
    }

    private func concerns(_ items: [Job]) -> [String] {
        items.flatMap { item -> [String] in
            var lines = plans[item.id]?.archives.flatMap(\.warnings) ?? []
            let replaces = item.options.rule.destructive || item.options.choices.values.contains(where: \.destructive)
            if replaces, let folder = item.options.parent {
                lines.append(trf("{0} will overwrite matching files in {1}. This may include files from earlier jobs.", item.name, folder.path))
            }
            return lines
        }
    }

    func extractJobs(_ ids: [UUID], confirmed: Bool = false, queued: Bool = false) {
        guard available, !extracting else { return }
        let items = ids.compactMap { id in profile.jobs.first { $0.id == id } }
        if items.isEmpty { alert("Queue", "There are no items to extract."); return }
        let concerns = concerns(items)
        if !confirmed && !concerns.isEmpty {
            alert("Review extraction", concerns.joined(separator: "\n\n"), action: "Extract") {
                self.extractJobs(ids, confirmed: true, queued: queued)
            }
            return
        }
        for i in profile.jobs.indices where ids.contains(profile.jobs[i].id) { profile.jobs[i].schedule = nil }
        let token = OperationCancellation()
        batchID = UUID().uuidString
        progress.start(items.map { ($0.id, planned($0)) })
        transfer = token
        locked = Set(ids)
        paused = false
        stopping = false
        results = nil
        notices.removeAll { ["results", "stopped"].contains($0.id) }
        if notify {
            notificationTask = Task {
                try? await Task.sleep(for: .seconds(5))
                if !Task.isCancelled && transfer === token { notifyProgress() }
            }
        }
        let width = items.contains { $0.options.rule != .new } ? 1 : max(1, min(4, parallel))
        let prevent = keepAwake ? ProcessInfo.processInfo.beginActivity(options: [.idleSystemSleepDisabled, .userInitiated], reason: "Extracting ZIPs") : nil
        Task { [self] in
            var outcomes = [Outcome]()
            var pending = items[...]
            var failed = false

            @MainActor func fail(_ item: Job, _ message: String) {
                var item = item
                item.schedule = nil
                item.error = message
                job = item
                outcomes.append(Outcome(id: item.id, report: nil, error: message, saved: item.checkpoint != nil))
                locked.remove(item.id)
                failed = true
            }

            while !pending.isEmpty && (!failed || continueQueue) && !token.stopping {
                let group = Array(pending.prefix(width))
                pending = pending.dropFirst(group.count)
                var batch = [Job]()
                var reserved = Set<String>()
                for original in group {
                    var item = original
                    do {
                        guard let first = item.sources.first else { throw DriveError("Empty job record.") }
                        let parent = item.options.parent ?? first.url.deletingLastPathComponent()
                        if item.options.rule != .new && item.options.parent == nil { throw DriveError("Choose an existing folder to merge into.") }
                        var target = item.target ?? parent
                        if item.target == nil && item.options.rule == .new {
                            guard try validParts(item.options.name).count == 1 else { throw DriveError("Choose a valid folder name.") }
                            target = Extraction.destination(in: parent, named: item.options.name)
                            var n = 2
                            while reserved.contains(target.path.lowercased()) || Extraction.itemExists(target) {
                                target = parent.appendingPathComponent("\(item.options.name) (\(n))")
                                n += 1
                            }
                        }
                        reserved.insert(target.path.lowercased())
                        item.target = target
                        item.checkpoint = item.checkpoint ?? UUID()
                        item.completed = nil
                        item.schedule = nil
                        item.error = nil
                        batch.append(item)
                    } catch { fail(original, error.localizedDescription) }
                }
                for item in batch { job = item }
                do { try profile.save() }
                catch {
                    let ids = Set(batch.map(\.id))
                    batch = []
                    for item in group where ids.contains(item.id) { fail(item, error.localizedDescription) }
                }
                if batch.isEmpty { continue }
                running = Set(batch.map(\.id))
                let wait = waitDrives
                let power = battery
                let current = await withTaskGroup(of: Outcome.self, returning: [Outcome].self) { group in
                    for item in batch {
                        group.addTask { [weak self] in
                            let target = item.target!
                            let id = item.id
                            let parent = item.options.rule == .new ? target.deletingLastPathComponent() : target
                            let volumes = (item.urls + [parent]).compactMap { url -> String? in
                                let parts = url.pathComponents
                                return parts.count > 2 && parts[1] == "Volumes" ? "/Volumes/" + parts[2] : nil
                            }
                            func missing() -> Bool { volumes.contains { !Extraction.itemExists(URL(fileURLWithPath: $0)) } }
                            var began = false
                            do {
                                while wait && missing() {
                                    try token.check()
                                    await self?.waiting("Waiting for disconnected drive…")
                                    try await Task.sleep(for: .seconds(2))
                                }
                                let plan = try item.reopen(token).selecting(item.checked)
                                if !confirmed && plan.archives.contains(where: { !$0.warnings.isEmpty }) {
                                    throw DriveError("Open the job to review archive safety warnings.")
                                }
                                let total = plan.root.bytes
                                let files = plan.fileCount
                                await self?.progress.expect(id, total)
                                began = true
                                let report = try Extraction.extract(plan, to: target, preserveDates: item.options.dates,
                                                                    options: item.options, checkpoint: item.checkpoint,
                                                                    cancellation: token) { path, bytes, completed in
                                    while power && total >= 1 << 30 && !token.ignoresBattery && onBattery() && !token.stopping {
                                        Task { @MainActor in self?.waiting("Paused on battery", power: true) }
                                        Thread.sleep(forTimeInterval: 2)
                                    }
                                    Task { @MainActor in
                                        guard let self, self.transfer === token, self.running.contains(id) else { return }
                                        self.progress.update(id, name: item.name, path: path, bytes: bytes, files: completed, of: files)
                                    }
                                }
                                return Outcome(id: id, report: report, error: nil, saved: false)
                            } catch {
                                // A job that never started keeps the files from an earlier run.
                                let staged = !began && item.stage.map(Extraction.itemExists) == true
                                return Outcome(id: id, report: nil, error: error is CancellationError ? nil : error.localizedDescription,
                                               saved: token.suspended || staged || (wait && missing()))
                            }
                        }
                    }
                    var finished = [Outcome]()
                    for await result in group {
                        finished.append(result)
                        self.settle(result)
                    }
                    return finished
                }
                if current.contains(where: { $0.error != nil }) { failed = true }
                outcomes += current
                running = []
                persist()
            }
            if let prevent { ProcessInfo.processInfo.endActivity(prevent) }
            notificationTask?.cancel()
            if notify { UNUserNotificationCenter.current().removeDeliveredNotifications(withIdentifiers: ["active-queue"]) }
            NSApp.dockTile.badgeLabel = nil
            running = []
            locked = []
            transfer = nil
            paused = false
            stopping = false
            if !closing { finish(items, outcomes, notStarted: pending.count, queued: queued) }
            operationEnded?()
            drainImports()
        }
    }

    // Each job is released as soon as it ends, also while the rest of the queue is still running.
    private func settle(_ result: Outcome) {
        running.remove(result.id)
        locked.remove(result.id)
        progress.finish(result.id)
        guard var item = profile.jobs.first(where: { $0.id == result.id }) else { return }
        item.error = result.error
        item.completed = result.report?.target
        item.finished = result.report == nil ? nil : Date()
        if let report = result.report { profile.history.insert(report, at: 0) }
        else if let message = result.error, let target = item.target {
            profile.history.insert(TransferRecord(target: target, summary: message), at: 0)
        }
        profile.history = Array(profile.history.prefix(25))
        if !result.saved { item.checkpoint = nil; item.target = nil }
        job = item
    }

    private func finish(_ items: [Job], _ outcomes: [Outcome], notStarted: Int, queued: Bool) {
        if window?.isVisible == false && !UserDefaults.standard.bool(forKey: "background") { window?.makeKeyAndOrderFront(nil) }
        let records = outcomes.compactMap(\.report)
        let failures = outcomes.compactMap { result in
            result.error.map { (id: result.id, name: items.first { $0.id == result.id }?.name ?? "", message: $0) }
        }
        let ids = Set(items.map(\.id))
        let watching = [.queue, .saved, .results].contains(page) || activeID.map(ids.contains) == true
        if outcomes.contains(where: \.saved) {
            show(Notice(id: "stopped", icon: "bookmark.fill", color: .indigo,
                        text: tr("Job saved") + ". " + tr("Open Saved jobs to resume. Keep your original ZIPs in place."),
                        action: page == .saved ? nil : "Open saved jobs") { self.page = .saved }, seconds: 12)
            if records.isEmpty && failures.isEmpty && watching { page = .saved }
        }
        guard !records.isEmpty || !failures.isEmpty else { return }
        let outcome = TransferResult(records: records, failures: failures, notStarted: notStarted)
        results = outcome
        if watching { page = .results }
        else {
            show(Notice(id: "results", icon: failures.isEmpty ? "checkmark.circle.fill" : "xmark.octagon.fill",
                        color: failures.isEmpty ? .green : .red, text: tr(outcome.title), action: "View results") { self.page = .results })
        }
        sendNotification(outcome)
        guard failures.isEmpty, records.count == items.count else { return }
        if openWhenDone { records.forEach { NSWorkspace.shared.open($0.target) } }
        if !afterQueue.isEmpty && queued { confirmPower() }
        else if trash && items.allSatisfy({ $0.checked.isEmpty && $0.paths.isEmpty && $0.options.readBack && $0.options.rule == .new }) {
            confirmTrash(items)
        }
    }

    func pause() {
        guard let transfer, !stopping else { return }
        paused.toggle()
        transfer.pause(paused)
        progress.pause(paused)
        notifyProgress()
    }

    func continueOnBattery() {
        transfer?.ignoreBattery()
        progress.onBattery = false
        progress.message = nil
    }

    func saveForLater() { stop(save: true) }
    func cancelTransfer() { stop(save: false) }

    private func stop(save: Bool) {
        guard let transfer, !stopping else { return }
        stopping = true
        progress.message = tr(save ? "Saving job…" : "Canceling…")
        transfer.cancel(save: save)
    }

    private func waiting(_ message: String, power: Bool = false) {
        guard !stopping else { return }
        progress.message = tr(message)
        progress.onBattery = power
    }

    private func notifyProgress() {
        guard notify, !running.isEmpty, !stopping else { return }
        let content = UNMutableNotificationContent()
        content.title = "Google Drive Extractor"
        content.body = tr(paused ? "Paused" : "Extracting")
        content.categoryIdentifier = paused ? "paused" : "running"
        content.userInfo = ["batch": batchID]
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: "active-queue", content: content, trigger: nil))
    }

    private func sendNotification(_ result: TransferResult) {
        guard notify else { return }
        let content = UNMutableNotificationContent()
        content.title = tr(result.title)
        content.body = result.records.count == 1 && result.failures.isEmpty ? result.records[0].target.lastPathComponent : result.totals
        content.categoryIdentifier = result.failures.isEmpty ? "finished" : "failed"
        content.userInfo = ["batch": batchID, "folders": result.records.map(\.target.path)]
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil))
    }

    private func confirmPower() {
        let action = afterQueue
        afterQueue = ""
        alert("Extraction complete", tr(action) + "?", action: action) {
            var error: NSDictionary?
            let command = action == "Sleep" ? "sleep" : "shut down"
            NSAppleScript(source: "tell application \"System Events\" to \(command)")?.executeAndReturnError(&error)
            if let error { self.alert(action, error.description) }
        }
    }

    private func confirmTrash(_ items: [Job]) {
        let sources = Dictionary(grouping: items.flatMap(\.sources), by: \.url).compactMap { $0.value.first }
        alert("Move original ZIPs to Trash?", sources.map { $0.url.path }.joined(separator: "\n"), action: "Move to Trash") {
            do {
                for source in sources {
                    guard try Stamp(ZIPArchive.read(source.url, check: {})) == source,
                          try source.url.resourceValues(forKeys: [.volumeIsLocalKey]).volumeIsLocal == true else {
                        throw DriveError("Could not verify local source \(source.url.path).")
                    }
                    try FileManager.default.trashItem(at: source.url, resultingItemURL: nil)
                }
            } catch { self.alert("Cleanup", error.localizedDescription) }
        }
    }
}

private func onBattery() -> Bool {
    guard let info = IOPSCopyPowerSourcesInfo()?.takeRetainedValue(),
          let type = IOPSGetProvidingPowerSourceType(info)?.takeUnretainedValue() else { return false }
    return type as String == kIOPSBatteryPowerValue
}
