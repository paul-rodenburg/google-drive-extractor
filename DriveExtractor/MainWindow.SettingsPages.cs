using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DriveExtractor;

// The pages behind Settings. Each one is drawn when it opens, so it always shows the current state and language.
public sealed partial class MainWindow
{
    // Options are the titles on the page that the settings search can find.
    private sealed record SettingsTool(string Title, string Glyph, string Description, string[] Options, Func<StackPanel, Task> Draw);
    private sealed record ToolRow(SettingsTool Tool, Button Button, TextBlock Hint, Border? Divider);
    private readonly List<ToolRow> toolRows = [];
    private SettingsTool profileTool = null!, watchTool = null!, backupTool = null!, diagnosticsTool = null!, windowsTool = null!,
        resetTool = null!, notesTool = null!, versionsTool = null!;
    private SettingsTool? openTool;

    private void InitializeTools()
    {
        profileTool = new("Profile and layout", "\uE771", "Layout, performance and photo dates.",
            ["Simplified mode", "Compact layout", "Hide source ZIP panel", "Use Windows Mica", "Use accent color in headings", "Performance", "Parallel jobs",
                "Pause large jobs on battery (1 GB or more)", "Wait for disconnected drives before extracting", "Restore Google Photos dates from JSON"], DrawProfile);
        watchTool = new("Watch folders", "\uE7B3", "Import new ZIPs from your own folders automatically.",
            ["Filename pattern", "Automatically extract to a new folder"], DrawWatch);
        backupTool = new("Back up or restore", "\uE74E", "Save or restore preferences and presets.", ["Preferences and presets"], DrawBackup);
        diagnosticsTool = new("Diagnostics and storage", "\uE9D9", "Free space, temporary files and a diagnostic ZIP.",
            ["Clean temporary files…", "Export diagnostics…", "Saved jobs", "Recent errors"], DrawDiagnostics);
        windowsTool = new("Windows integration", "\uE770", "Startup, ZIP file menus and portable settings.",
            ["Start minimized when I sign in", "Offer this app in Open with for ZIP files", "Store preferences beside the portable app", "Windows 11 menu"], DrawWindows);
        resetTool = new("Reset settings", "\uE7A7", "", [], DrawReset);
        notesTool = new("Release notes", "\uE8A5", "", [], DrawReleaseNotes);
        versionsTool = new("Earlier versions", "\uE81C", "", [], DrawVersions);
        DrawToolRows();
    }

    private void DrawToolRows()
    {
        toolRows.Clear();
        ToolRows.Children.Clear();
        foreach (var tool in new[] { profileTool, watchTool, backupTool, diagnosticsTool, windowsTool })
        {
            Border? divider = null;
            if (toolRows.Count > 0) ToolRows.Children.Add(divider = Divider());
            var row = Option(tool.Glyph, tool.Title, tool.Description, new FontIcon { Glyph = "\uE76C", FontSize = 14, MirroredWhenRightToLeft = true });
            var button = new Button { Content = row, Style = (Style)Application.Current.Resources["SubtleButtonStyle"], Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(button, L(tool.Title));
            AutomationProperties.SetAutomationId(button, "Tool:" + tool.Title);
            button.Click += (_, _) => OpenTool(tool);
            ToolRows.Children.Add(button);
            toolRows.Add(new(tool, button, row.Children.OfType<StackPanel>().Single().Children.OfType<TextBlock>().Last(), divider));
        }
    }

    private async void OpenTool(SettingsTool tool)
    {
        if (!Available) return;
        if (focusMode) FocusPreview(Root, new RoutedEventArgs());
        Sidebar.SelectedItem = SettingsTab;
        OpenSettingsPage(ToolPage, tool.Title);
        openTool = tool;
        ToolError.IsOpen = false;
        ToolPage.ChangeView(null, 0, null, true);
        FocusLater(SettingsBack);
        await DrawTool();
    }

    private async Task DrawTool()
    {
        if (openTool is not { } tool) return;
        SettingsTitle.Text = L(tool.Title);
        // A page that is still loading keeps its own panel. Opening another page replaces that panel.
        var panel = new StackPanel();
        ToolContent.Child = panel;
        try { await tool.Draw(panel); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (closed || openTool != tool || ToolContent.Child != panel) return;
            panel.Children.Clear();
            ShowPreferenceError(ex.Message);
        }
    }

    // Shows a failed action on the page it belongs to.
    private async void Try(Func<Task> action)
    {
        if (!Available) return;
        ToolError.IsOpen = false;
        try { await action(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (!closed) ShowPreferenceError(ex.Message);
        }
    }

    // One option, like the rows on the main settings page. Raw titles contain names or paths.
    private Grid Option(string glyph, string title, string? description = null, FrameworkElement? control = null, bool raw = false)
    {
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Tag = "Option" };
        text.Children.Add(new TextBlock { Text = raw ? title : L(title), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (description != null)
            text.Children.Add(new TextBlock { Text = raw ? description : L(description), Style = (Style)Root.Resources["SettingDescription"] });
        var row = new Grid { Style = (Style)Root.Resources["SettingRow"] };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 22, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (control != null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            if (control is Button { Content: string label }) AutomationProperties.SetName(control, $"{label}, {(raw ? title : L(title))}");
            else if (control is Control) AutomationProperties.SetName(control, L(title));
            if (control is Control) AutomationProperties.SetAutomationId(control, "Option:" + title);
            Grid.SetColumn(control, 2);
            row.Children.Add(control);
        }
        return row;
    }

    private Border Divider() => new() { Style = (Style)Root.Resources["SettingDivider"] };

    private Grid Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0) stack.Children.Add(Divider());
            stack.Children.Add(row);
        }
        return new Grid { Style = (Style)Root.Resources["Card"], Children = { stack } };
    }

    private TextBlock Group(string title) => new() { Text = L(title), Style = (Style)Root.Resources["SettingGroup"] };

    private TextBlock Note(string text) => new() { Text = L(text), Style = (Style)Root.Resources["SettingDescription"], Margin = new Thickness(0, 0, 0, 14) };

    private static ProgressRing Loading() => new() { IsActive = true, Margin = new Thickness(0, 24, 0, 24) };

    private static ToggleSwitch Switch(bool value, Action<bool>? change = null)
    {
        var toggle = new ToggleSwitch { IsOn = value, MinWidth = 0, OnContent = L("On"), OffContent = L("Off") };
        if (change != null) toggle.Toggled += (_, _) => change(toggle.IsOn);
        return toggle;
    }

    private static ComboBox Combo(string[] choices, int selected, Action<int> change)
    {
        var combo = new ComboBox { Width = 174 };
        foreach (var choice in choices) combo.Items.Add(new ComboBoxItem { Content = L(choice) });
        combo.SelectedIndex = selected;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) change(combo.SelectedIndex); };
        return combo;
    }

    private Button Command(string title, Func<Task> action)
    {
        var button = new Button { Content = L(title) };
        button.Click += (_, _) => Try(action);
        return button;
    }

    private Task DrawProfile(StackPanel page)
    {
        void Save(Preferences next)
        {
            SavePreferences(next);
            ApplyLayoutSettings();
            // Show the saved values again if the settings file could not be written.
            if (preferences != next) DispatcherQueue.TryEnqueue(async () => await DrawTool());
        }
        page.Children.Add(Card(
            Option("\uE71D", "Simplified mode", "Show only the main options.", Switch(preferences.Simple, v => Save(preferences with { Simple = v }))),
            Option("\uE8FD", "Compact layout", "Use less space between files.", Switch(preferences.Compact, v => Save(preferences with { Compact = v }))),
            Option("\uE89F", "Hide source ZIP panel", null, Switch(preferences.HideSources, v => Save(preferences with { HideSources = v }))),
            Option("\uE790", "Use Windows Mica", "Tint the window with your desktop background.", Switch(preferences.Mica, v => Save(preferences with { Mica = v }))),
            Option("\uE8D3", "Use accent color in headings", null, Switch(preferences.Accent, v => Save(preferences with { Accent = v })))));
        page.Children.Add(Group("Performance"));
        page.Children.Add(Card(
            Option("\uEC4A", "Performance", "Quiet uses one worker and throttles large writes. Maximum uses up to eight ZIP workers per job.",
                Combo(["Balanced", "Quiet", "Maximum"], preferences.Profile, v => Save(preferences with { Profile = v }))),
            Option("\uE7C4", "Parallel jobs", "Parallel jobs must create new folders.",
                Combo(["1", "2", "3", "4"], preferences.ParallelJobs - 1, v => Save(preferences with { ParallelJobs = v + 1 }))),
            Option("\uE83F", "Pause large jobs on battery (1 GB or more)", null, Switch(preferences.Battery, v => Save(preferences with { Battery = v }))),
            Option("\uEDA2", "Wait for disconnected drives before extracting", null, Switch(preferences.Reconnect, v => Save(preferences with { Reconnect = v }))),
            Option("\uE91B", "Restore Google Photos dates from JSON", null, Switch(preferences.PhotoDates, v => Save(preferences with { PhotoDates = v })))));
        return Task.CompletedTask;
    }

    private static readonly (string Name, string Glyph)[] resetScopes = [("All preferences", "\uE713"), ("Import and preview", "\uE8D5"), ("Extraction", "\uE8B7"),
        ("Appearance", "\uE790"), ("Advanced settings", "\uE9E9"), ("Keyboard shortcuts", "\uE765")];

    private Task DrawReset(StackPanel page)
    {
        page.Children.Add(Note("Jobs, history, Explorer integration and update preferences are kept."));
        page.Children.Add(Card(resetScopes.Select((scope, index) =>
            Option(scope.Glyph, scope.Name, null, Command("Reset", () => ResetPreferences(index)))).ToArray()));
        return Task.CompletedTask;
    }

    private async Task DrawReleaseNotes(StackPanel page)
    {
        string version = CurrentVersion, notes = "";
        try
        {
            notes = ReleaseNotes.ReadHistory(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "versions.md")), version)
                .FirstOrDefault(n => n.Version == version)?.Markdown ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
        var heading = Group($"Version {version}");
        heading.Margin = new Thickness(0, 0, 0, 10);
        page.Children.Add(heading);
        var content = NotesContent(notes);
        content.MaxWidth = 760;
        page.Children.Add(new Grid { Style = (Style)Root.Resources["Card"], Padding = new Thickness(20, 14, 20, 14), Children = { content } });
    }
}
