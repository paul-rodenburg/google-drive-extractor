import AppKit
import SwiftUI

// Written the way menus show it, such as ⇧⌘P.
struct Shortcut: Equatable {
    private static let symbols: [(symbol: Character, flag: NSEvent.ModifierFlags)] = [("⌃", .control), ("⌥", .option), ("⇧", .shift), ("⌘", .command)]
    private static let named: [(key: String, code: Int)] = [
        ("⌫", 51), ("⌦", 117), ("↩", 36), ("←", 123), ("→", 124), ("↓", 125), ("↑", 126), ("F1", 122), ("F2", 120), ("F3", 99), ("F4", 118),
        ("F5", 96), ("F6", 97), ("F7", 98), ("F8", 100), ("F9", 101), ("F10", 109), ("F11", 103), ("F12", 111), ("F13", 105), ("F14", 107),
        ("F15", 113), ("F16", 106), ("F17", 64), ("F18", 79), ("F19", 80), ("F20", 90)
    ]

    var key: String
    var modifiers: NSEvent.ModifierFlags

    init?(_ text: String) {
        var rest = text[...]
        modifiers = []
        for item in Self.symbols where rest.first == item.symbol { modifiers.insert(item.flag); rest = rest.dropFirst() }
        key = String(rest)
        guard key.count == 1 || Self.named.contains(where: { $0.key == key }) else { return nil }
    }

    init?(_ event: NSEvent) {
        modifiers = event.modifierFlags.intersection([.control, .option, .shift, .command])
        if let match = Self.named.first(where: { $0.code == Int(event.keyCode) }) { key = match.key }
        else {
            // The Command layer has Latin letters on keyboards for other scripts.
            guard let typed = event.characters(byApplyingModifiers: .command)?.uppercased(), typed.count == 1,
                  let scalar = typed.unicodeScalars.first, scalar.value > 32, !(0xF700...0xF8FF).contains(scalar.value), scalar.value != 127 else { return nil }
            key = typed
        }
        if modifiers.isEmpty && key == "⌦" { key = "⌫" }
    }

    var text: String { Self.symbols.filter { modifiers.contains($0.flag) }.map { String($0.symbol) }.joined() + key }
    var function: Bool { key.count > 1 }

    // Menus take a character. Plain Delete stays with the file list, so it keeps working in text fields.
    var equivalent: String {
        switch key {
        case "⌫": return modifiers.isEmpty ? "" : "\u{8}"
        case "⌦": return "\u{7f}"
        case "↩": return "\r"
        case "↑", "↓", "←", "→":
            return String(UnicodeScalar(NSUpArrowFunctionKey + ["↑", "↓", "←", "→"].firstIndex(of: key)!)!)
        default:
            if function, let number = Int(key.dropFirst()) { return String(UnicodeScalar(NSF1FunctionKey + number - 1)!) }
            return key.lowercased()
        }
    }
}

// Only changes from the defaults are stored. An empty shortcut means none.
@MainActor
enum Shortcuts {
    // Standard commands, and ⇧⌘/ for the search field in the Help menu.
    private static let reserved = ["⇧⌘/", "⌘Q", "⌘W", "⌘H", "⌥⌘H", "⌘M", "⌘X", "⌘C", "⌘V", "⌃⌘S"]
    private static var changes: [String: String] { UserDefaults.standard.dictionary(forKey: "shortcuts") as? [String: String] ?? [:] }

    // A default gives way when the user has assigned the same shortcut to another action.
    static func key(_ tool: Tool) -> String {
        let changes = changes
        return changes[tool.rawValue] ?? (changes.values.contains(tool.standardKey) ? "" : tool.standardKey)
    }

    static func owner(_ shortcut: Shortcut) -> Tool? { Tool.allCases.first { key($0) == shortcut.text } }

    // The reason this action cannot use the shortcut.
    static func problem(_ tool: Tool, _ shortcut: Shortcut) -> String? {
        if reserved.contains(shortcut.text) { return trf("{0} is reserved. Choose another shortcut.", shortcut.text) }
        if shortcut.function || !shortcut.modifiers.isDisjoint(with: [.command, .control]) || (tool == .exclude && shortcut.text == "⌫") { return nil }
        return trf("Include {0} in the shortcut or use a function key.", "⌘ / ⌃")
    }

    // Any other action that uses the shortcut loses it.
    static func set(_ tool: Tool, _ text: String) {
        var keys = [String: String]()
        for item in Tool.allCases {
            let current = item == tool ? text : key(item)
            let value = item != tool && current == text ? "" : current
            if value != item.standardKey { keys[item.rawValue] = value }
        }
        UserDefaults.standard.set(keys.isEmpty ? nil : keys, forKey: "shortcuts")
    }

    nonisolated static func valid(_ value: Any) -> Bool {
        guard let keys = value as? [String: String] else { return false }
        let used = keys.values.filter { !$0.isEmpty }
        return used.allSatisfy { Shortcut($0) != nil } && Set(used).count == used.count
    }

    static func apply(_ tool: Tool, to item: NSMenuItem) {
        let shortcut = Shortcut(key(tool))
        item.keyEquivalent = shortcut?.equivalent ?? ""
        item.keyEquivalentModifierMask = shortcut?.modifiers ?? []
    }
}

struct ShortcutSettings: View {
    @ObservedObject var model: Workspace
    let query: String
    @State private var recording: Tool?
    @State private var monitor: Any?
    @State private var conflict: (tool: Tool, shortcut: Shortcut, owner: Tool)?
    @State private var problem = ""
    @State private var hovered: Tool?
    // UserDefaults holds the shortcuts. This redraws the list after a change.
    @State private var revision = 0

    static func matches(_ tool: Tool, _ query: String) -> Bool {
        query.isEmpty || tr(tool.rawValue).localizedCaseInsensitiveContains(query) || tool.rawValue.localizedCaseInsensitiveContains(query) ||
            tool.key.localizedCaseInsensitiveContains(query)
    }

    var body: some View {
        let _ = revision
        let filtered = Tool.allCases.contains { Self.matches($0, query) } ? query : ""
        ForEach(Tool.groups, id: \.title) { group in
            let tools = group.tools.filter { Self.matches($0, filtered) }
            if !tools.isEmpty {
                Section(menuTitle(group.title)) { ForEach(tools) { row($0) } }
            }
        }
        Section {
            HStack {
                Spacer()
                Button(tr("Restore default shortcuts")) { stop(); UserDefaults.standard.removeObject(forKey: "shortcuts"); changed() }
                    .disabled(UserDefaults.standard.object(forKey: "shortcuts") == nil)
            }
        }
        .onDisappear(perform: stop)
        .alert(tr("Replace shortcut?"), isPresented: Binding(get: { conflict != nil }, set: { if !$0 { conflict = nil } }), presenting: conflict) { item in
            Button(tr("Replace"), role: .destructive) { assign(item.tool, item.shortcut.text) }
            Button(tr("Cancel"), role: .cancel) {}
        } message: { item in
            Text(trf("{0} is already used for “{1}”. If you continue, “{1}” will no longer have a shortcut.", item.shortcut.text, tr(item.owner.rawValue)))
        }
        .alert(tr("Keyboard shortcuts"), isPresented: Binding(get: { !problem.isEmpty }, set: { if !$0 { problem = "" } })) {
            Button(tr("Close")) {}
        } message: { Text(problem) }
    }

    private func row(_ tool: Tool) -> some View {
        let key = tool.key
        return LabeledContent(tr(tool.rawValue)) {
            HStack(spacing: 6) {
                if key != tool.standardKey && !tool.standardKey.isEmpty {
                    icon("arrow.uturn.backward.circle.fill", "Restore default shortcut", tool) { request(tool, Shortcut(tool.standardKey)!) }
                }
                if !key.isEmpty { icon("xmark.circle.fill", "Remove shortcut", tool) { stop(); assign(tool, "") } }
                Button { recording == tool ? stop() : record(tool) } label: {
                    Text(recording == tool ? tr("Press a shortcut…") : key.isEmpty ? tr("Add shortcut") : key)
                        .foregroundStyle(recording == tool ? AnyShapeStyle(.tint) : key.isEmpty ? AnyShapeStyle(.secondary) : AnyShapeStyle(.primary))
                        .frame(minWidth: 56)
                }
                .accessibilityLabel("\(tr(tool.rawValue)), \(key.isEmpty ? tr("Add shortcut") : key)")
            }
        }
        .onHover { inside in if inside { hovered = tool } else if hovered == tool { hovered = nil } }
    }

    // Shown under the pointer, like the buttons in macOS lists. VoiceOver always finds them.
    private func icon(_ name: String, _ title: String, _ tool: Tool, action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: name) }
            .buttonStyle(.plain).foregroundStyle(.secondary).help(tr(title)).opacity(hovered == tool ? 1 : 0)
            .accessibilityLabel("\(tr(title)), \(tr(tool.rawValue))")
    }

    private func record(_ tool: Tool) {
        stop()
        recording = tool
        monitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .leftMouseDown]) { event in
            guard event.type == .keyDown else { DispatchQueue.main.async { if recording == tool { stop() } }; return event }
            stop()
            // Escape without modifiers cancels.
            if event.keyCode == 53 { return nil }
            if let shortcut = Shortcut(event) { request(tool, shortcut) } else { problem = tr("This key cannot be used as a shortcut.") }
            return nil
        }
    }

    private func stop() {
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
        recording = nil
    }

    private func request(_ tool: Tool, _ shortcut: Shortcut) {
        if let reason = Shortcuts.problem(tool, shortcut) { problem = reason }
        else if let owner = Shortcuts.owner(shortcut), owner != tool { conflict = (tool, shortcut, owner) }
        else { assign(tool, shortcut.text) }
    }

    private func assign(_ tool: Tool, _ text: String) {
        Shortcuts.set(tool, text)
        changed()
    }

    private func changed() {
        revision += 1
        model.preferencesChanged?()
    }
}
