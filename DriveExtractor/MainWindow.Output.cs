using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private List<string> warningDetails = [];
    private async void DestinationHelp(object sender, RoutedEventArgs e)
    {
        await Dialog("Destination",
            "Browse selects the parent of a new folder or the folder to merge into. Use the gear to name a new folder and manage presets.\n\n" +
            "Keep both adds a number to conflicting names. Skip leaves existing files untouched. Replace if newer compares modification dates. Replace if different compares file contents.");
    }
    private sealed record Preset(string Name, Conflict Policy, bool ReadBack, bool Nested, string? Folder);
    private async void JobOptions(object sender, RoutedEventArgs e)
    {
        if (!Available || current is not { } group || locked.Contains(group)) return;
        try
        {
            var path = Local("presets");
            var presets = File.Exists(path) ? Records.Read<List<Preset>>(path) : [];
            var folder = new TextBox { Header = L("New folder name"), Text = group.FolderName, MaxLength = 255 };
            AutomationProperties.SetAutomationId(folder, "FolderName");
            var policy = new ComboBox { Header = L("Destination rule"), ItemsSource = MergeChoice.Items.Cast<ComboBoxItem>().Select(c => c.Content.ToString()).ToList(),
                SelectedIndex = (int)group.Policy };
            var read = new CheckBox { Content = L("Read back and verify extracted files"), IsChecked = group.ReadBack };
            var nested = new CheckBox { Content = L("Unpack embedded ZIPs one level and keep them"), IsChecked = group.Nested };
            var location = new TextBlock { Text = group.OutputOverride ?? L("Use default destination"), TextWrapping = TextWrapping.Wrap };
            string? parent = group.OutputOverride;
            var list = new ComboBox { Header = L("Load preset"), ItemsSource = presets.Select(p => p.Name).ToList(),
                PlaceholderText = L("Choose a preset"), IsEnabled = presets.Count > 0 };
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedIndex < 0) return;
                var preset = presets[list.SelectedIndex];
                policy.SelectedIndex = (int)preset.Policy;
                read.IsChecked = preset.ReadBack;
                nested.IsChecked = preset.Nested;
                parent = preset.Folder;
                location.Text = parent ?? L("Use default destination");
            };
            var name = new TextBox { Header = L("Save these options as a preset (optional)") };
            var dates = new CheckBox { Content = L("Restore Google Photos dates from JSON"), IsChecked = group.PhotoDates };
            var priority = new ComboBox { Header = L("Priority"), ItemsSource = new[] { L("Low"), L("Normal"), L("High") }, SelectedIndex = group.Priority + 1 };
            var panel = new StackPanel { Spacing = 8, Children = { list, folder, policy, location, read, nested, dates, priority, name } };
            if (await Ask("Job options", panel, "Apply") != ContentDialogResult.Primary) return;
            if (Archive.InvalidName(folder.Text)) throw new InvalidDataException("Choose a valid Windows folder name.");
            if (nested.IsChecked == true && policy.SelectedIndex != 0) throw new InvalidDataException("Embedded ZIP extraction requires a new folder.");
            if (!string.IsNullOrWhiteSpace(name.Text))
            {
                presets.RemoveAll(p => string.Equals(p.Name, name.Text.Trim(), StringComparison.OrdinalIgnoreCase));
                presets.Add(new(name.Text.Trim(), (Conflict)policy.SelectedIndex, read.IsChecked == true, nested.IsChecked == true, parent));
                Records.Save(path, presets);
            }
            group.FolderName = folder.Text;
            group.Priority = priority.SelectedIndex - 1;
            group.PhotoDates = dates.IsChecked == true;
            group.Policy = (Conflict)policy.SelectedIndex;
            group.OutputOverride = parent;
            group.ReadBack = read.IsChecked == true;
            group.Nested = nested.IsChecked == true;
            MergeChoice.SelectedIndex = policy.SelectedIndex;
            MarkPending(group);
            UpdateDestination();
        }
        catch (Exception ex) { await Dialog("Job options", ex.Message); }
    }

    private async void StripClicked(object sender, RoutedEventArgs e) => await Change(plan.StripWrapper);

    private async void ReviewWarnings(object sender, RoutedEventArgs e)
    {
        var groups = new StackPanel { Spacing = 6 };
        foreach (var warning in warningDetails)
        {
            string category = warning == plan.GapWarning ? "Missing parts" :
                warning.StartsWith("Name conflicts") ? "Name conflicts" :
                warning.StartsWith("Adjusted") ? "Windows paths" : warning.EndsWith("excluded.") ? "Excluded files" : "Archive size and structure";
            groups.Children.Add(new Expander
            {
                Header = category, IsExpanded = true, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
            });
        }
        if (await Ask("Review warnings", groups, "Find missing parts") == ContentDialogResult.Primary) FindParts(sender, e);
    }

    private async void FindParts(object sender, RoutedEventArgs e)
    {
        if (!Available || current == null) return;
        try
        {
            var group = current;
            var candidates = await Task.Run(() => Extractor.MissingParts(group.Originals,
                Downloads().Select(f => f.FullName)).ToArray());
            if (candidates.Length == 0) await Dialog("Missing parts", "No additional matching parts were found in Downloads.");
            else if (current == group && await Dialog("Found parts in Downloads", string.Join("\n", candidates), "Import"))
                await Import(candidates);
        }
        catch (Exception ex) { await Dialog("Downloads unavailable", ex.Message); }
    }

    private async void CompareClicked(object sender, RoutedEventArgs e)
    {
        if (!Available || current == null) return;
        try
        {
            if (await PickFolder("Compare here") is not string folder) return;
            var work = current.Selected;
            await Run("Comparing output", true, async token =>
            {
                var differences = await Task.Run(() => Extractor.Compare(work, folder, token).ToArray());
                await Ask("Output comparison", new ListView { ItemsSource = differences.Select(L).ToArray(), Height = 350 }, "");
            });
        }
        catch (Exception ex) { await Dialog("Comparison failed", ex.Message); }
    }

    private async void ExportZip(object sender, RoutedEventArgs e)
    {
        if (!Available || current == null) return;
        try
        {
            if (await PickFolder("Save ZIP here") is not string parent) return;
            var target = Extractor.NextDestination(parent, Archive.Repair(current.FolderName + ".zip"));
            var work = current.Selected;
            await Run("Creating combined ZIP", true, async token =>
            {
                await Task.Run(() => Extractor.CombineZip(work, target, token));
                await Dialog("ZIP created", target);
            });
        }
        catch (Exception ex) { await Dialog("Could not export ZIP", ex.Message); }
    }

    private async void BeforeAfter(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        var rows = History.Create(current.Originals, plan, "", null, "Preview").Rows.Where(r => r.Original != "")
            .Select(r => $"{Path.GetFileName(r.Source)} · {r.Original}\n→ {(r.Output.Length == 0 ? L("Excluded") : r.Output)}");
        await Ask("Original and output paths", new ListView { Height = 360, ItemsSource = rows.ToArray() }, "");
    }

    private async void RestoreItems(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        var original = MergePlan.Create(current.Originals);
        var activeItems = Recipe.Capture(plan);
        var included = activeItems.Items.Select(i => (i.Source, i.Index)).ToHashSet();
        var excluded = Recipe.Capture(original).Items.Where(i => i.Index >= 0 && !included.Contains((i.Source, i.Index))).ToList();
        if (excluded.Count == 0) { await Dialog("Excluded files", "No files are excluded."); return; }
        var view = new ListView { Height = 340, Opacity = .8, SelectionMode = ListViewSelectionMode.Multiple,
            ItemsSource = excluded.Select((item, index) => $"{index + 1}. ZIP {item.Source + 1} · {item.Path}").ToList() };
        var answer = await Ask("Excluded files", view, "Restore selected", "Restore all");
        if (answer == ContentDialogResult.None) return;
        var restored = answer == ContentDialogResult.Secondary ? excluded :
            excluded.Where((_, i) => view.SelectedRanges.Any(range => i >= range.FirstIndex && i <= range.LastIndex)).ToList();
        if (restored.Count > 0) await Change(() => (activeItems with { Items = [.. activeItems.Items, .. restored] }).Build(current.Originals));
    }
}
