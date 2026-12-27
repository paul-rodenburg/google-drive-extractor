import Foundation
import CryptoKit
import zlib

func validParts(_ path: String) throws -> [String] {
    let parts = path.utf8.split(separator: 47, omittingEmptySubsequences: false).map { String(decoding: $0, as: UTF8.self) }
    guard parts.count <= 256, parts.allSatisfy({
        !$0.isEmpty && $0 != "." && $0 != ".." && $0.utf8.count <= 255 &&
        !$0.contains(":") && !$0.contains("\\") && !$0.contains("\0")
    }) else { throw DriveError("Unsupported relative path “\(path)”.") }
    return parts
}

func safeName(_ input: String, portable: Bool = false) -> String {
    var name = input.replacingOccurrences(of: #"[/\\:\x00]"#, with: "_", options: .regularExpression)
    if portable {
        name = name.replacingOccurrences(of: #"[<>|"*?\x00-\x1f]"#, with: "_", options: .regularExpression)
            .replacingOccurrences(of: "[. ]+$", with: "", options: .regularExpression)
        if name.firstMatch(of: /(?i)^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|$)/) != nil { name = "_" + name }
    }
    if name.utf8.count > 255 {
        var prefix = ""
        for character in name {
            if prefix.utf8.count + String(character).utf8.count > 255 { break }
            prefix.append(character)
        }
        name = prefix
    }
    return ["", ".", ".."].contains(name) ? "_" : name
}

enum Downloads {
    static func title(_ file: String) -> String {
        if file.lowercased().hasPrefix("takeout-") { return "Google Takeout" }
        let stem = (file as NSString).deletingPathExtension
        let title = stem.replacingOccurrences(of: #"[-_ ]*\d{8}T\d{6}Z.*$"#, with: "", options: .regularExpression)
        return title.isEmpty ? stem : title.lowercased() == "drive-download" ? "Drive download" : title
    }

    static let suffixes = ["crdownload", "partial", "part", "download", "tmp"]
    static func partial(_ file: URL) -> Bool {
        suffixes.contains(file.pathExtension.lowercased()) && file.deletingPathExtension().pathExtension.lowercased() == "zip"
    }

    static func finished(_ file: URL, _ token: OperationCancellation, _ report: (String) -> Void) throws -> URL {
        let zip = partial(file) ? file.deletingPathExtension() : file
        guard zip.pathExtension.lowercased() == "zip" else { return file }
        var previous: Date?
        while true {
            try token.check()
            let date = try? FileManager.default.attributesOfItem(atPath: zip.path)[.modificationDate] as? Date
            let writing = suffixes.contains { Extraction.itemExists(zip.appendingPathExtension($0)) }
            if !writing && (date == previous || (date?.timeIntervalSinceNow ?? -2) < -1) { return zip }
            previous = date
            report("Waiting for \(zip.lastPathComponent)…")
            Thread.sleep(forTimeInterval: 0.6)
        }
    }

    static func group(_ name: String) -> String? {
        name.wholeMatch(of: /(?i)(.+\d{8}T\d{6}Z)(?:-\d{1,2})?(?:-\d{3,5})?\.zip/).map { String($0.1).lowercased() }
    }

    static func nearby(_ archives: [ZIPArchive], downloads: Bool = false) -> [URL] {
        let groups = Set(archives.compactMap { group($0.name) })
        if groups.isEmpty { return [] }
        let seen = Set(archives.map { $0.name.lowercased() })
        let locations = downloads ? FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)
            : Array(Set(archives.map { $0.url.deletingLastPathComponent() }))
        return locations.flatMap { (try? FileManager.default.contentsOfDirectory(at: $0, includingPropertiesForKeys: nil)) ?? [] }
            .filter { url in
                let name = (partial(url) ? url.deletingPathExtension() : url).lastPathComponent
                return !seen.contains(name.lowercased()) && groups.contains(group(name) ?? "")
            }.sorted { $0.path < $1.path }
    }

    static func inspect(_ plan: MergePlan, _ token: OperationCancellation) throws -> String {
        var lines = [String]()
        var series = [String: Set<Int>]()
        func register(_ name: String) {
            if let match = name.wholeMatch(of: /(?i)(.+\d{8}T\d{6}Z(?:-\d{1,2})?)-(\d{3,5})\.zip/),
               let part = Int(match.2) { series[String(match.1), default: []].insert(part) }
        }
        for archive in plan.archives {
            register(archive.name)
            do {
                try archive.verify(token)
                lines.append(tr("Complete") + " · " + archive.name)
            } catch {
                try token.check()
                lines.append("Damaged · \(archive.name) · \(error.localizedDescription)")
            }
        }
        for url in nearby(plan.archives) {
            register((partial(url) ? url.deletingPathExtension() : url).lastPathComponent)
            let state: String
            if partial(url) { state = "Downloading" }
            else { state = (try? ZIPArchive.read(url, check: token.check)) == nil ? "Damaged" : "Not added" }
            lines.append(tr(state) + " · " + url.lastPathComponent)
            try token.check()
        }
        for (prefix, parts) in series {
            for number in 1..<max(1, parts.max() ?? 1) where !parts.contains(number) {
                lines.append("Missing · \(prefix)-\(String(format: "%03d", number)).zip")
            }
        }
        return lines.joined(separator: "\n")
    }
}

extension ZIPArchive {
    var warnings: [String] {
        let expanded = members.reduce(0.0) { $0 + Double($1.size) }
        let ratio = expanded / Double(max(1, size))
        var lines = [String]()
        if expanded > Double(100 << 30) || (expanded > Double(100 << 20) && ratio > 200) {
            lines.append(trf("{0} expands to {1} bytes ({2}×). Check the source and available storage.",
                             name, expanded.formatted(), ratio.rounded().formatted()))
        }
        if members.count > 250000 || members.contains(where: { $0.parts.count > 60 }) {
            lines.append(trf("{0} contains unusually deep folders or more than 250,000 entries.", name))
        }
        return lines
    }
    func checked(_ token: OperationCancellation) throws -> ZIPReader {
        let reader = try ZIPReader(url)
        guard try reader.catalog(check: token.check) == self else {
            throw DriveError("\(name) changed since import. Remove it and add it again.")
        }
        return reader
    }

    func verify(_ token: OperationCancellation) throws {
        let reader = try checked(token)
        for member in members where !member.directory {
            try reader.stream(member, check: token.check) { _ in }
        }
    }
}

extension PreviewNode {
    var leaves: [PreviewNode] { children.isEmpty ? [self] : children.flatMap(\.leaves) }
    var key: String { member.map { "\(sources.first ?? 0):\($0.index)" } ?? path }
    var ext: String { (name as NSString).pathExtension.lowercased() }
    var image: Bool { kind == "Images" }
    var kind: String { Self.kinds.first { $0.value.contains(ext) }?.key ?? "Other" }

    static let kindNames = ["Images", "Videos", "Audio", "Documents", "ZIPs", "Other"]
    private static let kinds: [String: Set<String>] = [
        "Images": ["png", "jpg", "jpeg", "heic", "webp", "tif", "tiff", "bmp", "gif"],
        "Videos": ["mp4", "mov", "mkv", "webm", "avi", "wmv", "m4v"],
        "Audio": ["flac", "wav", "mp3", "aac", "m4a", "ogg"],
        "Documents": ["txt", "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "csv", "md", "rtf", "pages", "numbers", "key"],
        "ZIPs": ["zip"]
    ]
}

struct ReviewFilter: Codable, Equatable {
    var query = ""
    var type = ""
    var minimum = ""
    var maximum = ""
    var source: Int?
    var sort: String?
    var descending: Bool?
    var kind: String?
    var active: Bool { self != ReviewFilter() }
    // Sorting alone keeps every item and every open folder as it was.
    var filtering: Bool {
        var copy = self
        copy.sort = nil
        copy.descending = nil
        return copy.active
    }

    func sorted(_ nodes: [PreviewNode]) -> [PreviewNode] {
        guard let sort else { return nodes }
        return nodes.sorted { lhs, rhs in
            if lhs.folder != rhs.folder { return lhs.folder }
            let (a, b) = descending == true ? (rhs, lhs) : (lhs, rhs)
            let order: Bool
            if sort == "Size" && a.bytes != b.bytes { order = a.bytes < b.bytes }
            else if sort == "File type" && a.ext != b.ext { order = a.ext < b.ext }
            else if sort == "Modified date" && a.member?.date != b.member?.date {
                order = (a.member?.date ?? .distantPast) < (b.member?.date ?? .distantPast)
            } else if sort == "Source ZIP" && a.sources != b.sources {
                order = a.sources.sorted().lexicographicallyPrecedes(b.sources.sorted())
            } else { order = a.name.localizedStandardCompare(b.name) == .orderedAscending }
            return order
        }
    }

    func matches(_ item: PreviewNode) -> Bool {
        if let source, !item.sources.contains(source) { return false }
        if !query.isEmpty && !item.path.localizedCaseInsensitiveContains(query) { return false }
        if let kind, item.folder || item.kind != kind { return false }
        if !type.isEmpty && item.ext != type.lowercased().trimmingCharacters(in: CharacterSet(charactersIn: ".")) { return false }
        return item.bytes >= (UInt64(minimum) ?? 0) && item.bytes <= (UInt64(maximum) ?? .max)
    }
}

extension MergePlan {
    var leaves: [PreviewNode] { root.children.flatMap(\.leaves) }

    func mapping(_ transform: (PreviewNode) throws -> String?) rethrows -> [String: String] {
        var paths = [String: String]()
        for (source, archive) in archives.enumerated() {
            for member in archive.members { paths["\(source):\(member.index)"] = "" }
        }
        for node in leaves {
            guard let path = try transform(node) else { continue }
            if node.folder {
                for key in node.directoryKeys { paths[key] = path }
            } else { paths[node.key] = path }
        }
        return paths
    }

    func selecting(_ checked: Set<String>) throws -> MergePlan {
        guard !checked.isEmpty else { return self }
        return try Self.build(archives, paths: mapping { checked.contains($0.path) ? $0.path : nil }, check: {})
    }

    func data(_ node: PreviewNode, limit: UInt64 = 1 << 20) throws -> Data {
        guard let member = node.member, let source = node.sources.first, member.size <= limit else {
            throw DriveError(trf("Preview limited to {0} MB.", String(limit >> 20)))
        }
        var output = Data()
        try ZIPReader(archives[source].url).stream(member, check: {}) { output.append(contentsOf: $0) }
        return output
    }

    func duplicates(_ token: OperationCancellation) throws -> [[String]] {
        let groups = Dictionary(grouping: files.joined()) { "\($0.bytes)-\($0.member?.crc ?? 0)" }
        var hashes = [SHA256.Digest: [String]]()
        let candidates = Set(groups.values.filter { $0.count > 1 }.joined().map(\.path))
        for (index, nodes) in files.enumerated() {
            let reader = try archives[index].checked(token)
            for node in nodes where candidates.contains(node.path) {
                var hash = SHA256()
                try reader.stream(node.member!, check: token.check) { hash.update(bufferPointer: $0) }
                hashes[hash.finalize(), default: []].append(node.path)
            }
        }
        return hashes.values.filter { $0.count > 1 }.sorted { $0[0] < $1[0] }
    }

    func albums(_ token: OperationCancellation) throws -> [String: String] {
        var names = [String: String]()
        var used = Set(folders.map { $0.path.lowercased() })
        for item in files.joined() where item.name.wholeMatch(of: /(?i)m[eé]ta\p{L}*(?:\(\d+\))?\.json/) != nil {
            try token.check()
            let folder = (item.path as NSString).deletingLastPathComponent
            guard !folder.isEmpty, let json = try? JSONSerialization.jsonObject(with: data(item)) as? [String: Any],
                  let title = json["title"] as? String, !title.isEmpty, json["photoTakenTime"] == nil else { continue }
            let parent = (folder as NSString).deletingLastPathComponent
            var name = safeName(title)
            if name == (folder as NSString).lastPathComponent { continue }
            var number = 2
            while !used.insert((parent as NSString).appendingPathComponent(name).lowercased()).inserted {
                name = String(safeName(title).prefix(50)) + " (\(number))"
                number += 1
            }
            names[folder] = (parent as NSString).appendingPathComponent(name)
        }
        guard !names.isEmpty else { throw DriveError("No album folders with different titles in metadata.json were found.") }
        return mapping { item in
            var parent = (item.path as NSString).deletingLastPathComponent
            while !parent.isEmpty {
                if let new = names[parent] { return new + item.path.dropFirst(parent.count) }
                parent = (parent as NSString).deletingLastPathComponent
            }
            return item.path
        }
    }
}

func matchesPattern(_ name: String, _ pattern: String) -> Bool {
    pattern.split(whereSeparator: { $0 == ";" || $0 == "\n" }).contains {
        fnmatch(String($0).trimmingCharacters(in: .whitespaces).lowercased(), name.lowercased(), 0) == 0
    }
}
