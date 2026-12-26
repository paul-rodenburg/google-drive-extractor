using DriveExtractor.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;

namespace DriveExtractor;

public sealed partial class MainWindow : Window
{
    private MergePlan plan = MergePlan.Create([]);
    private readonly HashSet<Node> expanded = [];
    private CancellationTokenSource? active;
    private bool closeOnCancel;
    private string? outputOverride;
    private bool dialogOpen;

    public MainWindow()
    {
        InitializeComponent();
        Sidebar.SelectedItem = ExtractTab;
        Sidebar.SelectionChanged += (_, args) =>
        {
            bool settings = ReferenceEquals(args.SelectedItem, SettingsTab);
            Workspace.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
            SettingsPage.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        };
        InitializeUpdates();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        InitializeSettings();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "DriveExtractor.ico"));
        AppWindow.Closing += (_, e) =>
        {
            if (active == null) return;
            e.Cancel = true;
            closeOnCancel = true;
            active.Cancel();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= OnLoaded;
        double scale = Root.XamlRoot.RasterizationScale;
        int Px(int dip) => (int)Math.Round(dip * scale);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min(Px(850), area.Width);
            presenter.PreferredMinimumHeight = Math.Min(Px(550), area.Height);
        }
        int width = Math.Min(Px(1180), area.Width);
        int height = Math.Min(Px(720), area.Height);
        AppWindow.MoveAndResize(new(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        if (AutoUpdates.IsOn && updates.IsInstalled && pending == null)
            _ = CheckUpdatesAsync(automatic: true);
        var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (args.Length != 0) await Import(args);
    }

    private bool Available => active == null && !dialogOpen && previewDrag == null;

    private async Task<bool> Dialog(string title, string body, string? action = null)
    {
        dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = title, CloseButtonText = "Close",
                PrimaryButtonText = action ?? "",
                Content = new ScrollViewer
                {
                    MaxHeight = 300,
                    Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
                }
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { dialogOpen = false; }
    }

    private async void ShowHelp(object sender, RoutedEventArgs e)
    {
        if (Available) await Dialog("How it works",
            "1. Add all ZIPs from one Google Drive download. In Settings, choose whether to include subfolders when adding a folder.\n\n" +
            "2. Expand folders to check the merged paths. Hover over an item to see its source ZIPs. Select a file to see its details. Remove unrelated ZIPs with ×.\n\n" +
            "3. Choose a location and select Extract all. A new folder keeps existing files safe. Duplicate names get a number, as shown in the preview.\n\n" +
            "Only paths stored in the ZIPs can be restored. Check that you have every part, including the last one.");
    }

    private async void ChooseZips(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.Downloads };
            picker.FileTypeFilter.Add(".zip");
            var files = await picker.PickMultipleFilesAsync();
            if (files is { Count: > 0 }) await Import(files.Select(f => f.Path).ToArray());
        }
        catch (Exception ex) { await Dialog("Could not select ZIPs", ex.Message); }
    }

    private async Task<string?> PickFolder(string label)
    {
        var picker = new FolderPicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.Downloads, CommitButtonText = label };
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        try
        {
            if (await PickFolder("Add folder") is string path) await Import([path]);
        }
        catch (Exception ex) { await Dialog("Could not add folder", ex.Message); }
    }

    private async void Browse(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        try
        {
            if (await PickFolder("Select location") is string path)
            {
                outputOverride = path;
                UpdateDestination();
            }
        }
        catch (Exception ex) { await Dialog("Could not select location", ex.Message); }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!Available || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Add to preview";
        DropHint.Visibility = Visibility.Visible;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (!Available || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            Sidebar.SelectedItem = ExtractTab;
            await Import(items.Select(item => item.Path).ToArray());
        }
        catch (Exception ex) { await Dialog("Could not add selection", ex.Message); }
    }

    private async Task Run(string title, bool scanning, Func<CancellationToken, Task> work)
    {
        using var cts = new CancellationTokenSource();
        active = cts;
        Operation.Text = title;
        Bar.IsIndeterminate = scanning;
        Bar.Value = 0;
        Count.Text = "";
        Status.Text = scanning ? "Checking ZIP files…" : "Preparing folders…";
        Workspace.IsHitTestVisible = false;
        Busy.Visibility = Visibility.Visible;
        CancelButton.Focus(FocusState.Programmatic);
        try { await work(cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            closeOnCancel = false;
            await Dialog(scanning ? "Could not build preview" : "Extraction stopped", ex.Message);
        }
        finally
        {
            Bar.IsIndeterminate = false;
            Busy.Visibility = Visibility.Collapsed;
            Workspace.IsHitTestVisible = true;
            active = null;
            if (closeOnCancel) Close();
        }
    }

    private void Cancel(object sender, RoutedEventArgs e)
    {
        active?.Cancel();
        Operation.Text = "Canceling…";
    }

    private Task Import(string[] paths) => Run("Building preview", true, async token =>
    {
        var progress = new Progress<string>(text => Status.Text = text);
        var result = await Task.Run(() => Importer.Scan(paths, plan.Archives, progress, token, preferences.IncludeSubfolders));
        var next = await Task.Run(() => MergePlan.Create(result.Archives, token));
        token.ThrowIfCancellationRequested();
        Display(next);
        if (result.Errors.Count != 0)
            await Dialog("Some items could not be added", string.Join("\n\n", result.Errors));
    });

    private async void RemoveSource(object sender, RoutedEventArgs e)
    {
        if (!Available || sender is not Button { Tag: string path }) return;
        await Run("Updating preview", true, async token =>
        {
            var next = await Task.Run(() => MergePlan.Create(plan.Archives.Where(a => a.Path != path).ToArray(), token));
            token.ThrowIfCancellationRequested();
            Display(next);
        });
    }

    private void Clear(object sender, RoutedEventArgs e)
    {
        if (Available) Display(MergePlan.Create([]));
    }

    private void Display(MergePlan next)
    {
        plan = next;
        PreviewDragStatus.Text = PreviewDragHint;
        bool empty = plan.Archives.Count == 0;
        Welcome.Visibility = Privacy.Visibility = HelpLabel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        AddMore.Visibility = Review.Visibility = Output.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        Sources.ItemsSource = plan.Archives.Select((a, i) => new SourceRow(a, i)).ToList();
        if (empty)
        {
            expanded.Clear();
            Heading.Text = "Combine Drive ZIPs";
            Summary.Text = "Restore a split Google Drive download to a single folder.";
            Tree.ItemsSource = null;
            outputOverride = null;
            return;
        }
        Heading.Text = "Review files";
        Summary.Text = $"{Format.Amount(plan.FileCount, "file")}   ·   {Format.Amount(plan.Folders.Count, "folder")}   ·   {Format.Size(plan.Root.Bytes)} extracted";
        SourceCount.Text = $"ZIP files ({plan.Archives.Count})";
        List<string> warnings = [];
        if (plan.GapWarning != null) warnings.Add(plan.GapWarning);
        if (plan.Renamed > 0) warnings.Add($"Name conflicts resolved for {Format.Amount(plan.Renamed, "file")}. All copies will be kept.");
        Warnings.Message = string.Join(" ", warnings);
        Warnings.IsOpen = warnings.Count > 0;
        UpdateDestination();
        ResetPreview();
    }

    private void ResetPreview()
    {
        expanded.Clear();
        expanded.UnionWith(preferences.ExpandedFolders(plan));
        RenderTree();
    }

    private void UpdateDestination()
    {
        var parent = preferences.DestinationParent(plan.Archives[0].Path, outputOverride);
        Destination.Text = Extractor.NextDestination(parent);
        ToolTipService.SetToolTip(Destination, Destination.Text);
    }

    private void RenderTree()
    {
        var rows = new List<TreeRow>();
        void Visit(Node parentNode, int depth)
        {
            foreach (var child in parentNode.Children)
            {
                bool open = expanded.Contains(child);
                rows.Add(new(child, depth, open, plan.Archives));
                if (open) Visit(child, depth + 1);
            }
        }
        Visit(plan.Root, 0);
        Tree.ItemsSource = rows;
        ExpandButton.Content = plan.Folders.All(f => f.Children.Count == 0 || expanded.Contains(f))
            ? "Collapse all" : "Expand all";
        ExpandButton.IsEnabled = plan.Folders.Any(f => f.Children.Count > 0);
    }

    private void ToggleAll(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        if (plan.Folders.All(f => f.Children.Count == 0 || expanded.Contains(f))) expanded.Clear();
        else expanded.UnionWith(plan.Folders);
        RenderTree();
    }

    private async void ToggleFolder(object sender, ItemClickEventArgs e)
    {
        if (!Available || e.ClickedItem is not TreeRow row) return;
        if (row.Item.Children.Count == 0)
        {
            await Dialog(row.Name, $"{row.Detail}\n\n{row.Size}");
            return;
        }
        if (!expanded.Remove(row.Item)) expanded.Add(row.Item);
        RenderTree();
        Tree.ScrollIntoView(((List<TreeRow>)Tree.ItemsSource).First(r => r.Item == row.Item));
    }

    private async void Extract(object sender, RoutedEventArgs e)
    {
        if (!Available || plan.Archives.Count == 0) return;
        var target = Destination.Text;
        await Run("Extracting files", false, async token =>
        {
            var progress = new Progress<Transfer>(p =>
            {
                Status.Text = p.Path;
                Bar.Value = plan.Root.Bytes == 0 ? 1 : (double)p.Bytes / plan.Root.Bytes;
                Count.Text = $"{p.Completed:N0} of {plan.FileCount:N0} files   ·   {Format.Size(p.Bytes)}";
            });
            await Task.Run(() => Extractor.Extract(plan, target, progress, token, preferences.PreserveDates));
            if (closeOnCancel) return;
            if (preferences.OpenWhenDone || await Dialog("Extraction complete",
                $"{Format.Amount(plan.FileCount, "file")} saved to\n{target}", "Open folder"))
            {
                try
                {
                    if (await Launcher.LaunchFolderPathAsync(target)) return;
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                await Dialog("Extraction complete", $"Could not open the folder. Your files are saved in\n{target}");
            }
        });
        if (!closeOnCancel) UpdateDestination();
    }
}
