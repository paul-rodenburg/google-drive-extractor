using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI;

namespace DriveExtractor;

internal static class Format
{
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
        double value = bytes;
        int i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return $"{value:0.#} {units[i]}";
    }

    public static string Amount(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";
}

public sealed class SourceRow(Archive archive, int index)
{
    public string Label => $"ZIP {index + 1}";
    public string Name => archive.Name;
    public string Path => archive.Path;
    public string Detail => $"{Format.Amount(archive.FileCount, "file")}   ·   {Format.Size(archive.Size)}";
}

public sealed class TreeRow(Node node, int depth, bool open, IReadOnlyList<Archive> archives)
{
    public Node Item => node;
    public Thickness Indent => new(Math.Min(depth, 6) * 15, 0, 0, 0);
    public string Name => node.Name;
    public string Glyph => node.IsFolder ? "\uE8B7" : Path.GetExtension(Name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".heic" => "\uEB9F",
        ".mp4" or ".mov" or ".avi" => "\uE714",
        ".wav" or ".mp3" or ".flac" => "\uE8D6",
        ".pdf" => "\uEA90",
        _ => "\uE7C3"
    };
    public SolidColorBrush IconBrush => new(node.IsFolder
        ? ColorHelper.FromArgb(255, 224, 153, 27) : ColorHelper.FromArgb(255, 83, 146, 215));
    public string Chevron => node.Children.Count == 0 ? "" : open ? "\uE70D" : "\uE76C";
    public string Source => node.Sources.Count > 3 ? $"{node.Sources.Count} ZIPs"
        : "ZIP " + string.Join(", ", node.Sources.Select(i => i + 1));
    public string Size => Format.Size(node.Bytes);
    public string Detail => node.RelativePath + (node.Renamed ? $"\nOriginally {node.Entry!.Original}" : "") +
        "\n" + string.Join("\n", node.Sources.Select(i => $"ZIP {i + 1}   {archives[i].Name}"));
}
