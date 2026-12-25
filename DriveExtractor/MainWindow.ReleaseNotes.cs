using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private string CurrentVersion => ReleaseNotes.DisplayVersion(
        updates.CurrentVersion?.ToString() ?? typeof(App).Assembly.GetName().Version!.ToString(3));

    private List<ReleaseNotes> GetReleaseNotes()
    {
        var current = CurrentVersion;
        List<ReleaseNotes> notes = [];
        var update = pending ?? availableUpdate?.TargetFullRelease;
        if (update != null)
            notes.Add(new(ReleaseNotes.DisplayVersion(update.Version.ToString()), update.NotesMarkdown ?? ""));

        try
        {
            string history = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "versions.md"));
            notes.AddRange(ReleaseNotes.ReadHistory(history, current));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        if (!notes.Any(n => n.Version == current))
            notes.Insert(update == null ? 0 : 1, new(current, ""));
        return notes;
    }

    private async void ShowReleaseNotes(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        dialogOpen = true;
        try
        {
            var notes = GetReleaseNotes();
            var selector = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(selector, "Release version");
            string current = CurrentVersion;
            foreach (var note in notes)
            {
                string label = note.Version == current ? "  ·  Current version"
                    : note == notes[0] ? "  ·  Available update" : "";
                selector.Items.Add($"Version {note.Version}{label}");
            }
            var body = new ScrollViewer
            {
                MaxHeight = Math.Clamp(Root.ActualHeight - 315, 160, 490),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(0, 0, 12, 0)
            };
            var content = new StackPanel { Spacing = 16, Width = 444 };
            if (notes.Count > 1) content.Children.Add(selector);
            content.Children.Add(body);
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Title = notes.Count > 1 ? "Release notes" : $"Release notes  ·  Version {current}",
                Content = content,
                CloseButtonText = "Close"
            };
            void DisplaySelection()
            {
                if (selector.SelectedIndex < 0) return;
                var markdown = notes[selector.SelectedIndex].Markdown;
                bool hasNotes = !string.IsNullOrWhiteSpace(markdown);
                try
                {
                    body.Content = MarkdownView.Render(hasNotes ? markdown : "There are no release notes for this version.");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                    body.Content = new TextBlock { Text = markdown, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                }
                body.ChangeView(null, 0, null, true);
            }

            selector.SelectedIndex = 0;
            DisplaySelection();
            selector.SelectionChanged += (_, _) => DisplaySelection();
            await dialog.ShowAsync();
        }
        finally { dialogOpen = false; }
    }
}
