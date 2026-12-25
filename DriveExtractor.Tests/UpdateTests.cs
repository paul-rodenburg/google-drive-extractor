using System.Text;
using System.Text.Json;
using DriveExtractor;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

internal static class UpdateTests
{
    // Use real Velopack packages and GitHub source parsing, with all HTTP requests served locally.
    public static async Task Verify(string releases, string root)
    {
        const string feedName = "releases.win.json";
        var feed = VelopackAssetFeed.FromJson(File.ReadAllText(Path.Combine(releases, feedName)));
        var full = feed.Assets.Single(a => a.Type == VelopackAssetType.Full);
        var history = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "versions.md"));
        string version = ReleaseNotes.DisplayVersion(full.Version.ToString());
        var expected = ReleaseNotes.ReadHistory(history, version).Single(n => n.Version == version).Markdown;
        var copy = File.ReadAllText(Path.Combine(releases, $"DriveExtractor-{full.Version}-notes.md"));
        if (string.IsNullOrWhiteSpace(expected) || copy != expected) throw new Exception("Incorrect GitHub notes export.");
        Console.WriteLine("PASS  GitHub Markdown matches the version's section in versions.md");
        var http = new LocalGitHub(releases, [feedName, full.FileName]);
        var source = new ReleaseSource(http);
        UpdateManager Manager(string version)
        {
            var cache = Directory.CreateDirectory(Path.Combine(root, version));
            var locator = new TestVelopackLocator("DriveExtractor", version, cache.FullName,
                root, root, Path.Combine(root, "Update.exe"), "win");
            return new UpdateManager(source, locator: locator);
        }
        var previous = Manager("0.0.1");
        http.Empty = true;
        try
        {
            await previous.CheckForUpdatesAsync();
            throw new Exception("Empty repository reported a valid release.");
        }
        catch (NoReleasesException) { Console.WriteLine("PASS  Empty repository"); }
        http.Empty = false;
        var update = await previous.CheckForUpdatesAsync();
        if (update?.TargetFullRelease.FileName != full.FileName) throw new Exception("Update not detected.");
        if (update.TargetFullRelease.NotesMarkdown?.Trim().ReplaceLineEndings() != expected.ReplaceLineEndings())
            throw new Exception("Release notes unavailable before download.");
        Console.WriteLine("PASS  Update includes Markdown before downloading the package");
        Console.WriteLine($"PASS  Found version {full.Version} from an older installation");
        await previous.DownloadUpdatesAsync(update);
        if (previous.UpdatePendingRestart?.Version != full.Version) throw new Exception("Update not staged.");
        if (previous.UpdatePendingRestart?.NotesMarkdown?.Trim().ReplaceLineEndings() != expected.ReplaceLineEndings())
            throw new Exception("Staged update lost the release notes.");
        Console.WriteLine("PASS  Pending update retains Markdown");
        Console.WriteLine("PASS  Downloaded, verified and staged update for restart");
        if (await Manager(full.Version.ToString()).CheckForUpdatesAsync() != null)
            throw new Exception("Same version offered as an update.");
        Console.WriteLine("PASS  Latest version does not update again");
    }

    private sealed class LocalGitHub(string releases, string[] files) : IFileDownloader
    {
        public bool Empty { get; set; }
        private const string Prefix = ReleaseSource.Repository + "/releases/download/v-test/";

        private string AssetPath(string url) => Path.Combine(releases, files.Single(f => url == Prefix + f));

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers, double timeout)
        {
            if (url.StartsWith("https://api.github.com/repos/paul-rodenburg/google-drive-extractor/releases"))
            {
                if (Empty) return Task.FromResult("[]");
                return Task.FromResult(JsonSerializer.Serialize(new[] { new
                {
                    name = "Test release", prerelease = false, published_at = "2026-01-01T00:00:00Z",
                    assets = files.Select(name => new { name, browser_download_url = Prefix + name })
                }}));
            }
            return File.ReadAllTextAsync(AssetPath(url));
        }

        public async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers, double timeout) =>
            Encoding.UTF8.GetBytes(await DownloadString(url, headers, timeout));

        public Task DownloadFile(string url, string targetFile, Action<int> progress,
            IDictionary<string, string>? headers, double timeout, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            File.Copy(AssetPath(url), targetFile);
            progress(100);
            return Task.CompletedTask;
        }
    }
}
