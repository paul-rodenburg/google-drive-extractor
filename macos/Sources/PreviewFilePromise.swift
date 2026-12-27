import AppKit
import UniformTypeIdentifiers

final class PreviewFilePromise: NSObject, NSFilePromiseProviderDelegate {
    private static let queue: OperationQueue = {
        let queue = OperationQueue()
        queue.name = "Preview drag exports"
        queue.qualityOfService = .userInitiated
        queue.maxConcurrentOperationCount = 1
        return queue
    }()

    private let item: PreviewNode
    private let plan: MergePlan
    private let preserveDates: Bool

    init(item: PreviewNode, plan: MergePlan, preserveDates: Bool) {
        self.item = item
        self.plan = plan
        self.preserveDates = preserveDates
    }

    @MainActor
    func provider() -> NSFilePromiseProvider {
        let ext = (item.name as NSString).pathExtension
        let type = item.folder ? UTType.folder : UTType(filenameExtension: ext) ?? .data
        let provider = NSFilePromiseProvider(fileType: type.identifier, delegate: self)
        // The provider's delegate is weak. Keep the export snapshot alive until the promise is released.
        provider.userInfo = self
        return provider
    }

    func filePromiseProvider(_ provider: NSFilePromiseProvider, fileNameForType fileType: String) -> String {
        item.name
    }

    func operationQueue(for provider: NSFilePromiseProvider) -> OperationQueue {
        Self.queue
    }

    nonisolated func filePromiseProvider(_ provider: NSFilePromiseProvider, writePromiseTo url: URL,
                                         completionHandler: @escaping (Error?) -> Void) {
        var coordinationError: NSError?
        var extractionError: Error?
        NSFileCoordinator().coordinate(writingItemAt: url, options: [], error: &coordinationError) { destination in
            do {
                try Extraction.extract(plan, selection: item, to: destination, preserveDates: preserveDates,
                                       cancellation: OperationCancellation(), progress: { _, _, _ in })
            } catch {
                extractionError = error
            }
        }
        completionHandler(coordinationError ?? extractionError)
    }
}
