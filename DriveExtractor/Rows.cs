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
        var size = $"{value:0.#} {units[i]}";
        // Keeps the number in front of its unit and the rest of the line right to left. WinUI ignores isolates.
        return Localizer.RightToLeft ? "\u200f\u202a" + size + "\u202c\u200f" : size;
    }

    public static string Amount(int count, string noun) => $"{count:N0} {Localizer.L(count == 1 ? noun : noun + "s")}";
}

public sealed class SourceRow(Archive archive, int index, bool compact = false)
{
    public Thickness Spacing => new(0, compact ? 3 : 10, 0, compact ? 3 : 10);
    public SolidColorBrush Color => Badge(index);
    public SolidColorBrush BadgeText => Contrast(System.Drawing.SystemColors.HighlightText, Colors.White);
    internal static SolidColorBrush Contrast(System.Drawing.Color system, Windows.UI.Color fallback) =>
        new(System.Windows.Forms.SystemInformation.HighContrast
            ? ColorHelper.FromArgb(255, system.R, system.G, system.B) : fallback);
    internal static SolidColorBrush Badge(int index)
    {
        uint[] palette = [0x005B9E, 0x7142A1, 0x006954, 0xA13D17, 0x8B256B, 0x374C85];
        uint c = index < 0 ? 0x465269 : palette[index % palette.Length];
        return Contrast(System.Drawing.SystemColors.Highlight,
            ColorHelper.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c));
    }
    public string Label => $"ZIP {index + 1}";
    public string RemoveTip => Localizer.L("Remove from preview");
    public string Name => archive.Name;
    public string Path => archive.Path;
    public string Detail => $"{Format.Amount(archive.FileCount, "file")}   ·   {Format.Size(archive.Size)}";
}

public sealed class TreeRow(Node node, int depth, bool open, IReadOnlyList<Archive> archives, bool? check, bool compact = false)
{
    public bool? Checked => check;
    public double RowHeight => compact ? 26 : 36;
    public Node Item => node;
    public string OpenId => $"Open:{node.RelativePath}";
    public string CheckId => $"Select:{node.RelativePath}";
    public string EditId => $"Edit:{node.RelativePath}";
    public string EditTip => Localizer.L("Rename, move or exclude this item (F2)");
    public Thickness Indent => new(Math.Min(depth, 6) * 15, 0, 0, 0);
    public string Name => node.IsFolder ? $"{node.Name}  ({node.FileCount:N0})" : node.Name + (node.Renamed ? "  ↪" : "");
    public SolidColorBrush BadgeText => SourceRow.Contrast(System.Drawing.SystemColors.HighlightText, Colors.White);
    public SolidColorBrush SourceColor => SourceRow.Badge(node.Sources.Count == 1 ? node.Sources.Min : -1);
    public string Glyph => node.IsFolder ? "\uE8B7" : Path.GetExtension(node.Name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".heic" => "\uEB9F",
        ".mp4" or ".mov" or ".avi" => "\uE714",
        ".wav" or ".mp3" or ".flac" => "\uE8D6",
        ".pdf" => "\uEA90",
        _ => "\uE7C3"
    };
    public SolidColorBrush IconBrush => SourceRow.Contrast(System.Drawing.SystemColors.WindowText, node.IsFolder
        ? ColorHelper.FromArgb(255, 224, 153, 27) : ColorHelper.FromArgb(255, 83, 146, 215));
    public string Chevron => node.Children.Count == 0 ? "" : open ? "\uE70D" : "\uE76C";
    public string Source => node.Sources.Count > 3 ? $"{node.Sources.Count} ZIPs"
        : "ZIP " + string.Join(", ", node.Sources.Select(i => i + 1));
    public string Size => Format.Size(node.Bytes);
    public string Detail => node.RelativePath + (node.Renamed ? "\n" + Localizer.L($"Originally {node.Entry!.Original}") : "") +
        "\n" + string.Join("\n", node.Sources.Select(i => $"ZIP {i + 1}   {archives[i].Name}"));
}
