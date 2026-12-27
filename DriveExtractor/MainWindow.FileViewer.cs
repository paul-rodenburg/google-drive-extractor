using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private async Task ShowFile(TreeRow row)
    {
        var node = row.Item;
        string extension = Path.GetExtension(node.Name).ToLowerInvariant();
        bool text = extension is ".txt" or ".csv" or ".json" or ".md" or ".xml" or ".log" or ".html" or ".cs" or ".yaml";
        bool image = extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".heic" or ".tiff";
        string info = $"{row.Detail}\n{row.Size}";
        if (node.Entry == null || !(text || image || extension == ".pdf"))
        {
            await Dialog(row.Name, info, raw: true);
            return;
        }

        DialogOpen = true;
        try
        {
            var source = plan.Archives[node.Sources.Single()];
            var bytes = await Task.Run(() => Extractor.ReadPreview(source, node.Entry, (text ? 1 : 32) * 1024 * 1024));
            using var stream = new MemoryStream(bytes);
            if (text)
            {
                using var reader = new StreamReader(stream);
                await Dialog(row.Name, $"{info}\n\n{reader.ReadToEnd()}", raw: true);
                return;
            }

            var pageImage = new Image { MaxHeight = 315 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(pageImage, "PreviewImage");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pageImage, node.Name);
            var panel = new StackPanel { Spacing = 8, Children =
                { new TextBlock { Text = info, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Tag = Raw }, pageImage } };
            using var random = stream.AsRandomAccessStream();
            if (image)
            {
                var bitmap = new BitmapImage { DecodePixelWidth = 1024 };
                await bitmap.SetSourceAsync(random);
                pageImage.Source = bitmap;
                await Ask(node.Name, panel, "");
                return;
            }

            var pdf = await PdfDocument.LoadFromStreamAsync(random);
            uint index = 0;
            while (true)
            {
                using var page = pdf.GetPage(index);
                using var output = new InMemoryRandomAccessStream();
                double scale = 1200 / Math.Max(page.Size.Width, page.Size.Height);
                await page.RenderToStreamAsync(output, new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                    DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale)
                });
                output.Seek(0);
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(output);
                pageImage.Source = bitmap;
                var action = await Ask($"{node.Name} · {index + 1}/{pdf.PageCount}", panel,
                    index + 1 < pdf.PageCount ? "Next" : "", index > 0 ? "Previous" : "");
                if (action == ContentDialogResult.None) break;
                index = action == ContentDialogResult.Primary ? index + 1 : index - 1;
                DialogOpen = true;
            }
        }
        catch (Exception ex) { await Dialog("Preview unavailable", $"{ex.Message}\n\n{info}"); }
        finally { DialogOpen = false; }
    }
}
