using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Velopack;
using Windows.System;

namespace DriveExtractor;

// The update card and its dialogs match Whisper Studio.
public sealed partial class MainWindow
{
    private UpdateManager updates = null!;
    private bool checkingUpdates;
    private bool closed;
    private string? updateStatus;
    private DateTime? lastUpdateCheck;

    private string CurrentVersion => ReleaseNotes.DisplayVersion(
        updates.CurrentVersion?.ToString() ?? typeof(App).Assembly.GetName().Version!.ToString(3));

    private void InitializeUpdates()
    {
        updates = new(new ReleaseSource(beta: preferences.Beta));
        syncingSettings = true;
        AutoUpdates.IsOn = UpdatePreferences.Automatic;
        syncingSettings = false;
        RefreshVersionLabel();
        if (updates.IsInstalled && updates.UpdatePendingRestart != null) UpdateBadge.Visibility = Visibility.Visible;
        Closed += (_, _) => { closed = true; restoring?.Cancel(); };
    }

    private void RefreshVersionLabel()
    {
        var version = L($"Version {CurrentVersion}");
        VersionLabel.Text = updates.IsInstalled && !updates.IsPortable ? $"{version} · {L("Installed")}" : version;
    }

    private void UpdateHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (UpdateActions == null) return;
        bool stacked = e.NewSize.Width < 550;
        Grid.SetRow(UpdateActions, stacked ? 1 : 0);
        Grid.SetColumn(UpdateActions, stacked ? 0 : 1);
        Grid.SetColumnSpan(UpdateActions, stacked ? 2 : 1);
        UpdateActions.Margin = new Thickness(0, stacked ? 12 : 0, 0, 0);
        UpdateActions.Orientation = e.NewSize.Width < 360 ? Orientation.Vertical : Orientation.Horizontal;
    }

    private async void AutoUpdatesChanged(object sender, RoutedEventArgs e)
    {
        if (syncingSettings) return;
        try { UpdatePreferences.Automatic = AutoUpdates.IsOn; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SyncAutomatic();
            if (Available) await Dialog("Updates", "Could not save your update preference. " + ex.Message);
        }
    }

    private void SyncAutomatic()
    {
        syncingSettings = true;
        AutoUpdates.IsOn = UpdatePreferences.Automatic;
        syncingSettings = false;
    }

    private async void CheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (Available) await CheckUpdatesAsync(true);
    }

    // Kept in English so the status follows a change of language.
    private void SetUpdateStatus(string? message)
    {
        updateStatus = message;
        RefreshUpdateStatus();
    }

    private void RefreshUpdateStatus()
    {
        UpdateStatus.Visibility = updateStatus == null ? Visibility.Collapsed : Visibility.Visible;
        if (updateStatus != null)
            UpdateStatus.Text = L(updateStatus) + (lastUpdateCheck is { } time ? " " + L($"Checked {time:g}.") : "");
    }

    private void RefreshUpdateControls()
    {
        if (closed) return;
        CheckUpdatesButton.IsEnabled = Prereleases.IsEnabled = !checkingUpdates && restoring == null;
        ChooseVersion.IsEnabled = !checkingUpdates;
        ChooseVersion.Content = L(restoring == null ? "Choose version…" : "Cancel");
    }

    private bool CanPrompt => Available && transfer == null && !closed;

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (checkingUpdates || restoring != null || closed) return;
        if (!updates.IsInstalled)
        {
            if (manual) SetUpdateStatus(InstallHint);
            return;
        }
        checkingUpdates = true;
        RefreshUpdateControls();
        SetUpdateStatus("Checking for updates…");
        bool downloading = false;
        try
        {
            var available = await updates.CheckForUpdatesAsync();
            if (closed) return;
            lastUpdateCheck = DateTime.Now;
            UpdateBadge.Visibility = available == null ? Visibility.Collapsed : Visibility.Visible;
            if (available == null) { SetUpdateStatus("You’re up to date."); return; }
            var asset = available.TargetFullRelease;
            var version = ReleaseNotes.DisplayVersion(asset.Version.ToString());
            SetUpdateStatus($"Version {version} is available.");
            if (manual)
            {
                if (!CanPrompt) return;
                if (!await Show(FeatureDialog($"Update to {version}", NotesView(asset.NotesMarkdown), "Download update", "Later"))) return;
            }
            if (transfer != null || closed) return;
            downloading = true;
            await updates.DownloadUpdatesAsync(available, percent => DispatcherQueue.TryEnqueue(() =>
            {
                if (downloading && !closed) SetUpdateStatus($"Downloading update · {percent / 100d:P0}");
            }));
            downloading = false;
            if (closed) return;
            SetUpdateStatus("Update downloaded.");
            // An automatic update installs on the next launch if this can't ask now.
            if (!CanPrompt || !await Show(FeatureDialog($"Update ready · {version}",
                Fields(OpenJobsHint(), NotesView(asset.NotesMarkdown)), "Restart now", "Later")) || transfer != null) return;
            SaveWorkspace();
            EndSession();
            updates.ApplyUpdatesAndRestart(available);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (closed) return;
            SetUpdateStatus("Couldn’t check for or install updates.");
            if (manual && CanPrompt) await Dialog("Updates", ex is NoReleasesException ? "No Windows updates have been published on GitHub yet."
                : downloading ? "Couldn’t download the update. Check your connection and free disk space, then try again."
                : "Couldn’t check GitHub Releases. Check your connection or try again later.");
        }
        finally
        {
            downloading = checkingUpdates = false;
            RefreshUpdateControls();
        }
    }

    private const string InstallHint = "Install Google Drive Extractor using the Velopack installer to enable updates.";

    private TextBlock OpenJobsHint() => new()
    {
        Text = L("Restarting clears all open jobs. Your ZIPs and extracted files will stay intact."), TextWrapping = TextWrapping.Wrap,
        Visibility = collections.Count > 0 && !preferences.RestoreJobs ? Visibility.Visible : Visibility.Collapsed
    };

    private ContentDialog FeatureDialog(string title, object content, string? action = null, string? close = null) => new()
    {
        XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, FlowDirection = Direction,
        Title = L(title), Content = content, PrimaryButtonText = L(action ?? ""), CloseButtonText = L(close ?? (action == null ? "Close" : "Cancel"))
    };

    private ContentDialog Wide(string title, FrameworkElement content, string? action = null)
    {
        double width = Math.Clamp(Root.ActualWidth - 120, 400, 900);
        content.Width = width - 52;
        var dialog = FeatureDialog(title, content, action);
        dialog.Resources["ContentDialogMaxWidth"] = width;
        return dialog;
    }

    private async Task<bool> Show(ContentDialog dialog)
    {
        DialogOpen = true;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary; }
        finally { DialogOpen = false; }
    }

    private static StackPanel Fields(params UIElement[] elements)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var element in elements) panel.Children.Add(element);
        return panel;
    }

    private static ScrollViewer NotesView(string? markdown, double height = 440)
    {
        if (string.IsNullOrWhiteSpace(markdown)) markdown = L("No release notes were provided.");
        FrameworkElement content;
        try { content = MarkdownView.Render(markdown); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            content = new TextBlock { Text = markdown, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        }
        content.MaxWidth = 560;
        content.HorizontalAlignment = HorizontalAlignment.Left;
        return new ScrollViewer { Content = content, MaxHeight = height, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private async void ReleaseNotesClick(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        string version = CurrentVersion, notes = "";
        try
        {
            notes = ReleaseNotes.ReadHistory(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "versions.md")), version)
                .FirstOrDefault(n => n.Version == version)?.Markdown ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
        if (Available) await Show(FeatureDialog($"Release notes · {version}", NotesView(notes)));
    }

    private async void GitHubClick(object sender, RoutedEventArgs e) => await Launcher.LaunchUriAsync(new Uri(ReleaseSource.Repository));
}
