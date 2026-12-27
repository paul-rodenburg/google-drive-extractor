using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using System.Diagnostics;
using Windows.System;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private CancellationTokenSource? transfer;
    private readonly HashSet<Collection> locked = [];
    private readonly Dictionary<Collection, long> inFlight = [];
    private bool checkpointSaved, batteryPaused;
    private string queuePosition = "";
    private DateTime? scheduled;
    private double lastSpeed;
    private long queueBytes, processedBytes;
    private readonly Stopwatch transferClock = new();
    private static long PlannedBytes(Collection group) =>
        group.Checks.Count == 0 ? group.Plan.Root.Bytes : group.Checks.Sum(n => n.Bytes);
    private readonly List<string> failures = [];
    private List<History> lastResults = [];
    private object? origin;
    private static bool Replaces(Conflict policy) => policy is Conflict.Replace or Conflict.Different or Conflict.Newer;

    private async Task WaitForDialog()
    {
        while (DialogOpen) await Task.Delay(80);
    }

    private void ApplyLock()
    {
        bool editable = current == null || !locked.Contains(current);
        Review.IsEnabled = Output.IsEnabled = editable;
        foreach (var button in AddMore.Children.OfType<Button>()) button.IsEnabled = editable;
        ExtractButton.IsHitTestVisible = transfer == null;
        ExtractButton.Opacity = transfer == null ? 1 : .5;
        QueueStart.IsEnabled = transfer == null && collections.Any(c => c.Pending);
        ScheduleButton.IsEnabled = transfer == null;
        AfterQueue.IsEnabled = transfer == null;
    }

    private void CancelTransfer(object sender, RoutedEventArgs e)
    {
        transfer?.Cancel();
        TransferTitle.Text = L("Canceling…");
    }

    private async Task RunTransfer(string title, Func<CancellationToken, Task> work)
    {
        if (transfer != null) return;
        using var cts = new CancellationTokenSource();
        transfer = cts;
        origin = Sidebar.SelectedItem;
        failures.Clear();
        title = L(title);
        queuePosition = title;
        queueBytes = locked.Sum(PlannedBytes);
        processedBytes = 0;
        transferClock.Restart();
        using var gate = new ManualResetEventSlim(true);
        pauseGate = gate;
        checkpointSaved = batteryPaused = false;
        batteryOverride = false;
        PauseButton.Content = L("Pause");
        saveForLater = false;
        TransferPanel.Visibility = Visibility.Visible;
        TransferTitle.Text = title;
        TransferStats.Text = L("Preparing…");
        TransferBar.Value = 0;
        CheckBattery();
        RefreshQueue();
        DesktopIntegration.Awake(preferences.PreventSleep);
        try { await work(cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (checkpointSaved && !closeOnCancel) { await WaitForDialog(); await Dialog("Job saved", "Open Saved jobs to resume. Keep your original ZIPs in place."); }
        }
        catch (Exception ex)
        {
            Notify("Extraction stopped", ex.Message);
            if (!closeOnCancel) { await WaitForDialog(); await Dialog("Extraction stopped", ex.Message); }
        }
        finally
        {
            transferClock.Stop();
            AfterQueue.SelectedIndex = 0;
            DesktopIntegration.Awake(false);
            desktop?.Progress(0, false);
            locked.Clear();
            transfer = null;
            pauseGate = null;
            PauseActions.Visibility = Visibility.Collapsed;
            inFlight.Clear();
            TransferPanel.Visibility = Visibility.Collapsed;
            RefreshQueue();
            SaveWorkspace();
            if (closeOnCancel && active == null) Close();
        }
    }

    private IProgress<Transfer> TransferProgress(MergePlan work, ManualResetEventSlim gate, Collection? job)
    {
        var owner = transfer;
        if (queueBytes == 0) queueBytes = work.Root.Bytes;
        long highest = 0;
        return new Progress<Transfer>(p =>
        {
            if (owner == null || transfer != owner || gate != pauseGate) return;
            highest = Math.Max(highest, p.Bytes);
            if (job != null)
            {
                if (!job.Running) return;
                inFlight[job] = highest;
                job.Fraction = work.Root.Bytes == 0 ? 1 : (double)highest / work.Root.Bytes;
                ShowState(job);
            }
            long done = processedBytes + (job == null ? highest : inFlight.Values.Sum());
            double seconds = transferClock.Elapsed.TotalSeconds;
            if (seconds > .2 && done > 0) lastSpeed = done / seconds;
            var fraction = queueBytes == 0 ? 1 : Math.Clamp((double)done / queueBytes, 0, 1);
            TransferBar.Value = fraction;
            TransferTitle.Text = $"{job?.DisplayTitle ?? queuePosition} · {fraction:P0} · {L(p.Archive)}   {p.Path}";
            TransferStats.Text = $"{p.Completed:N0}/{work.FileCount:N0} {L("files")} · {Format.Size(done)} / {Format.Size(queueBytes)} · " +
                $"{Format.Size((long)lastSpeed)}/s · {transferClock.Elapsed:hh\\:mm\\:ss} {L("elapsed")} · {Eta(queueBytes - done)} {L("left")}";
            desktop?.Progress(fraction, !gate.IsSet);
            desktop?.TrayProgress(TransferTitle.Text);
        });
    }

    private string Eta(long bytes)
    {
        if (lastSpeed <= 0) return L("estimating");
        var seconds = Math.Clamp(bytes / lastSpeed, 0, 31536000);
        return seconds < 1 ? "<1 s" : TimeSpan.FromSeconds(seconds).ToString(@"d\.hh\:mm\:ss");
    }

    private void DrawQueue()
    {
        QueueList.Children.Clear();
        foreach (var group in collections) { group.CardProgress = null; group.CardStatus = null; }
        var pendingJobs = collections.Where(c => c.Pending).ToList();
        if (collections.Count == 0) QueueList.Children.Add(EmptyState("Start a new extraction to add jobs here."));
        var total = pendingJobs.Sum(PlannedBytes);
        QueueSummary.Text = $"{pendingJobs.Count} {L("pending")} · {Format.Size(total)}{(pendingJobs.Count == 0 ? "" : " · " + Eta(total))}\n" +
            (scheduled.HasValue ? $"{L("Scheduled for")} {scheduled:g} · {L("The app must be running at the scheduled time or will start the queue when reopened.")}" : L("Drag jobs in the sidebar to reorder them."));
        ScheduleButton.Content = L(scheduled.HasValue ? "Cancel schedule" : "Schedule…");
        foreach (var group in collections.OrderByDescending(g => g.Priority))
        {
            var bytes = PlannedBytes(group);
            var state = StateOf(group);
            var card = new Grid { Style = (Style)Root.Resources["Card"], Padding = new Thickness(14), ColumnSpacing = 14 };
            card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            card.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
            var icon = new FontIcon { FontSize = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
            Paint(icon, state);
            card.Children.Add(icon);
            string target;
            try { target = state == JobState.Extracted && group.LastTarget != null ? group.LastTarget : Target(group); }
            catch (Exception ex) { target = L(ex.Message); }
            group.CardStatus = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = .85, VerticalAlignment = VerticalAlignment.Center };
            group.CardProgress = new ProgressBar { Maximum = 1, Visibility = Visibility.Collapsed };
            var header = new Grid { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(group.CardStatus, 1);
            header.Children.Add(new TextBlock { Text = group.JobLabel.Text, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            header.Children.Add(group.CardStatus);
            string priority = group.Priority == 0 ? "" : $" · {L("Priority")}: {L(group.Priority < 0 ? "Low" : "High")}";
            var body = new StackPanel { Spacing = 6, Children = { header, group.CardProgress,
                new TextBlock { Text = $"{Format.Amount(group.Selected.FileCount, "file")} · {Format.Size(bytes)}{priority}\n{target}", FontSize = 12, Opacity = .8, TextWrapping = TextWrapping.Wrap } } };
            if (state == JobState.Attention)
                body.Children.Add(new TextBlock { Text = string.Join("\n", group.Attention.Select(L)),
                    FontSize = 12, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(body, 1);
            card.Children.Add(body);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            void Add(string name, Func<Task> command, bool enabled = true, string? tip = null)
            {
                var button = ActionButton(name, command);
                button.IsEnabled = enabled;
                if (tip != null) { ToolTipService.SetToolTip(button, L(tip)); AutomationProperties.SetName(button, L(tip)); }
                actions.Children.Add(button);
            }
            bool idle = !locked.Contains(group);
            Add("Open", () => { OpenJob(group); return Task.CompletedTask; });
            if (state == JobState.Extracted && group.LastTarget is string output)
                Add("Open folder", async () => { if (!await Launcher.LaunchFolderPathAsync(output)) await Dialog("Folder unavailable", output); });
            else if (state == JobState.Saved) Add("Resume", () => { Sidebar.SelectedItem = SavedTab; return Task.CompletedTask; }, transfer == null);
            else Add(state == JobState.Failed ? "Retry" : "Extract", () => { OpenJob(group); Extract(this, new RoutedEventArgs()); return Task.CompletedTask; }, transfer == null && group.Pending);
            Add("Options", () => { OpenJob(group); JobOptions(this, new RoutedEventArgs()); return Task.CompletedTask; }, idle);
            Add("Rename", () => RenameJob(group));
            Add("Duplicate", () => { DuplicateJob(group); return Task.CompletedTask; });
            Add("Remove", () => RemoveJob(group), idle);
            Add("↑", () => { MoveJob(group, collections.IndexOf(group) - 1); return Task.CompletedTask; }, transfer == null && group != collections[0], "Move up");
            Add("↓", () => { MoveJob(group, collections.IndexOf(group) + 1); return Task.CompletedTask; }, transfer == null && group != collections[^1], "Move down");
            body.Children.Add(new ScrollViewer { Content = actions, HorizontalScrollMode = ScrollMode.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            ShowState(group);
            QueueList.Children.Add(card);
        }
        TranslatePage();
    }

    private async void ScheduleClicked(object sender, RoutedEventArgs e)
    {
        if (scheduled != null) { SetSchedule(null); DrawQueue(); return; }
        var when = DateTimeOffset.Now.AddMinutes(10);
        var date = new CalendarDatePicker { Date = when, MinDate = DateTimeOffset.Now.Date };
        var time = new TimePicker { Time = when.TimeOfDay };
        if (await Ask("Schedule pending jobs", new StackPanel { Spacing = 10, Children = { date, time,
            new TextBlock { Text = "The app must be running at the scheduled time or will start the queue when reopened. Only new-folder jobs can run unattended.", TextWrapping = TextWrapping.Wrap }
        }}, "Schedule") != ContentDialogResult.Primary) return;
        var start = (date.Date ?? when).Date + time.Time;
        if (start <= DateTime.Now || !collections.Any(c => c.Pending) || collections.Any(c => c.Pending && c.Policy != Conflict.NewFolder))
        {
            await Dialog("Check the queue", "Choose a future time and queue at least one job. All jobs must create new folders.");
            return;
        }
        SetSchedule(start);
        DrawQueue();
    }

    private async void Maintain()
    {
        CheckBattery();
        if (!Available || transfer != null) return;
        if (preferences.CleanupHours > 0)
        {
            foreach (var group in collections.Where(c => c.Extracted && c.FinishedAt < DateTime.Now.AddHours(-preferences.CleanupHours)).ToList())
            {
                if (current == group) Sidebar.SelectedItem = ExtractTab;
                collections.Remove(group);
                QueueTab.MenuItems.Remove(group.Tab);
                RefreshQueue();
            }
        }
        if (scheduled <= DateTime.Now)
        {
            var queue = collections.Where(g => g.Pending && scheduledIds.Contains(g.Id)).OrderByDescending(g => g.Priority).ToList();
            SetSchedule(null);
            if (queue.Any(g => g.Policy != Conflict.NewFolder || Core.Downloads.Warnings(g.Originals).Any()))
                await Dialog("Schedule stopped", "Review the queue for existing folders or archive safety warnings.");
            else if (queue.Count > 0) await ExtractGroups(queue, true);
            DrawQueue();
        }
    }

    private async Task ConfirmPowerAction()
    {
        int action = AfterQueue.SelectedIndex;
        AfterQueue.SelectedIndex = 0;
        if (action < 1 || closeOnCancel || Program.IsTest) return;
        var label = new[] { "", "Sleep", "Hibernate", "Shut down" }[action];
        desktop?.Restore();
        if (await Dialog($"{label} this PC?", "All queued jobs finished. Save work in other applications before proceeding.", label))
        {
            SaveWorkspace();
            DesktopIntegration.Power(action);
        }
    }

    private async Task Finished(List<History> results, int notStarted = 0)
    {
        if (closeOnCancel) return;
        lastResults = results;
        var title = failures.Count == 0 ? "Extraction complete" : "Queue finished with errors";
        string totals = $"{results.Count} completed · {failures.Count} failed · {notStarted} not started · {results.Sum(r => r.Rows.Count(x => x.Result is "Skipped" or "Excluded"))} files skipped";
        Notify(title, totals);
        CompletedHeading.Text = L(title);
        CompletionSummary.Text = string.Join("\n\n", (results.Count + failures.Count + notStarted > 1 ? new[] { L(totals) } : []).Concat(results.Select(r =>
            $"{L(r.Status)} · {L($"{r.Rows.Count(row => row.Result == "Renamed")} renamed")}\n{r.Target}")).Concat(failures));
        while ((active != null || DialogOpen) && !closeOnCancel) await Task.Delay(100);
        if (closeOnCancel) return;
        if (ReferenceEquals(origin, Sidebar.SelectedItem))
        {
            Workspace.Visibility = ActivityPage.Visibility = QueuePage.Visibility = Visibility.Collapsed;
            OpenSettingsPage(null);
            CompletionPage.Visibility = Visibility.Visible;
        }
        else
        {
            ResultNotice.Message = L(title);
            ResultNotice.IsOpen = true;
        }
        if (preferences.OpenWhenDone && results.Count > 0) await Launcher.LaunchFolderPathAsync(results[^1].Target);
    }

    private void ViewResults(object sender, RoutedEventArgs e)
    {
        ResultNotice.IsOpen = false;
        Workspace.Visibility = ActivityPage.Visibility = QueuePage.Visibility = Visibility.Collapsed;
        OpenSettingsPage(null);
        CompletionPage.Visibility = Visibility.Visible;
    }

    private void BackFromResult(object sender, RoutedEventArgs e) => Navigate();

    private async void OpenResult(object sender, RoutedEventArgs e)
    {
        try
        {
            if (lastResults.Count == 0 || !await Launcher.LaunchFolderPathAsync(lastResults[^1].Target))
                await Dialog("Folder unavailable", "Check the paths in History.");
        }
        catch (Exception ex) { await Dialog("Folder unavailable", ex.Message); }
    }

    private async void ReportClicked(object sender, RoutedEventArgs e)
    {
        var lines = lastResults.SelectMany(h => h.Rows.Select(r => $"{L(r.Result)} · {r.Original} → {r.Output}"));
        await Dialog("Extraction report", string.Join("\n", failures.Concat(lines).Take(1000)) + "\n\nExport the complete CSV from History.");
    }
}
