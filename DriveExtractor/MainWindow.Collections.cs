using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private sealed class Collection(string name, Archive[] originals, MergePlan preview, bool allowCleanup)
    {
        public string Name { get; } = name;
        public Guid Id { get; set; } = Guid.NewGuid();
        public string? CustomTitle { get; set; }
        public string DisplayTitle => CustomTitle ?? ShortTitle;
        public string FolderName { get; set; } = Archive.Repair(Preview.JobTitle(originals[0].Name));
        public DateTime? FinishedAt { get; set; }
        public bool Nested { get; set; }
        public bool ReadBack { get; set; }
        public int Priority { get; set; }
        public bool PhotoDates { get; set; }
        public bool Running { get; set; }
        public bool Failed { get; set; }
        public double Fraction { get; set; }
        public Dictionary<string, Conflict> Decisions { get; } = new();
        public bool RestoredEdits { get; set; }
        public int Sort { get; set; }
        public bool Descending { get; set; }
        public string Title { get; } = Preview.Download(originals[0].Name) ?? Path.GetFileNameWithoutExtension(originals[0].Name);
        public string ShortTitle { get; } = Preview.JobTitle(originals[0].Name);
        public NavigationViewItem Tab { get; set; } = null!;
        public TextBlock JobLabel { get; set; } = null!;
        public TextBlock StatusLabel { get; set; } = null!;
        public FontIcon StatusIcon { get; set; } = null!;
        public ProgressBar SidebarProgress { get; set; } = null!;
        public ProgressBar? CardProgress { get; set; }
        public TextBlock? CardStatus { get; set; }
        public string? LastTarget { get; set; }
        public string[] Alerts { get; } = Core.Downloads.Warnings(originals).ToArray();
        public IEnumerable<string> Attention => Plan.GapWarning is string gap ? Alerts.Append(gap) : Alerts;
        public bool NeedsAttention => Attention.Any();
        public bool Extracted { get; set; }
        public Guid? SavedId { get; set; }
        public Guid? CheckpointId { get; set; }
        public bool Pending => !Extracted && SavedId == null && Plan.Root.Children.Count != 0;
        public string? OutputOverride { get; set; }
        public Conflict Policy { get; set; }
        public string SearchText { get; set; } = "";
        public long Minimum { get; set; }
        public long Maximum { get; set; } = long.MaxValue;
        public int SourceIndex { get; set; } = -1;
        public HashSet<Node>? Expanded { get; set; }
        public Archive[] Originals { get; } = originals;
        public MergePlan Plan { get; set; } = preview;
        public HashSet<Node> Checks { get; } = [];
        public HashSet<Node> ExplicitFolders { get; } = [];
        public Stack<MergePlan> Undo { get; } = [];
        public int Repairs { get; } = originals.SelectMany(a => a.Members)
            .Count(m => m.Original.Replace('/', '\\').TrimEnd('\\') != string.Join('\\', m.Parts));
        public bool Complete => allowCleanup && Checks.Count == 0 && Undo.Count == 0 && Plan.GapWarning == null &&
            Plan.FileCount == Originals.Sum(a => a.FileCount);
        public MergePlan Selected => Checks.Count == 0 ? Plan : Plan.SelectItems(Checks, false);
    }

    private readonly List<Collection> collections = [];
    private Collection? current;
    private bool switching;
    private long minimum, maximum = long.MaxValue;

    private async Task Import(string[] paths, bool newJob = false, bool discover = true)
    {
        if (!Available) return;
        var activeJob = newJob ? null : current;
        await Run("Building preview", true, async token =>
        {
            var progress = new Progress<string>(text => Status.Text = L(text));
            paths = [.. paths];
            if (discover)
            {
                for (int i = 0; i < paths.Length; ++i)
                {
                    var input = paths[i];
                    if (Core.Downloads.Partial(input) && Path.GetFileNameWithoutExtension(input).EndsWith(".zip",StringComparison.OrdinalIgnoreCase))
                        paths[i] = Path.ChangeExtension(input,null)!;
                    string item = paths[i];
                    if (!item.EndsWith(".zip",StringComparison.OrdinalIgnoreCase) && !Directory.Exists(item)) continue;
                    while (await Task.Run(() => input != item && !File.Exists(item) ? item : Core.Downloads.Waiting(item, preferences.IncludeSubfolders)) is string waiting)
                    {
                        Status.Text = L($"Waiting for browser download · {Path.GetFileName(waiting)}");
                        await Task.Delay(1500, token);
                    }
                }
            }
            var result = await Task.Run(() => Importer.Scan(paths, [], progress, token, preferences.IncludeSubfolders, true));
            if (discover && !paths.Any(Directory.Exists) && result.Archives.Any(a => Preview.Download(a.Name) != null))
            {
                var related = await Task.Run(() => Neighbors(result.Archives.ToArray()), token);
                var candidates = related.Except(collections.SelectMany(g => g.Originals).Select(a => a.Path), StringComparer.OrdinalIgnoreCase).ToArray();
                if (candidates.Length != 0 && await Dialog("Matching parts nearby",
                    string.Join("\n", candidates.Select(Path.GetFileName)), "Include parts"))
                    result = await Task.Run(() => Importer.Scan(candidates, result.Archives, progress, token, false, true));
            }
            var owners = collections.SelectMany(job => job.Originals.Select(a => (a.Path, job)))
                .GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().job, StringComparer.OrdinalIgnoreCase);
            var added = result.Archives.Where(a => !owners.ContainsKey(a.Path));
            var changes = new List<(Collection? Previous, Collection Next)>();
            foreach (var group in Preview.Groups(added, preferences.GroupDownloads))
            {
                // A numbered part belongs with its download. Ordinary ZIPs only join
                // the preview the user explicitly chose to add to.
                var previous = !preferences.GroupDownloads ? activeJob :
                    Preview.Download(group.First().Name) != null
                        ? collections.FirstOrDefault(c => c.Name.Equals(group.Key, StringComparison.OrdinalIgnoreCase))
                        : activeJob?.Name == group.Key ? activeJob : null;
                if (previous != null && locked.Contains(previous)) previous = null;
                if (previous != null && !await ConfirmRebuild(previous)) return;
                var all = (previous?.Originals ?? []).Concat(group)
                    .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var next = await BuildCollection(group.Key, all, result.Errors.Count == 0, token);
                next.ReadBack = preferences.VerifyOutput;
                next.PhotoDates = preferences.PhotoDates;
                changes.Add((previous, next));
            }

            token.ThrowIfCancellationRequested();
            foreach (var (previous, next) in changes) PutJob(previous, next);
            var selected = changes.Count > 0 ? changes[0].Next :
                result.Archives.Count > 0 ? owners[result.Archives[0].Path] : null;
            if (selected != null)
            {
                OpenJob(selected);
                if (changes.Count > 0)
                    Remember(changes.SelectMany(c => c.Next.Originals).Select(a => a.Path).ToArray());
            }
            if (changes.Count > 0) { PublishJumpList(); SaveWorkspace(); }
            if (result.Errors.Count > 0)
                await Dialog("Some items could not be added", string.Join("\n\n", result.Errors));
        });
    }

    private Task<Collection> BuildCollection(string name, Archive[] all, bool clean, CancellationToken token) =>
        Task.Run(() => new Collection(name, all, MergePlan.Create(all, token).Exclude(preferences.Exclusions),
            clean && string.IsNullOrWhiteSpace(preferences.Exclusions)), token);

    private async Task<bool> ConfirmRebuild(Collection group) =>
        (!group.RestoredEdits && group.Undo.Count == 0 && group.Checks.Count == 0) ||
        await Dialog("Rebuild this job?", $"Changing ZIPs resets the edits and selection in {group.Title}. Other jobs stay unchanged.", "Continue");

    private void PutJob(Collection? previous, Collection group)
    {
        group.JobLabel = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        group.StatusLabel = new TextBlock { FontSize = 11, Opacity = .72, MaxWidth = 98, TextTrimming = TextTrimming.CharacterEllipsis };
        group.StatusIcon = new FontIcon { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        group.SidebarProgress = new ProgressBar { Maximum = 1, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(group.SidebarProgress, group.Title);
        var label = new StackPanel { Width = 116, VerticalAlignment = VerticalAlignment.Center, Children = { group.JobLabel,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { group.StatusIcon, group.StatusLabel } }, group.SidebarProgress } };
        ToolTipService.SetToolTip(label, $"{group.Title}\n{group.Originals[0].Path}");
        var remove = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = new FontIcon { Glyph = "\uE711", FontSize = 11 },
            Width = 28, Height = 28, Padding = new Thickness(0)
        };
        string key = group.Originals[0].Name;
        if (collections.Any(c => c != previous && c.Originals[0].Name == key)) key += group.Id.ToString("N");
        AutomationProperties.SetAutomationId(remove, "RemoveJob:" + key);
        AutomationProperties.SetName(remove, L($"Remove {group.Title} from queue"));
        ToolTipService.SetToolTip(remove, L("Remove job"));
        remove.Click += async (_, _) => await RemoveJob(group);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, remove } };
        var tab = new NavigationViewItem { Tag = group, Content = content, MinHeight = 48 };
        AutomationProperties.SetAutomationId(tab, "Job:" + key);
        AutomationProperties.SetName(tab, group.Title);
        group.Tab = tab;
        AttachJobMenu(group, label);
        if (previous == null)
        {
            collections.Add(group);
            QueueTab.MenuItems.Add(tab);
        }
        else
        {
            group.CustomTitle = previous.CustomTitle;
            group.Id = previous.Id;
            group.Nested = previous.Nested;
            group.Priority = previous.Priority;
            group.PhotoDates = previous.PhotoDates;
            group.ReadBack = previous.ReadBack;
            group.FolderName = previous.FolderName;
            group.OutputOverride = previous.OutputOverride;
            group.Policy = previous.Policy;
            int index = collections.IndexOf(previous);
            collections[index] = group;
            QueueTab.MenuItems[index] = tab;
        }
    }

    private void RefreshQueue()
    {
        dirty = true;
        int count = collections.Count(c => c.Pending);
        BatchButton.Visibility = count > 0 && (current == null || collections.Count > 1)
            ? Visibility.Visible : Visibility.Collapsed;
        QueueCount.Value = count;
        QueueCount.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BatchButton.IsEnabled = transfer == null;
        ApplyLock();
        BatchButton.Content = $"{L("Extract queue")} ({count})";
        for (int i = 0; i < collections.Count; i++)
        {
            var group = collections[i];
            group.JobLabel.Text = $"{i + 1}. {group.DisplayTitle}";
            group.JobLabel.FontWeight = current == group ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
            ShowState(group);
        }
        if (current != null) UpdateExtractLabel(current);
        if (ReferenceEquals(Sidebar.SelectedItem, QueueTab)) DrawQueue();
    }

    private enum JobState { Queued, Extracting, Paused, Waiting, Saved, Extracted, Failed, Attention, Empty }
    private JobState StateOf(Collection g) =>
        g.Running ? pauseGate?.IsSet == false ? JobState.Paused : JobState.Extracting :
        locked.Contains(g) ? JobState.Waiting : g.SavedId != null ? JobState.Saved : g.Extracted ? JobState.Extracted :
        g.Failed ? JobState.Failed : !g.Pending ? JobState.Empty : g.NeedsAttention ? JobState.Attention : JobState.Queued;

    // The same symbol, wording and color in the sidebar and the queue.
    private static (string Glyph, string Label, uint Color) Look(JobState state) => state switch
    {
        JobState.Extracting => ("\uE768", "Extracting", 0x2B88D8), JobState.Paused => ("\uE769", "Paused", 0xC27C0E),
        JobState.Waiting => ("\uE916", "Waiting", 0x2B88D8), JobState.Saved => ("\uE74E", "Saved", 0x7A7FD1),
        JobState.Extracted => ("\uE73E", "Completed", 0x3A9B52), JobState.Failed => ("\uE783", "Failed", 0xD9483B),
        JobState.Attention => ("\uE7BA", "Needs attention", 0xC27C0E), JobState.Empty => ("\uE738", "Empty", 0x8A8A8A),
        _ => ("\uE823", "Queued", 0x8A8A8A)
    };

    private static void Paint(FontIcon icon, JobState state)
    {
        var (glyph, _, c) = Look(state);
        icon.Glyph = glyph;
        icon.Foreground = SourceRow.Contrast(System.Drawing.SystemColors.WindowText,
            Microsoft.UI.ColorHelper.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c));
    }

    private void ShowState(Collection group)
    {
        var state = StateOf(group);
        string label = L(Look(state).Label);
        bool busy = group.Running;
        Paint(group.StatusIcon, state);
        group.StatusLabel.Text = busy ? $"{group.Fraction:P0} · {label}" : $"{label} · {Format.Amount(group.Originals.Length, "ZIP")}";
        AutomationProperties.SetItemStatus(group.Tab, label);
        ToolTipService.SetToolTip(group.StatusLabel, state == JobState.Attention
            ? string.Join("\n", group.Attention.Select(L)) : label);
        if (group.CardStatus != null) group.CardStatus.Text = busy ? $"{label} · {group.Fraction:P0}" : label;
        foreach (var bar in new[] { group.SidebarProgress, group.CardProgress })
            if (bar != null)
            {
                bar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
                bar.Value = group.Fraction;
                bar.ShowPaused = state == JobState.Paused;
            }
    }

    private void UpdateExtractLabel(Collection group)
    {
        ExtractLabel.Text = L(group.SavedId != null ? "View saved job" :
            group.Checks.Count == 0 ? "Extract all" : "Extract selected");
    }

    private void MarkPending(Collection group)
    {
        group.FinishedAt = null;
        group.Extracted = false;
        group.Failed = false;
        group.SavedId = null;
        RefreshQueue();
    }

    private void ExpandJobs()
    {
        if (Sidebar.IsPaneOpen && collections.Count > 0) QueueTab.IsExpanded = true;
    }

    private void OpenJob(Collection group)
    {
        ExpandJobs();
        Sidebar.SelectedItem = group.Tab;
        DispatcherQueue.TryEnqueue(ExpandJobs);
    }

    private void NewJob(object sender, RoutedEventArgs e)
    {
        if (Available) { Sidebar.SelectedItem = ExtractTab; Navigate(); }
    }

    private void RememberView()
    {
        if (current == null) return;
        current.SearchText = Search.Text;
        current.Minimum = minimum;
        current.Maximum = maximum;
        current.SourceIndex = Sources.SelectedIndex;
        current.Expanded = [.. expanded];
    }

    private void SelectGroup(Collection? group)
    {
        if (current != group)
        {
            RememberView();
            current = group;
            ShowGroup();
        }
        RefreshQueue();
    }

    private void ShowGroup()
    {
        switching = true;
        try { Display(current); }
        finally { switching = false; }
    }

    private async void RemoveCurrentJob(object sender, RoutedEventArgs e)
    {
        if (current != null) await RemoveJob(current);
    }

    private async Task RemoveJob(Collection group)
    {
        if (!Available || locked.Contains(group) || !collections.Contains(group)) return;
        if (!await Dialog("Remove job?", $"Remove {group.DisplayTitle} and its preview edits from the queue? Original ZIPs and extracted files will stay on disk.", "Remove")) return;
        OfferUndo(group);
        if (current == group && ReferenceEquals(Sidebar.SelectedItem, group.Tab)) Sidebar.SelectedItem = ExtractTab;
        else if (current == group) SelectGroup(null);
        collections.Remove(group);
        QueueTab.MenuItems.Remove(group.Tab);
        if (current == null) ShowGroup();
        RefreshQueue();
    }

    private async void RemoveSource(object sender, RoutedEventArgs e)
    {
        if (!Available || current is not { } group || sender is not Button { Tag: string path }) return;
        var remaining = group.Originals.Where(a => a.Path != path).ToArray();
        if (remaining.Length == 0) { await RemoveJob(group); return; }
        if (!await ConfirmRebuild(group)) return;
        await Run("Updating preview", true, async token =>
        {
            var next = await BuildCollection(group.Name, remaining, true, token);
            token.ThrowIfCancellationRequested();
            PutJob(group, next);
            OpenJob(next);
            Remember(remaining.Select(a => a.Path).ToArray());
        });
    }

    private void MergeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (switching || current == null || MergeChoice.SelectedIndex < 0) return;
        current.Policy = (Conflict)MergeChoice.SelectedIndex;
        current.Decisions.Clear();
        MarkPending(current);
        UpdateDestination();
    }

    private string Target(Collection group)
    {
        var parent = preferences.DestinationParent(group.Originals[0].Path, group.OutputOverride);
        return group.Policy == Conflict.NewFolder ? Extractor.NextDestination(parent, group.FolderName) : parent;
    }

    private void UpdateDestination()
    {
        if (current == null) return;
        try
        {
            Destination.Text = Target(current);
            ToolTipService.SetToolTip(Destination, Destination.Text);
            long required = current.Checks.Count > 0 ? current.Checks.Sum(n => n.Bytes) : plan.Root.Bytes;
            long? free = Extractor.AvailableBytes(Destination.Text);
            SpaceLabel.Text = $"{Format.Size(required)} {L("required")}" + (free is long available ? $" · {Format.Size(available)} {L("free")}" : "");
            if (free < required) SpaceLabel.Text = L("Insufficient space") + " · " + SpaceLabel.Text;
            if (plan.Folders.Concat(plan.FilesBySource.SelectMany(l => l))
                .Any(n => n.RelativePath.Length + Destination.Text.Length + 1 >= 260))
                SpaceLabel.Text = L("Long paths") + " · " + SpaceLabel.Text;
            ToolTipService.SetToolTip(SpaceLabel, SpaceLabel.Text);
            ExtractButton.IsEnabled = plan.Root.Children.Count != 0 && !(free < required);
        }
        catch (Exception ex) { SpaceLabel.Text = L(ex.Message); ExtractButton.IsEnabled = false; }
    }

    private async void CheckPaths(object sender, RoutedEventArgs e)
    {
        if (current == null || !Available) return;
        try
        {
            UpdateDestination();
            var lines = current.Originals.SelectMany(a => a.Members)
                .Where(m => m.Original.Replace('/', '\\').TrimEnd('\\') != string.Join('\\', m.Parts))
                .Select(m => $"{m.Original} → {string.Join('\\', m.Parts)}").ToList();
            var paths = current.Selected.FilesBySource.SelectMany(l => l).Concat(plan.Folders)
                .Select(n => Path.Combine(Destination.Text, n.RelativePath)).Where(p => p.Length >= 260).ToList();
            long? temp = Extractor.AvailableBytes(Path.GetTempPath());
            await Dialog("Paths and storage", $"{SpaceLabel.Text}\n{Destination.Text}\n\n" +
                $"Extraction stages files on the destination drive. Dragging uses the temporary drive ({(temp.HasValue ? Format.Size(temp.Value) : "unknown space")} free).\n\n" +
                $"{lines.Count} Windows name corrections\n{string.Join("\n", lines.Take(100))}\n\n" +
                $"{paths.Count} long paths. If other apps have trouble opening them, choose a shorter destination, edit a path or flatten folders.\n" +
                string.Join("\n", paths.Take(100)));
        }
        catch (Exception ex) { await Dialog("Storage unavailable", ex.Message); }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => RefreshFilter();
    private void SourceChanged(object sender, SelectionChangedEventArgs e) => RefreshFilter();
    private void RefreshFilter()
    {
        if (!switching && current != null) RenderTree();
    }

    private Func<Node, bool> CurrentFilter()
    {
        int source = Sources.SelectedIndex;
        string query = Search.Text.Trim();
        return node => (source < 0 || node.Sources.Contains(source)) &&
            node.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) &&
            node.Bytes >= minimum && node.Bytes <= maximum;
    }

    private bool Filtering => minimum > 0 || maximum < long.MaxValue || Sources.SelectedIndex >= 0 ||
        !string.IsNullOrWhiteSpace(Search.Text);

    private void RenderTree()
    {
        dirty = true;
        if (current == null) return;
        bool filter = minimum > 0 || maximum < long.MaxValue || Sources.SelectedIndex >= 0;
        FilterButton.Content = L("Filter") + (filter ? " •" : "");
        bool searching = Filtering;
        var matches = CurrentFilter();
        var rows = new List<TreeRow>();
        var checks = current.Checks;
        bool Visit(Node node, int depth)
        {
            bool open = searching || expanded.Contains(node);
            int index = rows.Count;
            rows.Add(null!);
            bool match = !searching || node.Children.Count == 0 && matches(node);
            if (open)
                foreach (var child in Sorted(node.Children)) match |= Visit(child, depth + 1);
            if (!match)
            {
                rows.RemoveAt(index);
                return false;
            }
            bool? check = false;
            if (checks.Count > 0)
            {
                var visible = node.Leaves().Where(matches);
                check = visible.All(checks.Contains) ? true : visible.Any(checks.Contains) ? null : false;
            }
            rows[index] = new(node, depth, open, plan.Archives, check, preferences.Compact);
            return true;
        }
        foreach (var child in Sorted(plan.Root.Children)) Visit(child, 0);
        Tree.ItemsSource = rows;
        UpdateCommands();
        EmptyPreview.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyPreview.Content = L(Filtering ? "No matches · Reset filters" : "No files · Restore excluded items");
        ExpandButton.Text = plan.Folders.All(f => f.Children.Count == 0 || expanded.Contains(f))
            ? L("Collapse all") : L("Expand all");
        ExpandButton.IsEnabled = !searching && plan.Folders.Any(f => f.Children.Count > 0);
        UndoButton.IsEnabled = current.Undo.Count != 0;
        UpdateExtractLabel(current);
        PreviewSummary(rows.Count);
    }

    private void SelectionUpdated(Node? anchor = null)
    {
        if (current != null) MarkPending(current);
        RenderTree();
        UpdateDestination();
        if (anchor != null && ((List<TreeRow>)Tree.ItemsSource).FirstOrDefault(r => r.Item == anchor) is TreeRow row)
            Tree.ScrollIntoView(row);
    }

    private void CheckItem(object sender, RoutedEventArgs e)
    {
        if (current == null || sender is not CheckBox { Tag: Node item } box) return;
        var visible = item.Leaves().Where(CurrentFilter());
        if (box.IsChecked == true)
        {
            current.Checks.UnionWith(visible);
            if (item.IsFolder && !Filtering) current.ExplicitFolders.Add(item);
        }
        else
        {
            current.Checks.ExceptWith(visible);
            current.ExplicitFolders.RemoveWhere(n => n.Contains(item) || item.Contains(n));
        }
        SelectionUpdated(item);
    }

    private void SelectMatches(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        current.Checks.UnionWith(plan.Root.Leaves().Where(n => n != plan.Root).Where(CurrentFilter()));
        SelectionUpdated();
    }

    private void ClearChecks(object sender, RoutedEventArgs e)
    {
        current?.Checks.Clear();
        current?.ExplicitFolders.Clear();
        SelectionUpdated();
    }

    private async Task<ContentDialogResult> Ask(string title, FrameworkElement content, string primary, string secondary = "", bool enterRuns = false)
    {
        DialogOpen = true;
        LocalizeTree(content);
        var scroll = new ScrollViewer { MaxHeight = 420, Content = content };
        try
        {
            return await new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, FlowDirection = Direction, Title = L(title),
                Content = scroll,
                PrimaryButtonText = L(primary), SecondaryButtonText = L(secondary), CloseButtonText = L("Close"),
                DefaultButton = enterRuns ? ContentDialogButton.Primary : ContentDialogButton.None
            }.ShowAsync();
        }
        finally { scroll.Content = null; DialogOpen = false; }
    }

    private async void FilterClicked(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        var min = new NumberBox { Header = "Minimum size (bytes)", Minimum = 0, Value = minimum };
        var max = new NumberBox { Header = "Maximum size (bytes)", Minimum = 0, Value = maximum == long.MaxValue ? double.NaN : maximum };
        var source = new ComboBox { Header = "Source", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "All ZIPs" }.Concat(plan.Archives.Select(a => a.Name)).ToList(),
            SelectedIndex = Sources.SelectedIndex + 1 };
        var answer = await Ask("Filter preview", new StackPanel { Spacing = 10, Children = { source, min, max } }, "Apply", "Reset all");
        if (answer == ContentDialogResult.None) return;
        bool reset = answer == ContentDialogResult.Secondary;
        minimum = reset || double.IsNaN(min.Value) ? 0 : (long)min.Value;
        maximum = reset || double.IsNaN(max.Value) ? long.MaxValue : (long)max.Value;
        Sources.SelectedIndex = reset ? -1 : source.SelectedIndex - 1;
        if (reset) Search.Text = "";
        RenderTree();
    }

    private async Task Change(Func<MergePlan> transform, bool undo = false)
    {
        if (current == null) return;
        try
        {
            var next = transform();
            if (!undo) current.Undo.Push(plan);
            current.Decisions.Clear();
            current.Plan = next;
            current.Checks.Clear();
            current.ExplicitFolders.Clear();
            current.Expanded = null;
            current.SearchText = "";
            current.Minimum = 0;
            current.Maximum = long.MaxValue;
            current.SourceIndex = -1;
            MarkPending(current);
            ShowGroup();
        }
        catch (Exception ex) { await Dialog("Could not change preview", ex.Message); }
    }

    private async void EditClicked(object sender, RoutedEventArgs e)
    {
        if (!Available || sender is not Button { Tag: Node node }) return;
        await EditNode(node);
    }

    private async Task EditNode(Node node)
    {
        var path = new TextBox { Header = "Relative path, including the new name", Text = node.RelativePath };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(path, "EditPath");
        var answer = await Ask("Rename or move", path, "Apply", "Exclude");
        if (answer != ContentDialogResult.None)
            await Change(() => plan.Edit(node, answer == ContentDialogResult.Primary ? path.Text : null));
    }

    private async void UndoClicked(object sender, RoutedEventArgs e)
    {
        if (current?.Undo.Count > 0) await Change(current.Undo.Pop, true);
    }

    private async void ExcludeChecked(object sender, RoutedEventArgs e)
    {
        if (current?.Checks.Count > 0) await Change(() => plan.Map(n => current.Checks.Contains(n) ? null : n.RelativePath));
    }

    private async void FlattenClicked(object sender, RoutedEventArgs e)
    {
        if (await Dialog("Flatten folders?", "Put all files in one folder and omit empty directories. Name conflicts get a number.", "Flatten"))
            await Change(plan.Flatten);
    }

    private async void VerifyClicked(object sender, RoutedEventArgs e)
    {
        if (!Available || current == null) return;
        await Run("Verifying ZIPs", true, async token =>
        {
            var status = new Progress<string>(s => Status.Text = L(s));
            await Task.Run(() => Extractor.Verify(current.Originals, token, status));
            await Dialog("Verification complete", "All file sizes and checksums match the imported ZIPs.");
        });
    }

    private async void DuplicatesClicked(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        await Run("Comparing content", true, async token =>
        {
            var matches = await Task.Run(() => Extractor.Duplicates(plan, token));
            if (matches.Count == 0) { await Dialog("Duplicate files", "No identical files found."); return; }
            var panel = new StackPanel { Spacing = 10 };
            foreach (var group in matches)
                panel.Children.Add(new ComboBox
                {
                    Header = $"{group.Length} identical files · {Format.Size(group[0].Bytes)}",
                    ItemsSource = new[] { "Keep all copies" }.Concat(group.Select(n => $"Keep ZIP {n.Sources.Single() + 1} · {n.RelativePath}")).ToList(),
                    SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
                });
            var answer = await Ask("Choose copies to keep", panel, "Apply choices", "Keep first of each");
            if (answer == ContentDialogResult.None) return;
            var skip = new HashSet<Node>();
            for (int i = 0; i < matches.Count; i++)
            {
                int keep = answer == ContentDialogResult.Secondary ? 0 : ((ComboBox)panel.Children[i]).SelectedIndex - 1;
                if (keep >= 0) skip.UnionWith(matches[i].Where((_, j) => j != keep));
            }
            if (skip.Count != 0) await Change(() => plan.Map(n => skip.Contains(n) ? null : n.RelativePath));
        });
    }
}
