using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private static readonly string[] types = ["All files", "Images", "Videos", "Audio", "Documents", "ZIPs", "Other"];
    private void RowEntered(object sender, PointerRoutedEventArgs args) => ((Grid)sender).Children.Last().Opacity = 1;
    private void RowExited(object sender, PointerRoutedEventArgs args) => ((Grid)sender).Children.Last().Opacity = .7;
    private static int FileType(Node n) => Path.GetExtension(n.Name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".bmp" or ".png" or ".gif" or ".webp" or ".heic" or ".tiff" => 1,
        ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" or ".wmv" => 2,
        ".flac" or ".wav" or ".mp3" or ".aac" or ".m4a" or ".ogg" => 3,
        ".txt" or ".pdf" or ".doc" or ".docx" or ".xlsx" or ".xls" or ".ppt" or ".pptx" or ".csv" or ".md" or ".rtf" => 4,
        ".zip" => 5, _ => 6
    };

    private IEnumerable<Node> Sorted(List<Node> items)
    {
        if (current == null || current.Sort == 0 && !current.Descending) return items;
        Func<Node, object> key = current.Sort switch
        {
            1 => n => n.Bytes, 2 => n => n.Entry?.Modified ?? DateTime.MinValue,
            3 => n => Path.GetExtension(n.Name), 4 => n => n.Sources.Min, _ => n => n.Name
        };
        var ordered = items.OrderByDescending(n => n.IsFolder);
        return current.Descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key);
    }

    private async void SortTypes(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        var sort = new ComboBox { Header = "Sort by", ItemsSource = new[] { "Name", "Size", "Modified date", "File type", "Source ZIP" }, SelectedIndex = current.Sort };
        var reverse = new CheckBox { Content = "Descending", IsChecked = current.Descending };
        var kind = new ComboBox { Header = "Select matching files by type", ItemsSource = types, SelectedIndex = 0 };
        var answer = await Ask("Sort and select", new StackPanel { Children = { sort, reverse, kind }, Spacing = 8 }, "Sort", "Sort and select");
        if (answer == ContentDialogResult.None) return;
        current.Sort = sort.SelectedIndex;
        current.Descending = reverse.IsChecked == true;
        if (answer == ContentDialogResult.Secondary)
        {
            current.Checks.UnionWith(plan.FilesBySource.SelectMany(l => l).Where(CurrentFilter())
                .Where(n => kind.SelectedIndex == 0 || FileType(n) == kind.SelectedIndex));
            SelectionUpdated();
        }
        else RenderTree();
    }

    private void PreviewSummary(int count)
    {
        if (current == null) return;
        Details.Children.Clear();
        var checks = current.Checks;
        var visible = plan.Root.Leaves().Where(n => n != plan.Root).Where(CurrentFilter()).ToList();
        Master.IsEnabled = visible.Count > 0;
        Master.IsChecked = visible.Count == 0 || !visible.Any(checks.Contains) ? false : visible.All(checks.Contains) ? true : null;
        SelectionLabel.Text = count == 0 ? L(Filtering ? "No matches · Try resetting filters" : "No files · Restore excluded items") :
            $"{checks.Count:N0} {L("checked of")} {plan.FileCount + plan.Folders.Count(n => n.Children.Count == 0):N0} · {Format.Size(checks.Sum(n => n.Bytes))} {L("of")} {Format.Size(plan.Root.Bytes)}";
        ToolTipService.SetToolTip(SelectionLabel, SelectionLabel.Text);
        ResetFilter.Visibility = Filtering ? Visibility.Visible : Visibility.Collapsed;
        FilterChips.Children.Clear();
        void Chip(string text, Action clear)
        {
            var button = new Button { Content = text + "  ×", FontSize = 12 };
            button.Click += (_, _) => { clear(); RenderTree(); };
            FilterChips.Children.Add(button);
        }
        if (Sources.SelectedIndex >= 0) Chip($"ZIP {Sources.SelectedIndex + 1}", () => Sources.SelectedIndex = -1);
        if (!string.IsNullOrEmpty(Search.Text)) Chip(Search.Text, () => Search.Text = "");
        if (minimum > 0) Chip("≥ " + Format.Size(minimum), () => minimum = 0);
        if (maximum < long.MaxValue) Chip("≤ " + Format.Size(maximum), () => maximum = long.MaxValue);
    }

    private void MasterClicked(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        if (plan.Root.Leaves().Where(CurrentFilter()).Any(item => !current.Checks.Contains(item)))
            SelectMatches(sender, e);
        else
        {
            current.Checks.ExceptWith(plan.Root.Leaves().Where(CurrentFilter()));
            current.ExplicitFolders.Clear();
            SelectionUpdated();
        }
    }

    private void ResetFilterClicked(object sender, RoutedEventArgs e)
    {
        minimum = 0;
        maximum = long.MaxValue;
        Sources.SelectedIndex = -1;
        Search.Text = "";
        RenderTree();
    }

    private void InspectSelection(object sender, SelectionChangedEventArgs e)
    {
        Details.Children.Clear();
        UpdateCommands();
        if (Tree.SelectedItem is TreeRow row) Inspect(row.Item);
    }

    // Offer only what applies: checked items first, then the focused row.
    private void UpdateCommands()
    {
        SelectionCommands.Children.Clear();
        if (current is not { } group) return;
        void Add(string label, Action action)
        {
            var button = new Button { Content = L(label) };
            button.Click += (_, _) => { if (Available && !locked.Contains(group)) action(); };
            SelectionCommands.Children.Add(button);
        }
        var args = new RoutedEventArgs();
        if (group.Checks.Count > 0)
        {
            Add("Extract selected", () => Extract(this, args));
            Add("Exclude", () => ExcludeChecked(this, args));
            if (group.Checks.Count == 2 && group.Checks.All(n => !n.IsFolder)) Add("Compare copies…", () => CompareCopies(this, args));
            Add("Clear selection", () => ClearChecks(this, args));
        }
        else if (Tree.SelectedItem is TreeRow row)
        {
            Add(row.Item.IsFolder ? "Expand or collapse" : "Preview", async () => await OpenItemAsync(row));
            Add("Rename", () => InlineRename(row.Item));
            Add("Move…", async () => await EditNode(row.Item));
            Add("Exclude", async () => await Change(() => plan.Edit(row.Item, null)));
            Add("Copy output path", () => CopyPath(Path.Combine(Destination.Text, row.Item.RelativePath)));
        }
        SelectionCommands.Visibility = SelectionCommands.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Inspect(Node node)
    {
        Details.Children.Clear();
        var trail = new StackPanel { Orientation = Orientation.Horizontal };
        string path = "";
        foreach (var part in node.RelativePath.Split('\\'))
        {
            path = Path.Combine(path, part);
            string link = path;
            var button = new HyperlinkButton { Content = part + " ›", Padding = new Thickness(3), FontSize = 12 };
            button.Click += (_, _) =>
            {
                if (Filtering) ResetFilterClicked(button, new RoutedEventArgs());
                foreach (var parent in plan.Folders.Where(f => link.StartsWith(f.RelativePath + "\\", StringComparison.OrdinalIgnoreCase)))
                    expanded.Add(parent);
                RenderTree();
                var row = ((List<TreeRow>)Tree.ItemsSource).FirstOrDefault(r => r.Item.RelativePath == link);
                if (row != null) { Tree.SelectedItem = row; Tree.ScrollIntoView(row); }
            };
            trail.Children.Add(button);
        }
        Details.Children.Add(new ScrollViewer { Content = trail, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var detail = new TextBlock { Text = $"{Format.Size(node.Bytes)} · ZIP {string.Join(", ", node.Sources.Select(i => i + 1))} · " +
            (node.Entry != null ? $"{node.Entry.Modified.ToLocalTime():g} · CRC {node.Entry.Crc:X8}" : Format.Amount(node.FileCount, "file")),
            FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTipService.SetToolTip(detail, node.Entry?.Original ?? node.RelativePath);
        Details.Children.Add(detail);
    }

    private async void TreeKey(object sender, KeyRoutedEventArgs e)
    {
        if (current == null || !Available || locked.Contains(current)) return;
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        var node = (Tree.SelectedItem as TreeRow)?.Item;
        if (ctrl && e.Key == VirtualKey.A) SelectMatches(sender, e);
        else if (ctrl && e.Key == VirtualKey.Z) UndoClicked(sender, e);
        else if (ctrl && e.Key == VirtualKey.F) Search.Focus(FocusState.Keyboard);
        else if (e.Key == VirtualKey.F2 && node != null) InlineRename(node);
        else if (e.Key == VirtualKey.Delete && current.Checks.Count > 0) ExcludeChecked(sender, e);
        else if (e.Key == VirtualKey.Delete && node != null) await Change(() => plan.Edit(node, null));
        else if (e.Key == VirtualKey.Enter && Tree.SelectedItem is TreeRow row) await OpenItemAsync(row);
        else return;
        e.Handled = true;
    }

    private async void CopyPath(string path)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(path);
            Clipboard.SetContent(package);
        }
        catch (Exception ex) { await Dialog("Clipboard unavailable", ex.Message); }
    }

    private void RowMenu(UIElement sender, ContextRequestedEventArgs e)
    {
        if (current == null || sender is not FrameworkElement { Tag: Node node } element || !Available || locked.Contains(current)) return;
        var row = ((List<TreeRow>)Tree.ItemsSource).FirstOrDefault(r => r.Item == node);
        if (row == null) return;
        var menu = new MenuFlyout();
        Menu(menu, node.IsFolder ? "Expand or collapse" : "Preview", async () => await OpenItemAsync(row));
        Menu(menu, "Properties", () => Inspect(node));
        Menu(menu, "Rename or move   F2", async () => await EditNode(node));
        Menu(menu, "Exclude   Delete", async () => await Change(() => plan.Edit(node, null)));
        Menu(menu, "Copy relative path", () => CopyPath(node.RelativePath));
        Menu(menu, "Copy output path", () => CopyPath(Path.Combine(Destination.Text, node.RelativePath)));
        if (transfer == null) Menu(menu, "Extract this item", () =>
        {
            current.Checks.Clear();
            current.Checks.UnionWith(node.Leaves());
            SelectionUpdated();
            Extract(sender, new RoutedEventArgs());
        });
        if (e.TryGetPosition(element, out var point)) menu.ShowAt(element, point);
        else menu.ShowAt(element);
        e.Handled = true;
    }

    private async void SizeChart(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Spacing = 6 };
        foreach (var node in plan.Root.Children.Concat(plan.Folders.Where(f => f.RelativePath.Contains('\\')))
            .OrderByDescending(n => n.Bytes).Take(100))
        {
            panel.Children.Add(new TextBlock { Text = $"{node.RelativePath} · {Format.Size(node.Bytes)}", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new ProgressBar { Maximum = Math.Max(1, plan.Root.Bytes), Value = node.Bytes });
        }
        await Ask("Largest folders and top-level files", panel, "");
    }

    private async Task<FrameworkElement> Visual(Node node, int size)
    {
        try
        {
            var source = plan.Archives[node.Sources.Single()];
            bool image = FileType(node) == 1;
            var data = await Task.Run(() => Extractor.ReadPreview(source, node.Entry!, image ? 32 * 1024 * 1024 : 1024 * 1024));
            if (!image)
            {
                using var reader = new StreamReader(new MemoryStream(data));
                string text = reader.ReadToEnd();
                return new TextBlock { Text = text[..Math.Min(text.Length, 12000)], Tag = Raw, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            }
            var bitmap = new BitmapImage { DecodePixelWidth = size };
            using var stream = new MemoryStream(data);
            using var random = stream.AsRandomAccessStream();
            await bitmap.SetSourceAsync(random);
            return new Image { Source = bitmap, Height = size, Stretch = Stretch.Uniform };
        }
        catch (Exception ex) { return new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap }; }
    }

    private async void Thumbnails(object sender, RoutedEventArgs e)
    {
        var images = plan.FilesBySource.SelectMany(l => l).Where(CurrentFilter()).Where(n => FileType(n) == 1).ToList();
        if (images.Count == 0) { await Dialog("Thumbnails", "No images match the current filters."); return; }
        int start = 0;
        while (true)
        {
            var grid = new GridView { Height = 350, Width = 430, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
            var nodes = images.Skip(start).Take(12).ToArray();
            var cells = nodes.Select(n => new StackPanel { Width = 118, Children =
                { new TextBlock { Text = n.Name, TextTrimming = TextTrimming.CharacterEllipsis } } }).ToArray();
            grid.ItemsSource = cells;
            Node? chosen = null;
            grid.ItemClick += (_, args) =>
            {
                chosen = nodes[Array.IndexOf(cells, (StackPanel)args.ClickedItem)];
                for (DependencyObject? p = grid; p != null; p = VisualTreeHelper.GetParent(p))
                    if (p is ContentDialog dialog) { dialog.Hide(); break; }
            };
            var pending = Ask($"Images · {start + 1}–{start + nodes.Length} of {images.Count}", grid,
                start + nodes.Length < images.Count ? "Next" : "", start > 0 ? "Previous" : "");
            for (int i = 0; i < nodes.Length && !pending.IsCompleted; i++)
                cells[i].Children.Insert(0, await Visual(nodes[i], 100));
            var answer = await pending;
            if (chosen != null) { await ShowFile(new(chosen, 0, false, plan.Archives, false)); return; }
            if (answer == ContentDialogResult.None) return;
            start += answer == ContentDialogResult.Primary ? 12 : -12;
        }
    }

    private async void CompareCopies(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        var pair = current.Checks.Where(n => !n.IsFolder).ToArray();
        if (pair.Length != 2) { await Dialog("Compare copies", "Check two files to compare their contents and properties."); return; }
        var grid = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        DialogOpen = true;
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var node = pair[i];
                var column = new StackPanel { Width = 200, Spacing = 8 };
                column.Children.Add(new TextBlock { Text = $"{node.RelativePath}\nZIP {node.Sources.Single() + 1} · {Format.Size(node.Bytes)}\n{node.Entry!.Modified:g}",
                    TextWrapping = TextWrapping.Wrap });
                if (FileType(node) == 1 || new[] { ".txt", ".json", ".csv", ".xml", ".md", ".log" }.Contains(Path.GetExtension(node.Name).ToLowerInvariant()))
                    column.Children.Add(await Visual(node, 190));
                Grid.SetColumn(column, i);
                grid.Children.Add(column);
            }
            var result = await Ask("Compare copies", grid, "Keep left only", "Keep right only");
            if (result != ContentDialogResult.None)
                await Change(() => plan.Edit(pair[result == ContentDialogResult.Primary ? 1 : 0], null));
        }
        finally { DialogOpen = false; }
    }
}
