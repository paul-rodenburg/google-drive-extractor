import SwiftUI

@main
struct WorkspaceChecks {
    @MainActor static func main() async throws {
        let app = NSApplication.shared
        app.setActivationPolicy(.prohibited)
        let defaults = UserDefaults.standard
        defaults.set(true, forKey: "portable")
        defaults.set(false, forKey: "watchDownloads")
        defaults.set(false, forKey: "notify")
        defaults.set(false, forKey: "openWhenDone")
        defaults.set(false, forKey: "trash")
        defaults.set(true, forKey: "group")
        defaults.removeObject(forKey: "shortcuts")
        let model = Workspace()
        let controller = NSHostingController(rootView: WorkspaceView(model: model))
        let window = NSWindow(contentViewController: controller)
        window.setContentSize(NSSize(width: 1100, height: 720))
        let settings = NSHostingController(rootView: SettingsView(model: model, updates: Updates(), tab: .constant(.general)))
        settings.view.layoutSubtreeIfNeeded()
        let folder = Profile.directory
        precondition(folder.path.contains(".build"))
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        model.start()
        model.example()
        for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
        precondition(model.activeID != nil && model.plan.archives.count == 2)
        precondition(model.plan.fileCount == 4)
        window.contentView?.layoutSubtreeIfNeeded()
        model.job.filter.query = "csv"
        model.perform(.select)
        precondition(model.job.checked.count == 2)
        model.perform(.flatten)
        for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
        precondition(model.plan.folders.isEmpty)
        model.perform(.undo)
        for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
        precondition(model.plan.folders.count == 1)
        model.duplicate(model.job)
        model.removeJob(model.job.id)
        precondition(model.page == .queue && model.profile.jobs.count == 1)
        model.notices.first { $0.id == "removed" }?.run?()
        precondition(model.profile.jobs.count == 2 && model.activeID == model.profile.jobs[0].id)
        model.removeJob(model.job.id)
        model.openJob(model.profile.jobs[0].id)
        model.persist()
        let stored = try JSONDecoder().decode(Profile.self, from: Data(contentsOf: Profile.location))
        precondition(stored.active == model.activeID)
        model.job.options.parent = folder
        model.job.options.readBack = true
        model.duplicate(model.job)
        model.parallel = 2
        model.page = .queue
        model.queue()
        model.pause()
        try await Task.sleep(for: .milliseconds(200))
        precondition(model.running.count == 2)
        // The rest of the window stays usable, but the extracted jobs are read-only.
        precondition(model.available && model.enabled(.newJob) && !model.enabled(.queue))
        model.removeJob(model.profile.jobs[0].id)
        precondition(model.profile.jobs.count == 2)
        window.contentView?.layoutSubtreeIfNeeded()
        model.saveForLater()
        for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
        precondition(!model.working && !model.paused && model.locked.isEmpty)
        precondition(model.profile.jobs.allSatisfy { $0.checkpoint != nil })
        model.extractJobs(model.profile.jobs.map(\.id))
        for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
        precondition(model.profile.history.count == 2 && model.profile.jobs.allSatisfy { $0.completed != nil })
        precondition(Set(model.profile.history.map(\.target)).count == 2)
        precondition(model.page == .results && model.results?.records.count == 2 && model.results?.failures.isEmpty == true)
        window.contentView?.layoutSubtreeIfNeeded()
        // A job that cannot start is reported without stopping the other jobs in its batch.
        let broken = model.profile.jobs[0].id
        model.openJob(broken)
        model.job.options.name = "a/b"
        model.extractJobs(model.profile.jobs.map(\.id))
        for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
        precondition(model.results?.failures.map(\.id) == [broken] && model.results?.records.count == 1)
        precondition(model.enabled(.retry) && model.state(model.profile.jobs[0]) == .failed)
        model.openJob(broken)
        model.job.options.name = "Trip"
        model.retry()
        for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
        precondition(model.results?.failures.isEmpty == true)
        // Filters by kind, sorting without filtering and the selection totals.
        model.openJob(broken)
        model.job.checked = []
        model.job.filter = ReviewFilter()
        model.job.filter.kind = "Images"
        precondition(model.stats(model.job).matching == 0 && model.job.filter.filtering)
        model.job.filter = ReviewFilter()
        model.job.filter.sort = "Source ZIP"
        precondition(!model.job.filter.filtering && model.job.filter.active)
        model.perform(.select)
        precondition(model.stats(model.job).checked == 4 && model.stats(model.job).bytes == model.plan.root.bytes)
        // Keys on the file list. Delete excludes the selected row and a remapped key takes over.
        func table(_ view: NSView) -> NSOutlineView? { (view as? NSOutlineView).flatMap { $0.tableColumns.count > 1 ? $0 : nil } ?? view.subviews.lazy.compactMap(table).first }
        model.job.checked = []
        model.job.filter = ReviewFilter()
        window.contentView?.layoutSubtreeIfNeeded()
        try await Task.sleep(for: .milliseconds(200))
        let list = table(controller.view)!
        func press(_ code: CGKeyCode) { list.keyDown(with: NSEvent(cgEvent: CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: true)!)!) }
        for key in ["⌫", "F5"] {
            Shortcuts.set(.exclude, key)
            let count = model.plan.fileCount
            list.selectRowIndexes([list.numberOfRows - 1], byExtendingSelection: false)
            try await Task.sleep(for: .milliseconds(100))
            press(key == "F5" ? 51 : 96)
            try await Task.sleep(for: .milliseconds(100))
            precondition(!model.working && model.plan.fileCount == count)
            press(key == "F5" ? 96 : 51)
            for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
            precondition(model.plan.fileCount < count)
            model.perform(.undo)
            for _ in 0..<200 where model.working { try await Task.sleep(for: .milliseconds(50)) }
            precondition(model.plan.fileCount == count)
            try await Task.sleep(for: .milliseconds(100))
        }
        defaults.removeObject(forKey: "shortcuts")
        // Shortcuts: menus, conflicts, defaults and settings backups.
        precondition(Set(Tool.groups.flatMap(\.tools)) == Set(Tool.allCases) && Tool.groups.flatMap(\.tools).count == Tool.allCases.count)
        let standard = Tool.allCases.map(\.standardKey).filter { !$0.isEmpty }
        precondition(Set(standard).count == standard.count && standard.allSatisfy { Shortcut($0)?.text == $0 })
        precondition(Tool.allCases.allSatisfy { $0.standardKey.isEmpty || Shortcuts.problem($0, Shortcut($0.standardKey)!) == nil })
        let search = Shortcut("⌘F")!
        precondition(Shortcuts.owner(search) == .find)
        Shortcuts.set(.filter, search.text)
        precondition(Tool.filter.key == "⌘F" && Tool.find.key.isEmpty && Shortcuts.owner(search) == .filter)
        precondition(Shortcuts.problem(.filter, Shortcut("⌘Q")!) != nil && Shortcuts.problem(.filter, Shortcut("E")!) != nil)
        precondition(Shortcuts.problem(.filter, Shortcut("⌫")!) != nil && Shortcuts.problem(.filter, Shortcut("F5")!) == nil)
        for text in ["⇧⌘J", "⌘J", "F5", "⌃⌘⌫", "⌥⌘↓"] {
            let shortcut = Shortcut(text)!
            Shortcuts.set(.verify, text)
            let menu = NSMenu()
            let item = menu.addItem(withTitle: "Test", action: nil, keyEquivalent: "")
            Shortcuts.apply(.verify, to: item)
            precondition(shortcut.text == text && !item.keyEquivalent.isEmpty && item.keyEquivalentModifierMask == shortcut.modifiers)
        }
        let keys = folder.appendingPathComponent("Keys.plist")
        try Profile.backup(to: keys)
        UserDefaults.standard.removeObject(forKey: "shortcuts")
        precondition(Tool.find.key == "⌘F" && Tool.verify.key.isEmpty)
        try Profile.restore(from: keys)
        precondition(Tool.filter.key == "⌘F" && Tool.verify.key == "⌥⌘↓" && Tool.find.key.isEmpty)
        Shortcuts.set(.find, "⌘F")
        Shortcuts.set(.verify, "")
        precondition(UserDefaults.standard.object(forKey: "shortcuts") == nil)
        precondition(!Shortcuts.valid(["Filter": "⌘F", "Verify": "⌘F"]) && !Shortcuts.valid(["Filter": "nonsense"]))
        for tab in SettingsTab.allCases {
            let page = NSHostingController(rootView: SettingsView(model: model, updates: Updates(), tab: .constant(tab)))
            page.view.layoutSubtreeIfNeeded()
        }
        // Finder holds a coordinated write while the app fills a dragged folder, so the app must not wait for another one.
        let dragged = model.plan.root.children.first { $0.folder }!
        let promise = PreviewFilePromise(item: dragged, plan: model.plan, preserveDates: true)
        let dropURL = folder.appendingPathComponent("Dropped folder")
        let dropped = DispatchSemaphore(value: 0)
        let promised = promise.provider()
        var claimError: NSError?
        NSFileCoordinator().coordinate(writingItemAt: dropURL, options: [], error: &claimError) { url in
            DispatchQueue.global().async { promise.filePromiseProvider(promised, writePromiseTo: url) { error in if error == nil { dropped.signal() } } }
            precondition(dropped.wait(timeout: .now() + 10) == .success)
        }
        precondition(claimError == nil && FileManager.default.fileExists(atPath: dropURL.path))
        // The Settings sidebar stays, also when SwiftUI allows it to collapse again.
        let settingsWindow = NSWindow(contentViewController: settings)
        settingsWindow.layoutIfNeeded()
        let lock = SidebarLock(settingsWindow)!
        lock.item.canCollapse = true
        precondition(!lock.item.canCollapse)
        lock.item.isCollapsed = true
        precondition(!lock.item.isCollapsed)
        let backup = folder.appendingPathComponent("Test.plist")
        try Profile.backup(to: backup, presets: ["test": OutputOptions()])
        let presets = try Profile.restore(from: backup)
        precondition(presets?["test"] != nil)
        precondition(Updates().responds(to: NSSelectorFromString("feedURLStringForUpdater:")))
        // Windows-only releases, drafts and releases without a feed are left out. Tags may be shorter than versions.
        let published = """
        [{"tag_name":"1.1.1","draft":false,"prerelease":false,"assets":[{"name":"releases.win.json"},{"name":"DriveExtractor-1.1.1-full.nupkg"}]},
         {"tag_name":"1.1","draft":false,"prerelease":false,"assets":[{"name":"DriveExtractor-1.1.0-macOS.dmg"},{"name":"appcast.xml"}]},
         {"tag_name":"1.10.0","draft":false,"prerelease":false,"assets":[{"name":"DriveExtractor-1.10.0-macOS.dmg"},{"name":"appcast.xml"}]},
         {"tag_name":"2.0.0","draft":false,"prerelease":true,"assets":[{"name":"DriveExtractor-2.0.0-macOS.dmg"},{"name":"appcast.xml"}]},
         {"tag_name":"1.9.0","draft":true,"prerelease":false,"assets":[{"name":"DriveExtractor-1.9.0-macOS.dmg"},{"name":"appcast.xml"}]},
         {"tag_name":"1.8.0","draft":false,"prerelease":false,"assets":[{"name":"DriveExtractor-1.8.0-macOS.dmg"}]}]
        """.data(using: .utf8)!
        let releases = try MacRelease.parse(published, prereleases: false)
        precondition(releases.count == 6 && releases.releases.map(\.build) == ["1.10.0", "1.1.0"])
        precondition(releases.releases[1].feed.absoluteString == "https://github.com/paul-rodenburg/google-drive-extractor/releases/download/1.1/appcast.xml")
        let early = try MacRelease.parse(published, prereleases: true)
        precondition(early.releases.first?.build == "2.0.0")
        model.language = "nl"
        precondition(tr("Settings") == "Instellingen")
        print("macOS workspace checks passed")
    }
}
