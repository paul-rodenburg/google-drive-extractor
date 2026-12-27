using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private bool focusMode, sourcesHidden;
    private GridLength oldWidth = new(30, GridUnitType.Star);

    private void WindowResized(object sender, SizeChangedEventArgs e) => LayoutPreview();

    private void LayoutPreview()
    {
        if (OutputGrid == null || Root.ActualWidth <= 0) return;
        var width = Root.ActualWidth - (Sidebar.IsPaneOpen && Sidebar.DisplayMode == NavigationViewDisplayMode.Expanded ? Sidebar.OpenPaneLength : 50);
        bool narrow = width < 870;
        bool hide = preferences.HideSources || preferences.Simple || focusMode || width < 730;
        if (hide != sourcesHidden)
        {
            if (hide) oldWidth = ZipWidth.Width;
            ZipWidth.MinWidth = hide ? 0 : 202;
            ZipWidth.Width = hide ? new(0) : oldWidth;
            SplitterWidth.Width = new(hide ? 0 : 8);
            SourcePane.Visibility = PanelGrip.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            sourcesHidden = hide;
        }
        Grid.SetRow(MergeChoice, narrow ? 1 : 0);
        Grid.SetColumn(MergeChoice, narrow ? 1 : 2);
        Grid.SetColumnSpan(FolderDrop, narrow ? 4 : 1);
        Grid.SetRow(OutputActions, narrow ? 1 : 0);
        Grid.SetRow(ExtractButton, narrow ? 1 : 0);
        JobHeader.Visibility = focusMode ? Visibility.Collapsed : Visibility.Visible;
        if (current != null) AddMore.Visibility = preferences.Simple || narrow ? Visibility.Collapsed : Visibility.Visible;
        SourcesButton.Visibility = preferences.Simple || focusMode || width < 730 ? Visibility.Collapsed : Visibility.Visible;
        AdvancedButton.IsChecked = !preferences.Simple;
        ToolsButton.Visibility = QueueTools.Visibility = preferences.Simple ? Visibility.Collapsed : Visibility.Visible;
        var rowStyle = (Style)Root.Resources[preferences.Compact ? "CompactRow" : "Row"];
        if (Tree.ItemContainerStyle != rowStyle) Tree.ItemContainerStyle = Sources.ItemContainerStyle = rowStyle;
        FilterButton.Visibility = preferences.Simple ? Visibility.Collapsed : Visibility.Visible;
        Workspace.Padding = preferences.Compact ? new Thickness(8) : new Thickness(22,16,22,16);
        Workspace.RowSpacing = preferences.Compact ? 5 : 12;
    }

    private void ToggleSources(object sender, RoutedEventArgs e)
    {
        SavePreferences(preferences with { HideSources = !preferences.HideSources });
        LayoutPreview();
    }

    private void AdvancedClicked(object sender, RoutedEventArgs e)
    {
        SavePreferences(preferences with { Simple = AdvancedButton.IsChecked != true });
        LayoutPreview();
    }

    private void FocusPreview(object sender, RoutedEventArgs e)
    {
        if (current == null && !focusMode) return;
        focusMode = !focusMode;
        AppWindow.SetPresenter(focusMode ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
        Sidebar.IsPaneVisible = !focusMode;
        TitleStrip.Visibility = focusMode ? Visibility.Collapsed : Visibility.Visible;
        LayoutPreview();
    }

    private void EmptyClicked(object sender, RoutedEventArgs e)
    {
        if (Filtering) ResetFilterClicked(sender, e);
        else RestoreItems(sender, e);
    }

    private void DestinationOver(object sender, DragEventArgs e)
    {
        if (!Available || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = L("Use as destination");
    }

    private async void DestinationDropped(object sender, DragEventArgs e)
    {
        e.Handled = true;
        DropHint.Visibility = Visibility.Collapsed;
        if (!Available || current is not { } group || locked.Contains(group)) return;
        try
        {
            if (await e.DataView.GetStorageItemsAsync() is not [StorageFolder folder] || !Directory.Exists(folder.Path))
            { await Dialog("Destination", "Drop one local or network folder here."); return; }
            group.OutputOverride = folder.Path;
            MarkPending(group);
            UpdateDestination();
        }
        catch (Exception ex) { await Dialog("Destination", ex.Message); }
    }

    private async void InlineRename(Node node)
    {
        if (Tree.SelectedItem is not TreeRow row || Tree.ContainerFromItem(row) is not ListViewItem container) return;
        var border = Elements(container).OfType<Border>().FirstOrDefault(b => b.Tag == row);
        if (border == null) { await EditNode(node); return; }
        var original = border.Child;
        var edit = new TextBox { Text = node.Name, MinWidth = 75, MaxLength = 255 };
        AutomationProperties.SetAutomationId(edit, "InlineName");
        border.Child = edit;
        edit.Focus(FocusState.Programmatic);
        edit.SelectAll();
        edit.LostFocus += (_, _) => { if (border.Child == edit) border.Child = original; };
        edit.KeyDown += async (_, e) =>
        {
            if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
            e.Handled = true;
            border.Child = original;
            if (e.Key == VirtualKey.Escape || edit.Text == node.Name) return;
            if (Archive.InvalidName(edit.Text)) { await Dialog("Rename", "Choose a valid Windows filename."); return; }
            await Change(() => plan.Edit(node, Path.Combine(Path.GetDirectoryName(node.RelativePath) ?? "", edit.Text)));
        };
    }

    private void GlobalKey(object sender, KeyRoutedEventArgs e)
    {
        if (!Available || e.Handled) return;
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.F11 || focusMode && e.Key == VirtualKey.Escape) FocusPreview(sender, e);
        else if (Down(VirtualKey.Control) && e.Key is (VirtualKey)191 or VirtualKey.Divide) ShortcutsClicked(sender, e);
        else if (Down(VirtualKey.Control) && e.Key == VirtualKey.P && Down(VirtualKey.Shift)) CommandsClicked(sender, e);
        else return;
        e.Handled = true;
    }

    private async void CommandsClicked(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        var commands = new Dictionary<string, Action>
        {
            ["New extraction"] = () => NewJob(sender,e), ["Google Drive…"] = () => CloudClicked(sender,e),
            ["Queue"] = () => Sidebar.SelectedItem = QueueTab, ["History"] = () => Sidebar.SelectedItem = ActivityTab,
            ["Saved jobs"] = () => Sidebar.SelectedItem = SavedTab, ["Settings"] = () => Sidebar.SelectedItem = SettingsTab,
            ["Profile and layout…"] = () => ProfileClicked(sender,e), ["Diagnostics and storage…"] = () => DiagnosticsClicked(sender,e),
            ["Watch folders…"] = () => WatchClicked(sender,e), ["Back up or restore…"] = () => BackupClicked(sender,e),
            ["Windows integration…"] = () => WindowsClicked(sender,e), ["Take a tour"] = () => Tour(sender,e),
            ["Keyboard shortcuts…"] = () => ShortcutsClicked(sender,e), ["Select ZIP files"] = () => ChooseZips(sender,e),
            ["App language"] = () => { Sidebar.SelectedItem = SettingsTab; InterfacePicker.StartBringIntoView(); InterfacePicker.Focus(FocusState.Keyboard); },
            ["Choose version…"] = () => { Sidebar.SelectedItem = SettingsTab; UpdatesCard.StartBringIntoView(); ChooseVersionClick(sender,e); },
            ["Release notes"] = () => ReleaseNotesClick(sender,e), ["Check for updates"] = () => { Sidebar.SelectedItem = SettingsTab; UpdatesCard.StartBringIntoView(); CheckUpdatesClick(sender,e); },
            ["Export jobs…"] = () => ExportJobs(sender,e), ["Import jobs…"] = () => ImportJobs(sender,e),
            ["Advanced tools"] = () => { AdvancedButton.IsChecked = preferences.Simple; AdvancedClicked(sender,e); }
        };
        if (transfer == null && collections.Any(c => c.Pending))
        {
            commands["Start queue"] = () => BatchClicked(sender,e);
            commands["Schedule…"] = () => ScheduleClicked(sender,e);
        }
        if (transfer != null)
        {
            commands["Pause / Resume"] = () => PauseClicked(sender,e);
            commands["Save for later"] = () => SuspendClicked(sender,e);
            commands["Cancel extraction"] = () => CancelTransfer(sender,e);
        }
        if (current is { } group && !locked.Contains(group) && Workspace.Visibility == Visibility.Visible)
        {
            commands["F11 · Full-screen preview"] = () => FocusPreview(sender,e);
            commands["Ctrl+F · Search"] = () => Search.Focus(FocusState.Keyboard);
            commands["Ctrl+A · Select matching items"] = () => SelectMatches(sender,e);
            commands["Ctrl+Z · Undo last edit"] = () => UndoClicked(sender,e);
            commands["Delete · Exclude checked items"] = () => ExcludeChecked(sender,e);
            commands["F2 · Rename focused item"] = () => { if (Tree.SelectedItem is TreeRow row) InlineRename(row.Item); };
            commands["Filter"] = () => FilterClicked(sender,e);
            commands["Add ZIPs"] = () => ChooseZips(sender,e);
            commands["Add folder"] = () => ChooseFolder(sender,e);
            commands["Extraction summary…"] = () => PreviewOutput(sender,e);
            commands["Job options"] = () => JobOptions(sender,e);
            commands["Check download set"] = () => PartsClicked(sender,e);
            commands["Thumbnails"] = () => Thumbnails(sender,e);
            commands["Compare copies…"] = () => CompareCopies(sender,e);
            commands["Duplicates"] = () => DuplicatesClicked(sender,e);
            commands["Use Takeout album titles"] = () => AlbumsClicked(sender,e);
            commands["Create a single ZIP…"] = () => ExportZip(sender,e);
            commands["Folder sizes"] = () => SizeChart(sender,e);
            commands["Extract"] = () => Extract(sender,e);
            commands["Show or hide the ZIP list"] = () => ToggleSources(sender,e);
            commands["Verify"] = () => VerifyClicked(sender,e);
            commands["Clear selection"] = () => ClearChecks(sender,e);
            commands["Restore excluded items"] = () => RestoreItems(sender,e);
            commands["Remove shared outer folders"] = () => StripClicked(sender,e);
            commands["Flatten folders"] = () => FlattenClicked(sender,e);
            commands["Expand all"] = () => ToggleAll(sender,e);
            commands["Sort and select by type…"] = () => SortTypes(sender,e);
            commands["Original and output paths"] = () => BeforeAfter(sender,e);
            commands["Compare with a folder…"] = () => CompareClicked(sender,e);
            commands["Check paths and disk space"] = () => CheckPaths(sender,e);
            commands["Find missing parts in Downloads"] = () => FindParts(sender,e);
            commands["Browse…"] = () => Browse(sender,e);
            commands["Remove job"] = () => RemoveCurrentJob(sender,e);
        }
        var search = new TextBox { PlaceholderText = "Search commands or shortcuts" };
        var list = new ListView { Height = 290 };
        void Filter()
        {
            list.ItemsSource = commands.Keys.Where(k => L(k).Contains(search.Text, StringComparison.OrdinalIgnoreCase)).Select(L).ToArray();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        search.TextChanged += (_,_) => Filter();
        Filter();
        var panel = new StackPanel { Spacing = 6, Children = { search, list,
            new TextBlock { Text = "Ctrl+Shift+P · Ctrl+/   |   Preview: Ctrl+F, Ctrl+A, Ctrl+Z, F2, Delete, F11", TextWrapping = TextWrapping.Wrap } } };
        if (await Ask("Commands", panel, "Run", enterRuns: true) == ContentDialogResult.Primary && list.SelectedItem is string choice)
            commands.First(pair => L(pair.Key) == choice).Value();
    }

    private static readonly (string Keys, string Action)[] shortcuts =
    [
        ("Ctrl+Shift+P", "Find and run a command"), ("Ctrl+/", "Show keyboard shortcuts"), ("F11", "Full-screen preview"), ("Esc", "Leave the full-screen preview"),
        ("Ctrl+F", "Search the preview"), ("Ctrl+A", "Select matching items"), ("Ctrl+Z", "Undo last edit"), ("F2", "Rename the focused item"),
        ("Delete", "Exclude the checked or focused items"), ("Enter", "Open a file or folder"), ("↑ ↓", "Move through files and jobs"), ("Tab", "Move to the next control")
    ];

    private async void ShortcutsClicked(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        var search = new TextBox { PlaceholderText = "Search keyboard shortcuts" };
        AutomationProperties.SetAutomationId(search, "ShortcutSearch");
        var list = new ListView { Height = 300, SelectionMode = ListViewSelectionMode.None };
        var none = new TextBlock { Text = L("No matching shortcuts."), Visibility = Visibility.Collapsed };
        void Filter()
        {
            var rows = shortcuts.Select(s => $"{s.Keys}   ·   {L(s.Action)}").Where(s => s.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            list.ItemsSource = rows;
            none.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        await Ask("Keyboard shortcuts", new StackPanel { Spacing = 6, MinWidth = 380, Children = { search, none, list } }, "");
    }

    private Grid ConflictSide(string heading, string name, long bytes, DateTime modified, bool newer, bool larger) => new()
    {
        Style = (Style)Root.Resources["Card"], Padding = new Thickness(10), Children = { new StackPanel { Spacing = 3, Children =
        {
            new TextBlock { Text = L(heading), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
            new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = Format.Size(bytes) + (larger ? " · " + L("Larger") : ""), FontSize = 12 },
            new TextBlock { Text = $"{modified:g}" + (newer ? " · " + L("Newer") : ""), FontSize = 12 }
        }}}
    };

    private async void PreviewOutput(object sender, RoutedEventArgs e)
    {
        if (!Available || current == null) return;
        try { await ReviewOutput(current, false); }
        catch (Exception ex) { await Dialog("Extraction summary", ex.Message); }
    }

    private async Task<bool> ReviewOutput(Collection group, bool proceed)
    {
        var work = group.Selected;
        var target = Target(group);
        var nodes = work.FilesBySource.SelectMany(l => l).ToList();
        var existing = group.Policy == Conflict.NewFolder ? [] :
            await Task.Run(() => nodes.Where(n => Path.Exists(Path.Combine(target,n.RelativePath))).ToHashSet());
        var decisions = group.Decisions;
        var rows = new ListView { Height = 195 };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var details = new Grid { ColumnSpacing = 8, MinHeight = 88 };
        details.ColumnDefinitions.Add(new ColumnDefinition());
        details.ColumnDefinitions.Add(new ColumnDefinition());
        var policy = new ComboBox { ItemsSource = MergeChoice.Items.Cast<ComboBoxItem>().Skip(1).Select(c => c.Content.ToString()).ToList() };
        var other = new Button { Content = L("Apply to all") };
        var panel = new StackPanel { Spacing = 6, Children = { summary, rows } };
        var ordered = nodes.OrderByDescending(existing.Contains).ToList();
        bool syncing = false;
        Conflict Rule(Node n) => decisions.GetValueOrDefault(n.RelativePath, group.Policy);
        void Draw(int selected)
        {
            syncing = true;
            var labels = ordered.Select(n => !existing.Contains(n) ? n.Renamed ? "Rename" : "Create" :
                Rule(n) switch { Conflict.Skip => "Skip", Conflict.KeepBoth => "Rename", Conflict.Replace => "Overwrite",
                    Conflict.Newer => File.GetLastWriteTimeUtc(Path.Combine(target,n.RelativePath)) < n.Entry!.Modified ? "Overwrite" : "Skip",
                    _ => new FileInfo(Path.Combine(target,n.RelativePath)) is { Exists: true } old && old.Length != n.Bytes ? "Overwrite" : "Compare content" }).ToList();
            summary.Text = $"{target}\n{Format.Size(work.Root.Bytes)} · {Format.Amount(work.Folders.Count, "folder")}\n" +
                string.Join("   ",labels.GroupBy(x => x).Select(g => $"{L(g.Key)} {g.Count()}"));
            rows.ItemsSource = ordered.Select((n,i) => $"{L(labels[i])}    {n.RelativePath}").ToList();
            rows.SelectedIndex = selected;
            syncing = false;
        }
        if (existing.Count > 0)
        {
            panel.Children.Add(details);
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { policy, other } });
            rows.SelectionChanged += (_,_) =>
            {
                if (rows.SelectedIndex < 0) return;
                details.Children.Clear();
                var n = ordered[rows.SelectedIndex];
                var file = new FileInfo(Path.Combine(target,n.RelativePath));
                policy.IsEnabled = other.IsEnabled = existing.Contains(n);
                var incoming = n.Entry!.Modified.ToLocalTime();
                details.Children.Add(ConflictSide("From the ZIP", n.Name, n.Bytes, incoming,
                    file.Exists && incoming > file.LastWriteTime, file.Exists && n.Bytes > file.Length));
                if (file.Exists)
                {
                    var side = ConflictSide("In the destination", file.Name, file.Length, file.LastWriteTime, file.LastWriteTime > incoming, file.Length > n.Bytes);
                    Grid.SetColumn(side, 1);
                    details.Children.Add(side);
                }
                bool drawing = syncing;
                syncing = true;
                policy.SelectedIndex = (int)Rule(n)-1;
                syncing = drawing;
            };
            policy.SelectionChanged += (_,_) =>
            {
                if (syncing || rows.SelectedIndex < 0 || policy.SelectedIndex < 0) return;
                decisions[ordered[rows.SelectedIndex].RelativePath] = (Conflict)(policy.SelectedIndex + 1);
                Draw(rows.SelectedIndex);
            };
            other.Click += (_,_) =>
            {
                foreach (var n in existing) decisions[n.RelativePath] = (Conflict)(policy.SelectedIndex + 1);
                Draw(rows.SelectedIndex);
            };
        }
        var previous = new Dictionary<string,Conflict>(decisions);
        Draw(nodes.Count == 0 ? -1 : 0);
        var ok = await Ask("Extraction summary", panel, proceed ? "Extract" : "Apply") == ContentDialogResult.Primary;
        if (!ok) { decisions.Clear(); foreach (var item in previous) decisions.Add(item.Key,item.Value); }
        return ok;
    }
}
