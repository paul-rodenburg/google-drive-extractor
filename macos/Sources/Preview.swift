import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct PreviewOutline: NSViewRepresentable {
    @ObservedObject var workspace: Workspace

    func makeCoordinator() -> Coordinator { Coordinator(workspace) }

    func makeNSView(context: Context) -> NSScrollView {
        let outline = NSOutlineView()
        outline.style = .inset
        outline.usesAlternatingRowBackgroundColors = true
        outline.columnAutoresizingStyle = .firstColumnOnlyAutoresizingStyle
        outline.rowHeight = 24
        outline.allowsColumnReordering = false
        outline.allowsMultipleSelection = true
        outline.setDraggingSourceOperationMask(.copy, forLocal: false)
        outline.setDraggingSourceOperationMask([], forLocal: true)
        for (id, label, width, minimum) in [("name", "Name", 300.0, 130.0),
                                           ("source", "Source", 92.0, 65.0),
                                           ("size", "Size", 82.0, 60.0)] {
            let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier(id))
            column.title = label
            column.width = width
            column.minWidth = minimum
            outline.addTableColumn(column)
        }
        outline.outlineTableColumn = outline.tableColumns.first
        outline.delegate = context.coordinator
        outline.dataSource = context.coordinator
        outline.target = context.coordinator
        outline.doubleAction = #selector(Coordinator.showDetails(_:))
        outline.setAccessibilityLabel("Combined preview")

        let scroll = NSScrollView()
        scroll.borderType = .bezelBorder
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
    final class Coordinator: NSObject, NSOutlineViewDataSource, NSOutlineViewDelegate {
        let workspace: Workspace
        private var plan = MergePlan.empty
        private var revision = -1
        private var applying = false
        private var lastRequest = 0

        init(_ workspace: Workspace) { self.workspace = workspace }

        func update(_ outline: NSOutlineView) {
            if revision != workspace.previewRevision {
                applying = true
                revision = workspace.previewRevision
                lastRequest = workspace.expandRequest
                plan = workspace.plan
                outline.collapseItem(nil, collapseChildren: true)
                outline.reloadData()
                switch workspace.previewMode {
                case .automatic:
                    for folder in plan.root.children.filter({ !$0.children.isEmpty }).prefix(3) { outline.expandItem(folder) }
                case .expanded: outline.expandItem(nil, expandChildren: true)
                case .collapsed: break
                }
                applying = false
                publishExpansion(outline)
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

        private func publishExpansion(_ outline: NSOutlineView) {
            let expandable = plan.folders.filter { !$0.children.isEmpty }
            let available = !expandable.isEmpty
            let all = available && expandable.allSatisfy { outline.isItemExpanded($0) }
            let revision = revision
            DispatchQueue.main.async { [weak self] in
                guard let self, self.workspace.previewRevision == revision else { return }
                if self.workspace.expandAvailable != available { self.workspace.expandAvailable = available }
                if self.workspace.allExpanded != all { self.workspace.allExpanded = all }
            }
        }

        func outlineViewItemDidExpand(_ notification: Notification) {
            if !applying, let outline = notification.object as? NSOutlineView { publishExpansion(outline) }
        }

        func outlineViewItemDidCollapse(_ notification: Notification) { outlineViewItemDidExpand(notification) }

        func outlineView(_ outlineView: NSOutlineView, numberOfChildrenOfItem item: Any?) -> Int {
            ((item as? PreviewNode) ?? plan.root).children.count
        }

        func outlineView(_ outlineView: NSOutlineView, child index: Int, ofItem item: Any?) -> Any {
            ((item as? PreviewNode) ?? plan.root).children[index]
        }

        func outlineView(_ outlineView: NSOutlineView, isItemExpandable item: Any) -> Bool {
            (item as? PreviewNode)?.children.isEmpty == false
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
            return PreviewFilePromise(item: node, plan: plan, preserveDates: workspace.preserveDates).provider()
        }

        func outlineView(_ outlineView: NSOutlineView, viewFor column: NSTableColumn?, item: Any) -> NSView? {
            guard let node = item as? PreviewNode, let id = column?.identifier else { return nil }
            let existing = outlineView.makeView(withIdentifier: id, owner: nil) as? NSTableCellView
            let cell = existing ?? makeCell(id)
            cell.toolTip = node.detail(plan.archives)
            switch id.rawValue {
            case "name":
                cell.textField?.stringValue = node.name
                let ext = (node.name as NSString).pathExtension
                let type = node.folder ? UTType.folder : UTType(filenameExtension: ext) ?? .data
                cell.imageView?.image = NSWorkspace.shared.icon(for: type)
            case "source":
                cell.textField?.stringValue = node.sourceLabel
            default:
                cell.textField?.stringValue = fileSize(node.bytes)
            }
            return cell
        }

        private func makeCell(_ id: NSUserInterfaceItemIdentifier) -> NSTableCellView {
            let cell = NSTableCellView()
            cell.identifier = id
            let text = NSTextField(labelWithString: "")
            text.lineBreakMode = .byTruncatingTail
            text.translatesAutoresizingMaskIntoConstraints = false
            cell.addSubview(text)
            cell.textField = text
            var leading = cell.leadingAnchor
            if id.rawValue == "name" {
                let icon = NSImageView()
                icon.imageScaling = .scaleProportionallyDown
                icon.translatesAutoresizingMaskIntoConstraints = false
                cell.addSubview(icon)
                cell.imageView = icon
                NSLayoutConstraint.activate([
                    icon.leadingAnchor.constraint(equalTo: cell.leadingAnchor, constant: 2),
                    icon.centerYAnchor.constraint(equalTo: cell.centerYAnchor),
                    icon.widthAnchor.constraint(equalToConstant: 16),
                    icon.heightAnchor.constraint(equalToConstant: 16)
                ])
                leading = icon.trailingAnchor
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

        @objc func showDetails(_ outline: NSOutlineView) {
            guard workspace.available, outline.clickedRow >= 0,
                  let node = outline.item(atRow: outline.clickedRow) as? PreviewNode else { return }
            if !node.children.isEmpty {
                if outline.isItemExpanded(node) { outline.collapseItem(node) }
                else { outline.expandItem(node) }
            } else {
                workspace.alert(node.name, node.detail(plan.archives) + "\n\n" + fileSize(node.bytes))
            }
        }
    }
}
