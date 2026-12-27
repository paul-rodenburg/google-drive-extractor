import SwiftUI
import UniformTypeIdentifiers

extension View {
    @ViewBuilder func floatingControls() -> some View {
        if #available(macOS 26, *) { glassEffect(.regular, in: .rect(cornerRadius: 22)) }
        else { background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16)) }
    }

    @ViewBuilder func primaryAction() -> some View {
        if #available(macOS 26, *) { buttonStyle(.glassProminent) }
        else { buttonStyle(.borderedProminent) }
    }
}

struct WorkspaceView: View {
    @ObservedObject var model: Workspace
    @State private var dropping = false
    @State private var visibility = NavigationSplitViewVisibility.all
    @State private var showJobs = true
    @State private var space: UInt64?
    @AppStorage("hideSources") var hideSources = false
    @AppStorage("compact") var compact = false
    @FocusState private var focused: Bool

    var body: some View {
        NavigationSplitView(columnVisibility: $visibility) {
            sidebar.navigationSplitViewColumnWidth(min: 185, ideal: 232, max: 360)
        } detail: {
            VStack(spacing: 0) {
                ForEach(model.notices) { NoticeBar(model: model, notice: $0) }
                Group {
                    switch model.page {
                    case .start: welcome
                    case .job: review
                    case .results: ResultsView(model: model)
                    default: ActivityView(model: model)
                    }
                }
                .disabled(model.busy)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                if model.extracting { TransferBar(model: model, progress: model.progress) }
                if let activity = model.activity { progress(activity) }
            }
            .navigationTitle(title)
            .navigationSubtitle(subtitle)
            .toolbar { toolbar }
        }
        .frame(minWidth: 820, minHeight: 540)
        .onDrop(of: [.fileURL], isTargeted: $dropping, perform: acceptDrop)
        .overlay {
            if dropping && !model.busy {
                RoundedRectangle(cornerRadius: 18).strokeBorder(Color.accentColor, lineWidth: 3)
                    .padding(6).allowsHitTesting(false)
                    .overlay(alignment: .top) {
                        Label(tr("Release to add ZIPs"), systemImage: "arrow.down.doc.fill").font(.headline)
                            .padding(12).floatingControls().padding(24)
                    }
            }
        }
        .sheet(item: $model.sheet) { ToolSheet(model: model, tool: $0) }
        .environment(\.layoutDirection, NSApp.userInterfaceLayoutDirection == .rightToLeft ? .rightToLeft : .leftToRight)
        .onChange(of: model.searchFocus) { focused = true }
        .onChange(of: model.page) { model.previewItems = [] }
    }

    private var title: String {
        switch model.page {
        case .start: tr("New extraction")
        case .job: model.job.name
        case .queue: tr("Queue")
        case .saved: tr("Saved jobs")
        case .history: tr("History")
        case .results: tr(model.results?.title ?? "View results")
        }
    }

    private var subtitle: String {
        guard model.activeID != nil else { return "" }
        let state = model.state(model.job)
        return amount(model.plan.archives.count, "ZIP") + (state == .queued ? "" : " · " + tr(state.label))
    }

    private var sidebar: some View {
        List(selection: Binding<Workspace.Page?>(get: { model.page }, set: { page in
            guard let page, model.available else { return }
            if case let .job(id) = page { model.openJob(id) }
            else { model.page = page; model.profile.active = nil }
        })) {
            Label(tr("New extraction"), systemImage: "plus.circle").tag(Workspace.Page.start)
            Label(tr("Queue"), systemImage: "square.stack").badge(model.pending.count).tag(Workspace.Page.queue)
            Label(tr("Saved jobs"), systemImage: "bookmark").badge(model.profile.jobs.filter(model.isSaved).count).tag(Workspace.Page.saved)
            Label(tr("History"), systemImage: "clock").tag(Workspace.Page.history)
            if !model.profile.jobs.isEmpty {
                Section(isExpanded: $showJobs) {
                    ForEach(model.profile.jobs) { item in
                        let state = model.state(item)
                        HStack {
                            Label { Text(item.name) } icon: { Image(systemName: state.icon).foregroundStyle(state.color) }
                                .lineLimit(1).accessibilityValue(tr(state.label))
                            Spacer(minLength: 4)
                            if item.checkpoint == nil && !model.locked.contains(item.id) {
                                Button { model.removeJob(item.id) } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary) }
                                    .buttonStyle(.borderless).help(tr("Remove job"))
                                    .accessibilityLabel(tr("Remove job") + " " + item.name)
                            }
                        }
                        .help(item.name + " · " + tr(state.label))
                        .tag(Workspace.Page.job(item.id))
                        .contextMenu { JobMenu(model: model, item: item) }
                    }
                    .onMove { model.profile.jobs.move(fromOffsets: $0, toOffset: $1) }
                } header: { Text(tr("Jobs")) }
            }
        }
        .listStyle(.sidebar)
        .disabled(model.busy)
        .safeAreaInset(edge: .bottom) {
            VStack(alignment: .leading, spacing: 12) {
                if model.updateAvailable {
                    Button(tr("Update ready"), systemImage: "arrow.down.circle.fill") { model.perform(.updates) }
                        .buttonStyle(.plain).foregroundStyle(.tint)
                }
                Button(tr("Settings"), systemImage: "gearshape") { model.settings?() }
                    .buttonStyle(.plain)
            }.padding().frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    @ToolbarContentBuilder private var toolbar: some ToolbarContent {
        if model.activeID != nil {
            ToolbarItem(placement: .navigation) {
                Button(tr("New job"), systemImage: "chevron.backward") { model.perform(.newJob) }
                    .help(tr("Start another extraction and keep your jobs")).disabled(model.busy)
            }
        }
        ToolbarItemGroup {
            if model.activeID != nil {
                Menu(tr("Add ZIPs"), systemImage: "doc.badge.plus") {
                    toolButton(.add)
                    toolButton(.folder)
                    toolButton(.drive)
                }.help(tr("Add ZIPs"))
                Button(tr("Job options"), systemImage: "slider.horizontal.3") { model.perform(.options) }
                    .help(tr("Folder name and job options")).disabled(!model.enabled(.options))
                Toggle(tr("Advanced tools"), systemImage: "wrench.and.screwdriver", isOn: $model.advanced)
                    .help(tr("Show filters, the ZIP list and more tools"))
                if model.advanced { tools.disabled(model.busy).help(tr("Tools")) }
            }
            Button(tr("Commands"), systemImage: "command") { model.sheet = .commands }
                .help(tr("Find and run a command")).disabled(model.busy)
        }
    }

    private var welcome: some View {
        ScrollView {
            VStack(spacing: 22) {
                VStack(spacing: 7) {
                    Text(tr("Combine Drive ZIPs")).font(.largeTitle.bold())
                    Text(tr("Restore a split Google Drive download to a single folder.")).foregroundStyle(.secondary)
                }
                VStack(spacing: 14) {
                    Image(systemName: "archivebox.fill")
                        .font(.system(size: 52, weight: .medium)).foregroundStyle(.tint)
                        .symbolRenderingMode(.hierarchical).accessibilityHidden(true)
                    Text(tr("Drop ZIPs or a folder here")).font(.title3.weight(.semibold))
                    Text(tr("Add multiple ZIPs or a folder. Supported files include standard ZIP and ZIP64."))
                        .font(.callout).foregroundStyle(.secondary).multilineTextAlignment(.center)
                    HStack(spacing: 12) {
                        Button(tr("Select ZIP files"), systemImage: "doc.zipper", action: model.chooseZIPs).primaryAction()
                        Button(tr("Select folder"), systemImage: "folder", action: model.chooseFolder)
                    }.controlSize(.large)
                }
                .padding(28).frame(maxWidth: 560)
                .background(Color.accentColor.opacity(dropping ? 0.12 : 0.04), in: RoundedRectangle(cornerRadius: 20))
                .overlay { RoundedRectangle(cornerRadius: 20).strokeBorder(Color.accentColor.opacity(0.45), style: StrokeStyle(lineWidth: 1.5, dash: [7, 5])) }
                HStack(spacing: 16) {
                    toolButton(.drive)
                    Button(tr("Try an example"), action: model.example)
                    toolButton(.tour)
                }.buttonStyle(.link)
                Text(tr("1   Add ZIPs     →     2   Review files     →     3   Extract")).font(.callout.weight(.medium)).foregroundStyle(.secondary)
                if !model.profile.recent.isEmpty {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(tr("Recent ZIP collections")).font(.headline).padding(.bottom, 4)
                        ForEach(Array(model.profile.recent.prefix(4)), id: \.self) { RecentRow(model: model, urls: $0) }
                    }.frame(maxWidth: 560)
                }
                Text(tr("Files stay on your Mac. Original ZIPs are kept unless you confirm cleanup."))
                    .font(.caption).foregroundStyle(.secondary).multilineTextAlignment(.center)
            }.padding(.vertical, 40).padding(.horizontal, 22).frame(maxWidth: .infinity)
        }
    }

    private var review: some View {
        let plan = model.plan
        let job = model.job
        let stats = model.stats(job)
        return VStack(alignment: .leading, spacing: compact ? 6 : 12) {
            HStack {
                TextField(tr("Name or extension"), text: $model.job.filter.query)
                    .textFieldStyle(.roundedBorder).focused($focused)
                if model.advanced {
                    Button(tr("Filter"), systemImage: "line.3.horizontal.decrease") { model.perform(.filter) }
                    Button(tr("Verify"), systemImage: "checkmark.shield") { model.perform(.verify) }
                }
                Button(model.allExpanded ? tr("Collapse all") : tr("Expand all"),
                       systemImage: model.allExpanded ? "arrow.down.right.and.arrow.up.left" : "arrow.up.left.and.arrow.down.right") { model.expandRequest += 1 }
                    .labelStyle(.iconOnly).help(tr(model.allExpanded ? "Collapse all" : "Expand all")).disabled(!model.expandAvailable)
            }
            if job.filter.active { chips(job.filter) }
            if model.locked.contains(job.id) {
                Label(tr("Finish the extraction before making changes."), systemImage: "lock.fill").foregroundStyle(.secondary)
            }
            if plan.gap != nil || plan.renamed > 0 {
                Button { model.perform(.parts) } label: {
                    Label([plan.gap.map(trm), plan.renamed > 0 ? trf("Name conflicts resolved: {0}. All copies will be kept.", String(plan.renamed)) : nil]
                        .compactMap { $0 }.joined(separator: "  ·  "), systemImage: "exclamationmark.triangle.fill")
                }.buttonStyle(.plain).foregroundStyle(.orange).help(tr("Check download set"))
            }
            HSplitView {
                if model.advanced && !hideSources { sources.frame(minWidth: 150, idealWidth: 220, maxWidth: 300) }
                PreviewOutline(workspace: model).frame(minWidth: 380).overlay { empty(stats) }
            }
            if !model.previewItems.isEmpty { SelectionBar(model: model) }
            HStack {
                Toggle(sources: [CheckState(isOn: Binding(get: { stats.matchingChecked > 0 }, set: check)),
                                 CheckState(isOn: Binding(get: { stats.matching > 0 && stats.matchingChecked == stats.matching }, set: check))], isOn: \.isOn) {
                    Text(stats.checked == 0 ? "\(amount(plan.fileCount, "file")) · \(amount(plan.folders.count, "folder")) · \(fileSize(plan.root.bytes))"
                         : "\(stats.checked.formatted()) \(tr("checked of")) \(stats.total.formatted()) · \(fileSize(stats.bytes)) \(tr("of")) \(fileSize(plan.root.bytes))")
                        .monospacedDigit()
                }
                .toggleStyle(.checkbox).help(tr("Select matching items")).disabled(!model.editable || stats.matching == 0)
                Spacer()
                if model.advanced {
                    if job.paths.values.contains("") { Button(tr("Restore excluded items")) { model.perform(.restore) }.buttonStyle(.link) }
                    Button(tr("Duplicates")) { model.perform(.duplicates) }
                } else {
                    Text(tr("Drag checked items to Finder to extract a selection.")).font(.caption).lineLimit(1)
                }
            }.foregroundStyle(.secondary).font(.callout)
            destination(stats).disabled(!model.editable)
        }
        .padding(compact ? 10 : 18)
    }

    private struct CheckState { let isOn: Binding<Bool> }

    private func check(_ value: Bool) {
        guard model.editable else { return }
        let paths = model.plan.leaves.filter(model.job.filter.matches).map(\.path)
        if value { model.job.checked.formUnion(paths) }
        else { model.job.checked.subtract(paths) }
    }

    @ViewBuilder private func empty(_ stats: SelectionStats) -> some View {
        if model.plan.root.children.isEmpty {
            Button(tr("No files · Restore excluded items")) { model.perform(.restore) }.buttonStyle(.link)
        } else if stats.matching == 0 {
            Button(tr("No matches · Reset filters")) { model.perform(.reset) }.buttonStyle(.link)
        }
    }

    private func chips(_ filter: ReviewFilter) -> some View {
        ScrollView(.horizontal) {
            HStack(spacing: 6) {
                if !filter.query.isEmpty { chip("“\(filter.query)”") { $0.query = "" } }
                if let source = filter.source { chip("ZIP \(source + 1)") { $0.source = nil } }
                if let kind = filter.kind { chip(tr(kind)) { $0.kind = nil } }
                if !filter.type.isEmpty { chip("." + filter.type.trimmingCharacters(in: CharacterSet(charactersIn: "."))) { $0.type = "" } }
                if let bytes = UInt64(filter.minimum) { chip("≥ " + fileSize(bytes)) { $0.minimum = "" } }
                if let bytes = UInt64(filter.maximum) { chip("≤ " + fileSize(bytes)) { $0.maximum = "" } }
                if let sort = filter.sort { chip("\(tr(sort)) \(filter.descending == true ? "↓" : "↑")") { $0.sort = nil; $0.descending = nil } }
                Button(tr("Reset filters")) { model.perform(.reset) }.buttonStyle(.link)
            }
        }.scrollIndicators(.never)
    }

    private func chip(_ text: String, _ clear: @escaping (inout ReviewFilter) -> Void) -> some View {
        Button { clear(&model.job.filter) } label: {
            HStack(spacing: 4) { Text(text); Image(systemName: "xmark").font(.caption2.weight(.bold)) }
                .font(.callout).padding(.horizontal, 9).padding(.vertical, 3)
                .background(Color.accentColor.opacity(0.15), in: Capsule())
        }.buttonStyle(.plain).accessibilityLabel(tr("Remove") + " " + text)
    }

    private func destination(_ stats: SelectionStats) -> some View {
        let target = model.destination
        let folder = model.job.options.rule == .new ? target?.deletingLastPathComponent() : target
        let bytes = model.job.checked.isEmpty ? model.plan.root.bytes : stats.bytes
        let short = space.map { $0 < bytes } ?? false
        // PATH_MAX on macOS is 1,024 bytes.
        let long = target.map { $0.path.utf8.count + 1 + stats.longest >= 1024 } ?? false
        return HStack(spacing: 12) {
            Image(systemName: "folder.fill").font(.title2).foregroundStyle(.tint).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                Picker(tr("Existing files"), selection: Binding(get: { model.job.options.rule }, set: { rule in
                    model.job.options.rule = rule
                    model.job.options.choices = [:]
                    if rule != .new { model.job.options.nested = false }
                })) {
                    ForEach(Conflict.allCases, id: \.self) { Text(tr($0.rawValue)).tag($0) }
                }.labelsHidden().fixedSize().help(tr("Help with destination and existing files"))
                let path = target?.path ?? tr("Choose folder…")
                Text(path).font(.caption).lineLimit(1).truncationMode(.middle).help(path).foregroundStyle(.secondary)
                HStack(spacing: 6) {
                    Text("\(fileSize(bytes)) \(tr("required")) · \(space.map(fileSize) ?? "—") \(tr("free"))").lineLimit(1)
                    if short { Label(tr("Insufficient space"), systemImage: "exclamationmark.triangle.fill").foregroundStyle(.red) }
                    if long { Button(tr("Long paths"), systemImage: "exclamationmark.triangle.fill") { model.perform(.disk) }.buttonStyle(.plain).foregroundStyle(.orange) }
                }.font(.caption).foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
            Button(tr("Browse…")) { model.chooseOutput(asDefault: false) }
            Button(tr(model.job.checked.isEmpty ? "Extract all" : "Extract selected")) { model.extract() }
                .primaryAction().controlSize(.large).disabled(!model.enabled(.extract) || short)
        }
        .padding(12).floatingControls()
        .dropDestination(for: URL.self) { urls, _ in
            guard let url = urls.first, model.editable, (try? url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true else { return false }
            model.job.options.parent = url
            return true
        }
        .task(id: folder) {
            space = nil
            while !Task.isCancelled, let folder {
                let value = await Task.detached { freeSpace(at: folder) }.value
                guard !Task.isCancelled else { return }
                if space != value { space = value }
                try? await Task.sleep(for: .seconds(5))
            }
        }
    }

    private var sources: some View {
        List(selection: $model.job.filter.source) {
            ForEach(Array(model.plan.archives.enumerated()), id: \.element.url) { index, archive in
                HStack(alignment: .top) {
                    VStack(alignment: .leading, spacing: 4) {
                        HStack(spacing: 6) {
                            SourceBadge(index: index)
                            Text(fileSize(archive.size)).font(.caption).foregroundStyle(.secondary)
                        }
                        Text(archive.name).lineLimit(2).truncationMode(.middle)
                        Text(amount(archive.fileCount, "file")).font(.caption).foregroundStyle(.secondary)
                    }
                    Spacer(minLength: 0)
                    Button { model.remove(archive) } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary) }
                        .buttonStyle(.borderless).help(tr("Remove from preview")).disabled(!model.editable)
                        .accessibilityLabel(tr("Remove from preview") + " " + archive.name)
                }
                .padding(.vertical, compact ? 1 : 4).help(archive.url.path).tag(index)
                .contextMenu {
                    Button(tr("Select")) {
                        model.job.checked.formUnion(model.plan.files[index].map(\.path))
                    }.disabled(!model.editable)
                    Button(tr("Show in Finder")) { NSWorkspace.shared.activateFileViewerSelecting([archive.url]) }
                    Button(tr("Remove from preview")) { model.remove(archive) }.disabled(!model.editable)
                }
            }
        }.listStyle(.inset)
    }

    private func toolButton(_ tool: Tool) -> some View {
        Button(tr(tool.rawValue)) { model.perform(tool) }.disabled(!model.enabled(tool))
    }

    private var tools: some View {
        Menu(tr("Tools"), systemImage: "ellipsis.circle") {
            Menu(tr("Selection and folders")) {
                ForEach([Tool.sort, .select, .clear, .rename, .move, .exclude, .undo, .restore, .strip, .flatten, .repair, .albums]) { toolButton($0) }
            }
            Menu(tr("View and compare")) {
                ForEach([Tool.thumbnails, .compare, .sizes, .paths, .compareFolder]) { toolButton($0) }
            }
            ForEach([Tool.parts, .nearby, .disk, .summary, .zip, .options]) { toolButton($0) }
            Divider()
            ForEach([Tool.renameJob, .duplicateJob, .removeJob]) { toolButton($0) }
            Divider()
            Toggle(tr("Hide source ZIP panel"), isOn: $hideSources)
            Toggle(tr("Compact layout"), isOn: $compact)
            toolButton(.fullscreen)
        }
    }

    private func progress(_ activity: String) -> some View {
        HStack {
            VStack(alignment: .leading) {
                Text(tr(activity)).font(.headline)
                ProgressView(value: model.portion).progressViewStyle(.linear)
                Text(trm(model.status)).lineLimit(1).truncationMode(.middle)
                if !model.count.isEmpty { Text(model.count).font(.caption.monospacedDigit()) }
            }
            Button(tr("Cancel")) { model.cancel() }.keyboardShortcut(.cancelAction).disabled(!model.canCancel)
        }.padding().floatingControls().padding()
    }

    private func acceptDrop(_ providers: [NSItemProvider]) -> Bool {
        guard model.available, !providers.isEmpty else { return false }
        Task {
            var urls = [URL]()
            for provider in providers {
                let url: URL? = await withCheckedContinuation { continuation in
                    _ = provider.loadObject(ofClass: URL.self) { url, _ in
                        continuation.resume(returning: url?.isFileURL == true ? url : nil)
                    }
                }
                if let url { urls.append(url) }
            }
            model.importURLs(urls)
        }
        return true
    }
}
