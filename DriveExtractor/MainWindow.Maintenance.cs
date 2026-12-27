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

    private Task DrawBackup(StackPanel page)
    {
        page.Children.Add(Note("The backup includes folder paths. Restoring replaces preferences and presets. Authentication, watch rules, startup, Explorer and update settings are kept separate."));
        page.Children.Add(Card(
            Option("\uE74E", "Save backup", "Save preferences and presets to a file.", Command("Back up…", SaveBackup)),
            Option("\uE777", "Restore backup", "Replace preferences and presets with a backup.", Command("Restore…", RestoreBackup))));
        return Task.CompletedTask;
    }

    private async Task SaveBackup()
    {
        if (await PickFolder("Save backup") is not string folder) return;
        var file = ExportName(folder,"DriveExtractor-settings")!;
        Records.Save(file, new Backup(preferences, File.Exists(Local("presets")) ? Records.Read<Preset[]>(Local("presets")) : []));
        await Dialog("Backup saved",file);
    }

    private async Task RestoreBackup()
    {
        if (await PickJson() is not string path) return;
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

    private void RefreshPreferences()
    {
        ShowSettings();
        syncingSettings = true;
        foreach (var pair in extraSwitches) pair.Key.IsOn = pair.Value(preferences);
        cleanupChoice.SelectedIndex = Array.IndexOf(new[] { 0,1,24,168 }, preferences.CleanupHours);
        syncingSettings = false;
        ApplyLayoutSettings();
        TranslatePage();
        DispatcherQueue.TryEnqueue(async () => await DrawTool());
    }

    private static DirectoryInfo[] OldDrops() => new DirectoryInfo(Path.GetTempPath())
        .GetDirectories(DragFolderPrefix+"*",new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
        .Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1) && d.GetDirectories().All(sub => sub.Name == "files")
            && Directory.Exists(Path.Combine(d.FullName,"files")) && d.GetFiles().Length == 0).ToArray();

    private async Task DrawDiagnostics(StackPanel page)
    {
        var loading = Loading();
        page.Children.Add(loading);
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
        page.Children.Remove(loading);
        page.Children.Add(Card(
            Option("\uE946", $"Google Drive Extractor {CurrentVersion} · {system.Architecture}", $"Windows {system.OS} · .NET {system.Runtime}", raw: true),
            Option("\uEDA2", $"{Format.Size(system.Free ?? 0)} free on the settings drive"),
            Option("\uE9D2", $"{totals.Jobs:N0} jobs · {totals.Files:N0} files · {Format.Size(totals.Bytes)}",
                $"{Format.Size((long)(totals.Bytes/Math.Max(1,totals.Seconds)))}/s average per job")));
        page.Children.Add(Group("Storage"));
        var clean = Command("Clean temporary files…", async () =>
        {
            if (!await Dialog("Clean temporary files?","Remove drag copies and abandoned staging folders older than 24 hours. Saved jobs, extracted files and original ZIPs are kept.\n\n" +
                string.Join("\n", abandoned.Select(a => $"{Format.Size(a.Bytes)} · {a.Path}")),"Clean")) return;
            await Task.Run(() =>
            {
                CleanOldDrops();
                foreach (var item in abandoned) TemporaryFiles.Delete(item, cutoff);
            });
            await DrawTool();
        });
        page.Children.Add(Card(
            Option("\uE74D", $"{Format.Size(bytes)} in drag copies older than 24 hours",
                $"{Format.Size(abandoned.Sum(a => a.Bytes))} in {abandoned.Count} abandoned staging folders", clean),
            Option("\uE74E", $"{system.Checkpoints} saved jobs · {Format.Size(checkpointBytes)} staged", "Use Saved jobs → Forget to review or discard staging files.",
                Command("Saved jobs", () => { Sidebar.SelectedItem = SavedTab; return Task.CompletedTask; }))));
        page.Children.Add(Group("Diagnostics"));
        page.Children.Add(Card(Option("\uEDE1", "Export diagnostics", "Diagnostic ZIP includes versions, totals and error times. Paths, filenames and error text stay on this screen.",
            Command("Export diagnostics…", async () =>
            {
                if (await PickFolder("Export diagnostics") is not string folder) return;
                string output = Extractor.NextDestination(folder, "DriveExtractor-diagnostics.zip");
                using (var zip = ZipFile.Open(output,ZipArchiveMode.Create))
                using (var stream = zip.CreateEntry("diagnostics.json").Open())
                    JsonSerializer.Serialize(stream,system,new JsonSerializerOptions { WriteIndented = true });
                await Dialog("Diagnostics exported",output);
            }))));
        if (errors.Count == 0) return;
        page.Children.Add(Group("Recent errors"));
        page.Children.Add(Card(errors.Select(h => Option("\uE783", $"{h.When:g}", L(h.Status), raw: true)).ToArray()));
    }
}
