using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private static Dictionary<string, string[]> Catalog => Localizer.Catalog;
    private static int LanguageIndex => Localizer.Language;
    private static string L(string value) => Localizer.L(value);
    private static FlowDirection Direction => Localizer.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    private void ApplyLanguage()
    {
        Localizer.Language = preferences.Dutch ? 1 : Math.Max(0, Array.IndexOf(Localizer.Codes, preferences.Language));
        // Selects matching fonts, such as simplified Chinese characters. Arabic, Bengali and Hindi would
        // also replace the digits in file names.
        Root.Language = Localizer.Codes[LanguageIndex] is var code && code is "ar" or "bn" or "hi" ? "en" : code;
        // The title bar stays put because Windows keeps the caption buttons on the right.
        foreach (var part in Root.Children.OfType<FrameworkElement>().Where(c => Grid.GetRow(c) > 0)) part.FlowDirection = Direction;
    }

    // Marks text that comes from the user's files.
    private const string Raw = "raw";
    private static void LocalizeTree(object? item)
    {
        if (item is not DependencyObject || LanguageIndex == 0) return;
        if (item is FrameworkElement tip && ToolTipService.GetToolTip(tip) is string hint) ToolTipService.SetToolTip(tip, L(hint));
        if (item is FrameworkElement named && AutomationProperties.GetName(named) is { Length: > 0 } label) AutomationProperties.SetName(named, L(label));
        switch (item)
        {
            case TextBlock { Tag: Raw }: break;
            case TextBlock text: if (L(text.Text) is var t && t != text.Text) text.Text = t; break;
            case TextBox box:
                box.PlaceholderText = L(box.PlaceholderText ?? "");
                if (box.Header is string boxHeader) box.Header = L(boxHeader);
                break;
            case NumberBox number: if (number.Header is string numberHeader) number.Header = L(numberHeader); break;
            case ComboBox combo:
                if (combo.Header is string comboHeader) combo.Header = L(comboHeader);
                if (combo.ItemsSource is IEnumerable<string> choices)
                {
                    int selected = combo.SelectedIndex;
                    combo.ItemsSource = choices.Select(L).ToList();
                    combo.SelectedIndex = selected;
                }
                break;
            case Panel panel: foreach (var child in panel.Children) LocalizeTree(child); break;
            case Border border: LocalizeTree(border.Child); break;
            case ItemsControl: break;
            case Expander expander:
                if (expander.Header is string expanderHeader) expander.Header = L(expanderHeader);
                LocalizeTree(expander.Content);
                break;
            case ContentControl control:
                if (control.Content is string content) control.Content = L(content); else LocalizeTree(control.Content);
                break;
        }
    }

    private int translated;
    private void TranslatePage()
    {
        // Windows would label switches in its own display language.
        foreach (var toggle in Elements(SettingsStack).Concat(Elements(AdvancedStack)).OfType<ToggleSwitch>()) (toggle.OnContent, toggle.OffContent) = (L("On"), L("Off"));
        if (LanguageIndex == 0 && translated == 0) return;
        var previous = translated;
        translated = LanguageIndex;
        var old = previous != translated ? Catalog.Values.GroupBy(r => r[previous]).ToDictionary(g=>g.Key,g=>g.First()[0]) : null;
        string Map(string value) => L(old?.GetValueOrDefault(value,value) ?? value);
        void Localize(FrameworkElement element)
        {
            if (ToolTipService.GetToolTip(element) is string tip && Map(tip) != tip) ToolTipService.SetToolTip(element,Map(tip));
            if (AutomationProperties.GetName(element) is { Length: > 0 } name && Map(name) != name) AutomationProperties.SetName(element, Map(name));
            switch (element)
            {
                case NavigationViewItem { Content: string label } nav: nav.Content = Map(label); break;
                case TextBlock text when text.Name != "Heading" && !text.IsTextSelectionEnabled:
                    if (text.Text is string s && Map(s) != s) text.Text = Map(s);
                    break;
                case ToggleSwitch { Header: string h } toggle: toggle.Header = Map(h); break;
                case ButtonBase button when button.Content is string title: button.Content = Map(title); break;
                case TextBox box:
                    box.PlaceholderText = Map(box.PlaceholderText ?? "");
                    if (box.Header is string hBox) box.Header = Map(hBox);
                    break;
                case Slider { Header: string h } slider: slider.Header = Map(h); break;
                case Expander { Header: string h } expander: expander.Header = Map(h); break;
                case ComboBox combo:
                    if (combo.Header is string header) combo.Header = Map(header);
                    foreach (var item in combo.Items.OfType<ComboBoxItem>())
                        if (item.Content is string content) item.Content = Map(content);
                    break;
            }
        }
        foreach (var tab in Sidebar.MenuItems.Concat(Sidebar.FooterMenuItems).OfType<NavigationViewItem>()) Localize(tab);
        foreach (var panel in new FrameworkElement[] { Welcome, AddMore, Privacy, SettingsStack, QueuePage, ActivityPage,
            CompletionPage, Output, TransferPanel, Search, AdvancedStack, ShortcutsStack, SettingsHeader, HelpLabel, PreviewHeading, NewJobButton, ResetFilter, Summary, PreviewDragStatus, SelectionCommands, Master })
            foreach (var element in Elements(panel).ToArray()) Localize(element);
        if (current == null) Heading.Text = Map("Combine Drive ZIPs");
        foreach (var element in Elements(Review).OfType<ButtonBase>().Where(b => b.Tag == null)) Localize(element);
        void LocalizeMenu(IEnumerable<MenuFlyoutItemBase> items)
        {
            foreach (var entry in items)
                if (entry is MenuFlyoutSubItem sub)
                {
                    sub.Text = Map(sub.Text);
                    LocalizeMenu(sub.Items);
                }
                else if (entry is MenuFlyoutItem item) item.Text = Map(item.Text);
        }
        foreach (var group in collections)
            if (group.Tab.ContextFlyout is MenuFlyout context) LocalizeMenu(context.Items);
        foreach (var button in Elements(Review).OfType<DropDownButton>())
        {
            Localize(button);
            if (button.Flyout is MenuFlyout menu) LocalizeMenu(menu.Items);
        }
        DrawShortcuts();
        if (previous != translated) DrawToolRows();
        FilterSettings();
        Intro.Title = Map(Intro.Title);
        Intro.Message = Map(Intro.Message);
    }
}
