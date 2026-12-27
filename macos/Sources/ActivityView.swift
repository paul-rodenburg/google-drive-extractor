import SwiftUI

struct NoticeBar: View {
    @ObservedObject var model: Workspace
    let notice: Notice

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: notice.icon).foregroundStyle(notice.color).accessibilityHidden(true)
            Text(notice.text).lineLimit(2)
            Spacer(minLength: 8)
            if let action = notice.action {
                Button(tr(action)) { close(); notice.run?() }.disabled(model.busy)
            }
            Button(action: close) { Image(systemName: "xmark") }
                .buttonStyle(.borderless).help(tr("Close")).accessibilityLabel(tr("Close"))
        }
        .padding(.horizontal, 14).padding(.vertical, 9)
        .background(notice.color.opacity(0.1), in: RoundedRectangle(cornerRadius: 10))
        .padding(.horizontal, 16).padding(.top, 10)
    }

    private func close() { model.notices.removeAll { $0.id == notice.id } }
}

struct TransferBar: View {
    @ObservedObject var model: Workspace
    @ObservedObject var progress: TransferProgress

    var body: some View {
        VStack(alignment: .leading, spacing: 7) {
            HStack(spacing: 10) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(progress.message ?? (model.paused ? tr("Paused") : progress.title.isEmpty ? tr("Preparing…") : progress.title))
                        .font(.headline).lineLimit(1).truncationMode(.middle)
                    if !progress.path.isEmpty {
                        Text(progress.path).font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                    }
                }
                Spacer(minLength: 8)
                Group {
                    if progress.onBattery { Button(tr("Continue"), action: model.continueOnBattery) }
                    Button(tr(model.paused ? "Resume" : "Pause"), systemImage: model.paused ? "play.fill" : "pause.fill", action: model.pause)
                    Button(tr("Save for later"), systemImage: "bookmark", action: model.saveForLater)
                    Button(tr("Cancel"), systemImage: "xmark", action: model.cancelTransfer)
                }.disabled(model.stopping).fixedSize()
            }
            ProgressView(value: progress.fraction).progressViewStyle(.linear)
                .tint(model.paused || progress.onBattery ? .orange : .accentColor)
                .accessibilityLabel(tr("Extracting"))
            Text(progress.stats).font(.caption.monospacedDigit()).foregroundStyle(.secondary).lineLimit(1)
        }
        .padding(14).floatingControls().padding(.horizontal, 16).padding(.bottom, 14).padding(.top, 4)
    }
}

struct JobMenu: View {
    @ObservedObject var model: Workspace
    let item: Job

    var body: some View {
        let locked = model.locked.contains(item.id)
        Button(tr("Open")) { model.openJob(item.id) }
        if let folder = item.completed { Button(tr("Open folder")) { NSWorkspace.shared.open(folder) } }
        Divider()
        Button(tr("Rename job")) { model.renameJob(item) }.disabled(locked)
        Button(tr("Duplicate job")) { model.duplicate(item) }
        Picker(tr("Priority"), selection: Binding(get: { item.priority }, set: { value in
            guard var job = model.profile.jobs.first(where: { $0.id == item.id }) else { return }
            job.priority = value
            model.job = job
        })) {
            Text(tr("Low")).tag(0)
            Text(tr("Normal")).tag(1)
            Text(tr("High")).tag(2)
        }.disabled(locked)
        Divider()
        Button(tr("Move up")) { model.moveJob(item.id, by: -1) }.disabled(model.profile.jobs.first?.id == item.id)
        Button(tr("Move down")) { model.moveJob(item.id, by: 1) }.disabled(model.profile.jobs.last?.id == item.id)
        Divider()
        Button(tr("Remove job")) { model.removeJob(item.id) }.disabled(item.checkpoint != nil || locked)
    }
}

struct RecentRow: View {
    @ObservedObject var model: Workspace
    let urls: [URL]

    var body: some View {
        let found = urls.contains { Extraction.itemExists($0) }
        Button { model.importURLs(urls) } label: {
            HStack(spacing: 10) {
                Image(systemName: "doc.zipper").foregroundStyle(.secondary)
                VStack(alignment: .leading, spacing: 1) {
                    Text(Downloads.title(urls.first?.lastPathComponent ?? "")).lineLimit(1)
                    Text(urls.first?.lastPathComponent ?? "").font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                }
                Spacer()
                Text(found ? amount(urls.count, "ZIP") : tr("Folder unavailable")).font(.callout).foregroundStyle(.secondary)
            }.padding(.vertical, 5).contentShape(Rectangle())
        }.buttonStyle(.plain).disabled(!found).help(urls.map(\.path).joined(separator: "\n"))
    }
}

private struct JobProgress: View {
    @ObservedObject var progress: TransferProgress
    let id: UUID
    var body: some View {
        if let value = progress.fractions[id] {
            HStack {
                ProgressView(value: value).progressViewStyle(.linear)
                Text(value, format: .percent.precision(.fractionLength(0))).font(.caption.monospacedDigit()).foregroundStyle(.secondary)
            }
        }
    }
}

private struct JobCard: View {
    @ObservedObject var model: Workspace
    let item: Job

    var body: some View {
        let state = model.state(item)
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: state.icon).font(.title2).foregroundStyle(state.color).frame(width: 28).padding(.top, 2).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 4) {
                Text(item.name).font(.headline).lineLimit(1)
                HStack(spacing: 0) {
                    Text(tr(state.label)).foregroundStyle(state.color).fontWeight(.medium)
                    Text(" · " + details)
                }.font(.callout).foregroundStyle(.secondary).lineLimit(1)
                Text((item.completed ?? item.target ?? item.options.parent ?? item.urls.first?.deletingLastPathComponent())?.path ?? "")
                    .font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                if let schedule = item.schedule {
                    Text("\(tr("Scheduled for")) \(schedule.formatted(date: .abbreviated, time: .shortened))").font(.caption)
                }
                if let error = item.error { Text(trm(error)).font(.caption).foregroundStyle(.red).lineLimit(3).textSelection(.enabled) }
                else if state == .attention {
                    Text(model.attention(item.id).map(trm).joined(separator: " ")).font(.caption).foregroundStyle(.orange).lineLimit(2)
                }
                JobProgress(progress: model.progress, id: item.id)
            }
            Spacer(minLength: 8)
            HStack(spacing: 8) { actions(state) }.disabled(model.busy)
        }
        .padding(14)
        .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 12))
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { model.openJob(item.id) }
        .contextMenu { JobMenu(model: model, item: item) }
    }

    private var details: String {
        var parts = [String]()
        if let plan = model.plans[item.id] { parts.append(amount(item.checked.isEmpty ? plan.fileCount : item.checked.count, "file")) }
        else { parts.append(amount(item.sources.count, "ZIP")) }
        parts.append(fileSize(model.planned(item)))
        if item.priority != 1 { parts.append("\(tr("Priority")): \(tr(item.priority > 1 ? "High" : "Low"))") }
        return parts.joined(separator: " · ")
    }

    @ViewBuilder private func actions(_ state: JobState) -> some View {
        switch state {
        case .queued, .attention:
            Button(tr("Review")) { model.openJob(item.id) }
            Button(tr("Extract")) { model.extractJobs([item.id]) }.disabled(model.extracting)
        case .failed:
            Button(tr("Review")) { model.openJob(item.id) }
            Button(tr("Retry")) { model.extractJobs([item.id]) }.disabled(model.extracting)
        case .scheduled:
            Button(tr("Cancel schedule")) {
                var copy = item
                copy.schedule = nil
                model.job = copy
            }
        case .saved:
            Button(tr("Resume")) { model.extractJobs([item.id]) }.disabled(model.extracting)
            Button(tr("Forget")) { forget() }
        case .extracted:
            if let folder = item.completed { Button(tr("Open folder")) { NSWorkspace.shared.open(folder) } }
        default: EmptyView()
        }
        Menu { JobMenu(model: model, item: item) } label: { Image(systemName: "ellipsis.circle") }
            .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize().accessibilityLabel(tr("Options") + " " + item.name)
    }

    private func forget() {
        let prompt = NSAlert()
        prompt.messageText = tr("Forget saved job?")
        prompt.informativeText = item.name + "\n" + tr("Your original ZIPs are kept.")
        prompt.addButton(withTitle: tr("Forget"))
        prompt.addButton(withTitle: tr("Cancel"))
        prompt.addButton(withTitle: tr("Delete temporary files"))
        let answer = prompt.runModal()
        guard answer != .alertSecondButtonReturn else { return }
        if answer == .alertThirdButtonReturn, let stage = item.stage, Extraction.itemExists(stage) {
            do {
                let plan = try item.reopen(OperationCancellation()).selecting(item.checked)
                try Extraction.validateCheckpoint(stage, plan: plan)
                try FileManager.default.removeItem(at: stage)
            } catch { model.alert("Cleanup", error.localizedDescription); return }
        }
        var copy = item
        copy.checkpoint = nil
        copy.target = nil
        model.job = copy
    }
}

struct ActivityView: View {
    @ObservedObject var model: Workspace
    @State private var date = Date().addingTimeInterval(3600)
    @State private var scheduling = false

    var body: some View {
        switch model.page {
        case .history: history
        case .saved:
            let jobs = model.profile.jobs.filter(model.isSaved)
            if jobs.isEmpty {
                ContentUnavailableView(tr("Saved jobs"), systemImage: "bookmark",
                                       description: Text(tr("Nothing to resume. Choose Save for later during an extraction to continue it from here.")))
            } else {
                List { ForEach(jobs) { JobCard(model: model, item: $0).listRowSeparator(.hidden) } }.listStyle(.inset)
            }
        default: queue
        }
    }

    private var queue: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                Button(tr("Extract queue"), systemImage: "play.fill") { model.perform(.queue) }
                    .primaryAction().disabled(!model.enabled(.queue))
                Button(tr("Schedule…"), systemImage: "clock") { scheduling = true }
                    .disabled(!model.enabled(.queue)).popover(isPresented: $scheduling) { schedule }
                Picker(tr("After successful queue"), selection: $model.afterQueue) {
                    Text(tr("After queue · do nothing")).tag("")
                    Text(tr("Sleep")).tag("Sleep")
                    Text(tr("Shut down")).tag("Shut down")
                }.labelsHidden().fixedSize().help(tr("After successful queue"))
                Spacer()
                Menu(tr("Tools"), systemImage: "ellipsis.circle") {
                    ForEach([Tool.watch, .exportJobs, .importJobs]) { tool in
                        Button(tr(tool.rawValue)) { model.perform(tool) }
                    }
                }.fixedSize()
            }.padding(.horizontal, 18).padding(.vertical, 12)
            if model.profile.jobs.isEmpty {
                ContentUnavailableView {
                    Label(tr("Queue"), systemImage: "square.stack")
                } description: { Text(tr("Start a new extraction to add jobs here.")) } actions: {
                    Button(tr("New extraction")) { model.perform(.newJob) }
                }.frame(maxHeight: .infinity)
            } else {
                HStack {
                    let pending = model.pending
                    Text("\(pending.count.formatted()) \(tr("pending")) · \(fileSize(pending.reduce(0) { $0 &+ model.planned($1) }))").monospacedDigit()
                    Spacer()
                    Text(tr("Jobs run by priority, then sidebar order. Each uses its own output settings.")).lineLimit(1)
                }.font(.caption).foregroundStyle(.secondary).padding(.horizontal, 18)
                List {
                    ForEach(model.profile.jobs) { JobCard(model: model, item: $0).listRowSeparator(.hidden) }
                        .onMove { model.profile.jobs.move(fromOffsets: $0, toOffset: $1) }
                }.listStyle(.inset)
            }
        }
    }

    private var schedule: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(tr("Schedule pending jobs")).font(.headline)
            DatePicker(tr("Schedule"), selection: $date, in: Date()...)
            Text(tr("The app must be running at the scheduled time or will start the queue when reopened. Only new-folder jobs can run unattended."))
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            HStack {
                Spacer()
                Button(tr("Cancel")) { scheduling = false }.keyboardShortcut(.cancelAction)
                Button(tr("Schedule")) {
                    scheduling = false
                    let ids = Set(model.pending.map(\.id))
                    guard date > Date(), !ids.isEmpty, model.pending.allSatisfy({ $0.options.rule == .new }) else {
                        model.alert("Schedule", "Choose a future time and queue at least one job. All jobs must create new folders.")
                        return
                    }
                    for i in model.profile.jobs.indices where ids.contains(model.profile.jobs[i].id) { model.profile.jobs[i].schedule = date }
                }.keyboardShortcut(.defaultAction)
            }
        }.padding(18).frame(width: 340)
    }

    private var history: some View {
        List {
            Section(tr("Extraction history")) {
                if model.profile.history.isEmpty {
                    Text(tr("No extractions yet. Each finished extraction adds a report here.")).foregroundStyle(.secondary)
                }
                ForEach(model.profile.history) { RecordRow(model: model, record: $0) }
            }
            Section(tr("Recent ZIP collections")) {
                if model.profile.recent.isEmpty {
                    Text(tr("No recent downloads. ZIPs you add appear here so you can reopen them.")).foregroundStyle(.secondary)
                }
                ForEach(model.profile.recent, id: \.self) { RecentRow(model: model, urls: $0) }
            }
            if !model.profile.history.isEmpty || !model.profile.recent.isEmpty {
                Button(tr("Clear history")) {
                    model.alert("Clear activity?", "Remove recent imports, history and stored reports. Saved jobs and extracted files stay on disk.", action: "Clear") {
                        model.profile.history = []
                        model.profile.recent = []
                    }
                }.padding(.top, 14).listRowSeparator(.hidden)
            }
        }.listStyle(.inset)
    }
}

struct RecordRow: View {
    @ObservedObject var model: Workspace
    let record: TransferRecord

    var body: some View {
        let failed = record.rows.isEmpty
        let found = Extraction.itemExists(record.target)
        HStack(spacing: 12) {
            Image(systemName: failed ? "xmark.octagon.fill" : "checkmark.circle.fill")
                .foregroundStyle(failed ? .red : .green).font(.title3).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(record.target.lastPathComponent).font(.headline).lineLimit(1)
                Text(([record.date.formatted(date: .abbreviated, time: .shortened), trm(record.summary)] + (failed || record.bytes == 0 ? [] : [fileSize(record.bytes)])).joined(separator: " · "))
                    .font(.callout).foregroundStyle(.secondary).lineLimit(2)
                Text(record.target.path).font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
            }
            Spacer(minLength: 8)
            if !failed { Button(tr("View report")) { model.report = [record]; model.sheet = .report } }
            Button(tr("Open folder")) { NSWorkspace.shared.open(record.target) }.disabled(!found)
            ShareLink(item: record.target) { Image(systemName: "square.and.arrow.up") }
                .disabled(!found || failed).help(tr("Share")).accessibilityLabel(tr("Share") + " " + record.target.lastPathComponent)
        }.padding(.vertical, 6)
    }
}

struct ResultsView: View {
    @ObservedObject var model: Workspace

    var body: some View {
        if let result = model.results {
            ScrollView {
                VStack(spacing: 18) {
                    Image(systemName: result.failures.isEmpty ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                        .font(.system(size: 54)).foregroundStyle(result.failures.isEmpty ? .green : .orange).accessibilityHidden(true)
                    VStack(spacing: 6) {
                        Text(tr(result.title)).font(.largeTitle.bold())
                        let bytes = result.records.reduce(UInt64(0)) { $0 &+ $1.bytes }
                        let seconds = result.records.reduce(0) { $0 + $1.duration }
                        Text(result.records.count == 1 && result.failures.isEmpty
                             ? trm(result.records[0].summary) + (bytes == 0 ? "" : " · \(fileSize(bytes)) · \(fileSize(UInt64(Double(bytes) / max(0.1, seconds))))/s")
                             : result.totals).foregroundStyle(.secondary).multilineTextAlignment(.center)
                    }
                    HStack(spacing: 10) {
                        if !result.records.isEmpty {
                            Button(tr("Open folder"), systemImage: "folder") { result.records.forEach { NSWorkspace.shared.open($0.target) } }.primaryAction()
                            ShareLink(tr("Share"), items: result.records.map(\.target))
                            Button(tr("View report"), systemImage: "list.bullet.rectangle") { model.report = result.records; model.sheet = .report }
                        }
                        if !result.failures.isEmpty {
                            Button(tr("Retry failed jobs"), systemImage: "arrow.clockwise") { model.retry() }.disabled(!model.enabled(.retry))
                        }
                    }.controlSize(.large)
                    VStack(spacing: 8) {
                        ForEach(result.failures, id: \.id) { failure in
                            HStack(alignment: .top, spacing: 12) {
                                Image(systemName: "xmark.octagon.fill").foregroundStyle(.red).font(.title3)
                                VStack(alignment: .leading, spacing: 3) {
                                    Text(failure.name).font(.headline)
                                    Text(trm(failure.message)).font(.callout).foregroundStyle(.secondary).textSelection(.enabled)
                                }
                                Spacer(minLength: 0)
                                Button(tr("Review")) { model.openJob(failure.id) }
                                    .disabled(!model.profile.jobs.contains { $0.id == failure.id })
                            }.padding(12).background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 12))
                        }
                        if result.records.count == 1 && result.failures.isEmpty {
                            Text(result.records[0].target.path).font(.callout).foregroundStyle(.secondary).textSelection(.enabled)
                        } else { ForEach(result.records) { record in
                            RecordRow(model: model, record: record).padding(.horizontal, 12).padding(.vertical, 4)
                                .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 12))
                        } }
                    }.frame(maxWidth: 680)
                    HStack(spacing: 16) {
                        Button(tr("New extraction")) { model.perform(.newJob) }
                        Button(tr("Queue")) { model.perform(.queuePage) }
                    }.buttonStyle(.link)
                }.padding(.vertical, 40).padding(.horizontal, 22).frame(maxWidth: .infinity)
            }
        } else {
            ContentUnavailableView(tr("Nothing found."), systemImage: "checkmark.circle")
        }
    }
}
