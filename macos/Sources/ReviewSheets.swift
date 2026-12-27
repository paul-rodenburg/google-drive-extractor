import SwiftUI

// Shows where a selected item comes from and offers the actions that fit it.
struct SelectionBar: View {
    @ObservedObject var model: Workspace

    var body: some View {
        let items = model.previewItems
        HStack(alignment: .center, spacing: 12) {
            if items.count == 1, let item = items.first {
                VStack(alignment: .leading, spacing: 3) {
                    path(item)
                    HStack(spacing: 6) {
                        if let source = item.sources.first, item.sources.count == 1 { SourceBadge(index: source) }
                        else { Text(item.sourceLabel) }
                        Text(facts(item)).lineLimit(1).textSelection(.enabled)
                    }.font(.caption).foregroundStyle(.secondary)
                }
            } else {
                Text("\(amount(items.reduce(0) { $0 + $1.fileCount }, "file")) · \(fileSize(items.reduce(0) { $0 &+ $1.bytes }))").font(.callout)
            }
            Spacer(minLength: 0)
            Group {
                if items.count == 1, let item = items.first {
                    if !item.folder { icon("Preview", "eye") { model.view([item]) } }
                    icon("Rename", "pencil") { model.perform(.rename) }.disabled(!model.editable)
                    icon("Move…", "folder") { model.perform(.move) }.disabled(!model.editable)
                } else if items.count == 2 && !items.contains(where: \.folder) {
                    icon("Compare copies…", "rectangle.split.2x1") { model.view(items) }
                }
                icon("Select", "checkmark.square") { for item in items { model.job.checked.formUnion(item.leaves.map(\.path)) } }.disabled(!model.editable)
                icon("Exclude", "minus.circle") {
                    let paths = Set(items.flatMap(\.leaves).map(\.path))
                    model.edit(model.plan.mapping { paths.contains($0.path) ? nil : $0.path })
                }.disabled(!model.editable)
            }.buttonStyle(.borderless)
        }
        .padding(.horizontal, 12).padding(.vertical, 8)
        .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))
    }

    private func path(_ item: PreviewNode) -> some View {
        let parts = item.path.components(separatedBy: "/")
        return ScrollView(.horizontal) {
            HStack(spacing: 4) {
                ForEach(parts.indices, id: \.self) { i in
                    if i > 0 { Image(systemName: "chevron.forward").font(.caption2).foregroundStyle(.tertiary) }
                    if i == parts.count - 1 { Text(parts[i]).fontWeight(.medium) }
                    else { Button(parts[i]) { model.reveal = parts[...i].joined(separator: "/") }.buttonStyle(.link) }
                }
            }
        }.scrollIndicators(.never)
    }

    private func facts(_ item: PreviewNode) -> String {
        var parts = [fileSize(item.bytes)]
        if item.folder { parts.append(amount(item.fileCount, "file")) }
        if let member = item.member {
            if let date = member.date { parts.append(date.formatted(date: .abbreviated, time: .shortened)) }
            parts.append("CRC " + String(format: "%08X", member.crc))
            if member.path != item.path { parts.append(trf("Originally {0}", member.path)) }
        }
        return parts.joined(separator: " · ")
    }

    private func icon(_ title: String, _ image: String, _ action: @escaping () -> Void) -> some View {
        Button(tr(title), systemImage: image, action: action).labelStyle(.iconOnly).help(tr(title))
    }
}

struct SortSheet: View {
    @ObservedObject var model: Workspace

    var body: some View {
        let groups = Dictionary(grouping: model.plan.files.joined(), by: \.kind)
        Form {
            Section(tr("Sort")) {
                Picker(tr("Sort by"), selection: $model.job.filter.sort) {
                    Text(tr("Automatic")).tag(nil as String?)
                    ForEach(["Name", "Size", "Modified date", "File type", "Source ZIP"], id: \.self) { Text(tr($0)).tag(Optional($0)) }
                }
                Toggle(tr("Descending"), isOn: Binding(get: { model.job.filter.descending == true }, set: { model.job.filter.descending = $0 ? true : nil }))
                    .disabled(model.job.filter.sort == nil)
            }
            Section(tr("Select matching files by type")) {
                ForEach(PreviewNode.kindNames.filter { groups[$0] != nil }, id: \.self) { kind in
                    let files = groups[kind] ?? []
                    let paths = Set(files.map(\.path))
                    Toggle(isOn: Binding(get: { paths.isSubset(of: model.job.checked) }, set: { on in
                        if on { model.job.checked.formUnion(paths) } else { model.job.checked.subtract(paths) }
                    })) {
                        LabeledContent(tr(kind), value: "\(amount(files.count, "file")) · \(fileSize(files.reduce(0) { $0 &+ $1.bytes }))")
                    }.toggleStyle(.checkbox).disabled(!model.editable)
                }
            }
        }.formStyle(.grouped)
    }
}

struct SizeChart: View {
    @ObservedObject var model: Workspace

    var body: some View {
        let items = (model.plan.folders + model.plan.root.children.filter { !$0.folder }).sorted { $0.bytes > $1.bytes }.prefix(100)
        let largest = Double(max(1, items.first?.bytes ?? 1))
        Text(tr("Largest folders and top-level files")).font(.headline)
        ScrollView {
            LazyVStack(spacing: 10) {
                ForEach(items) { item in
                    Button { model.sheet = nil; model.reveal = item.path } label: {
                        VStack(alignment: .leading, spacing: 4) {
                            HStack {
                                Image(systemName: item.folder ? "folder.fill" : "doc.fill").foregroundStyle(.tint)
                                Text(item.path).lineLimit(1).truncationMode(.middle)
                                Spacer()
                                Text(fileSize(item.bytes)).monospacedDigit().foregroundStyle(.secondary)
                            }
                            GeometryReader { area in
                                ZStack(alignment: .leading) {
                                    Capsule().fill(.quaternary)
                                    Capsule().fill(.tint).frame(width: max(3, area.size.width * Double(item.bytes) / largest))
                                }
                            }.frame(height: 6)
                        }.contentShape(Rectangle())
                    }.buttonStyle(.plain)
                }
            }
        }
    }
}

struct LinesView: View {
    @ObservedObject var model: Workspace
    @State private var query = ""

    var body: some View {
        let rows = model.lines.rows.filter { query.isEmpty || $0.localizedCaseInsensitiveContains(query) }
        Text(model.lines.title).font(.headline)
        if !model.lines.note.isEmpty { Text(model.lines.note).font(.callout).foregroundStyle(.secondary).textSelection(.enabled) }
        TextField(tr("Filter"), text: $query).textFieldStyle(.roundedBorder)
        List(rows.indices, id: \.self) { Text(rows[$0]).textSelection(.enabled) }
            .overlay { if rows.isEmpty { Text(tr("Nothing found.")).foregroundStyle(.secondary) } }
    }
}

struct ReportView: View {
    @ObservedObject var model: Workspace
    @State private var query = ""
    private struct Row: Identifiable { let id: Int; let cells: [String] }

    var body: some View {
        let all = model.report.flatMap(\.rows).filter { $0.count == 5 }
        let rows = all.enumerated().map { Row(id: $0.offset, cells: $0.element) }.filter { row in
            query.isEmpty || row.cells.contains { $0.localizedCaseInsensitiveContains(query) }
        }
        HStack {
            Text(tr("Extraction report")).font(.headline)
            Spacer()
            ForEach(["Extracted", "Renamed", "Skipped", "Excluded"], id: \.self) { state in
                let count = all.filter { $0[4] == state }.count
                if count > 0 { Text("\(count.formatted()) \(tr(state))").font(.callout).foregroundStyle(.secondary) }
            }
        }
        TextField(tr("Filter"), text: $query).textFieldStyle(.roundedBorder)
        Table(rows) {
            TableColumn(tr("Name")) { Text($0.cells[3]).help($0.cells[3]) }
            TableColumn(tr("Source ZIP")) { Text(($0.cells[0] as NSString).lastPathComponent).help($0.cells[0]) }
            TableColumn(tr("Status")) { Text(tr($0.cells[4])) }.width(min: 70, ideal: 90, max: 130)
        }
        Button(tr("Export CSV")) {
            guard var combined = model.report.first, let url = model.saveURL("Extraction.csv") else { return }
            combined.rows = all
            do {
                // The save panel already asked before replacing a file.
                if Extraction.itemExists(url) { try FileManager.default.trashItem(at: url, resultingItemURL: nil) }
                try combined.export(url)
            } catch { model.alert("Export CSV", error.localizedDescription) }
        }
    }
}

struct SummarySheet: View {
    @ObservedObject var model: Workspace
    @Binding var conflict: PreviewNode?
    @State private var existing = [String: (size: UInt64, date: Date)]()
    @Binding var loaded: Bool

    var body: some View {
        let job = model.job
        let files = model.plan.files.joined().filter { job.checked.isEmpty || job.checked.contains($0.path) }
        let rows = files.filter { existing[$0.path] != nil } + files.filter { existing[$0.path] == nil }
        let merging = job.options.rule != .new
        Text(tr("Extraction summary")).font(.headline)
        Text(model.destination?.path ?? "").font(.callout).foregroundStyle(.secondary).textSelection(.enabled)
        HStack {
            Text("\(amount(files.count, "file")) · \(fileSize(files.reduce(0) { $0 &+ $1.bytes }))")
            if !existing.isEmpty { Text("\(tr("Destination conflicts")): \(existing.count.formatted())").foregroundStyle(.orange) }
            Spacer()
            if merging && !existing.isEmpty {
                Menu(tr("Apply to all")) {
                    ForEach(Conflict.allCases.dropFirst(), id: \.self) { rule in
                        Button(tr(rule.rawValue)) { for path in existing.keys { model.job.options.choices[path] = rule } }
                    }
                }.fixedSize().disabled(!model.editable)
            }
        }.font(.callout)
        List(rows) { item in
            HStack(spacing: 10) {
                let found = existing[item.path]
                let action = action(item, found)
                Text(tr(action.0)).font(.caption.weight(.semibold)).foregroundStyle(action.1).frame(width: 110, alignment: .leading)
                VStack(alignment: .leading, spacing: 2) {
                    Text(item.path).lineLimit(1).truncationMode(.middle).help(item.path)
                    if let found {
                        Text("\(tr("From the ZIP")): \(fileSize(item.bytes)) · \(tr("In the destination")): \(fileSize(found.size))")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
                Spacer(minLength: 0)
                if found != nil {
                    Button(tr("Compare content")) { conflict = item }
                    Picker(tr("Existing files"), selection: Binding(get: { model.job.options.choices[item.path] ?? model.job.options.rule },
                                                                    set: { model.job.options.choices[item.path] = $0 })) {
                        ForEach(Conflict.allCases.dropFirst(), id: \.self) { Text(tr($0.rawValue)).tag($0) }
                    }.labelsHidden().fixedSize().disabled(!model.editable)
                }
            }
        }
        .overlay { if !loaded { ProgressView() } }
        .task {
            guard merging, let folder = job.options.parent else { loaded = true; return }
            let paths = files.map(\.path)
            let found = await Task.detached { () -> [String: (size: UInt64, date: Date)] in
                var result = [String: (size: UInt64, date: Date)]()
                for path in paths {
                    let url = folder.appendingPathComponent(path)
                    guard Extraction.itemExists(url) else { continue }
                    let info = try? FileManager.default.attributesOfItem(atPath: url.path)
                    result[path] = ((info?[.size] as? NSNumber)?.uint64Value ?? 0, info?[.modificationDate] as? Date ?? .distantFuture)
                }
                return result
            }.value
            existing = found
            loaded = true
        }
    }

    private func action(_ item: PreviewNode, _ found: (size: UInt64, date: Date)?) -> (String, Color) {
        guard let found else { return ("Create", .green) }
        switch model.job.options.choices[item.path] ?? model.job.options.rule {
        case .keep, .new: return ("Rename", .blue)
        case .skip: return ("Skip", .secondary)
        case .replace: return ("Overwrite", .red)
        case .newer: return found.date >= (item.member?.date ?? .distantPast) ? ("Skip", .secondary) : ("Overwrite", .red)
        case .different: return found.size != item.bytes ? ("Overwrite", .red) : ("Replace if different", .orange)
        }
    }
}

struct CommandList: View {
    @ObservedObject var model: Workspace
    @State private var query = ""
    @State private var selected: Tool?
    @FocusState private var focused: Bool

    private var results: [Tool] {
        Tool.allCases.filter { tool in
            tool != .shortcuts && model.enabled(tool) &&
            (query.isEmpty || tr(tool.rawValue).localizedCaseInsensitiveContains(query) ||
             tool.rawValue.localizedCaseInsensitiveContains(query) || tool.key.contains(query))
        }
    }

    var body: some View {
        let tools = results
        TextField(tr("Search commands or shortcuts"), text: $query).textFieldStyle(.roundedBorder).focused($focused)
            .onAppear { focused = true; selected = tools.first }
            .onChange(of: query) { selected = results.first }
            .onSubmit { if let tool = selected ?? results.first { run(tool) } }
            .onKeyPress(.downArrow) { move(1) }
            .onKeyPress(.upArrow) { move(-1) }
        ScrollViewReader { reader in
            List(tools, selection: $selected) { tool in
                HStack { Text(tr(tool.rawValue)); Spacer(); Text(tool.key).foregroundStyle(.secondary) }
                    .contentShape(Rectangle()).onTapGesture { run(tool) }.tag(tool)
                    .foregroundStyle(model.enabled(tool) ? .primary : .secondary)
                    .accessibilityElement(children: .combine).accessibilityAddTraits(.isButton).accessibilityAction { run(tool) }
            }
            .onChange(of: selected) { if let selected { reader.scrollTo(selected) } }
        }
        .overlay { if tools.isEmpty { Text(tr("Nothing found.")).foregroundStyle(.secondary) } }
    }

    private func move(_ step: Int) -> KeyPress.Result {
        let tools = results
        guard !tools.isEmpty else { return .ignored }
        let index = selected.flatMap { tools.firstIndex(of: $0) } ?? -1
        selected = tools[min(tools.count - 1, max(0, index + step))]
        return .handled
    }

    private func run(_ tool: Tool) {
        guard model.enabled(tool) else { return }
        model.sheet = nil
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.25) { model.perform(tool) }
    }
}
