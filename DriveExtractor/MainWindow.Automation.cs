using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.IO.Enumeration;
using Forms = System.Windows.Forms;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private sealed record Schedule(DateTime Time, Guid[] Ids);
    private sealed record Rule(string Path, string Pattern, string? Output);
    private readonly DispatcherTimer heartbeat = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly Dictionary<string,(long Bytes,DateTime Modified)> seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> consumed = new(StringComparer.OrdinalIgnoreCase);
    private List<Rule> rules = [];
    private Guid[] scheduledIds = [];
    private bool watching;
    private bool dirty;
    private DateTime lastSnapshot;
    private string? ExportName(string directory, string title) =>
        Path.Combine(directory, Preview.UniqueName(title + ".json", p => Path.Exists(Path.Combine(directory,p))));

    private void SetSchedule(DateTime? time)
    {
        try
        {
            if (time == null)
            {
                File.Delete(Local("schedule"));
                scheduledIds = [];
            }
            else
            {
                if (!preferences.RestoreJobs) SavePreferences(preferences with { RestoreJobs = true });
                if (!preferences.RestoreJobs) return;
                SaveWorkspace();
                scheduledIds = collections.Where(g => g.Pending).Select(g => g.Id).ToArray();
                Records.Save(Local("schedule"), new Schedule(time.Value, scheduledIds));
            }
            scheduled = time;
        }
        catch (Exception ex) { ShowPreferenceError(ex.Message); }
    }

    private void InitializeAutomation()
    {
        try
        {
            if (File.Exists(Local("schedule")))
            {
                var schedule = Records.Read<Schedule>(Local("schedule"));
                scheduled = schedule.Time;
                scheduledIds = schedule.Ids;
            }
            if (File.Exists(Local("watch"))) rules = Records.Read<List<Rule>>(Local("watch"));
            if (File.Exists(Local("consumed"))) consumed.UnionWith(Records.Read<string[]>(Local("consumed")));
        }
        catch (Exception ex) { ShowPreferenceError(ex.Message); }
        heartbeat.Tick += async (_,_) =>
        {
            CheckBattery();
            if (dirty && Available && DateTime.UtcNow - lastSnapshot > TimeSpan.FromSeconds(4))
            {
                dirty = false;
                lastSnapshot = DateTime.UtcNow;
                SaveWorkspace();
            }
            if (rules.Count == 0 || watching || !Available || transfer != null || Program.IsTest || closeOnCancel) return;
            watching = true;
            try { await Watch(); }
            catch (Exception ex) { ShowPreferenceError(ex.Message); }
            finally { watching = false; }
        };
        heartbeat.Start();
        Closed += (_,_) => heartbeat.Stop();
    }

    private async Task WaitForDrives(Collection job, CancellationToken token)
    {
        if (!preferences.Reconnect) return;
        var paths = job.Originals.Select(a => a.Path).Append(preferences.DestinationParent(job.Originals[0].Path,job.OutputOverride))
            .Select(Path.GetPathRoot).OfType<string>().Distinct().ToList();
        while (await Task.Run(() => paths.Any(p => !Directory.Exists(p)),token))
        {
            TransferTitle.Text = L($"Waiting for drive · {job.DisplayTitle}");
            await Task.Delay(4000, token);
        }
    }

    private const long LargeJob = 1L << 30;
    private bool batteryOverride;
    private void CheckBattery()
    {
        if (pauseGate == null || Program.IsTest) return;
        bool onBattery = preferences.Battery && Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline;
        if (onBattery && pauseGate.IsSet && !batteryOverride && queueBytes >= LargeJob)
        {
            batteryPaused = true;
            SetPaused(true);
            TransferTitle.Text = L("Paused on battery");
        }
        else if (!onBattery)
        {
            batteryOverride = false;
            if (batteryPaused) { batteryPaused = false; SetPaused(false); }
        }
    }

    private void WatchClicked(object sender, RoutedEventArgs e) => OpenTool(watchTool);

    private Task DrawWatch(StackPanel page)
    {
        page.Children.Add(Note("Watch new ZIPs while running. Only use trusted folders. Existing files are ignored. Each rule monitors the top level of one folder."));
        page.Children.Add(Card(rules.Count == 0 ? [Option("\uE8B7", "No folders are being watched.")] : rules.Select(rule =>
            Option("\uE8B7", rule.Path, $"{rule.Pattern} · {(rule.Output == null ? L("Preview only") : "→ " + rule.Output)}", Command("Remove", async () =>
            {
                rules.Remove(rule);
                Records.Save(Local("watch"),rules);
                await DrawTool();
            }), raw: true)).ToArray()));

        var filter = new TextBox { Text = "*.zip", Width = 220 };
        var auto = Switch(false);
        var add = Command("Add folder…", async () =>
        {
            if (string.IsNullOrWhiteSpace(filter.Text) || await PickFolder("Watch here") is not string path) return;
            string? output = null;
            if (auto.IsOn && (output = await PickFolder("Extract new ZIPs here")) == null) return;
            foreach (var f in Directory.GetFiles(path,"*.zip")) consumed.Add(Stamp(new FileInfo(f)));
            rules.Add(new Rule(path, filter.Text.Trim(), output));
            Records.Save(Local("consumed"), consumed.ToArray());
            Records.Save(Local("watch"),rules);
            await DrawTool();
        });
        add.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        page.Children.Add(Group("Add folder"));
        page.Children.Add(Card(
            Option("\uE71C", "Filename pattern", null, filter),
            Option("\uE8DA", "Automatically extract to a new folder", null, auto),
            Option("\uE710", "Watch here", null, add)));
        return Task.CompletedTask;
    }

    private static string Stamp(FileInfo file) => $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
    private async Task Watch()
    {
        foreach (var rule in rules.ToArray())
        {
            var files = await Task.Run(() => Directory.Exists(rule.Path) ?
                new DirectoryInfo(rule.Path).GetFiles("*",new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }) : []);
            if (await Task.Run(() => files.Any(f => Core.Downloads.Partial(f.Name) && Core.Downloads.InUse(f.FullName)))) continue;
            if (!Available || transfer != null || !rules.Contains(rule)) return;
            var ready = new List<FileInfo>();
            foreach (var file in files.Where(f => f.Extension.Equals(".zip",StringComparison.OrdinalIgnoreCase) &&
                FileSystemName.MatchesSimpleExpression(rule.Pattern,f.Name) && !consumed.Contains(Stamp(f))))
            {
                var stamp = (file.Length,file.LastWriteTimeUtc);
                if (seen.GetValueOrDefault(file.FullName) == stamp && file.LastWriteTimeUtc < DateTime.UtcNow.AddSeconds(-12)
                    && !Core.Downloads.Busy(file.FullName)) ready.Add(file);
                seen[file.FullName] = stamp;
            }
            if (ready.Count == 0) continue;
            var existing = collections.Select(g => g.Id).ToHashSet();
            await Import(ready.Select(f => f.FullName).ToArray(),true,false);
            var jobs = collections.Where(g => !existing.Contains(g.Id)).ToList();
            foreach (var file in ready) consumed.Add(Stamp(file));
            Records.Save(Local("consumed"), consumed.ToArray());
            if (rule.Output == null || jobs.Count == 0 || !Directory.Exists(rule.Output) ||
                jobs.Sum(j => j.Originals.Length) != ready.Count || jobs.Any(g => g.Plan.GapWarning != null ||
                Core.Downloads.Warnings(g.Originals).Any() || !g.Pending)) return;
            foreach (var group in jobs) group.OutputOverride = rule.Output;
            UpdateDestination();
            await ExtractGroups(jobs);
            return;
        }
    }

    private async void ExportJobs(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await PickFolder("Export job definitions") is not string folder) return;
            var file = ExportName(folder, "DriveExtractor-jobs")!;
            Records.Save(file,collections.Select(Capture).ToArray());
            await Dialog("Jobs exported",file + "\nThe file contains paths and selections. Copy the original ZIPs separately.");
        }
        catch (Exception ex) { await Dialog("Export jobs",ex.Message); }
    }

    private async void ImportJobs(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        try
        {
            if (await PickJson() is not string path) return;
            var jobs = Records.Read<SavedPreview[]>(path);
            if (!await Dialog("Import jobs?", $"Import {jobs.Length} previews from a trusted file? Choose a folder with the matching original ZIPs. All jobs will use new output folders.", "Choose folder…")) return;
            if (await PickFolder("Locate ZIPs") is not string dir) return;
            await Run("Restoring jobs",true,async ct =>
            {
                foreach (var job in jobs)
                {
                    if (Archive.InvalidName(job.FolderName)) throw new InvalidDataException("Invalid output name.");
                    var sources = job.Recipe.Sources.Select(a =>
                    {
                        var name = Path.GetFileName(a.Path);
                        if (Archive.InvalidName(name) || !name.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Invalid ZIP name.");
                        return a with { Path = Path.Combine(dir,name) };
                    }).ToArray();
                    var clean = job with { Recipe = job.Recipe with { Sources = sources }, Id = Guid.NewGuid(), Destination = null,
                        Policy = Conflict.NewFolder, SavedId = null, FinishedAt = null, Priority = Math.Clamp(job.Priority,-1,1) };
                    var group = await Task.Run(() => Restore(clean,ct));
                    PutJob(null,group);
                    RefreshQueue();
                }
                SaveWorkspace();
            });
        }
        catch (Exception ex) { await Dialog("Import jobs",ex.Message); }
    }
}
