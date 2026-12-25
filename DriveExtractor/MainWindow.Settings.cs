using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private static readonly string PreferencesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GoogleDriveExtractor", "settings.json");
    private Preferences preferences = new();
    private bool syncingSettings;

    private void InitializeSettings()
    {
        try { preferences = Preferences.Load(PreferencesPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowPreferenceError("Could not read settings. Using defaults. " + ex.Message);
        }

        ShowSettings();
        ApplyTheme();
        IncludeSubfolders.Toggled += SaveSwitches;
        OpenWhenDone.Toggled += SaveSwitches;
        PreserveDates.Toggled += SaveSwitches;
        ThemeChoice.SelectionChanged += SaveChoices;
        PreviewChoice.SelectionChanged += SaveChoices;
    }

    private void ShowSettings()
    {
        syncingSettings = true;
        IncludeSubfolders.IsOn = preferences.IncludeSubfolders;
        PreserveDates.IsOn = preferences.PreserveDates;
        OpenWhenDone.IsOn = preferences.OpenWhenDone;
        ThemeChoice.SelectedIndex = (int)preferences.Theme;
        PreviewChoice.SelectedIndex = (int)preferences.Preview;
        FolderLabel.Text = preferences.OutputDirectory ?? "Next to the first ZIP file";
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
            PreserveDates = PreserveDates.IsOn,
            OpenWhenDone = OpenWhenDone.IsOn
        });
    }

    private void SaveChoices(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSettings || ThemeChoice.SelectedIndex < 0 || PreviewChoice.SelectedIndex < 0) return;
        SavePreferences(preferences with
        {
            Theme = (AppTheme)ThemeChoice.SelectedIndex,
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
        PreferenceError.IsOpen = false;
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
        PreferenceError.Message = message;
        PreferenceError.IsOpen = true;
        SettingsPage.ChangeView(null, 0, null);
    }

    private void ApplyTheme()
    {
        Root.RequestedTheme = preferences.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        Root.Background = new SolidColorBrush(preferences.Theme switch
        {
            AppTheme.Light => ColorHelper.FromArgb(255, 243, 243, 243),
            AppTheme.Dark => ColorHelper.FromArgb(255, 32, 32, 32),
            _ => Colors.Transparent
        });
        AppWindow.TitleBar.ButtonForegroundColor = preferences.Theme switch
        {
            AppTheme.Light => Colors.Black,
            AppTheme.Dark => Colors.White,
            _ => null
        };
    }
}
