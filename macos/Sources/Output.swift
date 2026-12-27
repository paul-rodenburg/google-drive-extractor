import Foundation
import zlib

enum Conflict: String, Codable, CaseIterable {
    case new = "Create a new folder", keep = "Keep both files", skip = "Skip existing files"
    case replace = "Overwrite existing files", newer = "Replace if newer", different = "Replace if different"
    var destructive: Bool { [.replace, .newer, .different].contains(self) }
}

struct OutputOptions: Codable, Equatable {
    var name = "Drive download"
    var parent: URL?
    var rule = Conflict.new
    var readBack = false
    var nested = false
    var photoDates = false
    var dates = true
    var workers = 2
    var quiet = false
    var choices = [String: Conflict]()

    func target(_ archive: ZIPArchive) throws -> URL {
        if rule != .new {
            guard let parent else { throw DriveError("Choose an existing folder to merge into.") }
            return parent
        }
        guard try validParts(name).count == 1 else { throw DriveError("Choose a valid folder name.") }
        return Extraction.destination(in: parent ?? archive.url.deletingLastPathComponent(), named: name)
    }
}

struct TransferRecord: Codable, Identifiable {
    var id = UUID()
    var date = Date()
    var target: URL
    var summary: String
    var rows = [[String]]()
    var bytes: UInt64 = 0
    var duration: Double = 0

    func export(_ url: URL) throws {
        func quote(_ value: String) -> String {
            let formula = value.trimmingCharacters(in: .whitespacesAndNewlines).first.map { "=+-@".contains($0) } ?? false
            return "\"" + (formula ? "'" : "") + value.replacingOccurrences(of: "\"", with: "\"\"") + "\""
        }
        let csv = rows.map { $0.map(quote).joined(separator: ",") }.joined(separator: "\r\n")
        try Data(("\u{feff}ZIP,Original,Destination,Output,Result\r\n" + csv).utf8).write(to: url, options: .withoutOverwriting)
    }
}

func freeSpace(at url: URL) -> UInt64? {
    guard let values = try? url.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey, .volumeAvailableCapacityKey]) else { return nil }
    if let bytes = values.volumeAvailableCapacityForImportantUsage, bytes > 0 { return UInt64(bytes) }
    return values.volumeAvailableCapacity.map { UInt64(max(0, $0)) }
}

final class TransferMeter: @unchecked Sendable {
    private let lock = NSLock()
    private var bytes: UInt64 = 0
    private var count = 0
    private var last = ContinuousClock.now
    private var failure: Error?

    func stop(_ error: Error) { lock.withLock { if failure == nil { failure = error } } }
    func check() throws { if let failure = lock.withLock({ failure }) { throw failure } }
    func finishFile() { lock.withLock { count += 1 } }
    func add(_ n: UInt64, path: String, report: (String, UInt64, Int) -> Void) {
        lock.withLock {
            bytes += n
            if last.duration(to: .now) >= .milliseconds(80) {
                last = .now
                report(path, bytes, count)
            }
        }
    }
}

extension Extraction {
    static func validate(_ url: URL, directory: Bool) throws {
        let attr = try FileManager.default.attributesOfItem(atPath: url.path)
        guard attr[.type] as? FileAttributeType == (directory ? .typeDirectory : .typeRegular),
              directory || (attr[.referenceCount] as? NSNumber)?.intValue == 1 else {
            throw DriveError("Unexpected link or file type at \(url.path).")
        }
    }

    static func matches(_ file: URL, _ member: ZIPMember, _ token: OperationCancellation) throws -> Bool {
        try validate(file, directory: false)
        let handle = try FileHandle(forReadingFrom: file)
        defer { try? handle.close() }
        var crc: UInt = 0
        var size: UInt64 = 0
        while let data = try handle.read(upToCount: 131072), !data.isEmpty {
            try token.check()
            size += UInt64(data.count)
            crc = data.withUnsafeBytes { crc32(crc, $0.bindMemory(to: UInt8.self).baseAddress, UInt32(data.count)) }
        }
        return size == member.size && crc == member.crc
    }

    static func validateCheckpoint(_ stage: URL, plan: MergePlan) throws {
        let valid = Dictionary(uniqueKeysWithValues: (plan.folders + plan.files.flatMap { $0 }).map { ($0.path, $0.folder) })
        func visit(_ folder: URL, path: String) throws {
            try validate(folder, directory: true)
            for name in try FileManager.default.contentsOfDirectory(atPath: folder.path) {
                let relative = path + name
                guard let directory = valid[relative] else { throw DriveError("Unexpected item in checkpoint “\(relative)”.") }
                let url = folder.appendingPathComponent(name)
                if directory { try visit(url, path: relative + "/") }
                else { try validate(url, directory: false) }
            }
        }
        try visit(stage, path: "")
    }

    static func restoreDates(_ files: [URL], token: OperationCancellation) throws {
        let lookup = Dictionary(files.map { ($0.path.lowercased(), $0) }, uniquingKeysWith: { first, _ in first })
        var dates = [URL: Date]()
        for file in files where file.pathExtension.lowercased() == "json" {
            try token.check()
            guard (try file.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0) <= 1 << 20,
                  let json = try? JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any],
                  let time = json["photoTakenTime"] as? [String: Any], let stamp = time["timestamp"],
                  let seconds = Double(String(describing: stamp)), (-11644473600...253402300799).contains(seconds) else { continue }
            let stem = file.deletingPathExtension().lastPathComponent
            let suffix = stem.firstMatch(of: /\(\d+\)$/).map { String($0.0) } ?? ""
            let raw = String(stem.dropLast(suffix.count))
            let ext = (raw as NSString).pathExtension
            let base = !ext.isEmpty && "supplemental-metadata".hasPrefix(ext) ? (raw as NSString).deletingPathExtension : raw
            let parent = file.deletingLastPathComponent()
            for title in [base, raw, json["title"] as? String ?? ""] where (try? validParts(title).count) == 1 {
                let name = suffix.isEmpty ? title : (title as NSString).deletingPathExtension + suffix + "." + (title as NSString).pathExtension
                let candidate = parent.appendingPathComponent(name).path.lowercased()
                var target = lookup[candidate]
                if target == nil && name.count >= 40 {
                    let close = lookup.filter { $0.key.hasPrefix(candidate) && $0.value.pathExtension != "json" }
                    if close.count == 1 { target = close.first?.value }
                }
                if let target, target.pathExtension.lowercased() != "json" {
                    dates[target] = Date(timeIntervalSince1970: seconds)
                    break
                }
            }
        }
        for (file, date) in dates {
            let base = file.deletingPathExtension().path.lowercased()
            for suffix in [".mp4", ".mov", "-edited." + file.pathExtension.lowercased()] {
                if let copy = lookup[base + suffix], dates[copy] == nil { dates[copy] = date }
            }
        }
        for (file, date) in dates { try FileManager.default.setAttributes([.modificationDate: date], ofItemAtPath: file.path) }
    }

    struct RecoveryFailure: LocalizedError {
        let errorDescription: String?
    }

    static func merge(_ plan: MergePlan, stage: URL, target: URL, options: OutputOptions,
                      token: OperationCancellation) throws -> [String: String] {
        let manager = FileManager.default
        var undo = [() throws -> Void]()
        var outputs = [String: String]()
        let sources = Set(plan.archives.map { $0.url.resolvingSymlinksInPath().path.lowercased() })
        let reserved = Set(plan.files.joined().map { $0.path.lowercased() })
        try validate(target, directory: true)
        do {
            for folder in plan.folders {
                try token.check()
                let url = target.appendingPathComponent(folder.path)
                if !itemExists(url) {
                    try manager.createDirectory(at: url, withIntermediateDirectories: false)
                    undo.append { if rmdir(url.path) != 0 { throw DriveError("Could not undo folder creation.") } }
                }
                try validate(url, directory: true)
            }
            for file in plan.files.joined() {
                try token.check()
                let incoming = stage.appendingPathComponent(file.path)
                var out = target.appendingPathComponent(file.path)
                let rule = options.choices[file.path] ?? options.rule
                guard rule != .new else { throw DriveError("Invalid merge choice.") }
                if itemExists(out) {
                    if rule == .keep {
                        var number = 2
                        let ext = file.ext.isEmpty || file.ext.utf8.count > 180 ? "" : "." + file.ext
                        let stem = String(file.name.dropLast(ext.count))
                        repeat {
                            var base = stem
                            let tail = " (\(number))" + ext
                            while base.utf8.count + tail.utf8.count > 255 { base.removeLast() }
                            out = out.deletingLastPathComponent().appendingPathComponent(base + tail)
                            number += 1
                        } while itemExists(out) || reserved.contains(String(out.path.dropFirst(target.path.count + 1)).lowercased())
                    } else {
                        try validate(out, directory: false)
                        let date = try out.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate ?? .distantFuture
                        if rule == .skip || (rule == .newer && date >= (file.member?.date ?? .distantPast)) ||
                            (rule == .different && manager.contentsEqual(atPath: incoming.path, andPath: out.path)) {
                            outputs[file.path] = ""
                            continue
                        }
                        guard !sources.contains(out.resolvingSymlinksInPath().path.lowercased()) else { throw DriveError("Cannot replace a source ZIP.") }
                        let backup = stage.appendingPathComponent(UUID().uuidString)
                        try manager.moveItem(at: out, to: backup)
                        undo.append { [out] in try manager.moveItem(at: backup, to: out) }
                    }
                }
                try manager.moveItem(at: incoming, to: out)
                undo.append { [out] in try manager.moveItem(at: out, to: incoming) }
                outputs[file.path] = String(out.path.dropFirst(target.path.count + 1))
            }
        } catch {
            let original = error
            do { for restore in undo.reversed() { try restore() } }
            catch { throw RecoveryFailure(errorDescription: "Recovery incomplete. Keep \(stage.path) for recovery. \(error.localizedDescription)") }
            throw original
        }
        return outputs
    }

    static func zip(_ directory: URL, to target: URL, token: OperationCancellation) throws {
        let tmp = target.deletingLastPathComponent().appendingPathComponent(".\(UUID().uuidString).zip")
        defer { try? FileManager.default.removeItem(at: tmp) }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        process.arguments = ["-c", "-k", "--norsrc", directory.path, tmp.path]
        try process.run()
        while process.isRunning {
            do { try token.check() }
            catch { process.terminate(); process.waitUntilExit(); throw error }
            Thread.sleep(forTimeInterval: 0.1)
        }
        guard process.terminationStatus == 0 else { throw DriveError("Could not create ZIP.") }
        try token.check()
        try FileManager.default.moveItem(at: tmp, to: target)
    }
}
