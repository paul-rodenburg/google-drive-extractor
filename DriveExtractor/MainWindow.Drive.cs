using DriveExtractor.Core;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Util.Store;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using System.Text.Json;
using Windows.System;
using DriveParts = DriveExtractor.Core.Downloads;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private sealed class SessionStore : IDataStore
    {
        public Task ClearAsync() => Task.CompletedTask;
        public Task DeleteAsync<T>(string key) => Task.CompletedTask;
        public Task<T> GetAsync<T>(string key) => Task.FromResult(default(T)!);
        public Task StoreAsync<T>(string key, T value) => Task.CompletedTask;
    }

    private async Task<string?> PickJson()
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".json");
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async void CloudClicked(object sender, RoutedEventArgs e)
    {
        if (!Available) return;
        try
        {
            if (!await Dialog("Download from Google Drive",
                "Select a Google OAuth Desktop client JSON file for a project with the Drive API enabled. Your browser will ask for read-only access. The app keeps the access token in memory for this session only.", "Choose JSON…")) return;
            if (await PickJson() is not string path) return;
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            var installed = doc.RootElement.GetProperty("installed");
            var secrets = new ClientSecrets { ClientId = installed.GetProperty("client_id").GetString(),
                ClientSecret = installed.GetProperty("client_secret").GetString() };
            using var http = new HttpClient();
            DriveClient? client = null;
            List<DriveItem> items = [];
            await Run("Connecting to Google Drive", true, async token =>
            {
                var user = await GoogleWebAuthorizationBroker.AuthorizeAsync(
                    new GoogleAuthorizationCodeFlow.Initializer { ClientSecrets = secrets },
                    new[] { "https://www.googleapis.com/auth/drive.readonly" }, "session", true, token, new SessionStore());
                client = new DriveClient(http, ct => user.GetAccessTokenForRequestAsync(null, ct));
                items = await client.List("root", token);
            });
            if (client == null || closeOnCancel) return;
            var history = new Stack<(string Title, List<DriveItem> Items)>();
            string title = L("My Drive");
            while (!closeOnCancel)
            {
                var link = new TextBox { PlaceholderText = "Or paste a Drive link or ID" };
                var list = new ListView { ItemsSource = items, SelectionMode = ListViewSelectionMode.Multiple, Height = 275 };
                var panel = new StackPanel { Spacing = 6, Children = { link, list,
                    new TextBlock { Text = "Check items to download. Open one folder to browse it, or open with nothing checked to go back.", TextWrapping = TextWrapping.Wrap } } };
                var choice = await Ask(title, panel, "Download", "Open / Back");
                if (choice == ContentDialogResult.None) return;
                var selection = list.SelectedItems.Cast<DriveItem>().ToList();
                if (link.Text.Trim().Length != 0)
                {
                    selection.Clear();
                    await Run("Reading Drive link", true, async ct => selection.Add(await client.Get(link.Text.Trim(), ct)));
                    if (selection.Count == 0) continue;
                }
                if (choice == ContentDialogResult.Secondary)
                {
                    if (selection.Count == 0 && history.TryPop(out var previous)) (title, items) = previous;
                    else if (selection is [{ Folder: true } folder])
                        await Run("Opening folder", true, async ct =>
                        {
                            var children = await client.List(folder.Id, ct);
                            history.Push((title, items));
                            (title, items) = (folder.Name, children);
                        });
                    continue;
                }
                if (selection.Count == 0 || await PickFolder("Download here") is not string parent) continue;
                await Run("Downloading from Drive", true, async ct =>
                {
                    var result = await client.Download(selection, parent, new Progress<string>(p => Status.Text = p), ct);
                    string message = result.Target + (result.Skipped.Count == 0 ? "" :
                        $"\n\n{result.Skipped.Count} items could not be downloaded\n" + string.Join("\n", result.Skipped));
                    if (await Dialog("Download complete", message, "Open folder")) await Launcher.LaunchFolderPathAsync(result.Target);
                });
                return;
            }
        }
        catch (Exception ex) { await Dialog("Google Drive", ex.Message); }
    }

    private async void AlbumsClicked(object sender, RoutedEventArgs e)
    {
        if (current == null || !Available) return;
        await Run("Reading Takeout albums", true, async ct =>
        {
            var next = await Task.Run(() => DriveParts.Albums(plan, ct));
            await Change(() => next);
        });
    }

    private static string[] Neighbors(Archive[] archives)
    {
        var folders = archives.Select(a => Path.GetDirectoryName(a.Path)!).Distinct(StringComparer.OrdinalIgnoreCase);
        var candidates = folders.SelectMany(dir =>
        {
            try { return Directory.GetFiles(dir, "*.zip"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        });
        return Extractor.MissingParts(archives, candidates).Where(p => !DriveParts.Busy(p)).ToArray();
    }

    private async void PartsClicked(object sender, RoutedEventArgs e)
    {
        if (!Available || current is not { } group) return;
        bool find = false;
        await Run("Checking download set", true, async ct =>
        {
            var progress = new Progress<string>(p => Status.Text = p);
            var parts = await Task.Run(() => DriveParts.Inspect(group.Originals, ct, progress), ct);
            var tiles = new GridView { MaxHeight = 300, SelectionMode = ListViewSelectionMode.None };
            foreach (var part in parts) tiles.Items.Add(PartTile(part));
            string summary = string.Join("   ", parts.GroupBy(p => p.State).OrderBy(g => g.Key).Select(g => $"{L(PartLook(g.Key).Label)} {g.Count()}"));
            bool missing = parts.Any(p => p.State is PartState.Missing or PartState.Available);
            var panel = new StackPanel { Spacing = 10, Children = { new TextBlock { Text = summary, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                tiles, new TextBlock { Text = "Google does not state how many parts a download has. Check there that you have the last one.", TextWrapping = TextWrapping.Wrap, Opacity = .75 } } };
            find = await Ask("Download set · checked parts", panel, missing ? "Find missing parts" : "") == ContentDialogResult.Primary;
        });
        if (!find || current != group || !Available) return;
        var nearby = await Task.Run(() => Neighbors(group.Originals));
        if (nearby.Length > 0) await Import(nearby); else FindParts(sender, e);
    }

    private static (string Glyph, string Label, uint Color) PartLook(PartState state) => state switch
    {
        PartState.Complete => ("\uE73E", "Complete", 0x3A9B52), PartState.Available => ("\uE710", "Not added", 0x2B88D8),
        PartState.Downloading => ("\uE896", "Downloading", 0x2B88D8), PartState.Damaged => ("\uE783", "Damaged", 0xD9483B),
        _ => ("\uE9CE", "Missing", 0xC27C0E)
    };

    private static Border PartTile(PartStatus part)
    {
        var (glyph, label, c) = PartLook(part.State);
        var color = SourceRow.Contrast(System.Drawing.SystemColors.WindowText,
            Microsoft.UI.ColorHelper.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c));
        var tile = new Border
        {
            Width = 118, Height = 86, CornerRadius = new CornerRadius(8), BorderBrush = color, BorderThickness = new Thickness(1.5), Padding = new Thickness(6),
            Child = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children =
            {
                new FontIcon { Glyph = glyph, Foreground = color, FontSize = 18 },
                new TextBlock { Text = part.Label, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                new TextBlock { Text = L(label), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 }
            }}
        };
        ToolTipService.SetToolTip(tile, L(part.Detail));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, $"{part.Label} · {L(label)}");
        return tile;
    }
}
