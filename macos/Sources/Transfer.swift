import SwiftUI

enum JobState {
    case queued, scheduled, extracting, paused, waiting, saved, extracted, failed, attention, empty

    // The same symbol, wording and color in the sidebar and the queue.
    var label: String {
        switch self {
        case .queued: "Queued"
        case .scheduled: "Scheduled"
        case .extracting: "Extracting"
        case .paused: "Paused"
        case .waiting: "Waiting"
        case .saved: "Saved"
        case .extracted: "Completed"
        case .failed: "Failed"
        case .attention: "Needs attention"
        case .empty: "Empty"
        }
    }

    var icon: String {
        switch self {
        case .queued: "doc.zipper"
        case .scheduled: "clock"
        case .extracting: "arrow.down.circle.fill"
        case .paused: "pause.circle.fill"
        case .waiting: "hourglass"
        case .saved: "bookmark.fill"
        case .extracted: "checkmark.circle.fill"
        case .failed: "xmark.octagon.fill"
        case .attention: "exclamationmark.triangle.fill"
        case .empty: "minus.circle"
        }
    }

    var color: Color {
        switch self {
        case .queued, .empty: .secondary
        case .scheduled, .extracting, .waiting: .accentColor
        case .paused, .attention: .orange
        case .saved: .indigo
        case .extracted: .green
        case .failed: .red
        }
    }
}

struct Notice: Identifiable {
    let id: String
    var icon = "info.circle.fill"
    var color = Color.accentColor
    let text: String
    var action: String?
    var run: (() -> Void)?
}

struct TransferResult {
    var records: [TransferRecord]
    var failures: [(id: UUID, name: String, message: String)]
    var notStarted: Int
    var title: String { failures.isEmpty ? "Extraction complete" : records.isEmpty ? "Extraction stopped" : "Queue finished with errors" }
    var totals: String {
        trf("{0} completed · {1} failed · {2} not started · {3} files skipped", String(records.count), String(failures.count),
            String(notStarted), String(records.reduce(0) { $0 + $1.rows.filter { ["Skipped", "Excluded"].contains($0.last) }.count }))
    }
}

// Progress changes several times a second. Only the views that draw it observe this object.
@MainActor
final class TransferProgress: ObservableObject {
    @Published private(set) var fractions = [UUID: Double]()
    @Published private(set) var fraction = 0.0
    @Published private(set) var title = ""
    @Published private(set) var path = ""
    @Published private(set) var stats = ""
    @Published var message: String?
    @Published var onBattery = false
    private(set) var speed = 0.0

    private var planned = [UUID: UInt64]()
    private var done = [UUID: UInt64]()
    private var order = [UUID]()
    private var active = 0.0
    private var resumed: Date?

    func start(_ jobs: [(UUID, UInt64)]) {
        order = jobs.map(\.0)
        planned = Dictionary(jobs, uniquingKeysWith: { first, _ in first })
        done = [:]
        fractions = [:]
        fraction = 0
        active = 0
        resumed = Date()
        title = ""
        path = ""
        stats = tr("Preparing…")
        message = nil
        onBattery = false
        speed = 0
    }

    func pause(_ paused: Bool) {
        if paused, let resumed { active += Date().timeIntervalSince(resumed) }
        resumed = paused ? nil : resumed ?? Date()
    }

    func expect(_ id: UUID, _ bytes: UInt64) { planned[id] = bytes }

    func finish(_ id: UUID) {
        done[id] = planned[id]
        fractions[id] = nil
    }

    func update(_ id: UUID, name: String, path: String, bytes: UInt64, files: Int, of count: Int) {
        let bytes = max(bytes, done[id] ?? 0)
        done[id] = bytes
        let own = planned[id] ?? 0
        fractions[id] = own == 0 ? 1 : min(1, Double(bytes) / Double(own))
        let total = planned.values.reduce(0, +)
        let current = done.values.reduce(0, +)
        fraction = total == 0 ? 1 : min(1, Double(current) / Double(total))
        let elapsed = active + (resumed.map { Date().timeIntervalSince($0) } ?? 0)
        // Early numbers mostly measure the setup.
        if elapsed > 1.5 { speed = Double(current) / elapsed }
        let position = order.count > 1 ? "\((order.firstIndex(of: id) ?? 0) + 1)/\(order.count) · " : ""
        title = position + name
        self.path = tr(path)
        message = nil
        stats = "\(files.formatted())/\(amount(count, "file")) · \(fileSize(current)) / \(fileSize(total)) · " + (speed > 0 ? "\(fileSize(UInt64(speed)))/s · " : "") +
            "\(duration(elapsed)) \(tr("elapsed")) · " + (speed > 0 ? "\(eta(total > current ? total - current : 0)) \(tr("left"))" : tr("estimating"))
        NSApp.dockTile.badgeLabel = "\(Int(fraction * 100))%"
    }

    private func eta(_ bytes: UInt64) -> String { duration(Double(bytes) / speed) }

    private func duration(_ seconds: Double) -> String {
        let value = Int(min(seconds.rounded(.up), 31_536_000))
        return Duration.seconds(value).formatted(.time(pattern: value >= 3600 ? .hourMinuteSecond : .minuteSecond))
    }
}

struct SelectionStats {
    var matching = 0
    var matchingChecked = 0
    var checked = 0
    var bytes: UInt64 = 0
    var total = 0
    var longest = 0
}

// Shared by the ZIP list, the filter chips and the tree. White text stays readable on every color.
enum SourceColor {
    static func badge(_ index: Int?) -> NSColor {
        let palette: [UInt32] = [0x005B9E, 0x7142A1, 0x006954, 0xA13D17, 0x8B256B, 0x374C85]
        let value = index.map { palette[$0 % palette.count] } ?? 0x465269
        return NSColor(srgbRed: CGFloat(value >> 16) / 255, green: CGFloat(value >> 8 & 255) / 255, blue: CGFloat(value & 255) / 255, alpha: 1)
    }
}

struct SourceBadge: View {
    let index: Int
    var body: some View {
        Text("ZIP \(index + 1)").font(.caption.weight(.semibold)).foregroundStyle(.white)
            .padding(.horizontal, 6).padding(.vertical, 2)
            .background(Color(nsColor: SourceColor.badge(index)), in: RoundedRectangle(cornerRadius: 5)).fixedSize()
    }
}
