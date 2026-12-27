using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private Button? recording;

    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);

    // Symbols depend on the keyboard layout. Show the character on the user's own key.
    private static string KeyLabel(Shortcut shortcut)
    {
        var symbol = shortcut.Symbol ? (char)(MapVirtualKeyW((uint)shortcut.Key, 2) & 0xffff) : '\0';
        return symbol > ' ' ? shortcut.Label(symbol.ToString()) : shortcut.ToString();
    }

    private string KeyLabel(string action) =>
        Shortcuts.For(preferences.KeyBindings, Shortcuts.Actions.First(a => a.Name == action)) is { } shortcut ? KeyLabel(shortcut) : "";

    private static Shortcut Pressed(VirtualKey key)
    {
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        return new(key == VirtualKey.Divide ? 191 : (int)key, Down(VirtualKey.Control), Down(VirtualKey.Shift));
    }

    // Alt and AltGr type characters or open menus, so shortcuts never use them.
    private static bool AltDown => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);

    private bool RunShortcut(KeyRoutedEventArgs e, bool preview)
    {
        var pressed = Pressed(e.Key);
        if (AltDown || Shortcuts.Owner(preferences.KeyBindings, pressed) is not { } action || action.Preview != preview) return false;
        bool typing = FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or PasswordBox or NumberBox;
        if (typing && pressed is { Ctrl: true, Shift: false, Key: 'A' or 'Z' }) return false;
        if (!AppCommands(Root, e).TryGetValue(action.Name, out var command)) return false;
        command();
        return true;
    }

    private void ShortcutsClicked(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        if (focusMode) FocusPreview(sender, e);
        OpenShortcuts("");
    }

    private void ShortcutsRowClicked(object sender, RoutedEventArgs e)
    {
        // Keep a settings search that led here.
        string query = SettingsSearch.Text.Trim();
        OpenShortcuts(query.Length > 0 && ShortcutList.Children.OfType<Grid>().Any(row => Matches(row, query)) ? query : "");
    }

    private void OpenShortcuts(string query)
    {
        Sidebar.SelectedItem = SettingsTab;
        ShortcutSearch.Text = query;
        // A page that was never shown doesn't report the new text.
        FilterShortcuts();
        OpenSettingsPage(ShortcutsPage, "Keyboard shortcuts");
        ShortcutsPage.ChangeView(null, 0, null, true);
        FocusLater(ShortcutSearch);
    }

    private void DrawShortcuts()
    {
        recording = null;
        ShortcutList.Children.Clear();
        foreach (var action in Shortcuts.Actions)
        {
            var shortcut = Shortcuts.For(preferences.KeyBindings, action);
            var standard = Shortcut.Parse(action.Default);
            var row = new Grid { ColumnSpacing = 6, MinHeight = 40, Tag = action };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 3; i++) row.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? GridLength.Auto : new GridLength(34) });
            row.Children.Add(new TextBlock { Text = L(action.Name), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });

            var key = new Button { Content = shortcut is { } value ? KeyLabel(value) : L("Add shortcut"), MinWidth = 150 };
            AutomationProperties.SetAutomationId(key, "Shortcut:" + action.Name);
            AutomationProperties.SetName(key, $"{L(action.Name)}, {key.Content}");
            key.Click += (_, _) => Record(key, action);
            Grid.SetColumn(key, 1);
            row.Children.Add(key);

            Button Icon(string glyph, string title, string id, int column, Shortcut? next)
            {
                var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(8),
                    Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
                ToolTipService.SetToolTip(button, L(title));
                AutomationProperties.SetName(button, $"{L(title)}, {L(action.Name)}");
                AutomationProperties.SetAutomationId(button, id + action.Name);
                button.Click += async (_, _) => await Assign(action, next);
                Grid.SetColumn(button, column);
                return button;
            }
            if (shortcut != null) row.Children.Add(Icon("\uE711", "Remove shortcut", "ClearShortcut:", 2, null));
            if (standard != null && shortcut != standard) row.Children.Add(Icon("\uE7A7", "Restore default shortcut", "ResetShortcut:", 3, standard));
            ShortcutList.Children.Add(row);
        }
        foreach (var (name, key) in new[] { ("Leave the full-screen preview", "Esc"), ("Open a file or folder", "Enter"),
            ("Move through files and jobs", "↑ ↓"), ("Move to the next control", "Tab") })
        {
            var row = new Grid { MinHeight = 32, Opacity = 0.7 };
            row.Children.Add(new TextBlock { Text = L(name), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = key, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right });
            ShortcutList.Children.Add(row);
        }
        FilterShortcuts();
        // The tooltip repeats the shortcut that is assigned now.
        var preview = KeyLabel("Full-screen preview");
        ToolTipService.SetToolTip(FocusButton, L("Full-screen preview") + (preview.Length > 0 ? $" ({preview})" : ""));
    }

    // The action first, then its shortcut.
    private static IEnumerable<string?> ShortcutTexts(Grid row) =>
        row.Children.Select(part => part is TextBlock text ? text.Text : (part as Button)?.Content as string);

    private static bool Matches(Grid row, string query) =>
        ShortcutTexts(row).Any(text => text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);

    private void SearchShortcuts(object sender, TextChangedEventArgs e) => FilterShortcuts();

    private void FilterShortcuts()
    {
        if (ShortcutList == null) return;
        string query = ShortcutSearch.Text.Trim();
        foreach (var row in ShortcutList.Children.OfType<Grid>())
            row.Visibility = Matches(row, query) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Record(Button button, ShortcutAction action)
    {
        if (recording != null) return;
        recording = button;
        var label = button.Content;
        button.Content = L("Press a shortcut…");
        button.PreviewKeyDown += Press;
        button.LostFocus += Leave;

        void Stop()
        {
            button.PreviewKeyDown -= Press;
            button.LostFocus -= Leave;
            button.Content = label;
            if (recording == button) recording = null;
        }
        void Leave(object sender, RoutedEventArgs e) => Stop();
        async void Press(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Tab) return;
            e.Handled = true;
            // Wait for the key that completes the combination.
            if (e.Key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows ||
                (int)e.Key is >= 160 and <= 165) return;
            bool alt = AltDown;
            var pressed = Pressed(e.Key);
            Stop();
            if (e.Key == VirtualKey.Escape) return;
            if (alt) await Dialog("Keyboard shortcuts", "Include Ctrl in the shortcut or use a function key.");
            else if (Shortcuts.Problem(action, pressed) is { } problem) await Dialog("Keyboard shortcuts", problem);
            else await Assign(action, pressed);
        }
    }

    private async Task Assign(ShortcutAction action, Shortcut? shortcut)
    {
        if (shortcut is { } value && Shortcuts.Owner(preferences.KeyBindings, value) is { } owner && owner != action &&
            !await Dialog("Replace shortcut?", $"{KeyLabel(value)} is already used for “{owner.Name}”. If you continue, “{owner.Name}” will no longer have a shortcut.", "Replace")) return;
        SavePreferences(preferences with { KeyBindings = Shortcuts.Set(preferences.KeyBindings, action, shortcut) });
        // Saving redraws the list. Keep the keyboard focus on the same action.
        ShortcutList.Children.OfType<Grid>().First(row => ReferenceEquals(row.Tag, action)).Children.OfType<Button>().First().Focus(FocusState.Programmatic);
    }

    private void ResetShortcuts(object sender, RoutedEventArgs e) => SavePreferences(preferences with { KeyBindings = "" });
}
