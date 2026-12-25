using System.Text.Json;
using System.Text.Json.Serialization;
using DriveExtractor.Core;

namespace DriveExtractor;

[JsonConverter(typeof(JsonStringEnumConverter<PreviewMode>))]
internal enum PreviewMode { Automatic, Collapsed, Expanded }

[JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
internal enum AppTheme { System, Light, Dark }

internal sealed record Preferences
{
    public bool IncludeSubfolders { get; init; } = true;
    public PreviewMode Preview { get; init; }
    public string? OutputDirectory { get; init; }
    public bool PreserveDates { get; init; } = true;
    public bool OpenWhenDone { get; init; }
    public AppTheme Theme { get; init; }

    public IEnumerable<Node> ExpandedFolders(MergePlan plan) => Preview switch
    {
        PreviewMode.Collapsed => [],
        PreviewMode.Expanded => plan.Folders.Where(n => n.Children.Count > 0),
        _ => plan.Root.Children.Where(n => n.Children.Count > 0).Take(3)
    };

    public string DestinationParent(string firstZip, string? overrideFolder) =>
        overrideFolder ?? OutputDirectory ?? Path.GetDirectoryName(firstZip)!;

    public static Preferences Load(string path)
    {
        try
        {
            var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path));
            if (value == null || !Enum.IsDefined(value.Preview) || !Enum.IsDefined(value.Theme) ||
                (value.OutputDirectory is string folder &&
                 (!Path.IsPathFullyQualified(folder) || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0)))
                throw new JsonException("Invalid preference value.");
            return value;
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
