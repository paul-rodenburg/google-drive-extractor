using System.Runtime.InteropServices;
using DriveExtractor.Core;
using Velopack;

namespace DriveExtractor;

internal static class Rollback
{
    private static readonly string RecordFile = Path.Combine(Program.DataDirectory, "launch.json");
    private static LaunchRecord? launch;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr window, string text, string caption, uint type);

    private static async Task<(UpdateManager Manager, UpdateInfo Update)?> FindPrevious(SemanticVersion current, CancellationToken token)
    {
        foreach (var release in (await ReleaseCatalog.List(token)).Where(v => v is { Installable: true, Prerelease: false } && v.Version < current))
            if (await ReleaseCatalog.Find(release, token) is { } found) return found;
        return null;
    }

    // Runs before WinUI, because a broken update may never show a window.
    public static void CheckLaunch()
    {
        if (Program.IsTest) return;
        try
        {
            var updates = new UpdateManager(new ReleaseSource());
            if (!updates.IsInstalled || updates.CurrentVersion is not { } current) return;
            launch = LaunchRecord.Begin(RecordFile, $"{current.Major}.{current.Minor}.{current.Patch}");
            if (!launch.OfferRollback) return;
            const uint yesNo = 0x4, warning = 0x30, yes = 6;
            string title = "Google Drive Extractor";
            if (MessageBox(IntPtr.Zero, Localizer.L($"Version {launch.Version} did not start correctly. Download and restore an earlier version?"),
                title, yesNo | warning) != yes) { Healthy(); return; }
            var previous = Task.Run(async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                var found = await FindPrevious(current, timeout.Token);
                if (found is { } match) await match.Manager.DownloadUpdatesAsync(match.Update, null, timeout.Token);
                return found;
            }).GetAwaiter().GetResult();
            if (previous is not { } result)
            {
                MessageBox(IntPtr.Zero, Localizer.L("No compatible earlier stable release was found."), title, warning);
                return;
            }
            UpdatePreferences.Automatic = false;
            result.Manager.ApplyUpdatesAndRestart(result.Update.TargetFullRelease);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            if (launch?.OfferRollback == true)
                MessageBox(IntPtr.Zero, Localizer.L("Could not restore an earlier version.") + "\n" + ex.Message, "Google Drive Extractor", 0x30);
        }
    }

    public static void Healthy()
    {
        if (launch == null || launch.Failures == 0) return;
        launch = launch.Healthy();
        try { Records.Save(RecordFile, launch); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
    }
}
