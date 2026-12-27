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
    private let checked: Set<String>
    private let name: String

    init(item: PreviewNode, plan: MergePlan, preserveDates: Bool, checked: Set<String> = [], name: String = "Drive download") {
        self.name = safeName(name)
        self.checked = checked
        self.item = item
        self.plan = plan
        self.preserveDates = preserveDates
    }

    @MainActor
    func provider() -> NSFilePromiseProvider {
        let ext = (item.name as NSString).pathExtension
        let type = item.folder || !checked.isEmpty ? UTType.folder : UTType(filenameExtension: ext) ?? .data
        let provider = NSFilePromiseProvider(fileType: type.identifier, delegate: self)
        // The provider's delegate is weak. Keep the export snapshot alive until the promise is released.
        provider.userInfo = self
        return provider
    }

    func filePromiseProvider(_ provider: NSFilePromiseProvider, fileNameForType fileType: String) -> String {
        checked.isEmpty ? item.name : name
    }

    func operationQueue(for provider: NSFilePromiseProvider) -> OperationQueue {
        Self.queue
    }

    nonisolated func filePromiseProvider(_ provider: NSFilePromiseProvider, writePromiseTo url: URL,
                                         completionHandler: @escaping (Error?) -> Void) {
        // The receiver already coordinates this write. Coordinating it again here would wait forever.
        do {
            try Extraction.extract(plan.selecting(checked), selection: checked.isEmpty ? item : nil, to: url, preserveDates: preserveDates,
                                   cancellation: OperationCancellation(), progress: { _, _, _ in })
            completionHandler(nil)
        } catch {
            completionHandler(error)
        }
    }
}
