using DriveExtractor.Core;

namespace DriveExtractor;

// Counts launches that never reached a working window, to offer the previous version after a bad update.
internal sealed record LaunchRecord(string Version, string? Previous, int Failures)
{
    public static LaunchRecord Next(LaunchRecord? last, string version) => last == null ? new(version, null, 1) :
        last.Version == version ? last with { Failures = last.Failures + 1 } :
        new(version, System.Version.Parse(last.Version) < System.Version.Parse(version) ? last.Version : null, 1);

    // This launch counts as a failure until it succeeds, so two earlier attempts must have failed.
    public bool OfferRollback => Failures > 2 && Previous != null;
    public LaunchRecord Healthy() => this with { Failures = 0 };

    public static LaunchRecord Begin(string path, string version)
    {
        LaunchRecord? last = null;
        try { if (File.Exists(path)) last = Records.Read<LaunchRecord>(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        var next = Next(last, version);
        try { Records.Save(path, next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return next;
    }
}
