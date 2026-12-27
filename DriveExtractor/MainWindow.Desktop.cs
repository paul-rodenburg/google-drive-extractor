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

    private void InitializeExtraSettings()
    {
        void Toggle(string title, Func<Preferences, bool> getter, Func<bool, Preferences> change)
        {
            var control = new ToggleSwitch { Header = L(title), IsOn = getter(preferences) };
            AutomationProperties.SetName(control, L(title));
            control.Toggled += (_, _) => { if (!syncingSettings) SavePreferences(change(control.IsOn)); };
            extraSwitches.Add(control, getter);
            ExtraSettings.Children.Add(control);
        }
        Toggle("Restore open jobs on startup", p => p.RestoreJobs, v => preferences with { RestoreJobs = v });
        Toggle("Verify written files before publishing", p => p.VerifyOutput, v => preferences with { VerifyOutput = v });
        Toggle("Continue the queue after errors", p => p.ContinueOnError, v => preferences with { ContinueOnError = v });
        Toggle("Prevent sleep during extraction", p => p.PreventSleep, v => preferences with { PreventSleep = v });
        Toggle("Close to the system tray during extraction", p => p.Tray, v => preferences with { Tray = v });
        Toggle("Show recent jobs on the taskbar Jump List", p => p.JumpList, v => preferences with { JumpList = v });
        cleanupChoice = new ComboBox { Header = "Remove completed jobs from sidebar", ItemsSource = new[] { "Never", "After 1 hour", "After 1 day", "After 7 days" },
            SelectedIndex = Array.IndexOf(new[] { 0, 1, 24, 168 }, preferences.CleanupHours) };
        cleanupChoice.SelectionChanged += (_, _) =>
        {
            if (!syncingSettings && cleanupChoice.SelectedIndex >= 0)
                SavePreferences(preferences with { CleanupHours = new[] { 0, 1, 24, 168 }[cleanupChoice.SelectedIndex] });
        };
        ExtraSettings.Children.Add(cleanupChoice);
        var width = new Slider { Header = "Sidebar width", Minimum = 220, Maximum = 320, Value = Sidebar.OpenPaneLength };
        width.ValueChanged += (_, _) => Sidebar.OpenPaneLength = width.Value;
        ExtraSettings.Children.Add(width);
    }

    private async void ResetSettings(object sender, RoutedEventArgs e)
    {
        var scope = new ComboBox { ItemsSource = new[] { "All preferences", "Import and preview", "Extraction", "Appearance", "Advanced settings", "Keyboard shortcuts" }, SelectedIndex = 0 };
        if (await Ask("Reset preferences", new StackPanel { Spacing = 8, Children = { scope, new TextBlock
        {
            Text = "Jobs, history, Explorer integration and update preferences are kept.", TextWrapping = TextWrapping.Wrap
        }}}, "Reset") != ContentDialogResult.Primary) return;
        var p = preferences;
        SavePreferences(scope.SelectedIndex switch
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
        if (scope.SelectedIndex is 0 or 3 or 4) { Sidebar.OpenPaneLength = 248; ZipWidth.Width = new GridLength(30, GridUnitType.Star); }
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

    private void SearchSettings(object sender, TextChangedEventArgs e)
    {
        if (SettingsStack == null) return;
        string query = SettingsSearch.Text.Trim();
        if (query.Length > 0) Advanced.IsExpanded = true;
        bool all = true;
        foreach (var child in SettingsStack.Children.Skip(3))
        {
            if (child is InfoBar) continue;
            if (child == ShortcutsCard)
            {
                bool found = FilterShortcuts(query);
                if (query.Length > 0 && found) ShortcutsCard.IsExpanded = true;
                child.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
                continue;
            }
            bool Contains(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
            if (child is TextBlock heading) all = Contains(heading.Text);
            bool match = query.Length == 0 || all || child == Advanced || Elements(child).Any(item => Contains(item switch
            {
                TextBlock text => text.Text,
                ToggleSwitch toggle => toggle.Header?.ToString(),
                ComboBox combo => combo.Header?.ToString(),
                Button button => button.Content?.ToString(),
                _ => null
            }));
            child.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var item in ExtraSettings.Children.OfType<FrameworkElement>())
        {
            var label = item switch { ToggleSwitch sw => sw.Header, Slider sl => sl.Header, ComboBox cb => cb.Header, _ => null };
            item.Visibility = query.Length == 0 || label?.ToString()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                ? Visibility.Visible : Visibility.Collapsed;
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
