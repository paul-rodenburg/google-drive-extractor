using Microsoft.UI.Xaml;
using Velopack;
using Velopack.Logging;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private readonly UpdateManager updates = new(new ReleaseSource());
    private UpdateInfo? availableUpdate;
    private VelopackAsset? pending;
    private CancellationTokenSource? checking;
    private bool automaticCheck;

    private void InitializeUpdates()
    {
        RepositoryLink.NavigateUri = new(ReleaseSource.Repository);
        ReleasesLink.NavigateUri = new(ReleaseSource.Repository + "/releases");
        AutoUpdates.IsOn = UpdatePreferences.Automatic;
        AutoUpdates.Toggled += AutomaticChanged;
        Closed += (_, _) => checking?.Cancel();

        VersionText.Text = $"Version {CurrentVersion}  ·  " +
            (!updates.IsInstalled ? "Development build" : updates.IsPortable ? "Portable" : "Installed");

        if (updates.IsInstalled) pending = updates.UpdatePendingRestart;
        if (pending != null) ShowPending();
        else UpdateStatus.Text = AutoUpdates.IsOn ? "Updates are enabled." : "Check manually whenever you like.";
    }

    private void AutomaticChanged(object sender, RoutedEventArgs e)
    {
        try
        {
            UpdatePreferences.Automatic = AutoUpdates.IsOn;
            SettingsError.IsOpen = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AutoUpdates.Toggled -= AutomaticChanged;
            AutoUpdates.IsOn = UpdatePreferences.Automatic;
            AutoUpdates.Toggled += AutomaticChanged;
            SettingsError.Message = "Could not save your update preference. " + ex.Message;
            SettingsError.IsOpen = true;
            return;
        }

        if (!AutoUpdates.IsOn && automaticCheck) checking?.Cancel();
        if (pending != null) ShowPending();
        else if (checking == null && availableUpdate == null)
            UpdateStatus.Text = AutoUpdates.IsOn ? "Automatic updates will run at startup." : "Automatic updates are off.";
    }

    private async void UpdateClicked(object sender, RoutedEventArgs e)
    {
        if (!Available || checking != null) return;
        if (pending == null)
        {
            await CheckUpdatesAsync(automatic: false);
            return;
        }

        if (plan.Archives.Count > 0 && !await Dialog("Restart to update?",
                "Restarting clears your current preview. Your ZIPs and extracted files will stay intact.", "Restart"))
            return;
        try { updates.ApplyUpdatesAndRestart(pending); }
        catch (Exception ex) { UpdateStatus.Text = "Could not restart to update. " + ex.Message; }
    }

    private void ShowPending()
    {
        UpdateBadge.Visibility = Visibility.Visible;
        UpdateButton.Content = "Restart and update";
        UpdateStatus.Text = $"Version {ReleaseNotes.DisplayVersion(pending!.Version.ToString())} is ready. " +
            (AutoUpdates.IsOn ? "It will install on your next launch." : "Restart here to install it.");
    }

    private async Task CheckUpdatesAsync(bool automatic)
    {
        if (checking != null || pending != null) return;
        using var cts = new CancellationTokenSource();
        checking = cts;
        automaticCheck = automatic;
        UpdateButton.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.IsIndeterminate = true;
        try
        {
            if (!updates.IsInstalled)
            {
                UpdateStatus.Text = "Checking GitHub Releases…";
                var feed = await new ReleaseSource().GetReleaseFeed(NullVelopackLogger.Instance,
                    "DriveExtractor", "win", null, null).WaitAsync(cts.Token);
                var latest = feed.Assets.Where(a => a.Type == VelopackAssetType.Full).MaxBy(a => a.Version);
                UpdateStatus.Text = $"Latest release: {ReleaseNotes.DisplayVersion(latest!.Version.ToString())}. Use the installer or portable ZIP for in-app updates.";
                return;
            }

            if (availableUpdate == null)
            {
                UpdateStatus.Text = "Checking GitHub Releases…";
                availableUpdate = await updates.CheckForUpdatesAsync().WaitAsync(cts.Token);
                if (availableUpdate == null)
                {
                    UpdateStatus.Text = $"You’re up to date. Checked {DateTime.Now:g}.";
                    return;
                }
                UpdateBadge.Visibility = Visibility.Visible;
                UpdateButton.Content = "Download update";
                UpdateStatus.Text = $"Version {ReleaseNotes.DisplayVersion(availableUpdate.TargetFullRelease.Version.ToString())} is available. View release notes to see what’s new.";
                if (!automatic) return;
            }

            cts.Token.ThrowIfCancellationRequested();
            UpdateProgress.IsIndeterminate = false;
            UpdateProgress.Value = 0;
            UpdateStatus.Text = $"Downloading version {ReleaseNotes.DisplayVersion(availableUpdate.TargetFullRelease.Version.ToString())}…";
            IProgress<int> progress = new Progress<int>(value =>
            {
                if (checking == cts) UpdateProgress.Value = value;
            });
            await updates.DownloadUpdatesAsync(availableUpdate, progress.Report, cts.Token);
            pending = availableUpdate.TargetFullRelease;
            availableUpdate = null;
            ShowPending();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            UpdateStatus.Text = "Automatic updates are off.";
        }
        catch (NoReleasesException)
        {
            UpdateStatus.Text = "No Windows updates have been published on GitHub yet.";
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? "The GitHub releases feed isn’t public or hasn’t been published yet."
                : availableUpdate == null
                    ? "Couldn’t check GitHub Releases. Check your connection or try again later."
                    : "Couldn’t download the update. Check your connection and free disk space, then try again.";
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            checking = null;
            automaticCheck = false;
            UpdateButton.IsEnabled = true;
            UpdateProgress.IsIndeterminate = false;
            UpdateProgress.Visibility = Visibility.Collapsed;
        }
    }
}
