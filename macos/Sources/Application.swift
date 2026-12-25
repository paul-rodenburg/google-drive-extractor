import AppKit
import SwiftUI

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
final class Application: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private let name = "Google Drive Extractor"
    private let workspace = Workspace()
    private let updates = Updates()
    private let navigation = SettingsNavigation()
    private var mainWindow: NSWindow?
    private var settingsWindow: NSWindow?
    private var quitPending = false

    func applicationDidFinishLaunching(_ notification: Notification) {
        buildMenu()
        workspace.applyTheme()
        workspace.operationEnded = { [weak self] in self?.finishClose() }
        showMainWindow()
        NSApp.activate()
        updates.start()
        let paths = CommandLine.arguments.dropFirst().filter { !$0.hasPrefix("-psn_") }
        workspace.importURLs(paths.map { URL(fileURLWithPath: $0) })
    }

    private func showMainWindow() {
        if let mainWindow { mainWindow.makeKeyAndOrderFront(nil); return }
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1060, height: 660),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.title = name
        window.contentView = NSHostingView(rootView: WorkspaceView(model: workspace))
        window.contentMinSize = NSSize(width: 810, height: 520)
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
            let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 570, height: 360),
                                  styleMask: [.titled, .closable], backing: .buffered, defer: false)
            window.title = "Settings"
            window.contentView = NSHostingView(rootView: HostedSettings(navigation: navigation, workspace: workspace, updates: updates))
            window.isReleasedWhenClosed = false
            window.center()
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
        guard sender === mainWindow, workspace.busy else { return true }
        workspace.cancel(closing: true)
        return false
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard workspace.busy else { return .terminateNow }
        quitPending = true
        workspace.cancel(closing: true)
        return .terminateLater
    }

    private func finishClose() {
        if quitPending {
            quitPending = false
            NSApp.reply(toApplicationShouldTerminate: workspace.closing)
        } else if workspace.closing {
            mainWindow?.close()
        }
        if workspace.closing { workspace.didClose() }
    }

    @objc private func addZIPs() { showMainWindow(); workspace.chooseZIPs() }
    @objc private func addFolder() { showMainWindow(); workspace.chooseFolder() }
    @objc private func showHelp() { showMainWindow(); workspace.help() }
    @objc private func checkForUpdates() { showSettings(tab: .updates); updates.advance(workspace) }

    private func buildMenu() {
        let bar = NSMenu()
        NSApp.mainMenu = bar
        func menu(_ title: String) -> NSMenu {
            let parent = NSMenuItem()
            let menu = NSMenu(title: title)
            parent.submenu = menu
            bar.addItem(parent)
            return menu
        }
        func add(_ menu: NSMenu, _ title: String, _ action: Selector, _ key: String = "", target: AnyObject? = nil) {
            let item = menu.addItem(withTitle: title, action: action, keyEquivalent: key)
            item.target = target
        }

        let application = menu(name)
        add(application, "About " + name, #selector(NSApplication.orderFrontStandardAboutPanel(_:)))
        application.addItem(.separator())
        add(application, "Settings…", #selector(openSettings), ",", target: self)
        add(application, "Check for Updates…", #selector(checkForUpdates), target: self)
        application.addItem(.separator())
        add(application, "Hide " + name, #selector(NSApplication.hide(_:)), "h")
        add(application, "Hide Others", #selector(NSApplication.hideOtherApplications(_:)), "h")
        application.items.last?.keyEquivalentModifierMask = [.command, .option]
        add(application, "Show All", #selector(NSApplication.unhideAllApplications(_:)))
        application.addItem(.separator())
        add(application, "Quit " + name, #selector(NSApplication.terminate(_:)), "q")

        let file = menu("File")
        add(file, "Add ZIPs…", #selector(addZIPs), "o", target: self)
        add(file, "Add Folder…", #selector(addFolder), "O", target: self)
        file.addItem(.separator())
        add(file, "Close Window", #selector(NSWindow.performClose(_:)), "w")

        let edit = menu("Edit")
        add(edit, "Copy", #selector(NSText.copy(_:)), "c")
        add(edit, "Select All", #selector(NSText.selectAll(_:)), "a")

        let window = menu("Window")
        NSApp.windowsMenu = window
        add(window, "Minimize", #selector(NSWindow.performMiniaturize(_:)), "m")
        add(window, "Zoom", #selector(NSWindow.performZoom(_:)))

        let help = menu("Help")
        NSApp.helpMenu = help
        add(help, "How It Works", #selector(showHelp), target: self)
    }
}

@main
struct DriveExtractorApp {
    @MainActor static func main() {
        let app = NSApplication.shared
        let delegate = Application()
        app.delegate = delegate
        app.setActivationPolicy(.regular)
        withExtendedLifetime(delegate) { app.run() }
    }
}
