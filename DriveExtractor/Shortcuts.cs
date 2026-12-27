namespace DriveExtractor;

// Key holds a Windows virtual key code.
internal readonly record struct Shortcut(int Key, bool Ctrl = false, bool Shift = false)
{
    // The names of the symbol keys follow the US layout. They identify keys in the settings file.
    private static readonly Dictionary<int, string> names = Enumerable.Range('0', 10).Concat(Enumerable.Range('A', 26))
        .ToDictionary(key => key, key => ((char)key).ToString())
        .Concat(Enumerable.Range(1, 24).ToDictionary(i => 111 + i, i => "F" + i))
        .Concat(new Dictionary<int, string>
        {
            [45] = "Insert", [46] = "Delete", [186] = ";", [187] = "=", [188] = ",", [189] = "-", [190] = ".", [191] = "/",
            [192] = "`", [219] = "[", [220] = "\\", [221] = "]", [222] = "'"
        }).ToDictionary();

    public bool Known => names.ContainsKey(Key);
    public bool Function => Key is >= 112 and <= 135;
    public bool Symbol => Key >= 186;
    public override string ToString() => Label(names.GetValueOrDefault(Key, "?"));
    public string Label(string key) => (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + key;

    public static Shortcut? Parse(string text)
    {
        bool ctrl = text.StartsWith("Ctrl+", StringComparison.Ordinal);
        if (ctrl) text = text[5..];
        bool shift = text.StartsWith("Shift+", StringComparison.Ordinal);
        if (shift) text = text[6..];
        foreach (var (key, name) in names) if (name == text) return new(key, ctrl, shift);
        return null;
    }
}

// Preview actions work while the file list has the focus, so text boxes keep their own editing keys.
internal sealed record ShortcutAction(string Name, string Default = "", bool Preview = false);

// The settings file keeps one "action=shortcut" line for each change from the defaults. An empty shortcut means none.
internal static class Shortcuts
{
    public const string Commands = "Find and run a command", Settings = "Keyboard shortcuts…";
    public static readonly ShortcutAction[] Actions =
    [
        new(Commands, "Ctrl+Shift+P"), new(Settings, "Ctrl+/"), new("Full-screen preview", "F11"), new("Search the preview", "Ctrl+F"),
        new("Select matching items", "Ctrl+A", true), new("Undo last edit", "Ctrl+Z", true),
        new("Rename the focused item", "F2", true), new("Exclude the checked or focused items", "Delete", true),
        new("New extraction"), new("Select ZIP files"), new("Add folder"), new("Google Drive…"), new("Watch folders…"),
        new("Queue"), new("Saved jobs"), new("History"), new("Settings"),
        new("Extract"), new("Start queue"), new("Pause / Resume"), new("Save for later"), new("Cancel extraction"),
        new("Filter"), new("Sort and select by type…"), new("Clear selection"), new("Restore excluded items"), new("Expand all"),
        new("Verify"), new("Duplicates"), new("Compare copies…"), new("Thumbnails"), new("Folder sizes"),
        new("Extraction summary…"), new("Job options"), new("Show or hide the ZIP list"), new("Remove job")
    ];

    // Editing keys, the menu key and the context menu.
    private static readonly string[] reserved = ["Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Y", "Ctrl+Insert", "F10", "Shift+F10"];

    private static Dictionary<string, string> Read(string saved) => saved.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]);

    // A default gives way when the user has assigned the same shortcut to another action.
    public static Shortcut? For(string saved, ShortcutAction action)
    {
        var changes = Read(saved);
        return Shortcut.Parse(changes.TryGetValue(action.Name, out var chosen) ? chosen : changes.ContainsValue(action.Default) ? "" : action.Default);
    }

    public static ShortcutAction? Owner(string saved, Shortcut shortcut) =>
        Actions.FirstOrDefault(action => For(saved, action) == shortcut);

    // The reason this action cannot use the shortcut.
    public static string? Problem(ShortcutAction action, Shortcut shortcut)
    {
        if (!shortcut.Known) return "This key cannot be used as a shortcut.";
        if (reserved.Contains(shortcut.ToString())) return $"{shortcut} is reserved. Choose another shortcut.";
        return shortcut.Ctrl || shortcut.Function || action.Preview && shortcut == new Shortcut(46) ? null
            : "Include Ctrl in the shortcut or use a function key.";
    }

    // Any other action that uses the shortcut loses it.
    public static string Set(string saved, ShortcutAction action, Shortcut? shortcut)
    {
        var lines = new List<string>();
        foreach (var item in Actions)
        {
            var key = item == action ? shortcut : For(saved, item);
            if (item != action && key == shortcut) key = null;
            var text = key?.ToString() ?? "";
            if (text != item.Default) lines.Add($"{item.Name}={text}");
        }
        return string.Join('\n', lines);
    }

    public static bool Valid(string? saved)
    {
        if (saved == null) return false;
        var lines = saved.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('=', 2)).ToArray();
        if (lines.Any(line => line.Length != 2) || lines.DistinctBy(line => line[0]).Count() != lines.Length) return false;
        foreach (var line in lines)
        {
            // Names from other versions of the app are ignored.
            if (line[1] == "" || Actions.FirstOrDefault(a => a.Name == line[0]) is not { } action) continue;
            if (Shortcut.Parse(line[1]) is not { } shortcut || Problem(action, shortcut) != null) return false;
        }
        var used = lines.Select(line => line[1]).Where(text => text != "").ToArray();
        return used.Distinct().Count() == used.Length;
    }
}
