import Foundation

@main
struct ExtractionChecks {
    static func main() throws {
        let root = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
        let token = OperationCancellation()
        let input = root.appendingPathComponent("input", isDirectory: true)
        let (plan, errors) = try Extraction.scan([input], existing: [], recursive: true,
                                                  cancellation: token, progress: { _ in })
        precondition(errors.isEmpty, errors.joined(separator: "\n"))
        precondition(plan.archives.count == 2 && plan.gap?.contains("002") == true)
        precondition(plan.renamed == 2 && plan.fileCount == 7)
        precondition(plan.folders.contains { $0.path == "Empty" })
        let (shallow, _) = try Extraction.scan([input], existing: [], recursive: false, cancellation: token, progress: { _ in })
        precondition(shallow.archives.count == 1)
        let (duplicates, _) = try Extraction.scan([input, plan.archives[0].url], existing: plan.archives,
                                                   recursive: true, cancellation: token, progress: { _ in })
        precondition(duplicates.archives.count == plan.archives.count)

        let output = Extraction.destination(in: root)
        try Extraction.extract(plan, to: output, preserveDates: true, cancellation: token, progress: { _, _, _ in })
        func read(_ path: String) throws -> String {
            try String(contentsOf: output.appendingPathComponent(path), encoding: .utf8)
        }
        let original = try read("Photos/cat.txt")
        let duplicate = try read("Photos/CAT (2).TXT")
        let conflict = try read("Folder (2)")
        let zip64 = try read("Folder/nested.txt")
        let unusual = try read("Photos/100%2F#file.txt")
        let large = try read("Large.txt")
        precondition(original == "first" && duplicate == "second" && conflict == "file" && zip64 == "nested")
        precondition(unusual == "literal" && large.utf8.count == 1_000_000)
        let date = try output.appendingPathComponent("Photos/cat.txt")
            .resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate
        let dateParts = date.map { Calendar.current.dateComponents([.year, .month, .day], from: $0) }
        precondition(dateParts?.year == 2010 && dateParts?.month == 1 && dateParts?.day == 2)
        precondition(Extraction.destination(in: root).lastPathComponent == "Drive download (2)")

        try checkPreviewExports(plan, in: root, cancellation: token)

        let rejected = ["Traversal.zip", "Symlink.zip"]
        let (bad, importErrors) = try Extraction.scan(rejected.map { root.appendingPathComponent($0) },
                                                      existing: [], recursive: false, cancellation: token, progress: { _ in })
        precondition(bad.archives.isEmpty && importErrors.count == rejected.count)

        let next = Extraction.destination(in: root)
        let cancelled = OperationCancellation()
        do {
            try Extraction.extract(plan, to: next, preserveDates: false, cancellation: cancelled) { _, _, _ in
                cancelled.cancel()
            }
            fatalError("A canceled extraction published its output")
        } catch is CancellationError {
            precondition(!FileManager.default.fileExists(atPath: next.path))
        }

        let crcArchive = try ZIPArchive.read(root.appendingPathComponent("CRC.zip"), check: token.check)
        let crcPlan = try MergePlan.build([crcArchive], check: token.check)
        let failedTarget = root.appendingPathComponent("Bad Output", isDirectory: true)
        do {
            try Extraction.extract(crcPlan, to: failedTarget, preserveDates: false, cancellation: token,
                                   progress: { _, _, _ in })
            fatalError("A bad CRC passed extraction")
        } catch let error as DriveError {
            precondition(error.message.contains("Damaged"), error.message)
        }
        precondition(!FileManager.default.fileExists(atPath: failedTarget.path))

        let changedTarget = root.appendingPathComponent("Changed Output", isDirectory: true)
        try FileManager.default.setAttributes([.modificationDate: Date(timeIntervalSince1970: 12345)],
                                              ofItemAtPath: plan.archives[0].url.path)
        do {
            try Extraction.extract(plan, to: changedTarget, preserveDates: false, cancellation: token,
                                   progress: { _, _, _ in })
            fatalError("A changed source passed extraction")
        } catch let error as DriveError {
            precondition(error.message.contains("changed"), error.message)
        }
        precondition(!FileManager.default.fileExists(atPath: changedTarget.path))
        let remaining = try FileManager.default.contentsOfDirectory(atPath: root.path)
        precondition(!remaining.contains { $0.hasPrefix(".drive-") })
        print("macOS extraction checks passed")
    }

    static func checkPreviewExports(_ plan: MergePlan, in root: URL, cancellation: OperationCancellation) throws {
        let manager = FileManager.default
        let folder = plan.root.children.first { $0.name == "Photos" }!
        let file = folder.children.first { $0.name == "CAT (2).TXT" }!
        let empty = plan.root.children.first { $0.name == "Empty" }!
        let drop = root.appendingPathComponent("Drop destination", isDirectory: true)
        try manager.createDirectory(at: drop, withIntermediateDirectories: false)

        func export(_ node: PreviewNode, as name: String) throws -> URL {
            let target = drop.appendingPathComponent(name, isDirectory: node.folder)
            try Extraction.extract(plan, selection: node, to: target, preserveDates: true,
                                   cancellation: cancellation, progress: { _, _, _ in })
            return target
        }

        let folderTarget = try export(folder, as: "Photos copy")
        let names = try manager.contentsOfDirectory(atPath: folderTarget.path).sorted()
        precondition(names == ["100%2F#file.txt", "CAT (2).TXT", "cat.txt"])
        let fileTarget = try export(file, as: file.name)
        let contents = try String(contentsOf: fileTarget, encoding: .utf8)
        precondition(contents == "second")
        let emptyTarget = try export(empty, as: empty.name)
        let emptyContents = try manager.contentsOfDirectory(atPath: emptyTarget.path)
        precondition(emptyContents.isEmpty)
        do {
            _ = try export(file, as: file.name)
            fatalError("A preview export overwrote an existing file")
        } catch let error as DriveError {
            precondition(error.message.contains("already exists"), error.message)
        }
        let finalContents = try manager.contentsOfDirectory(atPath: drop.path).sorted()
        precondition(finalContents == ["CAT (2).TXT", "Empty", "Photos copy"])
    }
}
