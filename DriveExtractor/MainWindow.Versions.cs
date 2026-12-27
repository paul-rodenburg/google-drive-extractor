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
        ShowUpdate(false);
        SetUpdateStatus(null);
    }

    private static async Task<PublishedVersion[]> LoadVersions(CancellationToken token) =>
        // UI tests supply a list instead of contacting GitHub.
        Program.IsTest ? await ReleaseCatalog.List(_ => File.ReadAllTextAsync(Path.Combine(Program.DataDirectory, "releases.json"), token))
            : await ReleaseCatalog.List(token);

    private void ChooseVersionClick(object sender, RoutedEventArgs e)
    {
        if (restoring != null) restoring.Cancel();
        else if (!checkingUpdates && !closed) OpenTool(versionsTool);
    }

    private bool CanInstall(PublishedVersion version) => updates.IsInstalled && version.Installable;

    private async Task DrawVersions(StackPanel page)
    {
        var loading = Loading();
        page.Children.Add(loading);
        PublishedVersion[] earlier;
        try
        {
            var current = updates.CurrentVersion ?? SemanticVersion.Parse(typeof(App).Assembly.GetName().Version!.ToString(3));
            earlier = (await LoadVersions(CancellationToken.None)).Where(v => v.Version < current).ToArray();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            page.Children.Remove(loading);
            page.Children.Add(Note("Couldn’t get the versions from GitHub. Check your internet connection and try again."));
            return;
        }
        page.Children.Remove(loading);
        page.Children.Add(Note(earlier.Length == 0 ? "No earlier versions were found on GitHub." : updates.IsInstalled ? RestoreHint : InstallHint));
        foreach (var version in earlier)
        {
            var name = ReleaseNotes.DisplayVersion(version.Version.ToString());
            var button = new Button { Content = L(CanInstall(version) ? "Restore" : "View on GitHub") };
            button.Click += (_, _) => RestoreVersionClick(version);
            var header = Option("\uE81C", name, $"{version.Date.ToLocalTime():d}" + (version.Prerelease ? $" · {L("Prerelease")}" : ""), button, raw: true);
            header.Padding = new Thickness(4, 14, 4, 14);
            var notes = Fields(NotesContent(version.Notes));
            if (!version.Installable) notes.Children.Insert(0, Note("This version can’t be restored from the app. Download its installer from GitHub."));
            var expander = new Expander { Header = header, Content = notes, IsExpanded = version == earlier[0], Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(expander, name);
            AutomationProperties.SetAutomationId(expander, "Version:" + name);
            page.Children.Add(expander);
        }
    }

    private async void RestoreVersionClick(PublishedVersion version)
    {
        if (!CanInstall(version))
        {
            await Launcher.LaunchUriAsync(new Uri(version.Page));
            return;
        }
        if (restoring != null || checkingUpdates || !Available || closed) return;
        // The update card shows the progress and can cancel the download.
        OpenSettings();
        UpdatesCard.StartBringIntoView();
        if (transfer != null) { SetUpdateStatus("Finish the extraction before making changes."); return; }
        using var source = new CancellationTokenSource();
        restoring = source;
        RefreshUpdateControls();
        try { await RestoreVersionAsync(version, source.Token); }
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

    private async Task RestoreVersionAsync(PublishedVersion version, CancellationToken token)
    {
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
