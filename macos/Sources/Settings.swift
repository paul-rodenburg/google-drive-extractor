import SwiftUI

struct SettingsView: View {
    @ObservedObject var model: Workspace
    @ObservedObject var updates: Updates
    @AppStorage("includeSubfolders") private var includeSubfolders = true
    @AppStorage("previewMode") private var previewMode = PreviewMode.automatic
    @AppStorage("outputFolder") private var outputFolder = ""
    @AppStorage("preserveDates") private var preserveDates = true
    @AppStorage("openWhenDone") private var openWhenDone = false
    @AppStorage("theme") private var theme = AppTheme.system
    @Binding var tab: SettingsTab

    var body: some View {
        TabView(selection: $tab) {
            general.tabItem { Label("General", systemImage: "gearshape") }.tag(SettingsTab.general)
            output.tabItem { Label("Extraction", systemImage: "folder") }.tag(SettingsTab.extraction)
            updateOptions.tabItem { Label("Updates", systemImage: "arrow.triangle.2.circlepath") }.tag(SettingsTab.updates)
        }
        .padding(16)
        .frame(width: 570, height: 360)
        .sheet(isPresented: $model.notesOpen) { ReleaseNotesView(update: updates.note) }
    }

    private var general: some View {
        Form {
            Section("Import and Preview") {
                Toggle("Include subfolders when adding a folder", isOn: $includeSubfolders)
                Picker("Preview folders", selection: $previewMode) {
                    ForEach(PreviewMode.allCases) { Text($0.rawValue).tag($0) }
                }
                Text("Automatic opens the first three top-level folders.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Section("Appearance") {
                Picker("App theme", selection: $theme) {
                    ForEach(AppTheme.allCases) { Text($0.rawValue).tag($0) }
                }
            }
        }
        .formStyle(.grouped)
        .onChange(of: previewMode) { model.previewRevision += 1 }
        .onChange(of: theme) { model.applyTheme() }
    }

    private var output: some View {
        Form {
            Section("Default Output Location") {
                Text(outputFolder.isEmpty ? "Beside the first ZIP file" : outputFolder)
                    .lineLimit(2).truncationMode(.middle).textSelection(.enabled)
                HStack {
                    Button("Choose Folder…") { model.chooseOutput(asDefault: true) }.disabled(model.busy)
                    Button("Reset", action: model.resetDefault).disabled(outputFolder.isEmpty)
                }
            }
            Section("Files and Folders") {
                Toggle("Keep original modification dates", isOn: $preserveDates)
                Toggle("Open folder in Finder after extraction", isOn: $openWhenDone)
            }
        }
        .formStyle(.grouped)
    }

    private var updateOptions: some View {
        Form {
            Section("Google Drive Extractor \(VersionNote.current)") {
                Text(updates.status).foregroundStyle(.secondary)
                if updates.working {
                    if let fraction = updates.fraction { ProgressView(value: fraction) }
                    else { ProgressView().progressViewStyle(.linear) }
                }
                HStack {
                    Button(updates.button) { updates.advance(model) }
                        .buttonStyle(.borderedProminent)
                        .disabled(updates.working || model.busy)
                    Button("View Release Notes") { model.notesOpen = true }
                }
                Toggle("Automatically check for and download updates", isOn: Binding(
                    get: { updates.automatic }, set: updates.setAutomatic
                ))
                .disabled(!updates.supportsInstallation)
            }
            Section("Project") {
                Link("Source Code and Issues", destination: Updates.project)
                Link("GitHub Releases", destination: Updates.releases)
            }
        }
        .formStyle(.grouped)
    }
}

enum SettingsTab { case general, extraction, updates }

struct ReleaseNotesView: View {
    @Environment(\.dismiss) private var dismiss
    @State private var selected: String
    let update: VersionNote?
    let history: [VersionNote]

    init(update: VersionNote?) {
        self.update = update
        var history = VersionNote.history()
        if !history.contains(where: { $0.version == VersionNote.current }) {
            history.insert(VersionNote(version: VersionNote.current, markdown: ""), at: 0)
        }
        self.history = history
        _selected = State(initialValue: update?.version ?? VersionNote.current)
    }

    private var notes: [VersionNote] {
        guard let update else { return history }
        return [update] + history.filter { $0.version != update.version }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 15) {
            Text("Release Notes").font(.title2.weight(.semibold))
            Picker("Version", selection: $selected) {
                ForEach(notes) { note in
                    let label = note.version == VersionNote.current ? " (Current)" :
                        note.version == update?.version ? " (Available Update)" : ""
                    Text(note.version + label).tag(note.version)
                }
            }
            ScrollView {
                if let markdown = notes.first(where: { $0.version == selected })?.markdown, !markdown.isEmpty {
                    VStack(alignment: .leading, spacing: 5) {
                        ForEach(Array(lines(markdown).enumerated()), id: \.offset) { _, line in
                            if line.code {
                                Text(line.text.isEmpty ? " " : line.text)
                                    .font(.system(.body, design: .monospaced))
                            } else {
                                noteLine(line.text)
                            }
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .textSelection(.enabled)
                } else {
                    Text("There are no release notes for this version.").foregroundStyle(.secondary)
                }
            }.id(selected)
            HStack {
                Spacer()
                Button("Done") { dismiss() }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(22)
        .frame(width: 520, height: 428)
    }

    private func lines(_ markdown: String) -> [(text: String, code: Bool)] {
        var fence: String?
        var result: [(String, Bool)] = []
        for line in markdown.components(separatedBy: .newlines) {
            let marker = line.trimmingCharacters(in: .whitespaces)
            if let closing = fence {
                if marker == closing { fence = nil }
                else { result.append((line, true)) }
            } else if marker.hasPrefix("```") || marker.hasPrefix("~~~") {
                if let delimiter = marker.first {
                    fence = String(marker.prefix(while: { $0 == delimiter }))
                }
            } else {
                result.append((line, false))
            }
        }
        return result
    }

    @ViewBuilder private func noteLine(_ line: String) -> some View {
        if line.hasPrefix("#") {
            Text(inline(String(line.drop(while: { $0 == "#" || $0 == " " }))))
                .font(.headline).padding(.top, 5)
        } else if line.hasPrefix("- ") || line.hasPrefix("* ") {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text("•")
                Text(inline(String(line.dropFirst(2))))
            }
        } else if line.hasPrefix("> ") {
            Text(inline(String(line.dropFirst(2))))
                .italic().foregroundStyle(.secondary).padding(.leading, 10)
        } else if line.isEmpty {
            Spacer().frame(height: 4)
        } else {
            Text(inline(line))
        }
    }

    private func inline(_ line: String) -> AttributedString {
        // Release notes are rendered locally. Keep link labels and strip image/link destinations.
        let safe = line.replacingOccurrences(of: #"!?\[([^\]]*)\]\([^)]*\)"#, with: "$1", options: .regularExpression)
        var rendered = (try? AttributedString(markdown: safe, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace)))
            ?? AttributedString(safe)
        rendered.link = nil
        return rendered
    }
}
