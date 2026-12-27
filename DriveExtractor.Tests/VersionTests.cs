using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DriveExtractor;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

// Small packages and a local copy of the GitHub API exercise the real Velopack downgrade code.
internal static class VersionTests
{
    private static void Check(bool success, string title)
    {
        if (!success) throw new Exception("Failed: " + title);
        Console.WriteLine("PASS  " + title);
    }

    public static async Task Run(string root)
    {
        var github = new LocalGitHub(Path.Combine(root, "github"));
        // The published tags of this repository have no v.
        github.Add("1.0", "1.0.0", false);
        github.Add("1.0.1", "1.0.1", false);
        github.Add("v1.2", "1.2.0", false);
        github.Add("v1.3-beta", "1.3.0-beta.1", true);
        int managers = 0;
        IVelopackLocator Locator(string version) => new TestVelopackLocator("DriveExtractor", version,
            Directory.CreateDirectory(Path.Combine(root, $"packages-{managers++}")).FullName, root, root, Path.Combine(root, "Update.exe"), "win");
        async Task<string?> Latest(string from, bool beta) => (await new UpdateManager(new ReleaseSource(github, beta), locator: Locator(from))
            .CheckForUpdatesAsync())?.TargetFullRelease.Version.ToString();
        Check(await Latest("1.0.1", false) == "1.2.0" && await Latest("1.2.0", false) == null && await Latest("1.2.0", true) == "1.3.0-beta.1" &&
            await Latest("1.3.0-beta.1", false) == null, "Prereleases stay on their own channel and leaving it does not downgrade");

        var json = github.Releases(
            new { tag_name = "v0.1", draft = false, prerelease = false, published_at = "2025-12-01T00:00:00Z", body = (string?)null, assets = new[] { new { name = "Setup.exe" } } },
            new { tag_name = "v9.0", draft = true, prerelease = false, published_at = (string?)null, body = "", assets = Array.Empty<object>() });
        var versions = await ReleaseCatalog.List(_ => Task.FromResult(json));
        Check(versions.Select(v => v.Version.ToString()).SequenceEqual(["1.3.0-beta.1", "1.2.0", "1.0.1", "1.0.0", "0.1.0"]) &&
            versions[0].Prerelease && versions[^1] is { Installable: false, Notes: "" } && versions.Take(4).All(v => v.Installable),
            "List every published version, newest first, without drafts");

        var many = Enumerable.Range(0, 130).Select(i => new { tag_name = $"0.{i}", draft = false, prerelease = false,
            published_at = "2025-01-01T00:00:00Z", body = "", assets = Array.Empty<object>() }).ToArray();
        Check((await ReleaseCatalog.List(page => Task.FromResult(JsonSerializer.Serialize(many.Skip((page - 1) * 100).Take(100))))).Length == 130,
            "Read more than one page of GitHub releases");

        foreach (var tag in new[] { "1.0.1", "1.0" })
        {
            var target = versions.Single(v => v.Tag == tag);
            if (await ReleaseCatalog.Find(target, default, github, Locator("1.2.0")) is not var (manager, update)) throw new Exception("Rollback not found.");
            await manager.DownloadUpdatesAsync(update);
            github.Damage = true;
            if (await ReleaseCatalog.Find(target, default, github, Locator("1.2.0")) is not var (second, broken)) throw new Exception("Rollback not found.");
            bool rejected = false;
            try { await second.DownloadUpdatesAsync(broken); }
            catch (Exception) { rejected = true; }
            github.Damage = false;
            Check(update.IsDowngrade && update.TargetFullRelease.Version == target.Version && rejected,
                $"Download exactly version {target.Version} for rollback and reject a damaged package");
        }
    }

    private sealed class LocalGitHub(string folder) : IFileDownloader
    {
        private const string Prefix = ReleaseSource.Repository + "/releases/download/";
        private readonly List<object> releases = [];
        public bool Damage { get; set; }

        public void Add(string tag, string version, bool prerelease)
        {
            var path = Directory.CreateDirectory(Path.Combine(folder, tag)).FullName;
            var name = $"DriveExtractor-{version}-full.nupkg";
            var file = Path.Combine(path, name);
            using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("DriveExtractor.nuspec").Open());
                writer.Write("<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd\"><metadata><id>DriveExtractor</id>" +
                    $"<version>{version}</version><title>Test</title><description>Test</description><authors>Test</authors><channel>win</channel><mainExe>DriveExtractor.exe</mainExe></metadata></package>");
            }
            var bytes = File.ReadAllBytes(file);
            File.WriteAllText(Path.Combine(path, "releases.win.json"), JsonSerializer.Serialize(new { Assets = new[] { new
            {
                PackageId = "DriveExtractor", Version = version, Type = "Full", FileName = name, Size = bytes.Length,
                SHA1 = Convert.ToHexString(SHA1.HashData(bytes)), SHA256 = Convert.ToHexString(SHA256.HashData(bytes))
            } } }));
            releases.Insert(0, new { name = tag, tag_name = tag, draft = false, prerelease, published_at = $"2026-01-0{releases.Count + 1}T00:00:00Z", body = "Notes",
                assets = new[] { "releases.win.json", name }.Select(n => new { name = n, url = Prefix + tag + "/" + n, browser_download_url = Prefix + tag + "/" + n }).ToArray() });
        }

        public string Releases(params object[] extra) => JsonSerializer.Serialize(releases.Concat(extra));

        // Velopack may append query parameters to feed addresses.
        private string Local(string url) => Path.Combine(folder, url.Split('?')[0][Prefix.Length..].Replace('/', Path.DirectorySeparatorChar));

        public async Task<string> DownloadString(string url, IDictionary<string, string>? headers, double timeout) =>
            url.StartsWith("https://api.github.com/") ? Releases() : await File.ReadAllTextAsync(Local(url));

        public async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers, double timeout) =>
            Encoding.UTF8.GetBytes(await DownloadString(url, headers, timeout));

        public Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers, double timeout, CancellationToken token)
        {
            var bytes = File.ReadAllBytes(Local(url));
            if (Damage) bytes[^1] ^= 1;
            File.WriteAllBytes(targetFile, bytes);
            progress(100);
            return Task.CompletedTask;
        }
    }
}
