using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.IO.Compression;
using System.Text.Json;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private sealed record Statistics(long Files, long Bytes, double Seconds, long Jobs);
    private sealed record Backup(Preferences Settings, Preset[] Presets);
    private static Statistics Totals() => File.Exists(Local("statistics")) ? Records.Read<Statistics>(Local("statistics")) : new(0,0,0,0);
    private void CountOutput(List<Published> files,TimeSpan elapsed)
    {
        try
        {
            var before = Totals();
            Records.Save(Local("statistics"),new Statistics(before.Files + files.Count(f => !f.Skipped),
                before.Bytes + files.Where(f => !f.Skipped).Sum(f => f.File.Bytes),
                before.Seconds + elapsed.TotalSeconds,before.Jobs+1));
        }
        catch (Exception ex) { ShowPreferenceError(ex.Message); }
    }

    private async void ProfileClicked(object sender, RoutedEventArgs e)
    {
        var simple = Choice("Simplified mode",preferences.Simple);
        var compact = Choice("Compact layout",preferences.Compact);
        var hide = Choice("Hide source ZIP panel",preferences.HideSources);
        var mica = Choice("Use Windows Mica",preferences.Mica);
        var accent = Choice("Use accent color in headings",preferences.Accent);
        var battery = Choice("Pause large jobs on battery (1 GB or more)",preferences.Battery);
        var reconnect = Choice("Wait for disconnected drives before extracting",preferences.Reconnect);
        var photos = Choice("Restore Google Photos dates from JSON",preferences.PhotoDates);
        var parallel = new ComboBox { Header = L("Parallel jobs"), ItemsSource = new[] {1,2,3,4}, SelectedIndex = preferences.ParallelJobs-1 };
        var profile = new ComboBox { Header = L("Performance"), ItemsSource = new[] { L("Balanced"),L("Quiet"),L("Maximum") }, SelectedIndex = preferences.Profile };
        var panel = new StackPanel { Children = { simple,compact,hide,mica,accent,parallel,profile,battery,reconnect,photos,
            new TextBlock { Text = "Quiet uses one worker and throttles large writes. Maximum uses up to eight ZIP workers per job. Parallel jobs must create new folders.",TextWrapping=TextWrapping.Wrap } } };
        if (await Ask("Profile and layout",panel,"Apply") != ContentDialogResult.Primary) return;
        SavePreferences(preferences with { Simple = simple.IsChecked == true, Compact = compact.IsChecked == true,
            HideSources = hide.IsChecked == true, Battery = battery.IsChecked == true, Reconnect = reconnect.IsChecked == true,
            PhotoDates = photos.IsChecked == true, Mica = mica.IsChecked == true, Accent = accent.IsChecked == true,
            Profile = profile.SelectedIndex, ParallelJobs = parallel.SelectedIndex + 1 });
        ApplyLayoutSettings();
    }

    private CheckBox Choice(string title, bool value) => new() { Content = L(title), IsChecked = value };
    private void ApplyLayoutSettings()
    {
        ApplyTheme();
        if (preferences.Mica && SystemBackdrop == null) SystemBackdrop = new MicaBackdrop();
        if (!preferences.Mica) SystemBackdrop = null;
        if (preferences.Accent) Heading.Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        else Heading.ClearValue(TextBlock.ForegroundProperty);
        LayoutPreview();
        if (current != null) RenderTree();
    }

    private async void BackupClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var result = await Ask("Preferences and presets",new TextBlock
            {
                Text = "The backup includes folder paths. Restoring replaces preferences and presets. Authentication, watch rules, startup, Explorer and update settings are kept separate.",
                TextWrapping = TextWrapping.Wrap
            },"Back up…","Restore…");
            if (result == ContentDialogResult.Primary && await PickFolder("Save backup") is string folder)
            {
                var file = ExportName(folder,"DriveExtractor-settings")!;
                Records.Save(file, new Backup(preferences, File.Exists(Local("presets")) ? Records.Read<Preset[]>(Local("presets")) : []));
                await Dialog("Backup saved",file);
            }
            else if (result == ContentDialogResult.Secondary && await PickJson() is string path)
            {
                var backup = Records.Read<Backup>(path);
                if (backup.Settings == null || backup.Presets == null || backup.Presets.Any(p => !Enum.IsDefined(p.Policy) ||
                    p.Folder != null && !Path.IsPathFullyQualified(p.Folder))) throw new InvalidDataException("Invalid backup.");
                if (!await Dialog("Restore preferences?", "Only restore a backup you trust. Existing presets will be replaced.", "Restore")) return;
                var temp = Local("restore-" + Guid.NewGuid().ToString("N"));
                try
                {
                    backup.Settings.Save(temp);
                    var validated = Preferences.Load(temp);
                    SavePreferences(validated with { Beta = preferences.Beta });
                    Records.Save(Local("presets"),backup.Presets);
                }
                finally { File.Delete(temp); }
                RefreshPreferences();
            }
        }
        catch (Exception ex) { await Dialog("Preferences and presets",ex.Message); }
    }

    private void RefreshPreferences()
    {
        ShowSettings();
        syncingSettings = true;
        foreach (var pair in extraSwitches) pair.Key.IsOn = pair.Value(preferences);
        cleanupChoice.SelectedIndex = Array.IndexOf(new[] { 0,1,24,168 }, preferences.CleanupHours);
        syncingSettings = false;
        ApplyLayoutSettings();
        TranslatePage();
    }

    private static DirectoryInfo[] OldDrops() => new DirectoryInfo(Path.GetTempPath())
        .GetDirectories(DragFolderPrefix+"*",new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
        .Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1) && d.GetDirectories().All(sub => sub.Name == "files")
            && Directory.Exists(Path.Combine(d.FullName,"files")) && d.GetFiles().Length == 0).ToArray();

    private async void DiagnosticsClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var totals = Totals();
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var bytes = await Task.Run(() => OldDrops().Sum(d => d.EnumerateFiles("*",options).Sum(f => f.Length)));
            var checkpointBytes = await Task.Run(() => Files("pending").Sum(file =>
            {
                try { return Extractor.CheckpointSize(Records.Read<Job>(file)); }
                catch { return 0L; }
            }));
            var known = Files("history").Select(file => Records.Read<History>(file).Target).ToList();
            var saved = Files("pending").Select(Records.Read<Job>).ToList();
            var parents = known.Concat(saved.Select(j => j.Target)).Concat(collections.Select(c => c.OutputOverride).OfType<string>())
                .SelectMany(p => new[] { p, Path.GetDirectoryName(p) }).Append(preferences.OutputDirectory).OfType<string>().ToList();
            var cutoff = DateTime.UtcNow.AddDays(-1);
            var active = saved.Select(j => j.Id).ToHashSet();
            var abandoned = transfer != null ? [] : await Task.Run(() => TemporaryFiles.Find(parents, active, cutoff));
            var errors = Files("history").Select(Records.Read<History>).Where(h => h.Rows.Any(r => r.Result == "Not published")).Take(5).ToList();
            var system = new
            {
                Version = CurrentVersion, Runtime = Environment.Version.ToString(), OS = Environment.OSVersion.Version.ToString(),
                Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                Free = Extractor.AvailableBytes(Program.DataDirectory), Statistics = totals, OldDragBytes = bytes, AbandonedStagingBytes = abandoned.Sum(a => a.Bytes),
                Checkpoints = Files("pending").Length, RecentFailures = errors.Select(h => h.When).ToArray()
            };
            var message = $"Google Drive Extractor {CurrentVersion} · {system.Architecture}\nWindows {system.OS} · .NET {system.Runtime}\n" +
                $"{Format.Size(system.Free ?? 0)} free on the settings drive\n\n{totals.Jobs:N0} jobs · {totals.Files:N0} files · {Format.Size(totals.Bytes)}\n" +
                $"{Format.Size((long)(totals.Bytes/Math.Max(1,totals.Seconds)))}/s average per job\n\n" +
                $"{Format.Size(bytes)} in drag copies older than 24 hours\n{Format.Size(abandoned.Sum(a => a.Bytes))} in {abandoned.Count} abandoned staging folders\n{system.Checkpoints} saved jobs · {Format.Size(checkpointBytes)} staged\nUse Saved jobs → Forget to review or discard staging files.\n\n" +
                "Diagnostic ZIP includes versions, totals and error times. Paths, filenames and error text stay on this screen.\n\n" +
                string.Join("\n",errors.Select(h => $"{h.When:g} · {L(h.Status)}"));
            var choice = await Ask("Diagnostics and storage", new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                "Export diagnostics…","Clean temporary files…");
            if (choice == ContentDialogResult.Primary && await PickFolder("Export diagnostics") is string folder)
            {
                string output = Extractor.NextDestination(folder, "DriveExtractor-diagnostics.zip");
                using (var zip = ZipFile.Open(output,ZipArchiveMode.Create))
                using (var stream = zip.CreateEntry("diagnostics.json").Open())
                    JsonSerializer.Serialize(stream,system,new JsonSerializerOptions { WriteIndented = true });
                await Dialog("Diagnostics exported",output);
            }
            if (choice == ContentDialogResult.Secondary && await Dialog("Clean temporary files?","Remove drag copies and abandoned staging folders older than 24 hours. Saved jobs, extracted files and original ZIPs are kept.\n\n" +
                string.Join("\n", abandoned.Select(a => $"{Format.Size(a.Bytes)} · {a.Path}")),"Clean"))
                await Task.Run(() =>
                {
                    CleanOldDrops();
                    foreach (var item in abandoned) TemporaryFiles.Delete(item, cutoff);
                });
        }
        catch (Exception ex) { await Dialog("Diagnostics",ex.Message); }
    }
}
