import AppKit
import SwiftUI
import UniformTypeIdentifiers

enum PreviewMode: String, CaseIterable, Identifiable {
    case automatic = "Automatic", collapsed = "Collapse all", expanded = "Expand all"
    var id: Self { self }
}

enum AppTheme: String, CaseIterable, Identifiable {
    case system = "System default", light = "Light", dark = "Dark"
    var id: Self { self }
}

@MainActor
final class Workspace: ObservableObject {
    @Published private(set) var plan = MergePlan.empty
    @Published private(set) var destination: URL?
    @Published private(set) var activity: String?
    @Published private(set) var status = ""
    @Published private(set) var portion: Double?
    @Published private(set) var count = ""
    @Published private(set) var canCancel = false
    @Published var previewRevision = 0
    @Published var expandAvailable = false
    @Published var allExpanded = false
    @Published var expandRequest = 0
    @Published var notesOpen = false

    @AppStorage("includeSubfolders") var includeSubfolders = true
    @AppStorage("previewMode") var previewMode = PreviewMode.automatic
    @AppStorage("outputFolder") private(set) var defaultFolder = ""
    @AppStorage("preserveDates") var preserveDates = true
    @AppStorage("openWhenDone") var openWhenDone = false
    @AppStorage("theme") var theme = AppTheme.system

    weak var window: NSWindow?
    var operationEnded: (() -> Void)?
    private var cancellation: OperationCancellation?
    private var outputOverride: URL?
    private var pendingImports: [URL] = []
    private var panelOpen = false
    private(set) var closing = false

    var busy: Bool { cancellation != nil }
    var available: Bool { !busy && !panelOpen && !closing }

    func applyTheme() {
        switch theme {
        case .system: NSApp.appearance = nil
        case .light: NSApp.appearance = NSAppearance(named: .aqua)
        case .dark: NSApp.appearance = NSAppearance(named: .darkAqua)
        }
    }

    private func pick(folders: Bool, label: String, _ completion: @escaping ([URL]) -> Void) {
        guard available else { return }
        let panel = NSOpenPanel()
        panel.canChooseDirectories = folders
        panel.canChooseFiles = !folders
        panel.allowsMultipleSelection = !folders
        panel.canCreateDirectories = folders
        panel.prompt = label
        if !folders { panel.allowedContentTypes = [.zip] }
        panel.directoryURL = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask).first
        panelOpen = true
        let finish: (NSApplication.ModalResponse) -> Void = { [weak self] response in
            self?.panelOpen = false
            if response == .OK { completion(panel.urls) }
            self?.drainImports()
        }
        if let parent = NSApp.keyWindow ?? window, parent.isVisible { panel.beginSheetModal(for: parent, completionHandler: finish) }
        else { panel.begin(completionHandler: finish) }
    }

    func chooseZIPs() { pick(folders: false, label: "Add ZIPs") { [weak self] in self?.importURLs($0) } }
    func chooseFolder() { pick(folders: true, label: "Add Folder") { [weak self] in self?.importURLs($0) } }

    func chooseOutput(asDefault: Bool) {
        pick(folders: true, label: asDefault ? "Set Default Location" : "Choose Location") { [weak self] urls in
            guard let self, let folder = urls.first else { return }
            if asDefault { self.defaultFolder = folder.path }
            else { self.outputOverride = folder }
            self.updateDestination()
        }
    }

    func resetDefault() {
        defaultFolder = ""
        updateDestination()
    }

    func updateDestination() {
        guard let first = plan.archives.first else { destination = nil; return }
        let configured = defaultFolder.isEmpty ? nil : URL(fileURLWithPath: defaultFolder, isDirectory: true)
        destination = Extraction.destination(in: outputOverride ?? configured ?? first.url.deletingLastPathComponent())
    }

    func importURLs(_ urls: [URL]) {
        guard !closing, !urls.isEmpty else { return }
        pendingImports.append(contentsOf: urls)
        drainImports()
    }

    private func drainImports() {
        guard available, !pendingImports.isEmpty else { return }
        let paths = pendingImports
        pendingImports.removeAll()
        let existing = plan.archives
        let recursive = includeSubfolders
        run("Building Preview", initial: "Checking ZIP files…", failure: "Could Not Build Preview") { token, report in
            try Extraction.scan(paths, existing: existing, recursive: recursive, cancellation: token) { path in
                report(path, nil, "")
            }
        } success: { [weak self] result in
            guard let self else { return }
            self.display(result.0)
            if !result.1.isEmpty {
                self.alert("Some Items Could Not Be Added", result.1.joined(separator: "\n\n"))
            }
        }
    }

    func remove(_ archive: ZIPArchive) {
        guard available else { return }
        let archives = plan.archives.filter { $0.url != archive.url }
        run("Updating Preview", initial: "Updating the merged tree…", failure: "Could Not Build Preview") { token, _ in
            try MergePlan.build(archives, check: token.check)
        } success: { [weak self] in self?.display($0) }
    }

    func cancelMerge() {
        guard available else { return }
        display(.empty)
    }

    private func display(_ next: MergePlan) {
        plan = next
        if next.archives.isEmpty { outputOverride = nil }
        previewRevision += 1
        updateDestination()
    }

    func extract() {
        guard available, let target = destination, !plan.archives.isEmpty else { return }
        let plan = self.plan
        let preserve = preserveDates
        run("Extracting Files", initial: "Preparing folders…", failure: "Extraction Stopped") { token, report in
            try Extraction.extract(plan, to: target, preserveDates: preserve, cancellation: token) { path, bytes, completed in
                let fraction = plan.root.bytes == 0 ? 1 : Double(bytes) / Double(plan.root.bytes)
                report(path, fraction, "\(completed.formatted()) of \(plan.fileCount.formatted()) files · \(fileSize(bytes))")
            }
        } success: { [weak self] _ in
            guard let self else { return }
            self.updateDestination()
            if self.openWhenDone { self.openFolder(target) }
            else {
                self.alert("Extraction Complete", "\(amount(plan.fileCount, "file")) saved to\n\(target.path)",
                           action: "Open Folder") { self.openFolder(target) }
            }
        }
    }

    private func openFolder(_ url: URL) {
        if !NSWorkspace.shared.open(url) {
            alert("Extraction Complete", "Could not open the folder. Your files are saved in\n\(url.path)")
        }
    }

    private func run<Value: Sendable>(_ title: String, initial: String, failure: String,
                                     work: @escaping @Sendable (OperationCancellation, @Sendable (String, Double?, String) -> Void) throws -> Value,
                                     success: @escaping (Value) -> Void) {
        let token = OperationCancellation()
        cancellation = token
        activity = title
        status = initial
        portion = nil
        count = ""
        canCancel = true

        let report: @Sendable (String, Double?, String) -> Void = { [weak self] status, portion, count in
            Task { @MainActor in
                guard let self, self.cancellation === token, self.canCancel else { return }
                self.status = status
                self.portion = portion
                self.count = count
            }
        }

        Task {
            let result = await Task.detached(priority: .userInitiated) { Result { try work(token, report) } }.value
            cancellation = nil
            activity = nil
            canCancel = false
            switch result {
            case .success(let value):
                if !closing { success(value) }
            case .failure(let error):
                if !(error is CancellationError) {
                    closing = false
                    alert(failure, error.localizedDescription)
                    if title == "Extracting Files" { updateDestination() }
                }
            }
            operationEnded?()
            drainImports()
        }
    }

    func cancel(closing: Bool = false) {
        if closing { self.closing = true }
        cancellation?.cancel()
        canCancel = false
        if busy { activity = "Canceling…" }
    }

    func didClose() { closing = false }

    func alert(_ title: String, _ message: String, action: String? = nil, parent: NSWindow? = nil,
               onAction: (() -> Void)? = nil) {
        let alert = NSAlert()
        alert.messageText = title
        if message.count > 650 {
            let scroll = NSTextView.scrollableTextView()
            scroll.frame.size = NSSize(width: 440, height: 190)
            if let text = scroll.documentView as? NSTextView {
                text.string = message
                text.isEditable = false
                text.font = NSFont.systemFont(ofSize: NSFont.systemFontSize)
                text.textContainerInset = NSSize(width: 4, height: 8)
            }
            alert.accessoryView = scroll
        } else {
            alert.informativeText = message
        }
        if let action { alert.addButton(withTitle: action) }
        let close = alert.addButton(withTitle: "Close")
        if action != nil { close.keyEquivalent = "\u{1b}" }
        panelOpen = true
        let complete: (NSApplication.ModalResponse) -> Void = { [weak self] response in
            self?.panelOpen = false
            if action != nil, response == .alertFirstButtonReturn { onAction?() }
            self?.drainImports()
        }
        if let window = parent ?? window, window.isVisible {
            alert.beginSheetModal(for: window, completionHandler: complete)
        } else {
            complete(alert.runModal())
        }
    }

    func help() {
        guard available else { return }
        alert("How It Works", """
        1. Add all ZIPs from one Google Drive download. Settings controls whether folder imports search subfolders.

        2. Expand folders to check the merged paths. Hover over an item to see its source ZIPs. Double-click a file for details. Remove ZIPs that belong to a different download.

        3. Drag files or folders from the preview to Finder, or choose a location and click Extract All to save the whole batch. Duplicate names get a number, as shown in the preview.

        The app restores paths stored in the ZIPs. Check that you have every part, including the last one.
        """)
    }
}
