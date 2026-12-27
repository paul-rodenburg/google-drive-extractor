using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private static readonly string PreferencesPath = Path.Combine(Program.DataDirectory, "settings.json");
    private Preferences preferences = new();
    private bool syncingSettings;

    private void InitializeSettings()
    {
        try { preferences = Preferences.Load(PreferencesPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowPreferenceError("Could not read settings. Using defaults. " + ex.Message);
        }

        ApplyLanguage();
        InterfacePicker.ItemsSource = Localizer.Names;
        ShowSettings();
        ApplyTheme();
        DrawShortcuts();
        InitializeTools();
        IncludeSubfolders.Toggled += SaveSwitches;
        OpenWhenDone.Toggled += SaveSwitches;
        PreserveDates.Toggled += SaveSwitches;
        ThemePicker.SelectionChanged += SaveChoices;
        InterfacePicker.SelectionChanged += LanguageChanged;
        PreviewChoice.SelectionChanged += SaveChoices;
        foreach (var toggle in new[] { WatchSwitch, GroupSwitch, NotifySwitch, RecycleSwitch })
            toggle.Toggled += SaveSwitches;
        WorkerChoice.SelectionChanged += SaveChoices;
        Patterns.LostFocus += (_, _) => SavePreferences(preferences with { Exclusions = Patterns.Text.Trim() });
        ExplorerSwitch.Toggled += ExplorerToggled;
        ConfigureWindows();
    }

    // Settings opens its other pages in the same place.
    private void OpenSettingsPage(ScrollViewer? page)
    {
        if (page != null) CompletionPage.Visibility = Visibility.Collapsed;
        if (page != ToolPage) { openTool = null; ToolContent.Child = null; }
        foreach (var item in new[] { SettingsPage, AdvancedPage, ShortcutsPage, ToolPage })
            item.Visibility = item == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenSettings()
    {
        Sidebar.SelectedItem = SettingsTab;
        OpenSettingsPage(SettingsPage);
    }

    private void AdvancedRowClicked(object sender, RoutedEventArgs e)
    {
        Sidebar.SelectedItem = SettingsTab;
        OpenSettingsPage(AdvancedPage);
        sidebarWidth.Value = Sidebar.OpenPaneLength;
        AdvancedPage.ChangeView(null, 0, null, true);
        FocusLater(AdvancedBack);
    }

    private void BackToSettings(object sender, RoutedEventArgs e)
    {
        var row = openTool is { } tool
            ? toolRows.Find(item => item.Tool == tool)?.Button ?? (tool == resetTool ? ResetButton : tool == versionsTool ? ChooseVersion : ViewNotes)
            : ShortcutsPage.Visibility == Visibility.Visible ? ShortcutsRow : AdvancedRow;
        OpenSettings();
        FocusLater(row);
    }

    // A page that was just shown can't take the focus before its layout is ready.
    private void FocusLater(Control control) => DispatcherQueue.TryEnqueue(() => control.Focus(FocusState.Programmatic));

    private void ShowSettings()
    {
        syncingSettings = true;
        GroupSwitch.IsOn = preferences.GroupDownloads;
        WatchSwitch.IsOn = preferences.WatchDownloads;
        NotifySwitch.IsOn = preferences.Notifications;
        RecycleSwitch.IsOn = preferences.OfferCleanup;
        ExplorerSwitch.IsOn = ShellIntegration.Enabled;
        WorkerChoice.SelectedIndex = Array.IndexOf(new[] { 1, 2, 4, 8 }, preferences.Workers);
        Patterns.Text = preferences.Exclusions;
        IncludeSubfolders.IsOn = preferences.IncludeSubfolders;
        PreserveDates.IsOn = preferences.PreserveDates;
        OpenWhenDone.IsOn = preferences.OpenWhenDone;
        Prereleases.IsOn = preferences.Beta;
        ThemePicker.SelectedIndex = (int)preferences.Theme;
        InterfacePicker.SelectedIndex = LanguageIndex;
        PreviewChoice.SelectedIndex = (int)preferences.Preview;
        FolderLabel.Text = preferences.OutputDirectory ?? L("Next to the first ZIP file");
        ToolTipService.SetToolTip(FolderLabel, FolderLabel.Text);
        ResetFolder.Visibility = preferences.OutputDirectory == null ? Visibility.Collapsed : Visibility.Visible;
        syncingSettings = false;
    }

    private void SaveSwitches(object sender, RoutedEventArgs e)
    {
        if (syncingSettings) return;
        SavePreferences(preferences with
        {
            IncludeSubfolders = IncludeSubfolders.IsOn,
            GroupDownloads = GroupSwitch.IsOn,
            WatchDownloads = WatchSwitch.IsOn,
            Notifications = NotifySwitch.IsOn,
            OfferCleanup = RecycleSwitch.IsOn,
            PreserveDates = PreserveDates.IsOn,
            OpenWhenDone = OpenWhenDone.IsOn
        });
    }

    private void SaveChoices(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSettings || ThemePicker.SelectedIndex < 0 || PreviewChoice.SelectedIndex < 0) return;
        SavePreferences(preferences with
        {
            Theme = (AppTheme)ThemePicker.SelectedIndex,
            Workers = 1 << Math.Max(0, WorkerChoice.SelectedIndex),
            Preview = (PreviewMode)PreviewChoice.SelectedIndex
        });
    }

    private async void ChooseDefaultFolder(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        try
        {
            if (await PickFolder("Set default location") is string folder)
                SavePreferences(preferences with { OutputDirectory = folder });
        }
        catch (Exception ex) { ShowPreferenceError("Could not choose the output folder. " + ex.Message); }
    }

    private void ResetFolderClicked(object sender, RoutedEventArgs e) =>
        SavePreferences(preferences with { OutputDirectory = null });

    private void SavePreferences(Preferences next)
    {
        var previous = preferences;
        if (next == previous) return;
        try { next.Save(PreferencesPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowSettings();
            ShowPreferenceError("Could not save your preferences. " + ex.Message);
            return;
        }
        preferences = next;
        ApplyLanguage();
        if (previous.JumpList != next.JumpList) PublishJumpList(true);
        if (previous.RestoreJobs != next.RestoreJobs) SaveWorkspace();
        PreferenceError.IsOpen = ToolError.IsOpen = false;
        if (previous.KeyBindings != next.KeyBindings) DrawShortcuts();
        if (previous.WatchDownloads != next.WatchDownloads || previous.Notifications != next.Notifications)
            ConfigureWindows();
        if (previous.Theme != next.Theme) ApplyTheme();
        if (previous.OutputDirectory != next.OutputDirectory)
        {
            ShowSettings();
            if (plan.Archives.Count > 0) UpdateDestination();
        }
        if (previous.Preview != next.Preview && plan.Archives.Count > 0) ResetPreview();
    }

    private void ShowPreferenceError(string message)
    {
        if (openTool != null)
        {
            ToolError.Message = L(message);
            ToolError.IsOpen = true;
            ToolPage.ChangeView(null, 0, null);
            return;
        }
        PreferenceError.Message = L(message);
        PreferenceError.IsOpen = true;
        // The message is at the top of the main page.
        if (AdvancedPage.Visibility == Visibility.Visible || ShortcutsPage.Visibility == Visibility.Visible) OpenSettingsPage(SettingsPage);
        SettingsPage.ChangeView(null, 0, null);
    }

    private void ApplyTheme()
    {
        var theme = System.Windows.Forms.SystemInformation.HighContrast ? AppTheme.System : preferences.Theme;
        Root.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        // Mica follows the element theme. Without it, paint the matching Windows background.
        Root.Background = new SolidColorBrush(preferences.Mica || System.Windows.Forms.SystemInformation.HighContrast ? Colors.Transparent :
            Root.ActualTheme == ElementTheme.Dark ? ColorHelper.FromArgb(255, 32, 32, 32) : ColorHelper.FromArgb(255, 243, 243, 243));
        UpdateCaption();
    }
    private void UpdateCaption()
    {
        if (AppWindow?.TitleBar is not { } title) return;
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        title.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        title.ButtonHoverForegroundColor = title.ButtonPressedForegroundColor = title.ButtonForegroundColor;
        title.ButtonBackgroundColor = title.ButtonInactiveBackgroundColor = Colors.Transparent;
        title.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(30, 255, 255, 255) : ColorHelper.FromArgb(20, 0, 0, 0);
        title.ButtonPressedBackgroundColor = title.ButtonHoverBackgroundColor;
    }
}
