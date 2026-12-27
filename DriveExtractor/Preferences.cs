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
    // New profiles start simplified. Existing settings files keep the full interface.
    public static Preferences Fresh => new() { Simple = true };
    public bool IncludeSubfolders { get; init; } = true;
    public PreviewMode Preview { get; init; }
    public string? OutputDirectory { get; init; }
    public bool PreserveDates { get; init; } = true;
    public bool OpenWhenDone { get; init; }
    public AppTheme Theme { get; init; }
    public bool GroupDownloads { get; init; } = true;
    public bool WatchDownloads { get; init; }
    public bool Notifications { get; init; }
    public bool OfferCleanup { get; init; }
    public int Workers { get; init; } = 1;
    public string Exclusions { get; init; } = "";
    public bool RestoreJobs { get; init; } = true;
    public bool VerifyOutput { get; init; }
    public bool ContinueOnError { get; init; }
    public bool PreventSleep { get; init; } = true;
    public bool Tray { get; init; }
    public bool JumpList { get; init; }
    public bool Dutch { get; init; }
    public bool IntroSeen { get; init; }
    public int CleanupHours { get; init; }
    public bool Simple { get; init; }
    public bool Compact { get; init; }
    public bool HideSources { get; init; }
    public bool Battery { get; init; }
    public bool Reconnect { get; init; } = true;
    public bool Beta { get; init; }
    public string Language { get; init; } = "en";
    public int ParallelJobs { get; init; } = 1;
    public int Profile { get; init; }
    public bool PhotoDates { get; init; }
    public bool Mica { get; init; } = true;
    public bool Accent { get; init; }
    public string KeyBindings { get; init; } = "";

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
            if (value == null || value.Workers is not (1 or 2 or 4 or 8) || value.Exclusions == null ||
                value.ParallelJobs is < 1 or > 4 || value.Profile is < 0 or > 2 || !Localizer.Codes.Contains(value.Language) ||
                !Enum.IsDefined(value.Preview) || !Enum.IsDefined(value.Theme) || value.CleanupHours is not (0 or 1 or 24 or 168) || !Shortcuts.Valid(value.KeyBindings) ||
                (value.OutputDirectory is string folder &&
                 (!Path.IsPathFullyQualified(folder) || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0)))
                throw new JsonException("Invalid preference value.");
            return value;
        }
        catch (FileNotFoundException) { return Fresh; }
        catch (DirectoryNotFoundException) { return Fresh; }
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
