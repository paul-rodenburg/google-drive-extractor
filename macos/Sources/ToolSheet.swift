import SwiftUI
import PDFKit

struct ToolSheet: View {
    @ObservedObject var model: Workspace
    let tool: Workspace.Sheet
    @State private var pattern = "*.zip"
    @State private var preferred = [Int: String]()
    @State private var preview: PreviewNode?
    @State private var restoring = Set<String>()
    @State private var conflict: PreviewNode?
    @State private var ruleOutput: URL?
    @State private var step = 0
    @State private var summarized = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            content
            HStack {
                Spacer()
                Button(tr("Close")) { model.sheet = nil }.keyboardShortcut(.cancelAction)
                if tool == .summary, let request = model.summary, request.proceed {
                    Button(tr("Extract")) {
                        model.sheet = nil
                        model.extractJobs([request.id], confirmed: true)
                    }.primaryAction().disabled(!summarized || model.extracting)
                }
            }
        }
        .padding(22)
        .frame(width: wide ? 780 : 610, height: wide ? 520 : 500)
        .sheet(item: $conflict) { item in
            if let parent = model.job.options.parent {
                let url = parent.appendingPathComponent(item.path)
                VStack {
                    HStack {
                        VStack { Text(side("From the ZIP", item, url, disk: false)).font(.headline); FileViewer(plan: model.plan, item: item) }
                        Divider()
                        VStack { Text(side("In the destination", item, url, disk: true)).font(.headline); FileViewer(plan: model.plan, item: item, existing: url) }
                    }
                    HStack {
                        ForEach([Conflict.keep, .skip, .replace], id: \.self) { rule in
                            Button(tr(rule.rawValue)) { model.job.options.choices[item.path] = rule; conflict = nil }.disabled(!model.editable)
                        }
                        Button(tr("Back")) { conflict = nil }.keyboardShortcut(.cancelAction)
                    }
                }.padding().frame(width: 780, height: 460)
            }
        }
        .sheet(item: $preview) { item in FileViewer(plan: model.plan, item: item).padding().frame(width: 580, height: 440) }
    }

    private var wide: Bool { tool == .summary || tool == .report || (tool == .viewer && model.previewItems.count == 2) }

    // Points out which copy is newer or larger, next to its title.
    private func side(_ title: String, _ item: PreviewNode, _ url: URL, disk: Bool) -> String {
        let info = try? url.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey])
        let size = UInt64(info?.fileSize ?? 0)
        let incoming = item.member?.date ?? .distantPast
        let existing = info?.contentModificationDate ?? .distantPast
        var labels = [tr(title)]
        if incoming != existing && (existing > incoming) == disk { labels.append(tr("Newer")) }
        if size != item.bytes && (size > item.bytes) == disk { labels.append(tr("Larger")) }
        return labels.joined(separator: " · ")
    }

    @ViewBuilder private var content: some View {
        switch tool {
        case .options: options
        case .commands:
            CommandList(model: model)
        case .sort: SortSheet(model: model)
        case .sizes: SizeChart(model: model)
        case .lines: LinesView(model: model)
        case .report: ReportView(model: model)
        case .summary: SummarySheet(model: model, conflict: $conflict, loaded: $summarized)
        case .exclusions:
            Text(tr("Excluded files")).font(.headline)
            List(selection: $restoring) {
                ForEach(Array(model.plan.archives.enumerated()), id: \.offset) { source, archive in
                    Section(archive.name) {
                        ForEach(archive.members.filter { model.job.paths["\(source):\($0.index)"] == "" }, id: \.index) { member in
                            Text(member.path).tag("\(source):\(member.index)")
                        }
                    }
                }
            }
            HStack {
                Button(tr("Restore selected")) {
                    model.sheet = nil
                    model.edit(model.job.paths.filter { !restoring.contains($0.key) })
                }.disabled(restoring.isEmpty)
                Button(tr("Restore all")) {
                    model.sheet = nil
                    model.edit(model.job.paths.filter { !$0.value.isEmpty })
                }
            }
        case .filters:
            Form {
                Picker(tr("Files"), selection: $model.job.filter.kind) {
                    Text(tr("All files")).tag(nil as String?)
                    ForEach(PreviewNode.kindNames, id: \.self) { Text(tr($0)).tag(Optional($0)) }
                }
                TextField(tr("Name or extension"), text: $model.job.filter.query)
                TextField(tr("File type"), text: $model.job.filter.type, prompt: Text(tr("pdf")))
                TextField(tr("Minimum bytes"), text: $model.job.filter.minimum)
                TextField(tr("Maximum bytes"), text: $model.job.filter.maximum)
                Picker(tr("Source"), selection: $model.job.filter.source) {
                    Text(tr("All ZIPs")).tag(nil as Int?)
                    ForEach(Array(model.plan.archives.enumerated()), id: \.offset) { i, file in Text(file.name).tag(Optional(i)) }
                }
                HStack {
                    Button(tr("Reset filters")) { model.job.filter = ReviewFilter() }
                    Button(tr("Sort")) { model.sheet = .sort }
                    Button(tr("Select matching items")) { model.perform(.select); model.sheet = nil }
                }
            }.formStyle(.grouped)
        case .viewer:
            HStack {
                ForEach(model.previewItems.prefix(2)) { item in
                    VStack {
                        FileViewer(plan: model.plan, item: item)
                        if model.previewItems.count == 2 {
                            Button(tr(item === model.previewItems.first ? "Keep left only" : "Keep right only")) {
                                let other = model.previewItems.first { $0 !== item }?.path
                                model.sheet = nil
                                model.edit(model.plan.mapping { $0.path == other ? nil : $0.path })
                            }
                        }
                    }
                }
            }
        case .thumbnails:
            Text(tr("Thumbnails")).font(.title2)
            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 125))]) {
                    ForEach(model.plan.files.flatMap { $0 }.filter { $0.image && model.job.filter.matches($0) }) { item in
                        Button { preview = item } label: {
                            FileViewer(plan: model.plan, item: item, thumbnail: true).frame(height: 130)
                        }.buttonStyle(.plain)
                    }
                }
            }
        case .duplicates:
            Text(tr("Find identical files")).font(.title2)
            List {
                ForEach(Array(model.duplicateGroups.enumerated()), id: \.offset) { i, paths in
                    Picker(tr("Keep both files") + " / " + tr("Select"), selection: Binding(
                        get: { preferred[i] ?? "" }, set: { preferred[i] = $0 }
                    )) {
                        Text(tr("Keep all")).tag("")
                        ForEach(paths, id: \.self) { Text($0).tag($0) }
                    }
                }
            }
            HStack {
                Button(tr("Keep first in each group")) {
                    for (i, paths) in model.duplicateGroups.enumerated() { preferred[i] = paths.first }
                }
                Button(tr("Apply")) {
                    var removed = Set<String>()
                    for (i, keep) in preferred where !keep.isEmpty {
                        removed.formUnion(model.duplicateGroups[i].filter { $0 != keep })
                    }
                    model.sheet = nil
                    if !removed.isEmpty { model.edit(model.plan.mapping { removed.contains($0.path) ? nil : $0.path }) }
                }
            }
        case .watch: watch
        case .drive: DriveBrowser()
        case .tour:
            let steps = ["Drop ZIPs or a folder here", "Check download set", "Select matching items", "Extract selected"]
            let images = ["doc.zipper", "checkmark.shield", "checklist", "folder.fill"]
            VStack(spacing: 20) {
                Spacer()
                Image(systemName: images[step]).font(.system(size: 60)).foregroundStyle(.tint)
                Text(tr(steps[step])).font(.title)
                Text(tr(["Drop all parts of one download together. Start another with New extraction. Your previous jobs stay in the queue.",
                      "Check that every part of your download is present before extracting.",
                      "Select a ZIP to trace its contents. Check items to extract a subset. Right-click a row to edit it or copy its path.",
                      "Choose a destination or start the queue. Use Save for later to resume a transfer from Saved jobs."][step]))
                    .multilineTextAlignment(.center)
                HStack {
                    Button(tr("Back")) { step -= 1 }.disabled(step == 0)
                    Button(tr(step < 3 ? "Next" : "Try an example")) {
                        if step < 3 { step += 1 } else { model.sheet = nil; model.example() }
                    }.primaryAction()
                }
                Spacer()
            }.frame(maxWidth: .infinity)
        case .diagnostics: DiagnosticsView(model: model)
        }
    }

    private var options: some View {
        Form {
            Section(tr("Job options")) {
                TextField(tr("New folder name"), text: $model.job.options.name).disabled(model.job.options.rule != .new)
                Picker(tr("Existing files"), selection: $model.job.options.rule) {
                    ForEach(Conflict.allCases, id: \.self) { Text(tr($0.rawValue)).tag($0) }
                }.onChange(of: model.job.options.rule) {
                    model.job.options.choices = [:]
                    if model.job.options.rule != .new { model.job.options.nested = false }
                }
                HStack {
                    Text(model.job.options.parent?.path ?? tr("Next to the first ZIP file")).lineLimit(1).truncationMode(.middle)
                    Spacer()
                    Button(tr("Browse…")) { if let url = model.chooseDirectory() { model.job.options.parent = url } }
                    Button(tr("Reset")) { model.job.options.parent = nil }
                }
                if model.job.options.rule != .new && model.job.options.parent != nil {
                    Button(tr("Resolve conflicts…")) { model.summary = (model.job.id, false); model.sheet = .summary }
                }
                Picker(tr("Priority"), selection: $model.job.priority) {
                    Text(tr("Low")).tag(0)
                    Text(tr("Normal")).tag(1)
                    Text(tr("High")).tag(2)
                }
                Toggle(tr("Keep original modification dates"), isOn: $model.job.options.dates)
                Toggle(tr("Read back and verify extracted files"), isOn: $model.job.options.readBack)
                Toggle(tr("Restore Google Photos dates from JSON"), isOn: $model.job.options.photoDates)
                Toggle(tr("Unpack embedded ZIPs one level and keep them"), isOn: $model.job.options.nested)
                    .disabled(model.job.options.rule != .new)
            }
            HStack {
                Menu(tr("Load preset")) {
                    if model.profile.presets.isEmpty { Text(tr("Nothing found.")) }
                    ForEach(model.profile.presets.keys.sorted(), id: \.self) { key in
                        Button(key) { if let preset = model.profile.presets[key] { model.job.options = preset } }
                    }
                }
                Button(tr("Save preset…")) {
                    if let name = model.prompt("Save preset", model.job.name) {
                        var options = model.job.options
                        options.choices = [:]
                        model.profile.presets[name] = options
                    }
                }
            }
        }.formStyle(.grouped)
    }

    private var watch: some View {
        VStack(alignment: .leading) {
            Text(tr("Watch folders")).font(.title2)
            List(model.profile.rules) { rule in
                HStack {
                    VStack(alignment: .leading) {
                        Text(rule.folder.path + "/" + rule.pattern)
                        Text(rule.destination?.path ?? tr("Review")).foregroundStyle(.secondary)
                    }
                    Spacer()
                    Button(tr("Remove")) { model.profile.rules.removeAll { $0.id == rule.id } }
                }
            }
            TextField(tr("Pattern"), text: $pattern)
            HStack {
                Button(tr("Destination")) { ruleOutput = model.chooseDirectory() }
                Text(ruleOutput?.path ?? tr("Review")).lineLimit(1)
                Button(tr("Reset")) { ruleOutput = nil }
            }
            Button(tr("Add folder…")) {
                guard let url = model.chooseDirectory(), let files = try? FileManager.default.contentsOfDirectory(at: url, includingPropertiesForKeys: nil) else { return }
                model.profile.rules.append(WatchRule(folder: url, pattern: pattern, destination: ruleOutput, known: Set(files.map(\.path))))
            }.disabled(pattern.isEmpty)
        }
    }
}

extension PreviewNode: Identifiable {}

struct FileViewer: View {
    let plan: MergePlan
    let item: PreviewNode
    var thumbnail = false
    var existing: URL?
    @State private var data: Data?
    @State private var diskDetails = ""
    @State private var image: NSImage?
    @State private var failure: String?

    var body: some View {
        VStack(alignment: .leading) {
            Text(item.name).font(.headline).lineLimit(1)
            if let image {
                Image(nsImage: image).resizable().scaledToFit()
            } else if let data {
                if item.ext == "pdf" {
                    PDFPreview(data: data)
                } else if let text = String(data: data, encoding: .utf8) {
                    ScrollView { Text(text).font(.body.monospaced()).textSelection(.enabled) }
                } else { Text(tr("Preview unavailable")).foregroundStyle(.secondary) }
            } else if let failure { Text(trm(failure)).foregroundStyle(.secondary) }
            else if !item.folder { ProgressView() }
            if !thumbnail {
                Spacer()
                let details = item.detail(plan.archives) + "\n" + fileSize(item.bytes) + "  " + (item.member?.date?.formatted() ?? "")
                Text(existing == nil ? details : diskDetails).font(.caption).textSelection(.enabled)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .task(id: item.path) {
            guard !item.folder else { return }
            do {
                let limit: UInt64 = item.image || item.ext == "pdf" ? 32 << 20 : 1 << 20
                if let existing {
                    try Extraction.validate(existing, directory: false)
                    let info = try existing.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey])
                    diskDetails = existing.path + "\n" + fileSize(UInt64(info.fileSize ?? 0)) + "  " + (info.contentModificationDate?.formatted() ?? "")
                }
                let result = try await Task.detached { [plan, item, existing, thumbnail] in
                    let bytes: Data
                    if let existing {
                        let handle = try FileHandle(forReadingFrom: existing)
                        defer { try? handle.close() }
                        bytes = try handle.read(upToCount: Int(limit) + 1) ?? Data()
                        guard bytes.count <= limit else { throw DriveError(trf("Preview limited to {0} MB.", String(limit >> 20))) }
                    } else { bytes = try plan.data(item, limit: limit) }
                    guard item.image else { return (bytes, nil as CGImage?) }
                    let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true,
                                                     kCGImageSourceCreateThumbnailWithTransform: true,
                                                     kCGImageSourceThumbnailMaxPixelSize: thumbnail ? 340 : 2048]
                    guard let source = CGImageSourceCreateWithData(bytes as CFData, nil),
                          let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else {
                        throw DriveError("Preview unavailable")
                    }
                    return (Data(), image)
                }.value
                guard !Task.isCancelled else { return }
                if let cg = result.1 { image = NSImage(cgImage: cg, size: .zero) }
                else { data = result.0 }
            } catch { failure = error.localizedDescription }
        }
    }
}

struct PDFPreview: NSViewRepresentable {
    let data: Data
    func makeNSView(context: Context) -> PDFView {
        let view = PDFView()
        view.autoScales = true
        view.document = PDFDocument(data: data)
        return view
    }
    func updateNSView(_ view: PDFView, context: Context) {}
}
