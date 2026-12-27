using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer monitor = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly Dictionary<string, (long Size, DateTime Changed)> observed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> handled = new(StringComparer.OrdinalIgnoreCase);
    private string[] offered = [];
    private bool registered;
    private bool polling;

    private void ExplorerToggled(object sender, RoutedEventArgs e)
    {
        if (syncingSettings) return;
        try { ShellIntegration.Enabled = ExplorerSwitch.IsOn; }
        catch (Exception ex) { ShowPreferenceError(ex.Message); ShowSettings(); }
    }

    private void StartWindowsServices()
    {
        monitor.Tick += CheckDownloads;
        Closed += (_, _) =>
        {
            monitor.Stop();
            if (registered) AppNotificationManager.Default.Unregister();
        };
        try
        {
            if (Files("pending").Length == 0) return;
            Notice.Message = L("There are saved extractions you can resume.");
            NoticeButton.Content = L("Open saved jobs");
            Notice.IsOpen = true;
        }
        catch (Exception ex) { ShowPreferenceError("Could not check for saved jobs. " + ex.Message); }
    }

    private static IEnumerable<FileInfo> Downloads()
    {
        var path = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
            "{374DE290-123F-4565-9164-39C4925E467B}", null) as string ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return new DirectoryInfo(path).EnumerateFiles("*.zip").Where(f => Preview.Download(f.Name) != null);
    }

    private void ConfigureWindows()
    {
        try
        {
            if (preferences.Notifications && !registered)
            {
                AppNotificationManager.Default.NotificationInvoked += (_, args) =>
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        desktop?.Restore();
                        Activate();
                        if (!Available) return;
                        var action = args.Arguments.TryGetValue("action", out var value) ? value : "";
                        if (action == "open" && lastResults.Count != 0) OpenResult(this,new RoutedEventArgs());
                        else if (action == "retry" && transfer == null)
                        {
                            var retry = collections.Where(c => c.Failed && c.Pending).ToList();
                            if (retry.Count > 0 && await Dialog("Retry failed jobs?",string.Join("\n",retry.Select(g=>g.DisplayTitle)),"Retry"))
                                await ExtractGroups(retry);
                            else Sidebar.SelectedItem = QueueTab;
                        }
                        else Sidebar.SelectedItem = ActivityTab;
                    });
                AppNotificationManager.Default.Register();
                registered = true;
            }
            else if (!preferences.Notifications && registered)
            {
                AppNotificationManager.Default.Unregister();
                registered = false;
            }
        }
        catch (Exception ex) { ShowPreferenceError("Could not configure notifications. " + ex.Message); }
        try
        {
            if (preferences.WatchDownloads && !monitor.IsEnabled)
            {
                observed.Clear();
                handled.Clear();
                foreach (var file in Downloads()) handled.Add(file.FullName);
                monitor.Start();
            }
            else if (!preferences.WatchDownloads) monitor.Stop();
        }
        catch (Exception ex) { ShowPreferenceError("Could not watch Downloads. " + ex.Message); }
    }

    private void Notify(string title, string message)
    {
        if (!preferences.Notifications || !registered) return;
        try
        {
            var builder = new AppNotificationBuilder().AddText(L(title)).AddText(L(message));
            if (title is "Extraction complete" or "Queue finished with errors" && lastResults.Count > 0)
                builder.AddButton(new AppNotificationButton(L("Open folder")).AddArgument("action","open"));
            if (collections.Any(c => c.Failed && c.Pending))
                builder.AddButton(new AppNotificationButton(L("Retry failed jobs")).AddArgument("action","retry"));
            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception ex) { ShowPreferenceError("Could not send notification. " + ex.Message); }
    }

    private async void CheckDownloads(object? sender, object e)
    {
        if (!Available || polling || Notice.IsOpen) return;
        polling = true;
        try
        {
            var files = await Task.Run(() => Downloads().Select(f => (f.FullName, f.Length, f.LastWriteTimeUtc)).ToList());
            if (!monitor.IsEnabled) return;
            handled.IntersectWith(files.Select(f => f.FullName));
            List<string> ready = [];
            foreach (var (path, size, changed) in files)
            {
                if (handled.Contains(path)) continue;
                if (observed.TryGetValue(path, out var previous) && previous == (size, changed) && size > 0)
                {
                    try
                    {
                        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                        ready.Add(path);
                        handled.Add(path);
                    }
                    catch (IOException) { }
                }
                observed[path] = (size, changed);
            }
            if (ready.Count == 0) return;
            offered = ready.ToArray();
            Notice.Message = L($"New Drive ZIPs in Downloads: {ready.Count}");
            NoticeButton.Content = L("Add to preview");
            Notice.IsOpen = true;
            Notify("Drive downloads", Notice.Message);
        }
        catch (Exception ex) { monitor.Stop(); ShowPreferenceError("Downloads monitoring stopped. " + ex.Message); }
        finally { polling = false; }
    }

    private async void NoticeClicked(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        Notice.IsOpen = false;
        if (offered.Length == 0) Sidebar.SelectedItem = SavedTab;
        else
        {
            await Import(offered, newJob: true);
            offered = [];
        }
    }
}
