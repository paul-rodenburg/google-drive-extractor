using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DriveExtractor.Core;

public record DriveShortcut(string TargetId, string TargetMimeType);
public record DriveDownload(string Target, IReadOnlyList<string> Skipped);
public sealed class DriveException(HttpStatusCode status) :
    IOException($"Drive returned {(int)status}. Check permission, export size and quota.")
{
    public HttpStatusCode Status => status;
}

public record DriveItem(string Id, string Name, string MimeType, DateTimeOffset? ModifiedTime, DriveShortcut? ShortcutDetails = null)
{
    public bool Folder => (ShortcutDetails?.TargetMimeType ?? MimeType) == "application/vnd.google-apps.folder";
    public override string ToString() => Folder ? "📁  " + Name : Name;
}

public sealed class DriveClient(HttpClient http, Func<CancellationToken, Task<string>> access)
{
    const string Api = "https://www.googleapis.com/drive/v3/files";
    const string Fields = "id,name,mimeType,modifiedTime,shortcutDetails(targetId,targetMimeType)";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly Dictionary<string, (string Extension, string Format)> Formats = new()
    {
        ["document"] = (".docx","application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
        ["spreadsheet"] = (".xlsx","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        ["presentation"] = (".pptx","application/vnd.openxmlformats-officedocument.presentationml.presentation"),
        ["drawing"] = (".pdf","application/pdf")
    };

    public static string ParseId(string value)
    {
        var match = Regex.Match(value.Trim(), @"^(?:https://(?:drive|docs)\.google\.com/(?:[^?#]*?/)?(?:folders/|d/|open\?id=))?([a-zA-Z0-9_-]+)(?:[/?#].*)?$");
        if (!match.Success || (!value.StartsWith("https://") && match.Groups[1].Value != value.Trim()))
            throw new InvalidDataException("Enter a Drive link or file ID.");
        return match.Groups[1].Value;
    }

    async Task<HttpResponseMessage> Send(string url, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await access(token));
            var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (result.IsSuccessStatusCode) return result;
            var status = result.StatusCode;
            result.Dispose();
            if (attempt == 3 || status != HttpStatusCode.TooManyRequests && (int)status < 500) throw new DriveException(status);
            await Task.Delay(TimeSpan.FromSeconds(1 << attempt), token);
        }
    }

    public async Task<DriveItem> Get(string id, CancellationToken token)
    {
        using var response = await Send($"{Api}/{ParseId(id)}?supportsAllDrives=true&fields={Fields}", token);
        return JsonSerializer.Deserialize<DriveItem>(await response.Content.ReadAsStringAsync(token), Json)
            ?? throw new InvalidDataException("No Drive metadata.");
    }

    public async Task<List<DriveItem>> List(string parent, CancellationToken token)
    {
        var items = new List<DriveItem>();
        string query = Uri.EscapeDataString($"'{ParseId(parent)}' in parents and trashed=false");
        string? page = null;
        do
        {
            using var response = await Send($"{Api}?q={query}&pageSize=1000&supportsAllDrives=true&includeItemsFromAllDrives=true&fields=nextPageToken,files({Fields})" +
                (page == null ? "" : "&pageToken=" + Uri.EscapeDataString(page)), token);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            items.AddRange(doc.RootElement.GetProperty("files").Deserialize<DriveItem[]>(Json)!);
            page = doc.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
        } while (!string.IsNullOrEmpty(page));
        return items.OrderByDescending(x => x.Folder).ThenBy(x => x.Name).ToList();
    }

    public async Task<DriveDownload> Download(IEnumerable<DriveItem> selection, string parent, IProgress<string>? progress, CancellationToken token)
    {
        string target = Extractor.NextDestination(parent, "Google Drive");
        string stage = Path.Combine(parent, ".drive-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var skipped = new List<string>();
        int saved = 0;
        // One inaccessible or unsupported item must not discard the rest of a long download.
        async Task Visit(DriveItem item, string folder, string[] parents)
        {
            try { await Save(item, folder, parents); }
            catch (Exception ex) when (ex is InvalidDataException or DriveException { Status: HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
            {
                skipped.Add($"{Path.GetRelativePath(stage, Path.Combine(folder, Archive.Repair(item.Name)))} — {ex.Message}");
            }
        }
        async Task Save(DriveItem item, string folder, string[] parents)
        {
            token.ThrowIfCancellationRequested();
            if (parents.Length > 100) throw new InvalidDataException("Too many nested Drive folders.");
            if (item.ShortcutDetails is { } shortcut) item = await Get(shortcut.TargetId, token) with { Name = item.Name };
            if (parents.Contains(item.Id)) throw new InvalidDataException("This shortcut points to a folder that contains it.");
            string name = item.Name;
            string url = Api + "/" + ParseId(item.Id);
            const string google = "application/vnd.google-apps.";
            if (!item.Folder && item.MimeType.StartsWith(google, StringComparison.Ordinal))
            {
                if (!Formats.TryGetValue(item.MimeType[google.Length..], out var export))
                    throw new InvalidDataException("Google does not offer a download for this file type.");
                name += export.Extension;
                url += "/export?mimeType=" + Uri.EscapeDataString(export.Format);
            }
            else url += "?alt=media&supportsAllDrives=true";
            string path = Extractor.NextDestination(folder, Archive.Repair(name));
            progress?.Report(Path.GetRelativePath(stage, path));
            if (item.Folder)
            {
                Directory.CreateDirectory(path);
                foreach (var child in await List(item.Id, token)) await Visit(child, path, [.. parents, item.Id]);
            }
            else
            {
                using var response = await Send(url, token);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
                await response.Content.CopyToAsync(output, token);
                saved++;
            }
            if (item.ModifiedTime.HasValue) File.SetLastWriteTimeUtc(path, item.ModifiedTime.Value.UtcDateTime);
        }
        try
        {
            foreach (var item in selection) await Visit(item, stage, []);
            if (saved == 0 && skipped.Count > 0) throw new IOException(string.Join("\n", skipped));
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
            return new(target, skipped);
        }
        catch { if (Directory.Exists(stage)) Directory.Delete(stage, true); throw; }
    }
}
