import Foundation
import Darwin

final class OperationCancellation: @unchecked Sendable {
    private let lock = NSLock()
    private var cancelled = false

    func cancel() { lock.withLock { cancelled = true } }
    func check() throws {
        if lock.withLock({ cancelled }) { throw CancellationError() }
    }

    // Cancellation and publication share a boundary so neither can interrupt the other.
    func publish(_ work: () throws -> Void) throws {
        try lock.withLock {
            if cancelled { throw CancellationError() }
            try work()
        }
    }
}

final class PreviewNode: @unchecked Sendable {
    let name: String
    let path: String
    let member: ZIPMember?
    fileprivate(set) var sources = Set<Int>()
    fileprivate(set) var children: [PreviewNode] = []
    fileprivate(set) var bytes: UInt64 = 0

    init(_ name: String, _ path: String, member: ZIPMember? = nil) {
        self.name = name
        self.path = path
        self.member = member
    }

    var folder: Bool { member == nil }
    var sourceLabel: String {
        sources.count > 3 ? "\(sources.count) ZIPs" : "ZIP " + sources.sorted().map { String($0 + 1) }.joined(separator: ", ")
    }

    func detail(_ archives: [ZIPArchive]) -> String {
        var lines = [path]
        if let member, name != member.parts.last { lines.append("Originally \(member.path)") }
        lines += sources.sorted().map { "ZIP \($0 + 1)   \(archives[$0].name)" }
        return lines.joined(separator: "\n")
    }
}

// Nodes are built on the worker queue and read-only once returned to the UI.
struct MergePlan: Sendable {
    let archives: [ZIPArchive]
    let root: PreviewNode
    let folders: [PreviewNode]
    let files: [[PreviewNode]]
    let renamed: Int
    let gap: String?
    var fileCount: Int { files.reduce(0) { $0 + $1.count } }

    static let empty = MergePlan(archives: [], root: PreviewNode("", ""), folders: [], files: [], renamed: 0, gap: nil)

    static func build(_ archives: [ZIPArchive], check: () throws -> Void) throws -> MergePlan {
        let root = PreviewNode("", "")
        var index: [ObjectIdentifier: [String: PreviewNode]] = [:]
        var suffixes: [String: Int] = [:]
        var folders: [PreviewNode] = []
        var files = Array(repeating: [PreviewNode](), count: archives.count)
        var renamed = 0

        func path(_ parent: PreviewNode, _ name: String) -> String {
            parent.path.isEmpty ? name : parent.path + "/" + name
        }
        func lookup(_ parent: PreviewNode, _ name: String) -> PreviewNode? {
            index[ObjectIdentifier(parent)]?[nameKey(name)]
        }
        func add(_ node: PreviewNode, to parent: PreviewNode) {
            index[ObjectIdentifier(parent), default: [:]][nameKey(node.name)] = node
            parent.children.append(node)
        }

        for (source, archive) in archives.enumerated() {
            for member in archive.members {
                try check()
                let (total, overflow) = root.bytes.addingReportingOverflow(member.size)
                guard !overflow else { throw DriveError("The combined download is too large.") }
                root.bytes = total
                var parent = root
                for name in member.parts.dropLast(member.directory ? 0 : 1) {
                    if let folder = lookup(parent, name) {
                        parent = folder
                    } else {
                        let folder = PreviewNode(name, path(parent, name))
                        add(folder, to: parent)
                        folders.append(folder)
                        parent = folder
                    }
                    parent.sources.insert(source)
                    parent.bytes += member.size
                }
            }
        }

        for (source, archive) in archives.enumerated() {
            for member in archive.members where !member.directory {
                try check()
                var parent = root
                for name in member.parts.dropLast() {
                    guard let folder = lookup(parent, name) else { throw DriveError("Could not build the folder preview.") }
                    parent = folder
                }
                var name = member.parts[member.parts.count - 1]
                if lookup(parent, name) != nil {
                    let key = nameKey(path(parent, name))
                    var number = suffixes[key, default: 2]
                    let ext = (name as NSString).pathExtension
                    let extensionTail = ext.isEmpty || ext.utf8.count > 240 ? "" : "." + ext
                    let stem = name.dropLast(extensionTail.count)
                    repeat {
                        let tail = " (\(number))" + extensionTail
                        var prefix = ""
                        var bytes = tail.utf8.count
                        for character in stem {
                            let size = String(character).utf8.count
                            if bytes + size > 255 { break }
                            prefix.append(character)
                            bytes += size
                        }
                        name = prefix + tail
                        number += 1
                    } while lookup(parent, name) != nil
                    suffixes[key] = number
                    renamed += 1
                }
                let node = PreviewNode(name, path(parent, name), member: member)
                node.sources.insert(source)
                node.bytes = member.size
                add(node, to: parent)
                files[source].append(node)
            }
        }

        for parent in [root] + folders {
            try check()
            parent.children.sort {
                if $0.folder != $1.folder { return $0.folder }
                let order = $0.name.localizedStandardCompare($1.name)
                return order == .orderedSame ? $0.name < $1.name : order == .orderedAscending
            }
        }
        return MergePlan(archives: archives, root: root, folders: folders, files: files,
                         renamed: renamed, gap: missingPart(archives))
    }

    private static func missingPart(_ archives: [ZIPArchive]) -> String? {
        let pattern = /(?i)^(.+[0-9]{8}T[0-9]{6}Z)-([0-9]{3,5})\.zip$/
        var numbers: [String: Set<Int>] = [:]
        for archive in archives {
            guard let match = archive.name.wholeMatch(of: pattern), let number = Int(match.2) else { continue }
            numbers[String(match.1), default: []].insert(number)
        }
        for group in numbers.keys.sorted() {
            var expected = 1
            for number in numbers[group, default: []].sorted() where number >= expected {
                if expected < number { return "Part \(String(format: "%03d", expected)) may be missing from \(group)." }
                expected += 1
            }
        }
        return nil
    }
}

private func nameKey(_ name: String) -> String {
    name.folding(options: [.caseInsensitive], locale: Locale(identifier: "en_US_POSIX")).precomposedStringWithCanonicalMapping
}

enum Extraction {
    static func scan(_ inputs: [URL], existing: [ZIPArchive], recursive: Bool,
                     cancellation: OperationCancellation, progress: (String) -> Void) throws -> (MergePlan, [String]) {
        let manager = FileManager.default
        let keys: Set<URLResourceKey> = [.isDirectoryKey, .isRegularFileKey, .isSymbolicLinkKey]
        var pending = Set<URL>()
        var errors: [String] = []
        for input in inputs {
            try cancellation.check()
            let url = input.standardizedFileURL.resolvingSymlinksInPath()
            do {
                let info = try url.resourceValues(forKeys: keys)
                if info.isDirectory == true {
                    progress("Looking for ZIPs in \(url.lastPathComponent)")
                    let options: FileManager.DirectoryEnumerationOptions = recursive ? [] : [.skipsSubdirectoryDescendants]
                    guard let entries = manager.enumerator(at: url, includingPropertiesForKeys: Array(keys),
                                                           options: options, errorHandler: { entry, error in
                        errors.append("\(entry.path) — \(error.localizedDescription)")
                        return true
                    }) else { throw DriveError("Could not read the folder.") }
                    for case let file as URL in entries {
                        try cancellation.check()
                        let info = try file.resourceValues(forKeys: keys)
                        if info.isSymbolicLink == true { entries.skipDescendants(); continue }
                        if info.isRegularFile == true && file.pathExtension.lowercased() == "zip" {
                            pending.insert(file.standardizedFileURL)
                        }
                    }
                } else if url.pathExtension.lowercased() == "zip" {
                    pending.insert(url)
                } else {
                    errors.append("\(url.lastPathComponent) is not a ZIP file.")
                }
            } catch is CancellationError {
                throw CancellationError()
            } catch {
                errors.append("\(url.lastPathComponent) — \(error.localizedDescription)")
            }
        }
        if pending.isEmpty && errors.isEmpty { errors.append("No ZIP files found in this selection.") }
        var archives = existing
        var seen = Set(existing.map { $0.url.path })
        for url in pending.sorted(by: { $0.path < $1.path }) {
            try cancellation.check()
            guard seen.insert(url.path).inserted else { continue }
            progress("Reading \(url.lastPathComponent)")
            do { archives.append(try ZIPArchive.read(url, check: cancellation.check)) }
            catch is CancellationError { throw CancellationError() }
            catch { errors.append("\(url.lastPathComponent) — \(error.localizedDescription)") }
        }
        archives.sort {
            let order = $0.name.caseInsensitiveCompare($1.name)
            return order == .orderedSame ? $0.url.path < $1.url.path : order == .orderedAscending
        }
        return (try MergePlan.build(archives, check: cancellation.check), errors)
    }

    static func destination(in parent: URL) -> URL {
        var name = "Drive download"
        var next = 2
        while itemExists(parent.appendingPathComponent(name)) {
            name = "Drive download (\(next))"
            next += 1
        }
        return parent.appendingPathComponent(name, isDirectory: true)
    }

    private static func itemExists(_ url: URL) -> Bool {
        var info = stat()
        return lstat(url.path, &info) == 0
    }

    static func extract(_ plan: MergePlan, selection: PreviewNode? = nil, to target: URL, preserveDates: Bool,
                        cancellation: OperationCancellation, progress: (String, UInt64, Int) -> Void) throws {
        try cancellation.check()
        let manager = FileManager.default
        let parent = target.deletingLastPathComponent()
        let destinationExists = DriveError(selection == nil
            ? "The output folder already exists. Choose a new location."
            : "An item named “\(target.lastPathComponent)” already exists at the drop location.")
        guard !itemExists(target) else { throw destinationExists }
        if let space = try parent.resourceValues(forKeys: [.volumeAvailableCapacityKey]).volumeAvailableCapacity,
           space >= 0, UInt64(space) < (selection ?? plan.root).bytes {
            throw DriveError("There is not enough free space. Choose another drive.")
        }

        let contents = try extractionContents(plan, selection: selection, check: cancellation.check)
        let prefixLength = selection.map { $0.path.utf8.count - $0.name.utf8.count } ?? 0
        let staging = parent.appendingPathComponent(".drive-\(UUID().uuidString)", isDirectory: true)
        func stagedURL(_ node: PreviewNode) -> URL {
            let path = String(decoding: node.path.utf8.dropFirst(prefixLength), as: UTF8.self)
            return staging.appendingPathComponent(path, isDirectory: node.folder)
        }
        guard mkdir(staging.path, 0o700) == 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        do {
            for folder in contents.folders {
                try cancellation.check()
                try manager.createDirectory(at: stagedURL(folder), withIntermediateDirectories: false)
            }

            var bytes: UInt64 = 0
            var completed = 0
            var last = ContinuousClock.now
            progress("Preparing files…", bytes, completed)
            for index in contents.sources {
                try cancellation.check()
                let archive = plan.archives[index]
                let reader = try ZIPReader(archive.url)
                guard try reader.catalog(check: cancellation.check) == archive else {
                    throw DriveError("\(archive.name) changed since import. Remove it and add it again.")
                }
                for node in contents.files[index] {
                    try cancellation.check()
                    guard let member = node.member else { continue }
                    let output = stagedURL(node)
                    let fd = open(output.path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW, 0o666)
                    guard fd != -1 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
                    let handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
                    try reader.extract(member, to: handle, check: cancellation.check) { chunk in
                        bytes += chunk
                        let now = ContinuousClock.now
                        if last.duration(to: now) >= .milliseconds(80) {
                            progress(node.path, bytes, completed)
                            last = now
                        }
                    }
                    try handle.close()
                    if preserveDates, let date = member.date {
                        try manager.setAttributes([.modificationDate: date], ofItemAtPath: output.path)
                    }
                    completed += 1
                }
            }
            let payload = selection.map(stagedURL) ?? staging
            try cancellation.publish {
                guard renamex_np(payload.path, target.path, UInt32(RENAME_EXCL)) == 0 else {
                    if errno == EEXIST { throw destinationExists }
                    throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
                }
            }
            if selection != nil { try manager.removeItem(at: staging) }
            progress("", bytes, completed)
        } catch {
            let failure = error
            do { try manager.removeItem(at: staging) }
            catch { throw DriveError("\(failure.localizedDescription)\nCould not remove \(staging.path). \(error.localizedDescription)") }
            throw failure
        }
    }

    private static func extractionContents(_ plan: MergePlan, selection: PreviewNode?, check: () throws -> Void)
        throws -> (folders: [PreviewNode], files: [[PreviewNode]], sources: [Int]) {
        guard let selection else { return (plan.folders, plan.files, Array(plan.archives.indices)) }
        var folders: [PreviewNode] = []
        var files = Array(repeating: [PreviewNode](), count: plan.archives.count)

        func visit(_ node: PreviewNode) throws {
            try check()
            if node.folder {
                folders.append(node)
                for child in node.children { try visit(child) }
            } else if let source = node.sources.first {
                files[source].append(node)
            }
        }

        try visit(selection)
        return (folders, files, selection.sources.sorted())
    }
}

func fileSize(_ bytes: UInt64) -> String {
    let units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"]
    var number = Double(bytes)
    var unit = 0
    while number >= 1024 && unit < units.count - 1 {
        number /= 1024
        unit += 1
    }
    return number.formatted(.number.precision(.fractionLength(0...1))) + " " + units[unit]
}

func amount(_ count: Int, _ noun: String) -> String {
    "\(count.formatted()) \(noun)\(count == 1 ? "" : "s")"
}
