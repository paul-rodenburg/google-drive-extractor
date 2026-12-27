import Foundation
import Darwin

final class OperationCancellation: @unchecked Sendable {
    private let lock = NSCondition()
    private var cancelled = false
    private var paused = false
    private var saving = false
    private var battery = false
    var suspended: Bool { lock.withLock { saving } }
    var stopping: Bool { lock.withLock { cancelled } }

    func cancel(save: Bool = false) {
        lock.withLock {
            cancelled = true
            saving = save
            lock.broadcast()
        }
    }

    // Resuming on battery is a deliberate choice. Respect it until this transfer ends.
    var ignoresBattery: Bool { lock.withLock { battery } }
    func ignoreBattery() { lock.withLock { battery = true } }

    func pause(_ value: Bool) {
        lock.withLock {
            paused = value
            lock.broadcast()
        }
    }

    func check() throws {
        try lock.withLock {
            while paused && !cancelled { lock.wait() }
            if cancelled { throw CancellationError() }
        }
    }

    func publish(_ work: () throws -> Void) throws {
        try check()
        try work()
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

    fileprivate(set) var directoryKeys = [String]()
    fileprivate(set) var fileCount = 0
    var folder: Bool { member == nil }
    var sourceLabel: String {
        sources.count > 3 ? "\(sources.count) ZIPs" : "ZIP " + sources.sorted().map { String($0 + 1) }.joined(separator: ", ")
    }

    func detail(_ archives: [ZIPArchive]) -> String {
        var lines = [path]
        if let member, path != member.path { lines.append("Originally \(member.path)") }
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

    static func build(_ archives: [ZIPArchive], paths: [String: String] = [:], check: () throws -> Void) throws -> MergePlan {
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

        // Preserve the original catalog for verification and use edited paths only in the tree.
        let mapped = try archives.enumerated().map { source, archive in
            try archive.members.enumerated().compactMap { index, member -> (ZIPMember, [String])? in
                try check()
                guard !paths.isEmpty, let path = paths["\(source):\(index)"] else { return (member, member.parts) }
                if path.isEmpty { return nil }
                return (member, try validParts(path))
            }
        }
        for (source, members) in mapped.enumerated() {
            for (member, parts) in members {
                try check()
                let (total, overflow) = root.bytes.addingReportingOverflow(member.size)
                guard !overflow else { throw DriveError("The combined download is too large.") }
                root.bytes = total
                var parent = root
                for name in parts.dropLast(member.directory ? 0 : 1) {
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
                    if !member.directory { parent.fileCount += 1 }
                }
                if member.directory { parent.directoryKeys.append("\(source):\(member.index)") }
            }
        }

        for (source, members) in mapped.enumerated() {
            for (member, parts) in members where !member.directory {
                try check()
                var parent = root
                for name in parts.dropLast() {
                    guard let folder = lookup(parent, name) else { throw DriveError("Could not build the folder preview.") }
                    parent = folder
                }
                var name = parts[parts.count - 1]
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
                node.fileCount = 1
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
        let pattern = /(?i)^(.+[0-9]{8}T[0-9]{6}Z(?:-[0-9]{1,2})?)-([0-9]{3,5})\.zip$/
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
            let url = try Downloads.finished(input.standardizedFileURL.resolvingSymlinksInPath(), cancellation, progress)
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
                        if Downloads.partial(file) || (info.isRegularFile == true && file.pathExtension.lowercased() == "zip") {
                            if info.isDirectory == true { entries.skipDescendants() }
                            pending.insert(try Downloads.finished(file.standardizedFileURL, cancellation, progress))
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
            do { archives.append(try ZIPArchive.read(Downloads.finished(url, cancellation, progress), check: cancellation.check)) }
            catch is CancellationError { throw CancellationError() }
            catch { errors.append("\(url.lastPathComponent) — \(error.localizedDescription)") }
        }
        archives.sort {
            let order = $0.name.caseInsensitiveCompare($1.name)
            return order == .orderedSame ? $0.url.path < $1.url.path : order == .orderedAscending
        }
        return (try MergePlan.build(archives, check: cancellation.check), errors)
    }

    static func destination(in parent: URL, named base: String = "Drive download") -> URL {
        var name = base
        var next = 2
        while itemExists(parent.appendingPathComponent(name)) {
            let suffix = " (\(next))"
            var stem = base
            while stem.utf8.count + suffix.utf8.count > 255 { stem.removeLast() }
            name = stem + suffix
            next += 1
        }
        return parent.appendingPathComponent(name, isDirectory: true)
    }

    static func itemExists(_ url: URL) -> Bool {
        var info = stat()
        return lstat(url.path, &info) == 0
    }

    @discardableResult
    static func extract(_ plan: MergePlan, selection: PreviewNode? = nil, to target: URL, preserveDates: Bool,
                        options: OutputOptions = OutputOptions(), checkpoint: UUID? = nil,
                        cancellation: OperationCancellation, progress: (String, UInt64, Int) -> Void) throws -> TransferRecord {
        try cancellation.check()
        let started = Date()
        let manager = FileManager.default
        let merging = options.rule != .new
        let parent = merging ? target : target.deletingLastPathComponent()
        let destinationExists = DriveError("An item named “\(target.lastPathComponent)” already exists.")
        guard !plan.root.children.isEmpty else { throw DriveError("There are no items to extract.") }
        if merging {
            guard !options.nested && selection == nil else { throw DriveError("Choose a new folder to unpack embedded ZIPs.") }
            try validate(parent, directory: true)
        } else if itemExists(target) { throw destinationExists }
        let contents = try extractionContents(plan, selection: selection, check: cancellation.check)
        let prefixLength = selection.map { $0.path.utf8.count - $0.name.utf8.count } ?? 0
        let staging = parent.appendingPathComponent(".drive-\((checkpoint ?? UUID()).uuidString)", isDirectory: true)
        func stagedURL(_ node: PreviewNode) -> URL {
            let path = String(decoding: node.path.utf8.dropFirst(prefixLength), as: UTF8.self)
            return staging.appendingPathComponent(path, isDirectory: node.folder)
        }
        let resume = checkpoint != nil && itemExists(staging)
        let total = (selection ?? plan.root).bytes
        if resume { try validateCheckpoint(staging, plan: plan) }
        else {
            if let space = freeSpace(at: parent), space < total { throw DriveError("There is not enough free space. Choose another drive.") }
            guard mkdir(staging.path, 0o700) == 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        }
        var unpacking = false
        do {
            for folder in contents.folders {
                try cancellation.check()
                let url = stagedURL(folder)
                if !resume || !itemExists(url) { try manager.createDirectory(at: url, withIntermediateDirectories: false) }
            }
            let meter = TransferMeter()
            let workers = min(8, max(1, options.workers), contents.sources.count)
            progress("Preparing files…", 0, 0)
            withoutActuallyEscaping(progress) { report in
                DispatchQueue.concurrentPerform(iterations: workers) { worker in
                    do {
                        for i in stride(from: worker, to: contents.sources.count, by: workers) {
                            try cancellation.check()
                            try meter.check()
                            let index = contents.sources[i]
                            let reader = try plan.archives[index].checked(cancellation)
                            for node in contents.files[index] {
                                try cancellation.check()
                                try meter.check()
                                guard let member = node.member else { continue }
                                let output = stagedURL(node)
                                var ready = false
                                if resume && itemExists(output) {
                                    ready = try matches(output, member, cancellation)
                                    if !ready { try manager.removeItem(at: output) }
                                }
                                if ready { meter.add(node.bytes, path: node.path, report: report) }
                                else {
                                    let fd = open(output.path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW, 0o666)
                                    guard fd != -1 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
                                    let handle = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
                                    try reader.extract(member, to: handle, check: cancellation.check) { chunk in
                                        if options.quiet && chunk >= 32768 { Thread.sleep(forTimeInterval: 0.004) }
                                        meter.add(chunk, path: node.path, report: report)
                                    }
                                    try handle.close()
                                }
                                if preserveDates, let date = member.date {
                                    try manager.setAttributes([.modificationDate: date], ofItemAtPath: output.path)
                                }
                                meter.finishFile()
                            }
                        }
                    } catch { meter.stop(error) }
                }
            }
            try meter.check()
            let files = contents.files.flatMap { $0 }
            if options.readBack {
                progress("Verifying output", total, files.count)
                for file in files {
                    try cancellation.check()
                    guard try matches(stagedURL(file), file.member!, cancellation) else { throw DriveError("Damaged output \(file.path)") }
                }
            }
            if options.photoDates { try restoreDates(files.map(stagedURL), token: cancellation) }
            if options.nested {
                unpacking = true
                for file in files where file.ext == "zip" {
                    try cancellation.check()
                    let zip = stagedURL(file)
                    let inner = try MergePlan.build([ZIPArchive.read(zip, check: cancellation.check)], check: cancellation.check)
                    let folder = destination(in: zip.deletingLastPathComponent(), named: safeName(zip.deletingPathExtension().lastPathComponent))
                    progress("Unpacking \(file.name)", total, files.count)
                    var innerOptions = options
                    innerOptions.nested = false
                    try extract(inner, to: folder, preserveDates: preserveDates, options: innerOptions, cancellation: cancellation) { _, _, _ in }
                }
            }
            let payload = selection.map(stagedURL) ?? staging
            var outputs = [String: String]()
            try cancellation.publish {
                if merging { outputs = try merge(plan, stage: staging, target: target, options: options, token: cancellation) }
                else if renamex_np(payload.path, target.path, UInt32(RENAME_EXCL)) != 0 {
                    if errno == EEXIST { throw destinationExists }
                    throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
                }
            }
            if merging || selection != nil { try manager.removeItem(at: staging) }
            progress("", total, files.count)
            let skipped = outputs.values.filter(\.isEmpty).count
            let written = files.reduce(UInt64(0)) { outputs[$1.path]?.isEmpty == true ? $0 : $0 &+ $1.bytes }
            // Stored in English and translated when shown, so history follows a language change.
            var result = TransferRecord(target: target, summary: "\(files.count - skipped) extracted, \(skipped) skipped",
                                        bytes: written, duration: Date().timeIntervalSince(started))
            if selection == nil {
                for (index, archive) in plan.archives.enumerated() {
                    let included = Dictionary(uniqueKeysWithValues: contents.files[index].map { ($0.member!.index, $0.path) })
                    for member in archive.members where !member.directory {
                        let path = included[member.index] ?? ""
                        let output = outputs[path] ?? path
                        let state = path.isEmpty ? "Excluded" : output.isEmpty ? "Skipped" : output == member.path ? "Extracted" : "Renamed"
                        result.rows.append([archive.url.path, member.path, target.path, output.isEmpty ? path : output, state])
                    }
                }
            }
            return result
        } catch {
            if error is RecoveryFailure || (checkpoint != nil && cancellation.suspended && !unpacking) { throw error }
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
    "\(count.formatted()) " + tr(noun + (count == 1 ? "" : "s"))
}
