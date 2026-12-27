import AppKit
import Combine
import SwiftUI
import UserNotifications

@MainActor
final class SettingsNavigation: ObservableObject {
    @Published var tab = SettingsTab.general
}

struct HostedSettings: View {
    @ObservedObject var navigation: SettingsNavigation
    let workspace: Workspace
    let updates: Updates

    var body: some View {
        SettingsView(model: workspace, updates: updates, tab: $navigation.tab)
    }
}

@MainActor
final class Application: NSObject, NSApplicationDelegate, NSWindowDelegate, NSMenuDelegate, NSMenuItemValidation, UNUserNotificationCenterDelegate {
    private let name = "Google Drive Extractor"
    private let workspace = Workspace()
    private let updates = Updates()
    private let navigation = SettingsNavigation()
    private var mainWindow: NSWindow?
    private var settingsWindow: NSWindow?
    private var sidebarLock: SidebarLock?
    private var statusItem: NSStatusItem?
    private var quitPending = false
    private var updateFound: AnyCancellable?

    func applicationDidFinishLaunching(_ notification: Notification) {
        buildMenu()
        NSApp.servicesProvider = self
        let notifications = UNUserNotificationCenter.current()
        notifications.delegate = self
        registerNotifications()
        workspace.appCommand = { [weak self] tool in
            guard let self else { return }
            showSettings(tab: tool == .keyboard ? .keyboard : .updates)
            if tool == .keyboard { return }
            if tool == .notes { workspace.notesOpen = true }
            else { updates.advance(workspace) }
        }
        updateFound = updates.$found.sink { [weak self] in self?.workspace.updateAvailable = $0 }
        workspace.settings = { [weak self] in self?.openSettings() }
        workspace.preferencesChanged = { [weak self] in
            self?.buildMenu()
            self?.registerNotifications()
            self?.refreshStatus()
        }
        refreshStatus()
        workspace.applyTheme()
        workspace.operationEnded = { [weak self] in self?.finishClose() }
        showMainWindow()
        NSApp.activate()
        let recovery = LaunchRecovery.begin()
        let interrupted = UserDefaults.standard.bool(forKey: "sessionOpen")
        UserDefaults.standard.set(true, forKey: "sessionOpen")
        workspace.start()
        if interrupted && !workspace.profile.jobs.isEmpty {
            workspace.show(Notice(id: "recovered", icon: "arrow.counterclockwise.circle.fill",
                                  text: tr("The app closed unexpectedly. Your open jobs and preview edits were restored.")))
        }
        updates.start()
        if recovery { showSettings(tab: .updates); updates.recovery = true }
        let paths = CommandLine.arguments.dropFirst().filter { !$0.hasPrefix("-") && FileManager.default.fileExists(atPath: $0) }
        workspace.importURLs(paths.map { URL(fileURLWithPath: $0) })
    }

    private func registerNotifications() {
        func action(_ id: String, _ title: String, _ options: UNNotificationActionOptions = []) -> UNNotificationAction {
            UNNotificationAction(identifier: id, title: tr(title), options: options)
        }
        let save = action("save", "Save for later")
        let categories = [("running", [action("pause", "Pause"), save]), ("paused", [action("resume", "Resume"), save]),
                          ("finished", [action("open", "Open folder")]), ("failed", [action("retry", "Retry failed jobs", .foreground)])]
        UNUserNotificationCenter.current().setNotificationCategories(Set(categories.map {
            UNNotificationCategory(identifier: $0.0, actions: $0.1, intentIdentifiers: [])
        }))
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                            withCompletionHandler completion: @escaping (UNNotificationPresentationOptions) -> Void) {
        completion([.banner, .list])
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                            withCompletionHandler completion: @escaping () -> Void) {
        let action = response.actionIdentifier
        let info = response.notification.request.content.userInfo
        let batch = info["batch"] as? String
        let folders = info["folders"] as? [String] ?? []
        Task { @MainActor in
            defer { completion() }
            if action == UNNotificationDefaultActionIdentifier {
                reveal()
                if workspace.available { workspace.page = workspace.extracting ? .queue : workspace.results == nil ? .history : .results }
            } else if action == "open" {
                for path in folders where Extraction.itemExists(URL(fileURLWithPath: path)) { NSWorkspace.shared.open(URL(fileURLWithPath: path)) }
            } else if action == "retry", batch == workspace.batchID {
                reveal()
                workspace.perform(.retry)
            } else if batch == workspace.batchID, workspace.extracting {
                if action == "save" { workspace.saveForLater() }
                if action == (workspace.paused ? "resume" : "pause") { workspace.pause() }
            }
        }
    }

    private func showMainWindow() {
        if let mainWindow { mainWindow.makeKeyAndOrderFront(nil); return }
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1140, height: 735),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                              backing: .buffered, defer: false)
        window.title = name
        window.toolbarStyle = .unified
        window.contentViewController = NSHostingController(rootView: WorkspaceView(model: workspace))
        window.contentMinSize = NSSize(width: 820, height: 540)
        // Assigning the controller shrinks the window to its smallest size.
        window.setContentSize(NSSize(width: 1140, height: 735))
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.center()
        window.setFrameAutosaveName("ExtractionWorkspace")
        workspace.window = window
        mainWindow = window
        window.makeKeyAndOrderFront(nil)
    }

    @objc private func openSettings() { showSettings(tab: nil) }

    private func showSettings(tab: SettingsTab?) {
        if let tab { navigation.tab = tab }
        if settingsWindow == nil {
            // Like System Settings, the window has one width and grows in height.
            let size = NSSize(width: 760, height: 640)
            let window = NSWindow(contentRect: NSRect(origin: .zero, size: size),
                                  styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
            window.title = tr("Settings")
            window.toolbarStyle = .unified
            let controller = NSHostingController(rootView: HostedSettings(navigation: navigation, workspace: workspace, updates: updates))
            // SwiftUI would otherwise replace the size limits below.
            controller.sizingOptions = []
            window.contentViewController = controller
            window.contentMinSize = NSSize(width: size.width, height: 480)
            window.contentMaxSize = NSSize(width: size.width, height: .greatestFiniteMagnitude)
            window.setContentSize(size)
            window.collectionBehavior = .fullScreenNone
            window.isReleasedWhenClosed = false
            window.center()
            window.layoutIfNeeded()
            sidebarLock = SidebarLock(window)
            settingsWindow = window
            updates.settingsWindow = window
        }
        settingsWindow?.makeKeyAndOrderFront(nil)
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        showMainWindow()
        workspace.importURLs(urls)
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if !flag { showMainWindow() }
        return true
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        guard sender === mainWindow, workspace.working else { return true }
        if UserDefaults.standard.bool(forKey: "background") { return true }
        workspace.close()
        return false
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard workspace.working else { return .terminateNow }
        quitPending = true
        workspace.close()
        return .terminateLater
    }

    func applicationWillTerminate(_ notification: Notification) {
        workspace.persist()
        UserDefaults.standard.set(false, forKey: "sessionOpen")
        LaunchRecovery.finish()
    }

    @objc func extractZIPs(_ pasteboard: NSPasteboard, userData: String?, error: AutoreleasingUnsafeMutablePointer<NSString?>) {
        let files = pasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
        showMainWindow()
        NSApp.activate()
        workspace.importURLs(files)
    }

    private func refreshStatus() {
        if let statusItem { NSStatusBar.system.removeStatusItem(statusItem); self.statusItem = nil }
        guard UserDefaults.standard.bool(forKey: "menuBar") else { return }
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = NSImage(systemSymbolName: "archivebox", accessibilityDescription: name)
        item.menu = applicationDockMenu(NSApp)
        item.menu?.delegate = self
        statusItem = item
    }

    func applicationDockMenu(_ sender: NSApplication) -> NSMenu? {
        let menu = NSMenu()
        fill(menu)
        return menu
    }

    private func fill(_ menu: NSMenu) {
        menu.removeAllItems()
        func add(_ title: String, _ action: Selector) {
            menu.addItem(withTitle: tr(title), action: action, keyEquivalent: "").target = self
        }
        add(name, #selector(reveal))
        if workspace.extracting && !workspace.stopping {
            add(workspace.paused ? "Resume" : "Pause", #selector(pause))
            add("Save for later", #selector(save))
            add("Cancel extraction", #selector(stop))
        } else if workspace.enabled(.queue) { add("Extract queue", #selector(runQueue)) }
    }

    func menuNeedsUpdate(_ menu: NSMenu) { fill(menu) }

    @objc private func reveal() { showMainWindow(); NSApp.activate() }
    @objc private func pause() { workspace.pause() }
    @objc private func save() { workspace.saveForLater() }
    @objc private func stop() { workspace.cancelTransfer() }
    @objc private func runQueue() { reveal(); workspace.perform(.queue) }
    @objc private func performTool(_ item: NSMenuItem) {
        guard let tool = item.representedObject as? Tool, workspace.sheet == nil else { return }
        if ![.settings, .keyboard, .notes].contains(tool) { reveal() }
        workspace.perform(tool)
    }
    @objc private func toggleSidebar() { NSApp.sendAction(#selector(NSSplitViewController.toggleSidebar(_:)), to: nil, from: self) }
    @objc private func selectItems() {
        if NSApp.keyWindow?.firstResponder is NSText { NSApp.sendAction(#selector(NSText.selectAll(_:)), to: nil, from: self) }
        else { workspace.perform(.select) }
    }
    @objc private func undoEdit() {
        if let text = NSApp.keyWindow?.firstResponder as? NSText { text.undoManager?.undo() }
        else { workspace.perform(.undo) }
    }

    private func finishClose() {
        guard !workspace.working else { return }
        if quitPending {
            quitPending = false
            NSApp.reply(toApplicationShouldTerminate: workspace.closing)
        } else if workspace.closing {
            mainWindow?.close()
        }
        if workspace.closing { workspace.didClose() }
    }

    @objc private func togglePreference(_ item: NSMenuItem) {
        guard let key = item.representedObject as? String else { return }
        if key == "advanced" { workspace.advanced.toggle() }
        else { UserDefaults.standard.set(!UserDefaults.standard.bool(forKey: key), forKey: key) }
    }

    func validateMenuItem(_ item: NSMenuItem) -> Bool {
        if let key = item.representedObject as? String { item.state = UserDefaults.standard.bool(forKey: key) ? .on : .off }
        let editing = NSApp.keyWindow?.firstResponder is NSText
        switch item.action {
        case #selector(performTool(_:)):
            guard let tool = item.representedObject as? Tool else { return false }
            if [.settings, .keyboard, .notes].contains(tool) { return true }
            // Text fields keep their own keys. The menu itself stays available.
            if editing, NSApp.currentEvent?.type == .keyDown, [.rename, .move, .exclude].contains(tool) { return false }
            return workspace.sheet == nil && workspace.enabled(tool)
        case #selector(undoEdit): return editing || (workspace.sheet == nil && workspace.enabled(.undo))
        case #selector(selectItems): return editing || (workspace.sheet == nil && workspace.enabled(.select))
        case #selector(toggleSidebar): return NSApp.keyWindow === mainWindow
        case #selector(showHelp): return workspace.sheet == nil && workspace.available
        default: return true
        }
    }

    @objc private func showHelp() { showMainWindow(); workspace.help() }
    @objc private func checkForUpdates() { showSettings(tab: .updates); updates.advance(workspace) }

    private func buildMenu() {
        let bar = NSMenu()
        NSApp.mainMenu = bar
        func menu(_ title: String) -> NSMenu {
            let parent = NSMenuItem()
            let menu = NSMenu(title: tr(title))
            parent.submenu = menu
            bar.addItem(parent)
            return menu
        }
        func add(_ menu: NSMenu, _ title: String, _ action: Selector, _ key: String = "", target: AnyObject? = nil) {
            let item = menu.addItem(withTitle: tr(title), action: action, keyEquivalent: key)
            item.target = target
        }

        let application = menu(name)
        add(application, trf("About {0}", name), #selector(NSApplication.orderFrontStandardAboutPanel(_:)))
        application.addItem(.separator())
        add(application, "Settings…", #selector(openSettings), target: self)
        Shortcuts.apply(.settings, to: application.items.last!)
        add(application, "Check for Updates…", #selector(checkForUpdates), target: self)
        Shortcuts.apply(.updates, to: application.items.last!)
        application.addItem(.separator())
        add(application, trf("Hide {0}", name), #selector(NSApplication.hide(_:)), "h")
        add(application, "Hide Others", #selector(NSApplication.hideOtherApplications(_:)), "h")
        application.items.last?.keyEquivalentModifierMask = [.command, .option]
        add(application, "Show All", #selector(NSApplication.unhideAllApplications(_:)))
        application.addItem(.separator())
        add(application, trf("Quit {0}", name), #selector(NSApplication.terminate(_:)), "q")

        func tool(_ menu: NSMenu, _ tool: Tool) {
            add(menu, tool.rawValue, #selector(performTool(_:)), target: self)
            menu.items.last!.representedObject = tool
            Shortcuts.apply(tool, to: menu.items.last!)
        }
        func submenu(_ menu: NSMenu, _ title: String, _ tools: [Tool]) {
            let list = NSMenu(title: tr(title))
            for item in tools { tool(list, item) }
            menu.addItem(withTitle: list.title, action: nil, keyEquivalent: "").submenu = list
        }
        let file = menu(menuTitle("File menu"))
        tool(file, .newJob)
        tool(file, .add)
        tool(file, .folder)
        tool(file, .drive)
        file.addItem(.separator())
        tool(file, .options)
        tool(file, .renameJob)
        tool(file, .duplicateJob)
        tool(file, .removeJob)
        file.addItem(.separator())
        tool(file, .importJobs)
        tool(file, .exportJobs)
        tool(file, .watch)
        file.addItem(.separator())
        add(file, "Close Window", #selector(NSWindow.performClose(_:)), "w")

        let edit = menu("Edit")
        add(edit, "Undo", #selector(undoEdit), target: self)
        Shortcuts.apply(.undo, to: edit.items.last!)
        add(edit, "Cut", #selector(NSText.cut(_:)), "x")
        add(edit, "Copy", #selector(NSText.copy(_:)), "c")
        add(edit, "Paste", #selector(NSText.paste(_:)), "v")
        add(edit, "Select All", #selector(selectItems), target: self)
        Shortcuts.apply(.select, to: edit.items.last!)
        tool(edit, .clear)
        edit.addItem(.separator())
        tool(edit, .find)
        tool(edit, .shortcuts)

        let view = menu("View")
        add(view, "Show or hide the sidebar", #selector(toggleSidebar), "s", target: self)
        view.items.last?.keyEquivalentModifierMask = [.control, .command]
        view.addItem(.separator())
        tool(view, .queuePage)
        tool(view, .saved)
        tool(view, .history)
        view.addItem(.separator())
        tool(view, .expand)
        for (key, title) in [("advanced", "Advanced tools"), ("hideSources", "Hide source ZIP panel"), ("compact", "Compact layout")] {
            add(view, title, #selector(togglePreference(_:)), target: self)
            view.items.last?.representedObject = key
        }
        view.addItem(.separator())
        tool(view, .fullscreen)

        let review = menu("Review")
        for commands in [[Tool.rename, .move, .exclude, .restore], [.filter, .sort, .reset], [.verify, .parts, .duplicates, .compare, .thumbnails, .sizes, .summary]] {
            for command in commands { tool(review, command) }
            review.addItem(.separator())
        }
        submenu(review, "Selection and folders", Tool.folders)
        submenu(review, "Tools", Tool.checks)
        let extraction = menu("Extraction")
        tool(extraction, .extract)
        tool(extraction, .queue)
        extraction.addItem(.separator())
        for command in [Tool.pause, .saveLater, .cancel, .retry] { tool(extraction, command) }

        let window = menu("Window")
        NSApp.windowsMenu = window
        add(window, "Minimize", #selector(NSWindow.performMiniaturize(_:)), "m")
        add(window, "Zoom", #selector(NSWindow.performZoom(_:)))
        window.addItem(.separator())
        add(window, "Bring All to Front", #selector(NSApplication.arrangeInFront(_:)))

        let help = menu("Help")
        NSApp.helpMenu = help
        tool(help, .keyboard)
        tool(help, .tour)
        tool(help, .notes)
        tool(help, .diagnostics)
        let services = NSMenu(title: tr("Services"))
        NSApp.servicesMenu = services
        let serviceItem = NSMenuItem()
        serviceItem.submenu = services
        serviceItem.title = tr("Services")
        application.insertItem(serviceItem, at: 5)
        application.insertItem(.separator(), at: 6)
        add(help, "How It Works", #selector(showHelp), target: self)
    }
}

@main
struct DriveExtractorApp {
    @MainActor static func main() {
        let args = Array(CommandLine.arguments.dropFirst())
        if let first = args.first, ["--help", "--verify", "--extract"].contains(first) {
            do { try CLI.run(args); exit(0) }
            catch { FileHandle.standardError.write(Data((error.localizedDescription + "\n").utf8)); exit(1) }
        }
        Profile.loadPreferences()
        // AppKit picks the direction of the title bar and toolbar once, at launch.
        // They only read stored settings, and the rest of the window follows them until the next launch.
        let mirrored = isRightToLeft(UserDefaults.standard.string(forKey: "language") ?? "en")
        UserDefaults.standard.set(mirrored, forKey: "AppleTextDirection")
        UserDefaults.standard.set(mirrored, forKey: "NSForceRightToLeftWritingDirection")
        let app = NSApplication.shared
        let delegate = Application()
        app.delegate = delegate
        app.setActivationPolicy(.regular)
        withExtendedLifetime(delegate) { app.run() }
    }
}
