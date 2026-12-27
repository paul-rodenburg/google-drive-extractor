using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Velopack;
using Windows.System;

namespace DriveExtractor;

// The version picker matches Whisper Studio.
public sealed partial class MainWindow
{
    private CancellationTokenSource? restoring;

    private void PrereleasesChanged(object sender, RoutedEventArgs e)
    {
        if (syncingSettings || Prereleases.IsOn == preferences.Beta) return;
        SavePreferences(preferences with { Beta = Prereleases.IsOn });
        updates = new(new ReleaseSource(beta: preferences.Beta));
        UpdateBadge.Visibility = Visibility.Collapsed;
        SetUpdateStatus(null);
    }

    private static async Task<PublishedVersion[]> LoadVersions(CancellationToken token) =>
        // UI tests supply a list instead of contacting GitHub.
        Program.IsTest ? await ReleaseCatalog.List(_ => File.ReadAllTextAsync(Path.Combine(Program.DataDirectory, "releases.json"), token))
            : await ReleaseCatalog.List(token);

    private async void ChooseVersionClick(object sender, RoutedEventArgs e)
    {
        if (restoring != null) { restoring.Cancel(); return; }
        if (checkingUpdates || !Available || closed) return;
        if (transfer != null) { SetUpdateStatus("Finish the extraction before making changes."); return; }
        using var source = new CancellationTokenSource();
        restoring = source;
        RefreshUpdateControls();
        try { await RestoreVersionAsync(source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { if (!closed) SetUpdateStatus("Stopped"); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (!closed) SetUpdateStatus("Couldn’t get this version from GitHub. Check your internet connection and try again.");
        }
        finally
        {
            restoring = null;
            RefreshUpdateControls();
        }
    }

    private const string RestoreHint = "Google Drive Extractor downloads this version and restarts. Automatic updates are turned off so it stays installed. Settings and features added later may be unavailable.";

    private async Task RestoreVersionAsync(CancellationToken token)
    {
        SetUpdateStatus("Checking for updates…");
        var current = updates.CurrentVersion ?? SemanticVersion.Parse(typeof(App).Assembly.GetName().Version!.ToString(3));
        var earlier = (await LoadVersions(token)).Where(v => v.Version < current).ToArray();
        token.ThrowIfCancellationRequested();
        SetUpdateStatus(null);
        if (earlier.Length == 0) { SetUpdateStatus("No earlier versions were found on GitHub."); return; }
        if (!CanPrompt) return;

        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 210,
            ItemsSource = earlier.Select(v => $"{ReleaseNotes.DisplayVersion(v.Version.ToString())}  ·  {v.Date.ToLocalTime():d}" +
                (v.Prerelease ? $"  ·  {L("Prerelease")}" : "")).ToArray() };
        AutomationProperties.SetName(list, L("Earlier versions"));
        var notes = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var dialog = Wide("Earlier versions", Fields(list, notes, hint), "Restore");
        PublishedVersion Selected() => earlier[Math.Max(0, list.SelectedIndex)];
        bool CanInstall() => updates.IsInstalled && Selected().Installable;
        list.SelectionChanged += (_, _) =>
        {
            notes.Content = NotesView(Selected().Notes, 170);
            dialog.PrimaryButtonText = L(CanInstall() ? "Restore" : "View on GitHub");
            hint.Text = L(CanInstall() ? RestoreHint : Selected().Installable ? InstallHint
                : "This version can’t be restored from the app. Download its installer from GitHub.");
        };
        list.SelectedIndex = 0;
        if (!await Show(dialog) || closed) return;
        var version = Selected();
        if (!CanInstall())
        {
            await Launcher.LaunchUriAsync(new Uri(version.Page));
            return;
        }

        SetUpdateStatus("Checking for updates…");
        if (await ReleaseCatalog.Find(version, token) is not var (manager, update)) throw new InvalidDataException(version.Tag);
        await manager.DownloadUpdatesAsync(update, percent => DispatcherQueue.TryEnqueue(() =>
        {
            if (restoring?.Token == token && !token.IsCancellationRequested) SetUpdateStatus($"Downloading update · {percent / 100d:P0}");
        }), token);
        token.ThrowIfCancellationRequested();
        string ready = $"Version {ReleaseNotes.DisplayVersion(version.Version.ToString())} is ready to restore";
        SetUpdateStatus(ready);
        // An extraction may have started during the download. Choosing the version again reuses the package.
        if (!CanPrompt || !await Show(FeatureDialog(ready, Fields(new TextBlock { Text = L(RestoreHint), TextWrapping = TextWrapping.Wrap },
            OpenJobsHint()), "Restart now")) || transfer != null || closed) return;

        // Otherwise the restored version would update itself straight away.
        UpdatePreferences.Automatic = false;
        SyncAutomatic();
        SaveWorkspace();
        EndSession();
        manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
    }
}
