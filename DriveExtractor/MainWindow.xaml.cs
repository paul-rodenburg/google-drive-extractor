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

    // Keep navigation and its automation peers disabled until the dialog has finished closing.
    private bool DialogOpen
    {
        get;
        set
        {
            field = value;
            Sidebar.IsEnabled = !value && active == null;
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        Sidebar.SelectedItem = ExtractTab;
        Sidebar.PaneOpened += (_, _) => ExpandJobs();
        Sidebar.SelectionChanged += (_, _) => Navigate();
        Sidebar.ItemInvoked += (_, e) =>
        {
            if (ReferenceEquals(e.InvokedItemContainer, UpdateTab)) UpdateClicked();
            // Choosing Settings again leaves its Advanced settings and Keyboard shortcuts pages.
            else if (ReferenceEquals(e.InvokedItemContainer, Sidebar.SelectedItem) &&
                (CompletionPage.Visibility == Visibility.Visible || ReferenceEquals(e.InvokedItemContainer, SettingsTab))) Navigate();
        };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        InitializeSettings();
        InitializeUpdates();
        ApplyLayoutSettings();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "DriveExtractor.ico"));
        AppWindow.Closing += ClosingApp;
        Root.ActualThemeChanged += (_, _) => ApplyTheme();
        Closed += (_, _) => StopDesktop();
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
        StartWindowsServices();
        await StartWorkspace();
        await ReceiveInputs(Program.Inputs);
        // Last, so the update dialog never meets a question about restored jobs or imports.
        if (AutoUpdates.IsOn && updates.IsInstalled) await CheckUpdatesAsync(false);
    }

    private bool Available => active == null && !DialogOpen && previewDrag == null;

    private async Task<bool> Dialog(string title, string body, string? action = null, bool raw = false)
    {
        DialogOpen = true;
        try
        {
            var message = new TextBlock { Text = raw ? body : L(body), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(message, "DialogBody");
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, FlowDirection = Direction, Title = raw ? title : L(title), CloseButtonText = L(action == null ? "Close" : "Cancel"),
                PrimaryButtonText = L(action ?? ""),
                Content = new ScrollViewer
                {
                    MaxHeight = 300,
                    Content = message
                }
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { DialogOpen = false; }
    }

    private async void ShowHelp(object sender, RoutedEventArgs e)
    {
        if (Available) await Dialog("How it works",
            "1. Use New extraction to start another download. Select a job under Queue to review it or use × to remove it. Extract queue runs pending jobs in sidebar order.\n\n" +
            "2. Select a ZIP to filter the tree. Open a file for a preview or use the pencil to change its path. Check items to extract or drag a selection. Search alone does not limit extraction.\n\n" +
            "3. Choose a destination and conflict rule. Save for later or close while extracting to resume from Saved jobs. History also has CSV reports and recent imports.\n\n" +
            "Only paths stored in the ZIPs can be restored. Check that you have every part, including the last one.\n\n" +
            "Select marks items to extract. Exclude leaves an item out of the output and can be undone. Remove takes a job or ZIP out of this app. Neither deletes files from your disk. Only actions named Delete, Recycle, Clean or Overwrite change files on disk.");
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
            if (current is { } group && await PickFolder("Select location") is string path)
            {
                group.OutputOverride = path;
                MarkPending(group);
                UpdateDestination();
            }
        }
        catch (Exception ex) { await Dialog("Could not select location", ex.Message); }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!Available || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = L(ReferenceEquals(Sidebar.SelectedItem, current?.Tab) ? "Add to preview" : "Start a new job");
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
            await Import(items.Select(item => item.Path).ToArray(), newJob: !ReferenceEquals(Sidebar.SelectedItem, current?.Tab));
        }
        catch (Exception ex) { await Dialog("Could not add selection", ex.Message); }
    }

    private async Task Run(string title, bool scanning, Func<CancellationToken, Task> work)
    {
        if (!scanning) { await RunTransfer(title, work); return; }
        using var cts = new CancellationTokenSource();
        active = cts;
        Operation.Text = L(title);

        Sidebar.IsEnabled = false;
        Bar.IsIndeterminate = scanning;
        Bar.Value = 0;
        Count.Text = "";
        Status.Text = L("Checking ZIP files…");
        Workspace.IsHitTestVisible = false;
        Busy.Visibility = Visibility.Visible;
        CancelButton.Focus(FocusState.Programmatic);
        try { await work(cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            closeOnCancel = false;
            Notify("Action needed", ex.Message);
            await Dialog(scanning ? title : "Extraction stopped", ex.Message);
        }
        finally
        {
            Bar.IsIndeterminate = false;
            Busy.Visibility = Visibility.Collapsed;
            Workspace.IsHitTestVisible = true;
            active = null;
            Sidebar.IsEnabled = true;
            if (closeOnCancel && transfer == null) Close();
        }
    }

    private void Cancel(object sender, RoutedEventArgs e)
    {
        active?.Cancel();
        Operation.Text = L("Canceling…");
    }

    private void Display(Collection? group)
    {
        plan = group?.Plan ?? MergePlan.Create([]);
        PreviewDragStatus.Text = L(PreviewDragHint);
        bool empty = group == null;
        Welcome.Visibility = Privacy.Visibility = HelpLabel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        NewJobButton.Visibility = AddMore.Visibility = Review.Visibility = Output.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        Search.Text = group?.SearchText ?? "";
        minimum = group?.Minimum ?? 0;
        maximum = group?.Maximum ?? long.MaxValue;
        MergeChoice.SelectedIndex = (int)(group?.Policy ?? Conflict.NewFolder);
        Sources.ItemsSource = plan.Archives.Select((a, i) => new SourceRow(a, i, preferences.Compact)).ToList();
        Sources.SelectedIndex = group?.SourceIndex ?? -1;
        if (group == null)
        {
            expanded.Clear();
            Heading.Text = L("Combine Drive ZIPs");
            ToolTipService.SetToolTip(Heading, null);
            Summary.Text = collections.Count == 0 ? L("Restore a split Google Drive download to a single folder.")
                : L($"{collections.Count} in the queue · Add ZIPs to start another.");
            Tree.ItemsSource = null;
            LoadHome();
            return;
        }
        Heading.Text = group.DisplayTitle;
        ToolTipService.SetToolTip(Heading, group.Title);
        Summary.Text = $"{Format.Amount(plan.FileCount, "file")}   ·   {Format.Amount(plan.Folders.Count, "folder")}   ·   {Format.Size(plan.Root.Bytes)}";
        SourceCount.Text = L($"ZIP files ({plan.Archives.Count})");
        List<string> warnings = [];
        warnings.AddRange(Core.Downloads.Warnings(group.Originals));
        if (plan.GapWarning != null) warnings.Add(plan.GapWarning);
        if (plan.Renamed > 0) warnings.Add($"Name conflicts resolved: {plan.Renamed:N0}. All copies will be kept.");
        if (group.Repairs > 0) warnings.Add($"Adjusted {group.Repairs} paths for Windows. See Tools → Check paths.");
        if (group.Originals.Sum(a => a.FileCount) > plan.FileCount)
            warnings.Add($"{group.Originals.Sum(a => a.FileCount) - plan.FileCount:N0} files excluded.");
        warningDetails = warnings;
        Warnings.Message = warnings.Count == 0 ? "" : L(warnings[0]) + (warnings.Count > 1 ? $" (+{warnings.Count - 1})" : "");
        Warnings.IsOpen = warnings.Count > 0;
        UpdateDestination();
        if (group.Expanded == null) ResetPreview();
        else
        {
            expanded.Clear();
            expanded.UnionWith(group.Expanded);
            RenderTree();
        }
    }

    private void ResetPreview()
    {
        expanded.Clear();
        expanded.UnionWith(preferences.ExpandedFolders(plan));
        RenderTree();
    }

    private void ToggleAll(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        if (plan.Folders.All(f => f.Children.Count == 0 || expanded.Contains(f))) expanded.Clear();
        else expanded.UnionWith(plan.Folders);
        RenderTree();
    }

    private async void ToggleFolder(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (!Available || sender is not FrameworkElement { Tag: TreeRow row }) return;
        e.Handled = true;
        await OpenItemAsync(row);
    }

    private async void OpenItem(object sender, RoutedEventArgs e)
    {
        if (Available && sender is Button { Tag: TreeRow row }) await OpenItemAsync(row);
    }

    private async Task OpenItemAsync(TreeRow row)
    {
        if (row.Item.Children.Count == 0)
        {
            await ShowFile(row);
            return;
        }
        if (Filtering) return;
        if (!expanded.Remove(row.Item)) expanded.Add(row.Item);
        RenderTree();
        Tree.ScrollIntoView(((List<TreeRow>)Tree.ItemsSource).First(r => r.Item == row.Item));
        Inspect(row.Item);
    }

}
