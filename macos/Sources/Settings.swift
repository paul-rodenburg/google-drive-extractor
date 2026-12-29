import SwiftUI
import UserNotifications
import ServiceManagement

enum SettingsTab: String, CaseIterable {
    case general = "General", updates = "Updates", appearance = "Appearance", keyboard = "Keyboard shortcuts"
    case imports = "Import and preview", extraction = "Extraction", performance = "Files and performance", automation = "Automation"
    case profile = "Profile and layout"

    // The sidebar separates these groups with a gap.
    static let groups: [[SettingsTab]] = [[.general, .updates], [.appearance, .keyboard], [.imports, .extraction, .performance, .automation], [.profile]]

    var icon: String {
        switch self {
        case .general: "gear"
        case .updates: "arrow.triangle.2.circlepath"
        case .appearance: "paintpalette.fill"
        case .keyboard: "keyboard.fill"
        case .imports: "tray.and.arrow.down.fill"
        case .extraction: "archivebox.fill"
        case .performance: "gauge.with.dots.needle.67percent"
        case .automation: "clock.fill"
        case .profile: "person.crop.circle.fill"
        }
    }

    // The part of the square that the icon fills. Round icons can be larger than wide ones, as in System Settings.
    var fill: Double {
        switch self {
        case .general: 0.75
        case .keyboard, .performance, .automation, .profile: 0.7
        case .updates: 0.68
        case .appearance, .imports, .extraction: 0.65
        }
    }

    var color: Color {
        switch self {
        case .general, .keyboard: .gray
        case .updates, .extraction: .blue
        case .appearance: .purple
        case .imports: .green
        case .performance: .orange
        case .automation: .indigo
        case .profile: .teal
        }
    }

    var summary: String {
        switch self {
        case .general: "Choose a language and how the app works with macOS."
        case .updates: "Get new versions, read release notes or go back to an earlier version."
        case .appearance: "Choose how the app looks and which tools it shows."
        case .keyboard: "Click a shortcut to change it. Press Esc to cancel."
        case .imports: "Choose how ZIPs are found, grouped and shown."
        case .extraction: "Choose where files go and what happens after an extraction."
        case .performance: "Balance speed, energy use and disk activity."
        case .automation: "Choose what happens on its own, from the queue to watched folders."
        case .profile: "Back up, restore or move your settings."
        }
    }
}

// The rounded, coloured icons that System Settings uses.
private struct SettingsIcon: View {
    let tab: SettingsTab
    var size = 20.0
    var body: some View {
        RoundedRectangle(cornerRadius: size * 0.25, style: .continuous).fill(tab.color.gradient)
            .overlay {
                Image(systemName: tab.icon).resizable().fontWeight(.medium).scaledToFit()
                    .frame(width: size * tab.fill, height: size * tab.fill).foregroundStyle(.white)
            }
            .frame(width: size, height: size)
            .shadow(color: .black.opacity(0.22), radius: size * 0.03, y: size * 0.02)
            .accessibilityHidden(true)
    }
}

// The small windows under Appearance in System Settings.
private struct ThemePicker: View {
    @Binding var theme: AppTheme

    var body: some View {
        LabeledContent(tr("App theme")) {
            HStack(spacing: 14) {
                ForEach(AppTheme.allCases) { item in
                    Button { theme = item } label: {
                        VStack(spacing: 5) {
                            sample(item).clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
                                .overlay { RoundedRectangle(cornerRadius: 7, style: .continuous).strokeBorder(.separator) }
                                .padding(3)
                                .overlay { if theme == item { RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(.tint, lineWidth: 3) } }
                            Text(tr(item.rawValue)).font(.callout).fontWeight(theme == item ? .semibold : .regular)
                        }
                    }
                    .buttonStyle(.plain).accessibilityLabel(tr(item.rawValue)).accessibilityAddTraits(theme == item ? .isSelected : [])
                }
            }
        }.padding(.vertical, 4)
    }

    @ViewBuilder private func sample(_ item: AppTheme) -> some View {
        switch item {
        case .light: window(dark: false)
        case .dark: window(dark: true)
        case .system: window(dark: false).overlay { window(dark: true).mask(alignment: .trailing) { Rectangle().frame(width: 34) } }
        }
    }

    private func window(dark: Bool) -> some View {
        ZStack(alignment: .topLeading) {
            LinearGradient(colors: dark ? [.indigo, .black] : [.cyan.opacity(0.6), .blue.opacity(0.7)], startPoint: .top, endPoint: .bottom)
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 2) { ForEach([Color.red, .yellow, .green], id: \.self) { Circle().fill($0).frame(width: 4, height: 4) } }
                Capsule().fill(.tint).frame(width: 26, height: 4)
                Capsule().fill(Color.gray.opacity(0.5)).frame(width: 36, height: 3)
            }
            .padding(5).frame(width: 56, height: 36, alignment: .topLeading)
            .background(dark ? Color(white: 0.17) : .white, in: RoundedRectangle(cornerRadius: 4, style: .continuous))
            .offset(x: 12, y: 10)
        }.frame(width: 68, height: 44)
    }
}

// Dragging the divider must not hide the sidebar. SwiftUI allows it again whenever it updates the split view.
@MainActor final class SidebarLock {
    let item: NSSplitViewItem
    private var observers: [NSKeyValueObservation] = []

    init?(_ window: NSWindow) {
        func split(in view: NSView?) -> NSSplitView? { view as? NSSplitView ?? view?.subviews.lazy.compactMap { split(in: $0) }.first }
        guard let item = (split(in: window.contentView)?.delegate as? NSSplitViewController)?.splitViewItems.first else { return nil }
        self.item = item
        observers = [item.observe(\.canCollapse, options: .initial) { item, _ in if item.canCollapse { item.canCollapse = false } },
                     item.observe(\.isCollapsed, options: .initial) { item, _ in if item.isCollapsed { item.isCollapsed = false } }]
    }
}

struct SettingsView: View {
    @ObservedObject var model: Workspace
    @ObservedObject var updates: Updates
    @Binding var tab: SettingsTab
    @AppStorage("previewMode") private var previewMode = PreviewMode.automatic
    @AppStorage("theme") private var theme = AppTheme.system
    @AppStorage("outputFolder") private var outputFolder = ""
    @AppStorage("exclude") private var exclude = ""
    @AppStorage("workers") private var workers = 2
    @AppStorage("parallel") private var parallel = 1
    @AppStorage("performance") private var performance = "Balanced"
    @AppStorage("portable") private var portable = false
    @AppStorage("notify") private var notify = false
    @AppStorage("menuBar") private var menuBar = false
    @AppStorage("prereleases") private var prereleases = false
    @State private var login = SMAppService.mainApp.status == .enabled
    @State private var query = ""
    @State private var error = ""
    @State private var versions = false
    @State private var reset = false
    @State private var visited = [SettingsTab]()
    @State private var next = [SettingsTab]()
    @State private var stepping = false
    @AppStorage("cleanupHours") private var cleanupHours = 0

    private func labels(_ group: SettingsTab) -> [(String, String, Bool)] {
        switch group {
        case .appearance: [("compact","Compact layout",false), ("hideSources","Hide source ZIP panel",false)]
        case .imports: [("includeSubfolders","Include subfolders",true), ("group","Group Drive ZIPs by download timestamp on import",true)]
        case .extraction: [("preserveDates","Keep original modification dates",true),
                           ("photoDates","Restore Google Photos dates from JSON",false), ("openWhenDone","Open folder after extraction",false),
                           ("readBack","Read back and verify extracted files",false), ("trash","Offer to trash original ZIPs after verification",false)]
        case .performance: [("battery","Pause large jobs on battery power",false), ("keepAwake","Prevent sleep during extraction",false),
                            ("waitDrives","Wait for disconnected drives before extracting",true)]
        case .automation: [("continueQueue","Continue the queue after errors",false), ("watchDownloads","Offer to import new Drive ZIPs in Downloads while the app is running",false)]
        case .general: [("background","Keep extracting when the window closes",false)]
        case .profile: [("restore","Restore open jobs on startup",true)]
        case .updates, .keyboard: []
        }
    }

    private static let descriptions = [
        "includeSubfolders": "Look for ZIPs in nested folders when you add a folder.",
        "group": "Each download becomes its own job.",
        "preserveDates": "Use the date and time stored in the ZIP for each file.",
        "photoDates": "Applies to new jobs. Uses the photo dates in Google Takeout files.",
        "openWhenDone": "Open the completed download in Finder automatically.",
        "readBack": "Compares every extracted file with its checksum. This takes longer.",
        "trash": "Asks first. Only ZIPs that were extracted in full and verified qualify.",
        "background": "Closing the window hides it. Extraction continues until you quit.",
        "restore": "Saved jobs always stay available."
    ]

    // The names of the settings that match the search.
    private func found(_ group: SettingsTab) -> [String] {
        let extra: [SettingsTab: [String]] = [
            .general: ["Language", "Open at login", "Notifications", "Menu bar"], .appearance: ["App theme", "Advanced tools"],
            .imports: ["Exclude", "Preview folders"], .extraction: ["Default output location"],
            .performance: ["Parallel jobs", "ZIPs processed in parallel", "Performance"], .automation: ["Remove completed jobs", "Watch folders…"],
            .keyboard: Tool.allCases.filter { ShortcutSettings.matches($0, query) }.map(\.rawValue),
            .profile: ["Back up settings", "Restore settings", "Portable profile", "Reset settings…"],
            .updates: ["Prereleases", "Automatic updates", "Release notes", "Restore version"]]
        return (labels(group).map { $0.1 } + (extra[group] ?? [])).filter {
            tr($0).localizedCaseInsensitiveContains(query) || $0.localizedCaseInsensitiveContains(query) || group == .keyboard
        }
    }

    private func matches(_ group: SettingsTab) -> Bool {
        query.isEmpty || tr(group.rawValue).localizedCaseInsensitiveContains(query) || !found(group).isEmpty
    }

    var body: some View {
        preferences
        .frame(minWidth: 760, minHeight: 480)
        .environment(\.layoutDirection, NSApp.userInterfaceLayoutDirection == .rightToLeft ? .rightToLeft : .leftToRight)
        .onChange(of: previewMode) {
            for i in model.profile.jobs.indices { model.profile.jobs[i].expanded = nil }
            model.previewRevision += 1
        }
        .onChange(of: theme) { model.applyTheme() }
        .onChange(of: menuBar) { model.preferencesChanged?() }
        .onChange(of: model.language) { model.preferencesChanged?() }
        .onChange(of: tab) { old, _ in
            if !stepping { visited.append(old); next = [] }
            stepping = false
            // A page opened from a menu may not match the search.
            if !matches(tab) { query = "" }
        }
        .onChange(of: query) {
            if !matches(tab), let first = SettingsTab.groups.joined().first(where: matches) { tab = first }
        }
        .sheet(isPresented: $model.notesOpen) { ReleaseNotesView(update: updates.note) }
        .onAppear { if updates.recovery { versions = true } }
        .onChange(of: updates.recovery) { versions = updates.recovery }
        .sheet(isPresented: $versions) { VersionBrowser(model: model, updates: updates) }
        .alert(tr("Settings"), isPresented: Binding(get: { !error.isEmpty }, set: { if !$0 { error = "" } })) {
            Button(tr("Close")) { error = "" }
        } message: { Text(error) }
        .confirmationDialog(tr("Reset preferences"), isPresented: $reset) {
            ForEach(Profile.sections, id: \.title) { section in
                Button(tr(section.title), role: .destructive) {
                    for key in section.keys { UserDefaults.standard.removeObject(forKey: key) }
                    reload()
                }
            }
            Button(tr("Cancel"), role: .cancel) {}
        } message: { Text(tr("Jobs, history and update preferences are kept.")) }
    }

    private var preferences: some View {
        NavigationSplitView(columnVisibility: .constant(.all)) {
            List(selection: Binding<SettingsTab?>(get: { tab }, set: { if let value = $0 { tab = value } })) {
                ForEach(SettingsTab.groups, id: \.self) { group in
                    let visible = group.filter(matches)
                    if !visible.isEmpty { Section { ForEach(visible, id: \.self) { sidebarRow($0) } } }
                }
            }
            .overlay { if !SettingsTab.allCases.contains(where: matches) { Text(tr("Nothing found.")).foregroundStyle(.secondary) } }
            .searchable(text: $query, placement: .sidebar, prompt: tr("Search settings"))
            .toolbar(removing: .sidebarToggle)
            .navigationSplitViewColumnWidth(230)
        } detail: {
            Form {
                Section { header }
                if tab == .keyboard { ShortcutSettings(model: model, query: query) } else { page }
            }
            .formStyle(.grouped).id(tab)
            .navigationTitle(tr(tab.rawValue))
            .toolbar {
                ToolbarItemGroup(placement: .navigation) {
                    Button(tr("Back"), systemImage: "chevron.backward") { step(from: &visited, to: &next) }.disabled(visited.isEmpty)
                    Button(tr("Forward"), systemImage: "chevron.forward") { step(from: &next, to: &visited) }.disabled(next.isEmpty)
                }
            }
        }
    }

    private func step(from source: inout [SettingsTab], to target: inout [SettingsTab]) {
        guard let destination = source.popLast() else { return }
        target.append(tab)
        stepping = true
        tab = destination
    }

    private func sidebarRow(_ item: SettingsTab) -> some View {
        let names = query.isEmpty ? [] : found(item).prefix(3).map(tr)
        return Label {
            VStack(alignment: .leading, spacing: 1) {
                Text(tr(item.rawValue))
                if !names.isEmpty { Text(names.joined(separator: ", ")).font(.caption).foregroundStyle(.secondary).lineLimit(2) }
            }
        } icon: { SettingsIcon(tab: item) }.tag(item)
    }

    private var header: some View {
        VStack(spacing: 2) {
            SettingsIcon(tab: tab, size: 48).padding(.bottom, 10)
            Text(tr(tab.rawValue)).font(.title.bold())
            Text(tr(tab.summary)).foregroundStyle(.secondary).multilineTextAlignment(.center)
        }.frame(maxWidth: .infinity).padding(.top, 14).padding(.bottom, 10).accessibilityElement(children: .combine)
    }

    @ViewBuilder private var page: some View {
        let options = labels(tab)
        controls(tab)
        if !options.isEmpty {
            Section {
                ForEach(options, id: \.0) { PreferenceToggle(key: $0.0, title: $0.1, fallback: $0.2, detail: Self.descriptions[$0.0]) }
            }
        }
    }

    @ViewBuilder private func controls(_ section: SettingsTab) -> some View {
        switch section {
        case .general:
            Section {
                Picker(tr("Language"), selection: $model.language) {
                    ForEach(languages, id: \.self) { code in
                        Text(Locale(identifier: code).localizedString(forIdentifier: code) ?? code).tag(code)
                    }
                }
                if isRightToLeft(model.language) != (NSApp.userInterfaceLayoutDirection == .rightToLeft) {
                    Text(tr("Reopen the app to change the layout direction.")).font(.caption).foregroundStyle(.secondary)
                }
            }
            Section {
                Toggle(tr("Menu bar"), isOn: $menuBar)
                Toggle(tr("Notifications"), isOn: $notify).onChange(of: notify) {
                    if notify {
                        Task {
                            do { notify = try await UNUserNotificationCenter.current().requestAuthorization(options: [.alert,.sound]) }
                            catch { notify = false; self.error = error.localizedDescription }
                        }
                    }
                }
                Toggle(tr("Open at login"), isOn: Binding(get: { login }, set: { enable in
                    Task {
                        do {
                            if enable { try SMAppService.mainApp.register() }
                            else { try await SMAppService.mainApp.unregister() }
                            login = SMAppService.mainApp.status == .enabled
                            if SMAppService.mainApp.status == .requiresApproval { SMAppService.openSystemSettingsLoginItems() }
                        } catch { self.error = error.localizedDescription }
                    }
                }))
            }
        case .appearance:
            Section {
                ThemePicker(theme: $theme)
            }
            Section {
                Toggle(tr("Advanced tools"), isOn: $model.advanced)
            }
        case .keyboard:
            EmptyView()
        case .imports:
            Section {
                Picker(selection: $previewMode) { ForEach(PreviewMode.allCases) { Text(tr($0.rawValue)).tag($0) } } label: {
                    SettingLabel(title: "Preview folders", detail: "Automatic opens the first three top-level folders.")
                }
                TextField(text: $exclude, prompt: Text(verbatim: "*.tmp; .DS_Store")) {
                    SettingLabel(title: "Exclude", detail: "Exclude names on import (separate patterns with a semicolon)")
                }
            }
        case .extraction:
            Section {
                LabeledContent {
                    Button(tr("Choose folder…")) { model.chooseOutput(asDefault: true) }
                    if !outputFolder.isEmpty { Button(tr("Reset"), action: model.resetDefault) }
                } label: {
                    Text(tr("Default output location"))
                    Text(outputFolder.isEmpty ? tr("Next to the first ZIP file") : outputFolder).textSelection(.enabled)
                }.disabled(model.busy)
            }
        case .performance:
            Section {
                Picker(tr("Performance"), selection: $performance) {
                    ForEach(["Quiet","Balanced","Maximum"], id: \.self) { Text(tr($0)).tag($0) }
                }
                if performance == "Balanced" { number("ZIPs processed in parallel", $workers, 1...8) }
                number("Parallel jobs", $parallel, 1...4)
            }
        case .automation:
            Section {
                Picker(tr("Remove completed jobs"), selection: $cleanupHours) {
                    ForEach(Profile.cleanupChoices, id: \.hours) { Text(tr($0.title)).tag($0.hours) }
                }
                LabeledContent(tr("Watch folders")) {
                    Button(tr("Watch folders…")) { updates.settingsWindow?.orderOut(nil); model.window?.makeKeyAndOrderFront(nil); model.sheet = .watch }
                }
            }
        case .profile:
            Section {
                Toggle(tr("Portable profile"), isOn: Binding(get: { portable }, set: { value in
                    let previous = portable
                    portable = value
                    do {
                        if Extraction.itemExists(Profile.location) {
                            let backup = Profile.directory.appendingPathComponent("workspace-\(UUID().uuidString).json")
                            try FileManager.default.copyItem(at: Profile.location, to: backup)
                        }
                        try model.profile.save()
                        if value { try Profile.backup(to: Profile.preferences) }
                    } catch { portable = previous; self.error = error.localizedDescription }
                })).disabled(model.working)
                Text(Profile.directory.path).font(.caption).textSelection(.enabled)
            }
            Section {
                HStack {
                    Spacer()
                    Button(tr("Back up settings")) {
                        if let url = model.saveURL("Settings.plist") {
                            do { try Profile.backup(to: url, presets: model.profile.presets) } catch { self.error = error.localizedDescription }
                        }
                    }
                    Button(tr("Restore settings")) {
                        let panel = NSOpenPanel()
                        if panel.runModal() == .OK, let url = panel.url {
                            let confirm = NSAlert()
                            confirm.messageText = tr("Restore preferences?")
                            confirm.informativeText = tr("Only restore a backup you trust. Existing presets will be replaced.")
                            confirm.addButton(withTitle: tr("Restore"))
                            confirm.addButton(withTitle: tr("Cancel"))
                            if confirm.runModal() == .alertFirstButtonReturn {
                                do {
                                    if let presets = try Profile.restore(from: url) { model.profile.presets = presets }
                                    reload()
                                } catch { self.error = error.localizedDescription }
                            }
                        }
                    }
                    Button(tr("Reset settings…")) { reset = true }
                }
            }
        case .updates:
            Section {
                LabeledContent {
                    Button(tr(updates.button)) { updates.advance(model) }.primaryAction().disabled(updates.working || model.working)
                } label: {
                    Text(verbatim: "Google Drive Extractor \(VersionNote.current)")
                    Text(trm(updates.status))
                }
                if updates.working {
                    ProgressView(value: updates.fraction).progressViewStyle(.linear)
                    if updates.cancellable { Button(tr("Cancel")) { updates.cancel() } }
                }
            }
            Section {
                Toggle(isOn: Binding(get: { updates.automatic }, set: updates.setAutomatic)) {
                    SettingLabel(title: "Automatic updates", detail: "Check for and download updates at startup. Restart when ready to install.")
                }.disabled(!updates.supportsInstallation)
                Toggle(isOn: $prereleases) {
                    SettingLabel(title: "Prereleases", detail: "Get early versions from GitHub. They can be less stable.")
                }.disabled(updates.working)
            }
            Section {
                LabeledContent(tr("Release notes")) { Button(tr("View Release Notes")) { model.notesOpen = true } }
                LabeledContent(tr("Earlier versions")) { Button(tr("Choose version…")) { versions = true }.disabled(model.working || updates.working) }
                Link(tr("Source Code and Issues"), destination: Updates.project)
                Link("GitHub Releases", destination: Updates.releases)
            }
        }
    }

    private func number(_ title: String, _ value: Binding<Int>, _ range: ClosedRange<Int>) -> some View {
        LabeledContent(tr(title)) {
            HStack(spacing: 6) {
                Text(value.wrappedValue.formatted()).monospacedDigit().foregroundStyle(.secondary)
                Stepper(tr(title), value: value, in: range).labelsHidden()
            }
        }
    }

    private func reload() {
        model.language = UserDefaults.standard.string(forKey: "language") ?? "en"
        model.advanced = UserDefaults.standard.bool(forKey: "advanced")
        model.applyTheme()
        model.persist()
        model.preferencesChanged?()
    }
}

private struct PreferenceToggle: View {
    @AppStorage var value: Bool
    let title: String
    let detail: String?
    init(key: String, title: String, fallback: Bool, detail: String? = nil) {
        self.detail = detail
        _value = AppStorage(wrappedValue: fallback, key)
        self.title = title
    }
    var body: some View { Toggle(isOn: $value) { SettingLabel(title: title, detail: detail) } }
}

private struct SettingLabel: View {
    let title: String
    let detail: String?
    var body: some View {
        // The form styles a second text as the description.
        Text(tr(title))
        if let detail { Text(tr(detail)) }
    }
}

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
            Text(tr("Release Notes")).font(.title2.weight(.semibold))
            Picker(tr("Version"), selection: $selected) {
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
                    Text(tr("There are no release notes for this version.")).foregroundStyle(.secondary)
                }
            }.id(selected)
            HStack {
                Spacer()
                Button(tr("Done")) { dismiss() }.keyboardShortcut(.defaultAction)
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
