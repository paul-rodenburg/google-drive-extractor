import Foundation

struct Stamp: Codable, Equatable {
    var url: URL
    var size: UInt64
    var modified: Date
    init(_ archive: ZIPArchive) {
        url = archive.url
        size = archive.size
        modified = archive.modified
    }
}

struct Job: Codable, Identifiable {
    var id = UUID()
    var name: String
    var sources: [Stamp]
    var paths = [String: String]()
    var checked = Set<String>()
    var expanded: Set<String>?
    var filter = ReviewFilter()
    var options: OutputOptions
    var priority = 1
    var schedule: Date?
    var completed: URL?
    var finished: Date?
    var checkpoint: UUID?
    var target: URL?
    var error: String?
    var urls: [URL] { sources.map(\.url) }
    var stage: URL? {
        guard let checkpoint, let target else { return nil }
        let parent = options.rule == .new ? target.deletingLastPathComponent() : target
        return parent.appendingPathComponent(".drive-\(checkpoint.uuidString)")
    }

    func reopen(_ token: OperationCancellation) throws -> MergePlan {
        let archives = try urls.map { try ZIPArchive.read($0, check: token.check) }
        guard !archives.isEmpty, archives.map(Stamp.init) == sources else {
            throw DriveError("A source ZIP has changed. Import it again.")
        }
        let plan = try MergePlan.build(archives, paths: paths, check: token.check)
        guard checked.isSubset(of: Set(plan.leaves.map(\.path))) else { throw DriveError("Selection could not be restored.") }
        return plan
    }
}

struct WatchRule: Codable, Identifiable {
    var id = UUID()
    var folder: URL
    var pattern: String
    var destination: URL?
    var known: Set<String>
}

struct Profile: Codable {
    var jobs = [Job]()
    var recent = [[URL]]()
    var history = [TransferRecord]()
    var presets = [String: OutputOptions]()
    var rules = [WatchRule]()
    var active: UUID?

    static var directory: URL {
        if UserDefaults.standard.bool(forKey: "portable") {
            return Bundle.main.bundleURL.deletingLastPathComponent().appendingPathComponent("Drive Extractor Profile")
        }
        return URL.applicationSupportDirectory.appendingPathComponent(Bundle.main.bundleIdentifier ?? "DriveExtractor")
    }

    static var location: URL { directory.appendingPathComponent("workspace.json") }

    func save() throws {
        try FileManager.default.createDirectory(at: Self.directory, withIntermediateDirectories: true)
        try JSONEncoder().encode(self).write(to: Self.location, options: .atomic)
    }
}

enum CLI {
    static let help = """
    DriveExtractor --verify ZIP_OR_FOLDER ...
    DriveExtractor --extract OUTPUT [options] ZIP_OR_FOLDER ...
    --merge keep|skip|replace|newer|different  --workers 1...8  --exclude "*.tmp;.DS_Store"
    --repair  --flatten  --deduplicate  --report FILE.csv  --no-dates  --read-back  --nested
    Replacement rules may overwrite existing files.
    """

    static func run(_ args: [String]) throws {
        if args == ["--help"] { print(help); return }
        guard args.count > 1 else { throw DriveError(help) }
        let verify = args[0] == "--verify"
        var options = OutputOptions()
        var exclude = ""
        var report: URL?
        var flat = false
        var dedup = false
        var portable = false
        var inputs = [URL]()
        var iterator = args.dropFirst(verify ? 1 : 2).makeIterator()
        func next() throws -> String {
            guard let value = iterator.next() else { throw DriveError(help) }
            return value
        }
        while let argument = iterator.next() {
            switch argument {
            case "--merge":
                let rules: [String: Conflict] = ["skip": .skip, "keep": .keep, "newer": .newer, "different": .different, "replace": .replace]
                guard let rule = rules[try next()] else { throw DriveError(help) }
                options.rule = rule
            case "--workers":
                guard let workers = Int(try next()), (1...8).contains(workers) else { throw DriveError(help) }
                options.workers = workers
            case "--exclude": exclude = try next()
            case "--report": report = URL(fileURLWithPath: try next())
            case "--flatten": flat = true
            case "--deduplicate": dedup = true
            case "--repair": portable = true
            case "--no-dates": options.dates = false
            case "--read-back": options.readBack = true
            case "--nested": options.nested = true
            default:
                guard !argument.hasPrefix("--") else { throw DriveError(help) }
                inputs.append(URL(fileURLWithPath: argument))
            }
        }
        guard !inputs.isEmpty else { throw DriveError(help) }
        let token = OperationCancellation()
        let (original, errors) = try Extraction.scan(inputs, existing: [], recursive: true, cancellation: token) { _ in }
        guard errors.isEmpty else { throw DriveError(errors.joined(separator: "\n")) }
        if verify {
            for archive in original.archives { try archive.verify(token) }
            print("Verified \(original.archives.count) ZIPs.")
            return
        }
        if let report, Extraction.itemExists(report) { throw DriveError("Choose a new report filename.") }
        let duplicates = dedup ? try original.duplicates(token) : []
        var seen = Set<Int>()
        var groups = [String: Int]()
        for (index, group) in duplicates.enumerated() { for path in group { groups[path] = index } }
        let paths = original.mapping { item -> String? in
            let parts = item.path.components(separatedBy: "/")
            if parts.contains(where: { matchesPattern($0, exclude) }) { return nil }
            if let index = groups[item.path], !seen.insert(index).inserted { return nil }
            if flat && item.folder { return nil }
            return (flat ? [item.name] : parts).map { safeName($0, portable: portable) }.joined(separator: "/")
        }
        let plan = try MergePlan.build(original.archives, paths: paths, check: token.check)
        if let gap = plan.gap { print(gap) }
        let target = URL(fileURLWithPath: args[1], isDirectory: true)
        do {
            let result = try Extraction.extract(plan, to: target, preserveDates: options.dates, options: options,
                                                cancellation: token) { _, _, _ in }
            if let report { try result.export(report) }
            print("\(trm(result.summary)) — \(target.path)")
        } catch {
            if let report {
                var failure = TransferRecord(target: target, summary: error.localizedDescription)
                failure.rows = [["", "", target.path, "", failure.summary]]
                try? failure.export(report)
            }
            throw error
        }
    }
}
