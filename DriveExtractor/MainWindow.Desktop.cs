using DriveExtractor.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private DesktopIntegration? desktop;

    private void StartDesktop()
    {
        desktop = new(WinRT.Interop.WindowNative.GetWindowHandle(this), () =>
        {
            AppWindow.Show();
            if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized) p.Restore();
            Activate();
        });
        SingleInstance.Received += Forwarded;
        if (Program.StartMinimized && preferences.Tray && !Program.IsTest)
        {
            desktop.HideToTray();
            AppWindow.Hide();
        }
        else if (Program.StartMinimized && AppWindow.Presenter is OverlappedPresenter start) start.Minimize();
        desktop.Controls(() => PauseClicked(this,new RoutedEventArgs()), () => CancelTransfer(this,new RoutedEventArgs()));
        SingleInstance.DeliverPending();
        PublishJumpList();
    }

    private void Forwarded(string[] args) => DispatcherQueue.TryEnqueue(async () =>
    {
        desktop?.Restore();
        while (!Available && !closeOnCancel) await Task.Delay(150);
        if (!closeOnCancel) await ReceiveInputs(args);
    });

    private async Task ReceiveInputs(string[] inputs)
    {
        try
        {
            if (inputs.Length == 0) return;
            if (inputs is ["--new"]) Sidebar.SelectedItem = ExtractTab;
            else if (inputs is ["--queue"]) Sidebar.SelectedItem = QueueTab;
            else if (inputs is ["--recent", var id] && Guid.TryParseExact(id, "N", out var key))
                await Import(Records.Read<Recent>(RecordPath("recent", key)).Paths, true);
            else await Import(inputs, true);
        }
        catch (Exception ex) { await Dialog("Could not open files", ex.Message); }
    }

    private void PublishJumpList(bool clear = false)
    {
        if (!clear && !preferences.JumpList) return;
        try
        {
            DesktopIntegration.Publish(Files("recent").Take(6).Select(path =>
            {
                var item = Records.Read<Recent>(path);
                return (Path.GetFileName(item.Paths[0]), Path.GetFileNameWithoutExtension(path)["recent-".Length..]);
            }), preferences.JumpList);
        }
        catch (Exception ex) { ShowPreferenceError("Could not update the Jump List. " + ex.Message); }
    }

    private void ClosingApp(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (transfer != null && preferences.Tray && !closeOnCancel && !Program.IsTest)
        {
            try
            {
                desktop!.HideToTray();
                sender.Hide();
                e.Cancel = true;
                return;
            }
            catch (Exception ex) { ShowPreferenceError(ex.Message); }
        }
        if (active == null && transfer == null) { SaveWorkspace(); return; }
        e.Cancel = true;
        closeOnCancel = saveForLater = true;
        transfer?.Cancel();
        active?.Cancel();
    }

    private void StopDesktop()
    {
        SingleInstance.Received -= Forwarded;
        EndSession();
        maintenance.Stop();
        undoTimer.Stop();
        desktop?.Dispose();
    }

    private readonly Dictionary<ToggleSwitch, Func<Preferences, bool>> extraSwitches = [];
    private ComboBox cleanupChoice = null!;
    private Slider sidebarWidth = null!;

    private void InitializeExtraSettings()
    {
        Grid Toggle(string glyph, string title, string? description, Func<Preferences, bool> getter, Func<bool, Preferences> change)
        {
            var control = Switch(getter(preferences), value => { if (!syncingSettings) SavePreferences(change(value)); });
            extraSwitches.Add(control, getter);
            return Option(glyph, title, description, control);
        }
        cleanupChoice = Combo(["Never", "After 1 hour", "After 1 day", "After 7 days"], Array.IndexOf(new[] { 0, 1, 24, 168 }, preferences.CleanupHours),
            index => { if (!syncingSettings) SavePreferences(preferences with { CleanupHours = new[] { 0, 1, 24, 168 }[index] }); });
        sidebarWidth = new Slider { Minimum = 220, Maximum = 320, Value = Sidebar.OpenPaneLength, Width = 174 };
        sidebarWidth.ValueChanged += (_, _) => Sidebar.OpenPaneLength = sidebarWidth.Value;

        var queue = Group("Startup and queue");
        queue.Margin = new Thickness(0, 0, 0, 10);
        ExtraSettings.Children.Add(queue);
        ExtraSettings.Children.Add(Card(
            Toggle("\uE7E8", "Restore open jobs on startup", "Reopen your previews and edits. The original ZIPs must still be available.", p => p.RestoreJobs, v => preferences with { RestoreJobs = v }),
            Toggle("\uE73E", "Verify written files before publishing", null, p => p.VerifyOutput, v => preferences with { VerifyOutput = v }),
            Toggle("\uE893", "Continue the queue after errors", null, p => p.ContinueOnError, v => preferences with { ContinueOnError = v }),
            Toggle("\uE708", "Prevent sleep during extraction", null, p => p.PreventSleep, v => preferences with { PreventSleep = v }),
            Option("\uE894", "Remove completed jobs from sidebar", "They stay available in History.", cleanupChoice)));
        ExtraSettings.Children.Add(Group("Taskbar and sidebar"));
        ExtraSettings.Children.Add(Card(
            Toggle("\uE8A0", "Close to the system tray during extraction", null, p => p.Tray, v => preferences with { Tray = v }),
            Toggle("\uE718", "Show recent jobs on the taskbar Jump List", null, p => p.JumpList, v => preferences with { JumpList = v }),
            Option("\uE90C", "Sidebar width", null, sidebarWidth)));
    }

    private void ResetSettings(object sender, RoutedEventArgs e) => OpenTool(resetTool);

    // The index follows resetScopes.
    private async Task ResetPreferences(int scope)
    {
        if (!await Dialog("Reset preferences", resetScopes[scope].Name + "\nJobs, history, Explorer integration and update preferences are kept.", "Reset")) return;
        var p = preferences;
        SavePreferences(scope switch
        {
            1 => p with { IncludeSubfolders = true, Preview = PreviewMode.Automatic, Exclusions = "", GroupDownloads = true },
            2 => p with { OutputDirectory = null, PreserveDates = true, OpenWhenDone = false, Workers = 1, VerifyOutput = false },
            3 => p with { Theme = AppTheme.System, Simple = true, Compact = false, HideSources = false, Mica = true, Accent = false },
            5 => p with { KeyBindings = "" },
            4 => new Preferences { KeyBindings = p.KeyBindings, Simple = p.Simple, Compact = p.Compact, Mica = p.Mica, Accent = p.Accent, Theme = p.Theme, Dutch = p.Dutch, Language = p.Language, Beta = p.Beta, IncludeSubfolders = p.IncludeSubfolders, Preview = p.Preview,
                OutputDirectory = p.OutputDirectory, PreserveDates = p.PreserveDates, OpenWhenDone = p.OpenWhenDone, IntroSeen = true },
            _ => Preferences.Fresh with { IntroSeen = true, Beta = p.Beta }
        });
        RefreshPreferences();
        if (scope is 0 or 3 or 4) { sidebarWidth.Value = Sidebar.OpenPaneLength = 248; ZipWidth.Width = new GridLength(30, GridUnitType.Star); }
        TranslatePage();
    }

    private static IEnumerable<FrameworkElement> Elements(DependencyObject root)
    {
        if (root is FrameworkElement element) yield return element;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Elements(VisualTreeHelper.GetChild(root, i))) yield return child;
        // Pages that were never shown and closed expanders have no visual tree yet.
        if (root is ContentControl { Content: FrameworkElement content } && VisualTreeHelper.GetParent(content) == null)
            foreach (var child in Elements(content)) yield return child;
    }

    private static string? SettingLabel(FrameworkElement item) => item switch
    {
        TextBlock text => text.Text,
        ToggleSwitch toggle => toggle.Header?.ToString(),
        ComboBox combo => combo.Header?.ToString(),
        Slider slider => slider.Header?.ToString(),
        TextBox box => box.Header?.ToString(),
        Button button => button.Content as string,
        _ => null
    };

    private void SearchSettings(object sender, TextChangedEventArgs e) => FilterSettings();

    private void FilterSettings()
    {
        if (SettingsStack == null) return;
        string query = SettingsSearch.Text.Trim();
        bool Contains(string? text) => text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
        // A row that opens another page lists the matches on that page.
        bool Row(Button row, TextBlock hint, string title, string description, IEnumerable<string?> labels)
        {
            var found = query.Length == 0 ? [] : labels.Where(Contains).Distinct().Take(3).ToArray();
            hint.Text = found.Length > 0 ? string.Join(" · ", found) : L(description);
            bool match = found.Length > 0 || Contains(L(title));
            row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            return match;
        }
        bool all = true;
        foreach (var child in SettingsStack.Children.Skip(2))
        {
            if (child is InfoBar) continue;
            if (child == MoreSettings)
            {
                bool advanced = Row(AdvancedRow, AdvancedHint, "Advanced settings", "Startup, queue, downloads, the taskbar and performance.",
                    Elements(AdvancedStack).OfType<StackPanel>().Where(option => option.Tag is "Option").Select(option => (option.Children[0] as TextBlock)?.Text));
                bool shortcuts = Row(ShortcutsRow, ShortcutsHint, "Keyboard shortcuts", "View and change the keyboard shortcuts.",
                    ShortcutList.Children.OfType<Grid>().Select(ShortcutTexts).Select(texts => texts.ToArray()).Select(texts =>
                        // A match on the keys shows them beside the action.
                        Contains(texts[0]) || texts[1] == L("Add shortcut") ? texts[0] : $"{texts[0]} ({texts[1]})"));
                MoreDivider.Visibility = advanced && shortcuts ? Visibility.Visible : Visibility.Collapsed;
                child.Visibility = advanced || shortcuts ? Visibility.Visible : Visibility.Collapsed;
                continue;
            }
            if (child == ToolCard)
            {
                bool shown = false;
                foreach (var item in toolRows)
                {
                    bool match = Row(item.Button, item.Hint, item.Tool.Title, item.Tool.Description, item.Tool.Options.Select(L)) || all;
                    if (match) item.Button.Visibility = Visibility.Visible;
                    if (item.Divider != null) item.Divider.Visibility = match && shown ? Visibility.Visible : Visibility.Collapsed;
                    shown |= match;
                }
                child.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                continue;
            }
            if (child is TextBlock heading) all = Contains(heading.Text);
            child.Visibility = all || Elements(child).Any(item => Contains(SettingLabel(item))) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void LanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        int choice = InterfacePicker.SelectedIndex;
        if (syncingSettings || choice < 0 || choice == LanguageIndex) return;
        SavePreferences(preferences with { Dutch = choice == 1, Language = Localizer.Codes[choice] });
        RememberView();
        ShowGroup();
        RefreshQueue();
        TranslatePage();
        RefreshVersionLabel();
        RefreshUpdateControls();
        RefreshUpdateStatus();
    }
}
