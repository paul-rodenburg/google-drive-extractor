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
    enum Page: Hashable { case start, queue, saved, history, results, job(UUID) }
    enum Sheet: Identifiable {
        case exclusions, options, commands, filters, sort, thumbnails, viewer, duplicates, watch, drive, summary, report, sizes, lines, tour, diagnostics
        var id: String { String(describing: self) }
    }
    @Published var profile = Profile() { didSet { persistSoon() } }
    @Published var page = Page.start
    @Published var sheet: Sheet?
    @Published var previewItems = [PreviewNode]()
    @Published var duplicateGroups = [[String]]()
    @Published var plans = [UUID: MergePlan]() { didSet { statsCache = [:]; attentionCache = [:] } }
    @Published var previewRevision = 0
    @Published var expandAvailable = false
    @Published var allExpanded = false
    @Published var expandRequest = 0
    @Published var notesOpen = false
    @Published var activity: String?
    @Published var status = ""
    @Published var portion: Double?
    @Published var count = ""
    @Published var canCancel = false
    @Published var paused = false
    @Published var transfer: OperationCancellation?
    @Published var stopping = false
    @Published var running = Set<UUID>()
    // Every job in the current extraction, including the ones that have not started.
    @Published var locked = Set<UUID>()
    @Published var notices = [Notice]()
    @Published var results: TransferResult?
    @Published var reveal: String?
    @Published var renaming: PreviewNode?
    @Published var updateAvailable = false
    let progress = TransferProgress()
    var summary: (id: UUID, proceed: Bool)?
    var report = [TransferRecord]()
    var lines = (title: "", rows: [String](), note: "")
    var statsCache = [UUID: (filter: ReviewFilter, checked: Set<String>, stats: SelectionStats)]()
    var attentionCache = [UUID: [String]]()
    var appCommand: ((Tool) -> Void)?
    @Published var undoPaths = [UUID: [[String: String]]]()
    @Published var afterQueue = ""
    @Published var searchFocus = false
    @Published var advanced = UserDefaults.standard.bool(forKey: "advanced") {
        didSet { UserDefaults.standard.set(advanced, forKey: "advanced") }
    }
    @Published var language = UserDefaults.standard.string(forKey: "language") ?? "en" {
        didSet { UserDefaults.standard.set(language, forKey: "language"); previewRevision += 1 }
    }
    @AppStorage("includeSubfolders") var includeSubfolders = true
    @AppStorage("previewMode") var previewMode = PreviewMode.automatic
    @AppStorage("outputFolder") private(set) var defaultFolder = ""
    @AppStorage("preserveDates") var preserveDates = true
    @AppStorage("openWhenDone") var openWhenDone = false
    @AppStorage("theme") var theme = AppTheme.system
    @AppStorage("group") var group = true
    @AppStorage("exclude") var exclude = ""
    @AppStorage("restore") var restore = true
    @AppStorage("workers") var workers = 2
    @AppStorage("parallel") var parallel = 1
    @AppStorage("performance") var performance = "Balanced"
    @AppStorage("readBack") var readBack = false
    @AppStorage("keepAwake") var keepAwake = false
    @AppStorage("continueQueue") var continueQueue = false
    @AppStorage("waitDrives") var waitDrives = true
    @AppStorage("battery") var battery = false
    @AppStorage("photoDates") var photoDates = false
    @AppStorage("cleanupHours") var cleanupHours = 0
    @AppStorage("notify") var notify = false
    @AppStorage("trash") var trash = false
    @AppStorage("watchDownloads") var watchDownloads = false

    weak var window: NSWindow?
    var operationEnded: (() -> Void)?
    var preferencesChanged: (() -> Void)?
    var settings: (() -> Void)?
    var cancellation: OperationCancellation?
    var initialized = false
    var pendingImports: [URL] = []
    var panelOpen = false
    var closing = false
    var saveTask: Task<Void, Never>?
    var automation: Timer?
    var downloadBaseline: Set<String>?
    var pendingRule: WatchRule?
    var batchID = UUID().uuidString
    var notificationTask: Task<Void, Never>?
    var busy: Bool { cancellation != nil }
    var extracting: Bool { transfer != nil }
    var working: Bool { busy || extracting }
    var available: Bool { !busy && !panelOpen && !closing }
    var editable: Bool { available && activeID.map { !locked.contains($0) } == true }
    var activeID: UUID? { if case let .job(id) = page { return id }; return nil }
    var plan: MergePlan { activeID.flatMap { plans[$0] } ?? .empty }
    var job: Job {
        get { profile.jobs.first { $0.id == activeID } ?? Job(name: "", sources: [], options: OutputOptions()) }
        set {
            guard let index = profile.jobs.firstIndex(where: { $0.id == newValue.id }) else { return }
            var value = newValue
            let old = profile.jobs[index]
            if old.options != value.options || old.checked != value.checked || old.paths != value.paths {
                value.completed = nil
                value.finished = nil
                value.error = nil
            }
            profile.jobs[index] = value
        }
    }
    func isSaved(_ job: Job) -> Bool { job.checkpoint != nil && !locked.contains(job.id) }
    func isPending(_ job: Job) -> Bool {
        job.completed == nil && job.checkpoint == nil && !locked.contains(job.id) && plans[job.id]?.root.children.isEmpty != true
    }
    var pending: [Job] { profile.jobs.filter { isPending($0) && $0.schedule == nil }.sorted { $0.priority > $1.priority } }

    func attention(_ id: UUID) -> [String] {
        if let cached = attentionCache[id] { return cached }
        guard let plan = plans[id] else { return [] }
        let found = plan.archives.flatMap(\.warnings) + [plan.gap].compactMap { $0 }
        attentionCache[id] = found
        return found
    }

    func state(_ job: Job) -> JobState {
        if running.contains(job.id) { return paused ? .paused : .extracting }
        if locked.contains(job.id) { return .waiting }
        if job.checkpoint != nil { return .saved }
        if job.completed != nil { return .extracted }
        if job.error != nil { return .failed }
        if plans[job.id]?.root.children.isEmpty == true { return .empty }
        if job.schedule != nil { return .scheduled }
        return attention(job.id).isEmpty ? .queued : .attention
    }

    func stats(_ job: Job) -> SelectionStats {
        if let cached = statsCache[job.id], cached.filter == job.filter, cached.checked == job.checked { return cached.stats }
        var result = SelectionStats()
        guard let plan = plans[job.id] else {
            result.bytes = job.sources.reduce(0) { $0 &+ $1.size }
            return result
        }
        for item in plan.leaves {
            result.total += 1
            result.longest = max(result.longest, item.path.utf8.count)
            let checked = job.checked.contains(item.path)
            if checked { result.checked += 1; result.bytes += item.bytes }
            if job.filter.matches(item) {
                result.matching += 1
                if checked { result.matchingChecked += 1 }
            }
        }
        statsCache[job.id] = (job.filter, job.checked, result)
        return result
    }

    func planned(_ job: Job) -> UInt64 {
        if job.checked.isEmpty, let plan = plans[job.id] { return plan.root.bytes }
        return stats(job).bytes
    }

    var destination: URL? {
        guard let first = plan.archives.first else { return nil }
        return try? job.options.target(first)
    }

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
        panel.prompt = tr(label)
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
            if self.editable { self.job.options.parent = folder }
        }
    }

    func resetDefault() {
        defaultFolder = ""
        if editable { job.options.parent = nil }
    }

    func run<Value: Sendable>(_ title: String, initial: String, failure: String,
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

                }
            }
            operationEnded?()
            drainImports()
        }
    }

    func cancel() {
        cancellation?.cancel()
        canCancel = false
        if busy { activity = "Canceling…" }
    }

    // Closing keeps the extracted files of unfinished jobs so they can be resumed.
    func close() {
        closing = true
        cancel()
        if extracting { saveForLater() }
    }

    func didClose() { closing = false }

    func alert(_ title: String, _ message: String, action: String? = nil, parent: NSWindow? = nil,
               onAction: (() -> Void)? = nil) {
        let alert = NSAlert()
        alert.messageText = tr(title)
        if message.count > 650 {
            let scroll = NSTextView.scrollableTextView()
            scroll.frame.size = NSSize(width: 440, height: 190)
            if let text = scroll.documentView as? NSTextView {
                text.string = trm(message)
                text.isEditable = false
                text.font = NSFont.systemFont(ofSize: NSFont.systemFontSize)
                text.textContainerInset = NSSize(width: 4, height: 8)
            }
            alert.accessoryView = scroll
        } else {
            alert.informativeText = trm(message)
        }
        if let action { alert.addButton(withTitle: tr(action)) }
        let close = alert.addButton(withTitle: tr(action == nil ? "Close" : "Cancel"))
        if action != nil { close.keyEquivalent = "\u{1b}" }
        panelOpen = true
        let complete: (NSApplication.ModalResponse) -> Void = { [weak self] response in
            self?.panelOpen = false
            if action != nil, response == .alertFirstButtonReturn { onAction?() }
            self?.drainImports()
        }
        if let window = parent ?? window, window.isVisible {
            alert.beginSheetModal(for: window.attachedSheet ?? window, completionHandler: complete)
        } else {
            complete(alert.runModal())
        }
    }

    func show(_ notice: Notice, seconds: Double? = nil) {
        notices.removeAll { $0.id == notice.id }
        notices.append(notice)
        guard let seconds else { return }
        Task {
            try? await Task.sleep(for: .seconds(seconds))
            notices.removeAll { $0.id == notice.id }
        }
    }

    func help() {
        guard available else { return }
        sheet = .tour
    }
}
