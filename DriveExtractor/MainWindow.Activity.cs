using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private static string ActivityRoot => Path.Combine(Path.GetDirectoryName(PreferencesPath)!, "Activity");
    private ManualResetEventSlim? pauseGate;
    private volatile bool saveForLater;
    private static string RecordPath(string category, Guid id) => Path.Combine(ActivityRoot, $"{category}-{id:N}.json");
    private static string[] Files(string category) => Directory.Exists(ActivityRoot)
        ? Directory.GetFiles(ActivityRoot, category + "-*.json").OrderByDescending(File.GetLastWriteTimeUtc).ToArray() : [];

    private void Remember(string[] paths)
    {
        try
        {
            foreach (var file in Files("recent"))
                if (Records.Read<Recent>(file).Paths.SequenceEqual(paths)) File.Delete(file);
            Records.Save(RecordPath("recent", Guid.NewGuid()), new Recent(DateTime.Now, paths));
            foreach (var old in Files("recent").Skip(12)) File.Delete(old);
        }
        catch (Exception ex) { ShowPreferenceError("Could not save recent ZIPs. " + ex.Message); }
    }

    private StackPanel EmptyState(string explanation)
    {
        var start = ActionButton(L("New extraction"), () => { Sidebar.SelectedItem = ExtractTab; return Task.CompletedTask; });
        return new StackPanel { Spacing = 8, Margin = new Thickness(0, 2, 0, 6), Children =
            { new TextBlock { Text = L(explanation), TextWrapping = TextWrapping.Wrap, Opacity = .75 }, start } };
    }

    private void LoadActivity()
    {
        void Section(StackPanel host, string kind, string empty, Action<string> add)
        {
            host.Children.Clear();
            try
            {
                foreach (var file in Files(kind))
                    try { add(file); }
                    catch (Exception ex) { host.Children.Add(new TextBlock { Text = L(ex.Message) }); }
                if (host.Children.Count == 0) host.Children.Add(EmptyState(empty));
            }
            catch (Exception ex) { host.Children.Add(new TextBlock { Text = L(ex.Message) }); }
        }

        void Card(StackPanel host, string title, string description, params (string Label, Func<Task> Action)[] actions)
        {
            var grid = new Grid { Style = (Style)Root.Resources["Card"], Padding = new Thickness(14), ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new StackPanel { Spacing = 3, Children =
            {
                new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = L(description), TextWrapping = TextWrapping.Wrap, Opacity = .75, FontSize = 12 }
            }};
            ToolTipService.SetToolTip(label, title);
            grid.Children.Add(label);
            foreach (var action in actions)
            {
                var button = new Button { Content = L(action.Label) };
                button.Click += async (_, _) =>
                {
                    if (!Available) return;
                    try { await action.Action(); }
                    catch (Exception ex) { await Dialog("Activity", ex.Message); }
                };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(button, grid.ColumnDefinitions.Count - 1);
                grid.Children.Add(button);
            }
            host.Children.Add(grid);
        }

        Section(PendingList, "pending", "Nothing to resume. Choose Save for later during an extraction to continue it from here.", file =>
        {
            var job = Records.Read<Job>(file);
            Card(PendingList, job.Target, $"{L($"{job.Recipe.Items.Length:N0} items")} · {L(RuleName(job.Options.Conflict))}",
                ("Resume", async () =>
                {
                    if (transfer != null) return;
                    if ((Replaces(job.Options.Conflict) || job.Options.Decisions?.Values.Any(Replaces) == true) &&
                        !await Dialog("Replace existing files?", $"Matching files in {job.Target} will be replaced.", "Replace")) return;
                    await Run("Resuming extraction", false, async token =>
                    {
                        var originals = await Task.Run(() => job.Recipe.Reopen(token));
                        var work = job.Recipe.Build(originals);
                        var result = await Execute(job, originals, work, token);
                        if (collections.Find(c => c.SavedId == job.Id) is { } resumed)
                        {
                            resumed.SavedId = null;
                            resumed.Extracted = true;
                            resumed.FinishedAt = DateTime.Now;
                            RefreshQueue();
                            UpdateDestination();
                        }
                        await Finished([result]);
                    });
                    if (!closeOnCancel)
                    {
                        if (!File.Exists(file) && collections.Find(c => c.SavedId == job.Id) is { } canceled) MarkPending(canceled);
                        LoadActivity();
                    }
                }),
                ("Forget", async () =>
                {
                    string parent = job.Options.Conflict == Conflict.NewFolder ? Path.GetDirectoryName(job.Target)! : job.Target;
                    string path = Path.Combine(parent, $".drive-{job.Id:N}");
                    if (transfer != null) return;
                    using var guard = LockJob(file);
                    long bytes = await Task.Run(() => Extractor.CheckpointSize(job));
                    var choice = await Ask("Forget saved job?",new TextBlock
                    {
                        Text = $"Forget removes the resume entry only. Delete temporary files also removes {Format.Size(bytes)} of staged files from\n{path}\nYour original ZIPs are kept.",
                        TextWrapping = TextWrapping.Wrap
                    }, "Forget", "Delete temporary files");
                    if (choice != ContentDialogResult.None)
                    {
                        if (choice == ContentDialogResult.Secondary) await Task.Run(() => Extractor.CheckpointSize(job,true));
                        File.Delete(file);
                        if (collections.Find(c => c.SavedId == job.Id) is { } forgotten) MarkPending(forgotten);
                        LoadActivity();
                    }
                }));
        });
        Section(RecentList, "recent", "No recent downloads. ZIPs you add appear here so you can reopen them.", file =>
        {
            var recent = Records.Read<Recent>(file);
            Card(RecentList, Path.GetFileName(recent.Paths[0]), $"{recent.When:g} · {recent.Paths.Length} ZIPs",
                ("Reopen", () => Import(recent.Paths, newJob: true)));
        });
        Section(HistoryList, "history", "No extractions yet. Each finished extraction adds a report here.", file =>
        {
            var item = Records.Read<History>(file);
            Card(HistoryList, item.Target, $"{item.When:g} · {item.Status}",
                ("Open folder", async () =>
                {
                    if (!await Launcher.LaunchFolderPathAsync(item.Target)) await Dialog("Folder unavailable", item.Target);
                }),
                ("Export CSV", async () =>
                {
                    if (await PickFolder("Save report here") is not string folder) return;
                    var path = Path.Combine(folder, Preview.UniqueName($"Extraction-{item.When:yyyyMMdd-HHmmss}.csv",
                        name => Path.Exists(Path.Combine(folder, name))));
                    await Task.Run(() => item.Export(path));
                    await Dialog("Report saved", path);
                }));
        });
    }

    private async void ClearHistory(object sender, RoutedEventArgs e)
    {
        if (!await Dialog("Clear activity?", "Remove recent imports, history and stored reports. Saved jobs and extracted files stay on disk.", "Clear")) return;
        try
        {
            foreach (var file in Files("recent").Concat(Files("history"))) File.Delete(file);
            PublishJumpList();
            LoadActivity();
        }
        catch (Exception ex) { await Dialog("Could not clear activity", ex.Message); }
    }

    private void PauseClicked(object sender, RoutedEventArgs e)
    {
        if (pauseGate == null) return;
        // Resuming on battery is a deliberate choice. Respect it until this transfer ends.
        if (batteryPaused) batteryOverride = true;
        batteryPaused = false;
        SetPaused(pauseGate.IsSet);
    }

    private void SetPaused(bool pause)
    {
        if (pauseGate == null) return;
        if (pause) { pauseGate.Reset(); transferClock.Stop(); }
        else { pauseGate.Set(); transferClock.Start(); }
        PauseButton.Content = L(pause ? "Resume" : "Pause");
        desktop?.Progress(TransferBar.Value, pause);
        foreach (var group in collections) ShowState(group);
    }

    private void SuspendClicked(object sender, RoutedEventArgs e)
    {
        saveForLater = true;
        transfer?.Cancel();
        TransferTitle.Text = L("Saving job…");
    }

    private async void Extract(object sender, RoutedEventArgs e)
    {
        if (!Available || current == null || transfer != null) return;
        if (current.SavedId != null) { Sidebar.SelectedItem = SavedTab; return; }
        if (warningDetails.Count > 0 || current.NeedsAttention || current.Selected.Root.Bytes > 1024L * 1024 * 1024 || current.Nested)
        {
            if (!await Dialog("Review extraction", $"{Format.Amount(current.Selected.FileCount, "file")} · {Format.Size(current.Selected.Root.Bytes)}\n{Destination.Text}\n" +
                string.Join("\n", warningDetails) + (current.Nested ? "\nEmbedded ZIPs will expand one level." : ""), "Extract")) return;
        }
        await ExtractGroups([current]);
    }

    private string RuleName(Conflict policy) => policy switch
    {
        Conflict.KeepBoth => "Keep both files", Conflict.Skip => "Skip existing files", Conflict.Replace => "Overwrite existing files",
        Conflict.Newer => "Replace if newer", Conflict.Different => "Replace if different", _ => "Create a new folder"
    };

    private async void BatchClicked(object sender, RoutedEventArgs e)
    {
        if (!Available || transfer != null) return;
        var queue = collections.Where(g => g.Pending).OrderByDescending(g => g.Priority).ToList();
        if (queue.Count == 0) return;
        var summary = queue.Select(g => $"{collections.IndexOf(g) + 1}. {g.CustomTitle ?? g.Title} · {L(g.Checks.Count > 0 ? $"{g.Checks.Count} checked" : "all items")} · " + L(RuleName(g.Policy)));
        var alerts = Core.Downloads.Warnings(queue.SelectMany(g => g.Originals)).ToList();
        if (await Dialog("Extract queue?", string.Join("\n", summary.Concat(alerts)) + "\n\n" +
            "Jobs run by priority, then sidebar order. Each uses its own output settings.\n" +
            (preferences.ContinueOnError ? "The queue continues after errors." : "The queue stops on an error."), "Start queue"))
            await ExtractGroups(queue, true);
    }

    private async Task ExtractGroups(List<Collection> groups, bool batch = false)
    {
        if (transfer != null) return;
        if (groups.Any(g => g.Nested && g.Policy != Conflict.NewFolder))
        {
            await Dialog("New folder required", "Choose Create a new folder for jobs with embedded ZIP extraction.");
            return;
        }
        foreach (var group in groups.Where(g => g.Policy != Conflict.NewFolder))
        {
            if (group.OutputOverride == null)
            {
                try
                {
                    if (await PickFolder($"Merge {group.Title} here") is not string folder) return;
                    group.OutputOverride = folder;
                }
                catch (Exception ex) { await Dialog("Choose a folder", ex.Message); return; }
                UpdateDestination();
            }
            try { if (!await ReviewOutput(group, true)) return; }
            catch (Exception ex) { await Dialog("Extraction summary", ex.Message); return; }
            if ((Replaces(group.Policy) || group.Decisions.Values.Any(Replaces)) &&
                !await Dialog("Replace existing files?", $"{group.Title} will overwrite matching files in {group.OutputOverride}. This may include files from earlier jobs.", "Replace")) return;
        }

        if (transfer != null) return;
        locked.UnionWith(groups);
        await Run("Extracting files", false, async token =>
        {
            List<History> results = [];
            List<Archive> cleanup = [];
            var protectedPaths = collections.SelectMany(c => c.Originals).Select(a => a.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool stopped = false;
            async Task ProcessGroup(Collection group)
            {
                token.ThrowIfCancellationRequested();
                group.Running = true;
                group.Fraction = 0;
                group.Failed = false;
                RefreshQueue();
                queuePosition = $"{groups.IndexOf(group) + 1}/{groups.Count} · {group.DisplayTitle}";
                try
                {
                    var work = group.Selected;
                    await WaitForDrives(group, token);
                    var target = Target(group);
                    if (group.Policy == Conflict.NewFolder)
                    {
                        var parent = Path.GetDirectoryName(target)!;
                        target = Path.Combine(parent, Preview.UniqueName(group.FolderName, name =>
                            Path.Exists(Path.Combine(parent, name)) || !reserved.Add(Path.Combine(parent, name))));
                    }
                    int workers = preferences.Profile switch { 1 => 1, 2 => 8, _ => preferences.Workers };
                    var job = new Job(Guid.NewGuid(), target, new(preferences.PreserveDates, workers, group.Policy, group.ReadBack,
                        group.Nested, group.PhotoDates, group.Policy == Conflict.NewFolder ? null : new(group.Decisions), preferences.Profile == 1), Recipe.Capture(work));
                    if ((Replaces(group.Policy) || group.Decisions.Values.Any(Replaces)) && work.FilesBySource.SelectMany(list => list)
                        .Any(n => protectedPaths.Contains(Path.Combine(job.Target, n.RelativePath))))
                        throw new IOException("An output file would replace an imported ZIP. Choose a different destination.");
                    group.LastTarget = job.Target;
                    History result;
                    for (bool again = false; ; again = true)
                    {
                        try { result = await Execute(job, group.Originals, work, token, group, again); break; }
                        // Completed files stay in the staging folder, so continue the same job.
                        catch (DriveUnavailableException) when (preferences.Reconnect) { await WaitForDrives(group, token); }
                    }
                    results.Add(result);
                    group.Decisions.Clear();
                    group.Extracted = true;
                    group.FinishedAt = DateTime.Now;
                    RefreshQueue();
                    if (preferences.OfferCleanup && group.Policy == Conflict.NewFolder && group.Complete &&
                        !group.Originals.Any(a => collections.Any(c => c != group && c.Originals.Any(other => other.Path == a.Path))) &&
                        result.Rows.All(row => row.Result is "Renamed" or "Extracted"))
                        cleanup.AddRange(group.Originals);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    group.Failed = true;
                    if (groups.Count == 1) throw;
                    failures.Add($"{group.DisplayTitle} — {L(ex.Message)}");
                    if (!preferences.ContinueOnError) stopped = true;
                }
                finally
                {
                    processedBytes += PlannedBytes(group);
                    locked.Remove(group);
                    group.Running = false;
                    inFlight.Remove(group);
                    RefreshQueue();
                    SaveWorkspace();
                }
            }
            int concurrency = groups.All(g => g.Policy == Conflict.NewFolder) && preferences.Profile != 1 ? preferences.ParallelJobs : 1;
            int next = 0;
            async Task Work() { while (!stopped && next < groups.Count) await ProcessGroup(groups[next++]); }
            await Task.WhenAll(Enumerable.Range(0, concurrency).Select(_ => Work()));
            locked.ExceptWith(groups.Skip(next));
            if (closeOnCancel) return;
            if (cleanup.Count > 0) await WaitForDialog();
            if (cleanup.Count > 0 && await Dialog("Move original ZIPs to the Recycle Bin?",
                "The following archives were extracted and verified. Keep them if you still need a backup.\n\n" +
                string.Join("\n", cleanup.Select(a => a.Path)), "Recycle ZIPs"))
            {
                try { ShellIntegration.Recycle(cleanup); }
                catch (Exception ex) { await Dialog("Cleanup stopped", ex.Message); }
            }
            await Finished(results, groups.Count - next);
            if (batch && failures.Count == 0) await ConfirmPowerAction();
        });
        if (!closeOnCancel) UpdateDestination();
    }

    private static FileStream LockJob(string path) => new(path + ".lock", FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    private async Task<History> Execute(Job job, Archive[] originals, MergePlan work, CancellationToken token, Collection? group = null, bool again = false)
    {
        string file = RecordPath("pending", job.Id);
        Directory.CreateDirectory(ActivityRoot);
        using var guard = LockJob(file);
        var gate = pauseGate!;
        PauseActions.Visibility = Visibility.Visible;
        var progress = TransferProgress(work, gate, group);
        bool saved = false;
        bool resuming = File.Exists(file) && !again;
        if (again && group != null) group.SavedId = null;
        try
        {
            await Task.Run(() => Records.Save(file, job));
            if (group != null) { group.CheckpointId = job.Id; SaveWorkspace(); }
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var files = await Task.Run(() => Extractor.Run(work, job.Target, job.Options, progress, token,
                job.Id, () => saveForLater, gate));
            CountOutput(files, stopwatch.Elapsed);
            var result = History.Create(originals, work, job.Target, files);
            WriteHistory(result);
            return result;
        }
        catch (OperationCanceledException) when (saveForLater)
        {
            saved = true;
            if (group != null)
            {
                group.SavedId = job.Id;
                RefreshQueue();
            }
            checkpointSaved = true;
            throw;
        }
        catch (DriveUnavailableException ex)
        {
            saved = true;
            if (group != null) { group.SavedId = job.Id; RefreshQueue(); }
            if (!preferences.Reconnect || group == null) WriteHistory(History.Create(originals, work, job.Target, null, ex.Message));
            throw;
        }
        catch (Exception ex)
        {
            saved = resuming && ex is not OperationCanceledException;
            WriteHistory(History.Create(originals, work, job.Target, null, ex is OperationCanceledException ? "Canceled" : ex.Message));
            throw;
        }
        finally
        {

            if (group != null) group.CheckpointId = null;
            if (!saved) File.Delete(file);
        }
    }

    private void WriteHistory(History item)
    {
        try
        {
            Records.Save(RecordPath("history", Guid.NewGuid()), item);
            foreach (var file in Files("history").Skip(25)) File.Delete(file);
        }
        catch (Exception ex) { ShowPreferenceError("Could not save the extraction report. " + ex.Message); }
    }

}
