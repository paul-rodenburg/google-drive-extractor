import AppKit
import SwiftUI
import UniformTypeIdentifiers

private final class PreviewTable: NSOutlineView {
    weak var model: Workspace?
    override func keyDown(with event: NSEvent) {
        if event.keyCode == 49 {
            if let model, model.editable, selectedRow >= 0, let item = item(atRow: selectedRow) as? PreviewNode { model.select(item) }
        } else if let shortcut = Shortcut(event), let tool = Shortcuts.owner(shortcut) { model?.perform(tool) }
        else { super.keyDown(with: event) }
    }
}

// Keeps every column inside the pane when it gets narrower.
private final class PreviewScroll: NSScrollView {
    private var width = CGFloat(0)
    override func tile() {
        super.tile()
        guard contentView.bounds.width != width else { return }
        width = contentView.bounds.width
        (documentView as? NSOutlineView)?.sizeToFit()
    }
}

struct PreviewOutline: NSViewRepresentable {
    @ObservedObject var workspace: Workspace

    func makeCoordinator() -> Coordinator { Coordinator(workspace) }

    func makeNSView(context: Context) -> NSScrollView {
        let outline = PreviewTable()
        outline.model = workspace
        outline.style = .inset
        outline.usesAlternatingRowBackgroundColors = false
        outline.columnAutoresizingStyle = .firstColumnOnlyAutoresizingStyle
        outline.rowHeight = 29
        outline.allowsColumnReordering = false
        outline.allowsMultipleSelection = true
        outline.setDraggingSourceOperationMask(.copy, forLocal: false)
        outline.setDraggingSourceOperationMask([], forLocal: true)
        for (id, label, width, minimum) in [("name", "Name", 300.0, 130.0),
                                           ("source", "Source", 88.0, 74.0),
                                           ("size", "Size", 74.0, 60.0)] {
            let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier(id))
            column.title = tr(label)
            column.width = width
            column.minWidth = minimum
            outline.addTableColumn(column)
        }
        outline.outlineTableColumn = outline.tableColumns.first
        outline.delegate = context.coordinator
        outline.dataSource = context.coordinator
        outline.target = context.coordinator
        outline.doubleAction = #selector(Coordinator.showDetails(_:))
        let menu = NSMenu()
        for title in ["Preview", "Rename", "Move…", "Exclude", "Copy relative path", "Copy output path", "Extract this item"] {
            let item = menu.addItem(withTitle: tr(title), action: #selector(Coordinator.contextAction(_:)), keyEquivalent: "")
            item.representedObject = title
            item.target = context.coordinator
        }
        menu.autoenablesItems = true
        outline.menu = menu
        context.coordinator.outline = outline
        outline.setAccessibilityLabel(tr("Extraction preview"))

        let scroll = PreviewScroll()
        scroll.borderType = .noBorder
        scroll.hasVerticalScroller = true
        scroll.hasHorizontalScroller = true
        scroll.autohidesScrollers = true
        scroll.documentView = outline
        return scroll
    }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        guard let outline = scroll.documentView as? NSOutlineView else { return }
        context.coordinator.update(outline)
    }

    @MainActor
    final class Coordinator: NSObject, NSOutlineViewDataSource, NSOutlineViewDelegate, NSTextFieldDelegate, NSMenuItemValidation {
        let workspace: Workspace
        private var plan = MergePlan.empty
        private var revision = -1
        weak var outline: NSOutlineView?
        private var filter = ReviewFilter()
        private var checked = Set<String>()
        private var visible = [ObjectIdentifier: [PreviewNode]]()
        private var applying = false
        private var lastRequest = 0
        private var renaming: PreviewNode?

        init(_ workspace: Workspace) { self.workspace = workspace }

        func update(_ outline: NSOutlineView) {
            let job = workspace.job
            outline.rowHeight = UserDefaults.standard.bool(forKey: "compact") ? 22 : 29
            if revision != workspace.previewRevision || filter != job.filter {
                applying = true
                for (column, title) in zip(outline.tableColumns, ["Name","Source","Size"]) { column.title = tr(title) }
                for item in outline.menu?.items ?? [] { if let title = item.representedObject as? String { item.title = tr(title) } }
                revision = workspace.previewRevision
                lastRequest = workspace.expandRequest
                plan = workspace.plan
                checked = job.checked
                filter = job.filter
                visible.removeAll()
                if filter.active { _ = buildFilter(plan.root) }
                outline.collapseItem(nil, collapseChildren: true)
                outline.reloadData()
                if filter.filtering { outline.expandItem(nil, expandChildren: true) }
                else if let saved = job.expanded {
                    for folder in plan.folders where saved.contains(folder.path) { outline.expandItem(folder) }
                } else {
                switch workspace.previewMode {
                case .automatic:
                    for folder in plan.root.children.filter({ !$0.children.isEmpty }).prefix(3) { outline.expandItem(folder) }
                case .expanded: outline.expandItem(nil, expandChildren: true)
                case .collapsed: break
                }
                }
                applying = false
                publishExpansion(outline)
            }
            if job.checked != checked {
                checked = job.checked
                for row in 0..<outline.numberOfRows {
                    if let cell = outline.view(atColumn: 0, row: row, makeIfNecessary: false) as? PreviewCell,
                       let node = outline.item(atRow: row) as? PreviewNode { updateCheck(cell, node) }
                }
            }
            if let path = workspace.reveal {
                DispatchQueue.main.async { [self] in
                    guard workspace.reveal == path else { return }
                    workspace.reveal = nil
                    reveal(path, in: outline)
                }
            }
            if let node = workspace.renaming {
                DispatchQueue.main.async { [self] in
                    guard workspace.renaming === node else { return }
                    workspace.renaming = nil
                    beginRename(node, in: outline)
                }
            }
            if workspace.expandRequest != lastRequest {
                lastRequest = workspace.expandRequest
                applying = true
                if !workspace.allExpanded { outline.expandItem(nil, expandChildren: true) }
                else { outline.collapseItem(nil, collapseChildren: true) }
                applying = false
                publishExpansion(outline)
            }
        }

        private func reveal(_ path: String, in outline: NSOutlineView) {
            var node = plan.root
            while node.path != path {
                guard let next = children(of: node).first(where: { $0.path == path || path.hasPrefix($0.path + "/") }) else { break }
                if next.path != path { outline.expandItem(next) }
                node = next
            }
            let row = outline.row(forItem: node)
            guard row >= 0 else { return }
            outline.selectRowIndexes([row], byExtendingSelection: false)
            outline.scrollRowToVisible(row)
            outline.window?.makeFirstResponder(outline)
        }

        // Renames in place, like Finder. Escape keeps the old name.
        private func beginRename(_ node: PreviewNode, in outline: NSOutlineView) {
            let row = outline.row(forItem: node)
            guard row >= 0, workspace.editable else { return }
            outline.scrollRowToVisible(row)
            guard let field = (outline.view(atColumn: 0, row: row, makeIfNecessary: true) as? PreviewCell)?.textField else { return }
            renaming = node
            field.stringValue = node.name
            field.isEditable = true
            field.drawsBackground = true
            field.backgroundColor = .textBackgroundColor
            field.delegate = self
            outline.window?.makeFirstResponder(field)
            let stem = node.folder ? node.name : (node.name as NSString).deletingPathExtension
            field.currentEditor()?.selectedRange = NSRange(location: 0, length: (stem as NSString).length)
        }

        func control(_ control: NSControl, textView: NSTextView, doCommandBy command: Selector) -> Bool {
            guard command == #selector(NSResponder.cancelOperation(_:)) else { return false }
            if let renaming { textView.string = renaming.name }
            control.window?.makeFirstResponder(outline)
            return true
        }

        func controlTextDidEndEditing(_ notification: Notification) {
            guard let field = notification.object as? NSTextField, let node = renaming else { return }
            renaming = nil
            field.isEditable = false
            field.drawsBackground = false
            field.delegate = nil
            let name = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
            field.stringValue = title(node)
            guard !name.isEmpty, name != node.name else { return }
            guard (try? validParts(name).count) == 1 else {
                workspace.alert("Rename", "Choose a valid filename.")
                return
            }
            let parent = (node.path as NSString).deletingLastPathComponent
            workspace.move(node, to: parent.isEmpty ? name : parent + "/" + name)
        }

        private func title(_ node: PreviewNode) -> String {
            node.folder ? "\(node.name)  ·  \(amount(node.fileCount, "file"))" : node.name
        }

        private func publishExpansion(_ outline: NSOutlineView) {
            let expandable = plan.folders.filter { !$0.children.isEmpty }
            let available = !expandable.isEmpty
            let all = available && expandable.allSatisfy { outline.isItemExpanded($0) }
            let revision = revision
            let open = Set(expandable.filter { outline.isItemExpanded($0) }.map(\.path))
            DispatchQueue.main.async { [weak self] in
                guard let self, self.workspace.previewRevision == revision else { return }
                if !self.filter.filtering && self.workspace.job.expanded != open { self.workspace.job.expanded = open }
                if self.workspace.expandAvailable != available { self.workspace.expandAvailable = available }
                if self.workspace.allExpanded != all { self.workspace.allExpanded = all }
            }
        }

        func outlineViewItemDidExpand(_ notification: Notification) {
            if !applying, let outline = notification.object as? NSOutlineView { publishExpansion(outline) }
        }

        func outlineViewItemDidCollapse(_ notification: Notification) { outlineViewItemDidExpand(notification) }

        func outlineView(_ outlineView: NSOutlineView, numberOfChildrenOfItem item: Any?) -> Int {
            children(of: (item as? PreviewNode) ?? plan.root).count
        }

        func outlineView(_ outlineView: NSOutlineView, child index: Int, ofItem item: Any?) -> Any {
            children(of: (item as? PreviewNode) ?? plan.root)[index]
        }

        func outlineView(_ outlineView: NSOutlineView, isItemExpandable item: Any) -> Bool {
            guard let node = item as? PreviewNode else { return false }
            return !children(of: node).isEmpty
        }

        func outlineView(_ outlineView: NSOutlineView, pasteboardWriterForItem item: Any) -> NSPasteboardWriting? {
            guard workspace.available, let node = item as? PreviewNode else { return nil }
            let selected = outlineView.selectedRowIndexes
            let row = outlineView.row(forItem: node)
            if row >= 0 && selected.contains(row) {
                var parent = outlineView.parent(forItem: node)
                while let ancestor = parent {
                    let parentRow = outlineView.row(forItem: ancestor)
                    if parentRow >= 0 && selected.contains(parentRow) { return nil }
                    parent = outlineView.parent(forItem: ancestor)
                }
            }
            let selection = selected.count <= 1 && checked.count > 1 && node.leaves.contains { checked.contains($0.path) }
            return PreviewFilePromise(item: node, plan: plan, preserveDates: workspace.job.options.dates,
                                      checked: selection ? checked : [], name: workspace.job.options.name).provider()
        }

        func outlineView(_ outlineView: NSOutlineView, viewFor column: NSTableColumn?, item: Any) -> NSView? {
            guard let node = item as? PreviewNode, let id = column?.identifier else { return nil }
            let existing = outlineView.makeView(withIdentifier: id, owner: nil) as? PreviewCell
            let cell = existing ?? makeCell(id)
            cell.toolTip = node.detail(plan.archives)
            switch id.rawValue {
            case "name":
                if node !== renaming { cell.textField?.stringValue = title(node) }
                updateCheck(cell, node)
                let ext = (node.name as NSString).pathExtension
                let type = node.folder ? UTType.folder : UTType(filenameExtension: ext) ?? .data
                cell.imageView?.image = NSWorkspace.shared.icon(for: type)
            case "source":
                cell.textField?.stringValue = node.sourceLabel
                cell.badge.layer?.backgroundColor = SourceColor.badge(node.sources.count == 1 ? node.sources.first : nil).cgColor
            default:
                cell.textField?.stringValue = fileSize(node.bytes)
            }
            return cell
        }

        private func makeCell(_ id: NSUserInterfaceItemIdentifier) -> PreviewCell {
            let cell = PreviewCell()
            cell.identifier = id
            let text = NSTextField(labelWithString: "")
            text.lineBreakMode = .byTruncatingTail
            text.translatesAutoresizingMaskIntoConstraints = false
            cell.addSubview(text)
            cell.textField = text
            var leading = cell.leadingAnchor
            if id.rawValue == "name" {
                let button = cell.check
                button.allowsMixedState = true
                button.target = self
                button.action = #selector(toggle(_:))
                button.translatesAutoresizingMaskIntoConstraints = false
                button.setContentHuggingPriority(.required, for: .horizontal)
                button.setContentCompressionResistancePriority(.required, for: .horizontal)
                cell.addSubview(button)
                let icon = NSImageView()
                icon.imageScaling = .scaleProportionallyDown
                icon.translatesAutoresizingMaskIntoConstraints = false
                cell.addSubview(icon)
                cell.imageView = icon
                NSLayoutConstraint.activate([
                    button.leadingAnchor.constraint(equalTo: cell.leadingAnchor),
                    button.centerYAnchor.constraint(equalTo: cell.centerYAnchor),
                    icon.leadingAnchor.constraint(equalTo: button.trailingAnchor, constant: 6),
                    icon.centerYAnchor.constraint(equalTo: cell.centerYAnchor),
                    icon.widthAnchor.constraint(equalToConstant: 16),
                    icon.heightAnchor.constraint(equalToConstant: 16)
                ])
                leading = icon.trailingAnchor
            } else if id.rawValue == "source" {
                let badge = cell.badge
                badge.wantsLayer = true
                badge.layer?.cornerRadius = 5
                badge.translatesAutoresizingMaskIntoConstraints = false
                cell.addSubview(badge, positioned: .below, relativeTo: text)
                text.textColor = .white
                text.font = NSFont.systemFont(ofSize: 11, weight: .semibold)
                NSLayoutConstraint.activate([
                    text.leadingAnchor.constraint(equalTo: cell.leadingAnchor, constant: 8),
                    text.trailingAnchor.constraint(lessThanOrEqualTo: cell.trailingAnchor, constant: -8),
                    text.centerYAnchor.constraint(equalTo: cell.centerYAnchor),
                    badge.leadingAnchor.constraint(equalTo: text.leadingAnchor, constant: -6),
                    badge.trailingAnchor.constraint(equalTo: text.trailingAnchor, constant: 6),
                    badge.topAnchor.constraint(equalTo: text.topAnchor, constant: -2),
                    badge.bottomAnchor.constraint(equalTo: text.bottomAnchor, constant: 2)
                ])
                return cell
            } else {
                text.textColor = .secondaryLabelColor
                text.font = NSFont.systemFont(ofSize: 12)
                if id.rawValue == "size" { text.alignment = .right }
            }
            NSLayoutConstraint.activate([
                text.leadingAnchor.constraint(equalTo: leading, constant: 5),
                text.trailingAnchor.constraint(equalTo: cell.trailingAnchor, constant: -5),
                text.centerYAnchor.constraint(equalTo: cell.centerYAnchor)
            ])
            return cell
        }

        private func buildFilter(_ node: PreviewNode) -> Bool {
            if node.children.isEmpty { return filter.matches(node) }
            let items = node.children.filter(buildFilter)
            visible[ObjectIdentifier(node)] = filter.sorted(items)
            return !items.isEmpty
        }

        private func children(of node: PreviewNode) -> [PreviewNode] {
            visible[ObjectIdentifier(node)] ?? node.children
        }

        private func updateCheck(_ cell: PreviewCell, _ node: PreviewNode) {
            let leaves = filter.active ? node.leaves.filter(filter.matches) : node.leaves
            let count = leaves.filter { checked.contains($0.path) }.count
            cell.check.state = count == 0 ? .off : count == leaves.count ? .on : .mixed
            cell.check.setAccessibilityLabel(node.name)
        }

        @objc func toggle(_ button: NSButton) {
            guard let outline, let node = outline.item(atRow: outline.row(for: button)) as? PreviewNode else { return }
            guard workspace.editable else {
                if let cell = button.superview as? PreviewCell { updateCheck(cell, node) }
                return
            }
            if filter.active {
                let paths = Set(node.leaves.filter(filter.matches).map(\.path))
                if paths.isSubset(of: checked) { workspace.job.checked.subtract(paths) }
                else { workspace.job.checked.formUnion(paths) }
            } else { workspace.select(node) }
        }

        func outlineViewSelectionDidChange(_ notification: Notification) {
            guard !applying, let outline else { return }
            workspace.previewItems = outline.selectedRowIndexes.compactMap { outline.item(atRow: $0) as? PreviewNode }
        }

        func validateMenuItem(_ item: NSMenuItem) -> Bool {
            guard let outline, outline.clickedRow >= 0, workspace.available else { return false }
            switch item.representedObject as? String {
            case "Preview": return (outline.item(atRow: outline.clickedRow) as? PreviewNode)?.folder == false
            case "Rename", "Move…", "Exclude": return workspace.editable
            case "Extract this item": return workspace.editable && !workspace.extracting
            default: return true
            }
        }

        @objc func contextAction(_ sender: NSMenuItem) {
            guard let outline, workspace.available, outline.clickedRow >= 0,
                  let node = outline.item(atRow: outline.clickedRow) as? PreviewNode else { return }
            switch sender.representedObject as? String {
            case "Preview": workspace.view([node])
            case "Rename": beginRename(node, in: outline)
            case "Move…": workspace.move(node)
            case "Exclude":
                let removed = Set(node.leaves.map(\.path))
                workspace.edit(plan.mapping { removed.contains($0.path) ? nil : $0.path })
            case "Extract this item":
                workspace.job.checked = Set(node.leaves.map(\.path))
                workspace.extract()
            default:
                let path = sender.representedObject as? String == "Copy output path"
                    ? workspace.destination?.appendingPathComponent(node.path).path : nil
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(path ?? node.path, forType: .string)
            }
        }

        @objc func showDetails(_ outline: NSOutlineView) {
            guard workspace.available, outline.clickedRow >= 0,
                  let node = outline.item(atRow: outline.clickedRow) as? PreviewNode else { return }
            if !node.children.isEmpty {
                if outline.isItemExpanded(node) { outline.collapseItem(node) }
                else { outline.expandItem(node) }
            } else {
                workspace.view([node])
            }
        }
    }
}

final class PreviewCell: NSTableCellView {
    let check = NSButton(checkboxWithTitle: "", target: nil, action: nil)
    let badge = NSView()
}
