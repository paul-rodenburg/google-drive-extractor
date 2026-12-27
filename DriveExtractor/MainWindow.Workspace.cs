using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using System.IO.Compression;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private sealed record SavedPreview(Guid Id, Recipe Recipe, string[] Checks, string[] Folders,
        string? Name, string FolderName, string? Destination, Conflict Policy, bool Nested, bool ReadBack,
        DateTime? FinishedAt, Guid? SavedId, string[]? Expanded, string Search, int Source, long Min, long Max, int Sort, bool Reverse,
        bool Edited = true, int Priority = 0, bool PhotoDates = false);
    private sealed record Layout(int X, int Y, int Width, int Height, double Panel, double SidebarWidth);
    private static string Local(string name) => Path.Combine(Program.DataDirectory, name + ".json");
    private readonly DispatcherTimer maintenance = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer undoTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private (Collection Group, int Index)? removed;
    private Collection? dragging;
    private bool initialized;
    private readonly List<SavedPreview> unavailable = [];

    private void Navigate()
    {
        if (Sidebar.SelectedItem is not NavigationViewItem selected) return;
        if (selected == UpdateTab)
        {
            // Assistive technology can select this item instead of invoking it. It has no page of its own.
            DispatcherQueue.TryEnqueue(() => { OpenSettings(); UpdateClicked(); });
            return;
        }
        CompletionPage.Visibility = Visibility.Collapsed;
        bool saved = selected == SavedTab;
        bool history = selected == ActivityTab;
        ActivityPage.Visibility = saved || history ? Visibility.Visible : Visibility.Collapsed;
        if (saved || history)
        {
            ActivityHeading.Text = L(saved ? "Saved jobs" : "History");
            SavedHeading.Visibility = PendingList.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
            RecentHeading.Visibility = RecentList.Visibility = HistoryHeading.Visibility = HistoryList.Visibility =
                ClearHistoryButton.Visibility = history ? Visibility.Visible : Visibility.Collapsed;
            LoadActivity();
        }
        QueuePage.Visibility = selected == QueueTab ? Visibility.Visible : Visibility.Collapsed;
        if (selected == QueueTab)
        {
            DrawQueue();
            // Clicking the item also toggles its list of jobs. Keep that open when the page opens.
            DispatcherQueue.TryEnqueue(ExpandJobs);
        }
        OpenSettingsPage(selected == SettingsTab ? SettingsPage : null);
        Workspace.Visibility = selected == ExtractTab || selected.Tag is Collection ? Visibility.Visible : Visibility.Collapsed;
        if (selected.Tag is Collection group) SelectGroup(group);
        else if (selected == ExtractTab)
        {
            SelectGroup(null);
            DispatcherQueue.TryEnqueue(ExpandJobs);
            LoadHome();
        }
        TranslatePage();
        LayoutPreview();
    }

    private static Button ActionButton(string title, Func<Task> command)
    {
        var button = new Button { Content = L(title) };
        button.Click += async (_, _) => await command();
        return button;
    }

    private void LoadHome()
    {
        HomeRecent.Children.Clear();
        try
        {
            foreach (var file in Files("recent").Take(3))
            {
                var recent = Records.Read<Recent>(file);
                var button = ActionButton($"{L("Reopen")} · {Path.GetFileName(recent.Paths[0])} ({recent.Paths.Length})",
                    () => Import(recent.Paths, true));
                button.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
                HomeRecent.Children.Add(button);
            }
        }
        catch (Exception ex) { ShowPreferenceError(ex.Message); }
    }

    private async Task StartWorkspace()
    {
        InitializeExtraSettings();
        bool crashed = File.Exists(SessionFlag);
        try { Directory.CreateDirectory(Program.DataDirectory); File.WriteAllText(SessionFlag, ""); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
        Intro.IsOpen = !preferences.IntroSeen;
        try
        {
            if (File.Exists(Local("layout")))
            {
                var layout = Records.Read<Layout>(Local("layout"));
                var area = Microsoft.UI.Windowing.DisplayArea.GetFromPoint(new(layout.X + 80, layout.Y + 30),
                    Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
                int width = Math.Clamp(layout.Width, Math.Min(area.Width, 850), area.Width);
                int height = Math.Clamp(layout.Height, Math.Min(area.Height, 550), area.Height);
                AppWindow.MoveAndResize(new(Math.Clamp(layout.X, area.X, area.X + area.Width - width),
                    Math.Clamp(layout.Y, area.Y, area.Y + area.Height - height), width, height));
                if (layout.Panel >= 202) ZipWidth.Width = new GridLength(Math.Min(layout.Panel, width * .42));
                Sidebar.OpenPaneLength = Math.Clamp(layout.SidebarWidth, 220, 320);
            }
            if ((preferences.RestoreJobs || crashed) && File.Exists(Local("workspace")))
            {
                var records = Records.Read<SavedPreview[]>(Local("workspace"));
                await Run("Restoring jobs", true, async token =>
                {
                    foreach (var record in records)
                    {
                        try
                        {
                            var group = await Task.Run(() => Restore(record, token), token);
                            PutJob(null, group);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            unavailable.Add(record);
                            ShowPreferenceError("Could not restore a job. " + ex.Message);
                        }
                    }
                });
            }
        }
        catch (Exception ex) { ShowPreferenceError("Could not restore workspace. " + ex.Message); }
        initialized = true;
        if (crashed && collections.Count > 0)
        {
            RecoveryNotice.Message = L("The app closed unexpectedly. Your open jobs and preview edits were restored.");
            RecoveryNotice.IsOpen = true;
        }
        InitializeAutomation();
        undoTimer.Tick += (_, _) => { undoTimer.Stop(); UndoRemoval.IsOpen = false; removed = null; };
        maintenance.Tick += (_, _) => Maintain();
        maintenance.Start();
        Maintain();
        ExpandJobs();
        RefreshQueue();
        ShowGroup();
        Navigate();
        StartDesktop();
        Rollback.Healthy();
    }

    private static string SessionFlag => Path.Combine(Program.DataDirectory, "session.lock");

    // A leftover flag on the next start means the app did not close normally.
    private void EndSession()
    {
        Rollback.Healthy();
        try
        {
            if (!preferences.RestoreJobs) File.Delete(Local("workspace"));
            File.Delete(SessionFlag);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private SavedPreview Capture(Collection group)
    {
        bool displayed = current == group;
        return new(group.Id, Recipe.Capture(group.Plan), group.Checks.Select(n => n.RelativePath).ToArray(),
            group.ExplicitFolders.Select(n => n.RelativePath).ToArray(), group.CustomTitle, group.FolderName,
            group.OutputOverride, group.Policy, group.Nested, group.ReadBack, group.FinishedAt, group.CheckpointId ?? group.SavedId,
            (displayed ? expanded : group.Expanded)?.Select(n => n.RelativePath).ToArray(),
            displayed ? Search.Text : group.SearchText, displayed ? Sources.SelectedIndex : group.SourceIndex,
            displayed ? minimum : group.Minimum, displayed ? maximum : group.Maximum, group.Sort, group.Descending,
            group.RestoredEdits || group.Undo.Count != 0, group.Priority, group.PhotoDates);
    }

    private static Collection Restore(SavedPreview state, CancellationToken token)
    {
        var originals = state.Recipe.Reopen(token);
        var plan = state.Recipe.Build(originals);
        var group = new Collection(Preview.Download(originals[0].Name) ?? "Other ZIPs", originals, plan, false)
        {
            Id = state.Id, CustomTitle = state.Name, FolderName = state.FolderName, OutputOverride = state.Destination,
            Priority = state.Priority, PhotoDates = state.PhotoDates,
            Policy = state.Policy, ReadBack = state.ReadBack, Nested = state.Nested, FinishedAt = state.FinishedAt,
            Extracted = state.FinishedAt.HasValue, SavedId = state.SavedId is Guid id && File.Exists(RecordPath("pending", id)) ? id : null,
            SearchText = state.Search, SourceIndex = state.Source, Minimum = state.Min, Maximum = state.Max,
            Sort = state.Sort, Descending = state.Reverse, RestoredEdits = state.Edited
        };
        var checks = state.Checks.ToHashSet();
        var folders = state.Folders.ToHashSet();
        var expanded = state.Expanded?.ToHashSet();
        group.Checks.UnionWith(plan.Root.Leaves().Where(n => checks.Contains(n.RelativePath)));
        group.ExplicitFolders.UnionWith(plan.Folders.Where(n => folders.Contains(n.RelativePath)));
        if (expanded != null) group.Expanded = plan.Folders.Where(n => expanded.Contains(n.RelativePath)).ToHashSet();
        return group;
    }

    private void SaveWorkspace()
    {
        if (!initialized) return;
        try
        {
            var p = AppWindow.Position;
            var size = AppWindow.Size;
            if (p.X > -30000 && size.Width > 0)
                Records.Save(Local("layout"), new Layout(p.X, p.Y, size.Width, size.Height,
                    sourcesHidden ? oldWidth.Value : ZipWidth.Width.IsAbsolute ? ZipWidth.Width.Value : 0, Sidebar.OpenPaneLength));
            // Always keep a snapshot for crash recovery. EndSession removes it when restoring is off.
            Records.Save(Local("workspace"), collections.Select(Capture).Concat(unavailable).ToArray());
        }
        catch (Exception ex) { ShowPreferenceError("Could not save your jobs. " + ex.Message); }
    }

    private void ResizePanels(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        ZipWidth.Width = new GridLength(Math.Clamp(ZipWidth.ActualWidth + e.Delta.Translation.X, 202, Math.Max(202, Review.ActualWidth - 428)));
        e.Handled = true;
    }

    private void OfferUndo(Collection group)
    {
        removed = (group, collections.IndexOf(group));
        UndoRemoval.Message = L($"{group.DisplayTitle} removed. Files are unchanged.");
        UndoRemoval.IsOpen = true;
        undoTimer.Stop();
        undoTimer.Start();
    }

    private void UndoRemoved(object sender, RoutedEventArgs e)
    {
        if (removed is not { } entry || !Available) return;
        UndoRemoval.IsOpen = false;
        removed = null;
        int index = Math.Min(entry.Index, collections.Count);
        collections.Insert(index, entry.Group);
        QueueTab.MenuItems.Insert(index, entry.Group.Tab);
        OpenJob(entry.Group);
        RefreshQueue();
    }

    private void MoveJob(Collection group, int index)
    {
        if (transfer != null || !Available || index < 0 || index >= collections.Count || index == collections.IndexOf(group)) return;
        bool selected = ReferenceEquals(Sidebar.SelectedItem, group.Tab);
        collections.Remove(group);
        QueueTab.MenuItems.Remove(group.Tab);
        collections.Insert(index, group);
        QueueTab.MenuItems.Insert(index, group.Tab);
        if (selected) OpenJob(group);
        RefreshQueue();
    }

    private async Task RenameJob(Collection group)
    {
        var box = new TextBox { Header = "Job name", Text = group.DisplayTitle, MaxLength = 100 };
        if (await Ask("Rename job", box, "Rename") != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(box.Text)) return;
        group.CustomTitle = box.Text.Trim();
        if (group == current) Heading.Text = group.DisplayTitle;
        AutomationProperties.SetName(group.Tab, group.DisplayTitle);
        RefreshQueue();
    }

    private void DuplicateJob(Collection group)
    {
        var copy = new Collection(group.Name, group.Originals, group.Plan, false)
        {
            CustomTitle = L($"{group.DisplayTitle} (copy)"), FolderName = group.FolderName,
            RestoredEdits = group.RestoredEdits || group.Undo.Count != 0, Sort = group.Sort, Descending = group.Descending,
            Priority = group.Priority, PhotoDates = group.PhotoDates,
            OutputOverride = group.OutputOverride, Nested = group.Nested, ReadBack = group.ReadBack, Policy = group.Policy
        };
        copy.Checks.UnionWith(group.Checks);
        copy.ExplicitFolders.UnionWith(group.ExplicitFolders);
        PutJob(null, copy);
        OpenJob(copy);
    }

    private void Menu(MenuFlyout menu, string title, Action run)
    {
        var item = new MenuFlyoutItem { Text = L(title) };
        item.Click += (_, _) => run();
        menu.Items.Add(item);
    }

    private void AttachJobMenu(Collection group, StackPanel label)
    {
        var menu = new MenuFlyout();
        Menu(menu, "Rename job", async () => await RenameJob(group));
        Menu(menu, "Duplicate job", () => DuplicateJob(group));
        Menu(menu, "Move up", () => MoveJob(group, collections.IndexOf(group) - 1));
        Menu(menu, "Move down", () => MoveJob(group, collections.IndexOf(group) + 1));
        Menu(menu, "Remove job", async () => await RemoveJob(group));
        group.Tab.ContextFlyout = menu;
        label.CanDrag = true;
        group.Tab.AllowDrop = true;
        label.DragStarting += (_, e) =>
        {
            if (transfer != null || !Available) { e.Cancel = true; return; }
            dragging = group;
            e.AllowedOperations = DataPackageOperation.Move;
            e.Data.SetText(group.DisplayTitle);
        };
        group.Tab.DragOver += (_, e) =>
        {
            if (dragging == null) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            e.Handled = true;
        };
        group.Tab.Drop += (_, e) =>
        {
            if (dragging == null) return;
            e.Handled = true;
            MoveJob(dragging, collections.IndexOf(group));
            dragging = null;
        };
        label.DropCompleted += (_, _) => dragging = null;
    }

    private async void ExampleClicked(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(Program.DataDirectory, "Example")).FullName;
            for (int i = 1; i <= 2; i++)
            {
                string path = Path.Combine(folder, $"Travel-20260415T113000Z-00{i}.zip");
                if (File.Exists(path)) continue;
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                using var text = new StreamWriter(zip.CreateEntry($"Travel/Day {i}/Notes.txt").Open());
                text.WriteLine(i == 1 ? "Arrival and city walk" : "Museum visit");
            }
            await Import([folder], true);
        }
        catch (Exception ex) { await Dialog("Example unavailable", ex.Message); }
    }

    private void IntroClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (initialized) SavePreferences(preferences with { IntroSeen = true });
    }

    private async void Tour(object sender, RoutedEventArgs e)
    {
        Intro.IsOpen = false;
        if (!await Dialog("1 of 3 · Add ZIPs", "Drop all parts of one download together. Start another with New extraction. Your previous jobs stay in the queue.", "Next")) return;
        if (!await Dialog("2 of 3 · Review files", "Select a ZIP to trace its contents. Check items to extract a subset. Right-click a row to edit it or copy its path.", "Next")) return;
        if (await Dialog("3 of 3 · Extract", "Choose a destination or start the queue. Use Save for later to resume a transfer from Saved jobs.", "Try the example"))
            ExampleClicked(sender, e);
    }
}
