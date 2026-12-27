import SwiftUI
import UniformTypeIdentifiers

struct WorkspaceView: View {
    @ObservedObject var model: Workspace
    @State private var dropping = false

    var body: some View {
        VStack(spacing: 0) {
            if model.plan.archives.isEmpty { welcome }
            else { review }
            if let activity = model.activity {
                Divider()
                progress(activity)
            }
        }
        .frame(minWidth: 810, minHeight: 520)
        .onDrop(of: [.fileURL], isTargeted: $dropping, perform: acceptDrop)
        .overlay {
            if dropping && !model.busy {
                RoundedRectangle(cornerRadius: 9)
                    .strokeBorder(Color.accentColor, style: StrokeStyle(lineWidth: 2, dash: [6, 4]))
                    .padding(6)
                    .allowsHitTesting(false)
            }
        }
    }

    private var welcome: some View {
        VStack(spacing: 12) {
            Image(systemName: "archivebox")
                .font(.system(size: 52, weight: .light))
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            Text("Combine Drive ZIPs").font(.largeTitle.weight(.semibold))
            Text("Drop the ZIPs from one Google Drive download, or select the folder that contains them.")
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 370)
            HStack {
                Button("Select ZIP Files…", action: model.chooseZIPs).buttonStyle(.borderedProminent)
                Button("Select Folder…", action: model.chooseFolder)
            }
            .padding(.top, 5)
            Button("How It Works", action: model.help).buttonStyle(.link)
            Text("Archives are processed locally.")
                .font(.caption).foregroundStyle(.secondary)
                .padding(.top, 12)
        }
        .controlSize(.large)
        .disabled(model.busy)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var review: some View {
        VStack(alignment: .leading, spacing: 15) {
            Button("Cancel Merge", systemImage: "chevron.left", action: model.cancelMerge)
                .help("Return to the start screen to select a different batch of ZIPs")
            HStack(alignment: .center) {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Review Files").font(.largeTitle.weight(.semibold))
                    Text("\(amount(model.plan.fileCount, "file")) · \(amount(model.plan.folders.count, "folder")) · \(fileSize(model.plan.root.bytes)) extracted")
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Button("Add ZIPs…", systemImage: "plus", action: model.chooseZIPs)
                Button("Add Folder…", systemImage: "folder", action: model.chooseFolder)
                Button(action: model.help) { Image(systemName: "questionmark.circle") }
                    .help("How It Works").accessibilityLabel("How It Works")
            }
            if model.plan.gap != nil || model.plan.renamed > 0 {
                let messages = [model.plan.gap, model.plan.renamed > 0
                    ? "Name conflicts resolved for \(amount(model.plan.renamed, "file")). All copies will be kept."
                    : nil].compactMap { $0 }
                Label(messages.joined(separator: " "), systemImage: "exclamationmark.triangle.fill")
                    .foregroundStyle(.primary)
                    .padding(9)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(.yellow.opacity(0.13), in: RoundedRectangle(cornerRadius: 6))
            }
            HStack(alignment: .top, spacing: 15) {
                sources.frame(width: 247)
                VStack(alignment: .leading, spacing: 7) {
                    HStack {
                        Text("Combined Preview").font(.headline)
                        Spacer()
                        Button(model.allExpanded ? "Collapse All" : "Expand All") {
                            model.expandRequest += 1
                        }
                        .disabled(!model.expandAvailable)
                    }
                    PreviewOutline(workspace: model)
                    Text("Drag files or folders from the preview to Finder.")
                        .font(.caption).foregroundStyle(.secondary)
                }
            }
            Divider()
            HStack {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Extract to a New Folder").font(.headline)
                    if let destination = model.destination {
                        Text(destination.path)
                            .foregroundStyle(.secondary)
                            .lineLimit(1).truncationMode(.middle)
                            .textSelection(.enabled).help(destination.path)
                    }
                }
                Spacer()
                Button("Browse…") { model.chooseOutput(asDefault: false) }
                Button("Extract All", action: model.extract).buttonStyle(.borderedProminent)
            }
        }
        .padding(20)
        .disabled(model.busy)
    }

    private var sources: some View {
        VStack(alignment: .leading, spacing: 7) {
            Text("ZIP Files (\(model.plan.archives.count))")
                .font(.headline)
                .frame(minHeight: 22)
            List {
                ForEach(Array(model.plan.archives.enumerated()), id: \.element.url) { index, archive in
                    HStack(alignment: .top, spacing: 8) {
                        Image(systemName: "doc.zipper").foregroundStyle(.secondary)
                            .accessibilityHidden(true)
                        VStack(alignment: .leading, spacing: 4) {
                            Text(archive.name).lineLimit(2).truncationMode(.middle)
                            Text("ZIP \(index + 1) · \(amount(archive.fileCount, "file")) · \(fileSize(archive.size))")
                                .font(.caption).foregroundStyle(.secondary)
                        }
                        Spacer(minLength: 0)
                        Button { model.remove(archive) } label: { Image(systemName: "xmark.circle.fill") }
                            .buttonStyle(.borderless)
                            .help("Remove \(archive.name)")
                            .accessibilityLabel("Remove \(archive.name)")
                    }
                    .padding(.vertical, 4)
                    .help(archive.url.path)
                }
            }
            .listStyle(.inset)
            .border(.separator)
            Text("Drop more ZIPs or folders to add them.")
                .font(.caption).foregroundStyle(.secondary)
        }
    }

    private func progress(_ activity: String) -> some View {
        HStack(spacing: 14) {
            VStack(alignment: .leading, spacing: 5) {
                Text(activity).font(.headline)
                if let portion = model.portion { ProgressView(value: portion) }
                else { ProgressView().progressViewStyle(.linear) }
                HStack {
                    Text(model.status).lineLimit(1).truncationMode(.middle)
                    Spacer()
                    Text(model.count)
                }
                .font(.caption).foregroundStyle(.secondary)
            }
            Button("Cancel") { model.cancel() }
                .keyboardShortcut(.cancelAction).disabled(!model.canCancel)
        }
        .padding(.vertical, 12).padding(.horizontal, 20)
        .background(.regularMaterial)
    }

    private func acceptDrop(_ providers: [NSItemProvider]) -> Bool {
        guard model.available, !providers.isEmpty else { return false }
        Task {
            let urls = await withTaskGroup(of: URL?.self, returning: [URL].self) { group in
                for provider in providers {
                    group.addTask {
                        await withCheckedContinuation { continuation in
                            _ = provider.loadObject(ofClass: URL.self) { url, _ in
                                continuation.resume(returning: url?.isFileURL == true ? url : nil)
                            }
                        }
                    }
                }
                var urls: [URL] = []
                for await url in group { if let url { urls.append(url) } }
                return urls
            }
            model.importURLs(urls)
        }
        return true
    }
}
