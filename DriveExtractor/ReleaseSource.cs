using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace DriveExtractor;

internal sealed class NoReleasesException : Exception;

internal sealed class ReleaseSource(IFileDownloader? downloader = null)
    : GithubSource(Repository, accessToken: null, prerelease: false, downloader: downloader)
{
    public const string Repository = "https://github.com/paul-rodenburg/google-drive-extractor";

    public override async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId,
        string channel, Guid? stagingId, VelopackAsset? latestLocalRelease)
    {
        var feed = await base.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease);
        // An empty repository is different from a published, up-to-date installation.
        feed.Assets = feed.Assets.Where(a => a.PackageId == "DriveExtractor" && !a.Version.IsPrerelease).ToArray();
        if (!feed.Assets.Any(a => a.Type == VelopackAssetType.Full)) throw new NoReleasesException();
        return feed;
    }
}
