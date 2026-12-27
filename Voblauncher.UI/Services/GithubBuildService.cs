using System.Net.Http;
using System.IO;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Security.Cryptography;
using System.Diagnostics;
using Voblauncher.UI.Models;
namespace Voblauncher.UI.Services;
public sealed class GithubBuildService
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(30) };
    private static HttpRequestMessage Request(Uri uri, string token, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("VobLauncher/2.0");
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return request;
    }
    public async Task<string> GetUserAsync(string token)
    {
        using var request = Request(new Uri("https://api.github.com/user"), token, "application/vnd.github+json");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await Client.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"GitHub sign-in failed ({(int)response.StatusCode}). Check your account and credentials.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        return document.RootElement.GetProperty("login").GetString() ?? throw new InvalidOperationException("GitHub did not return an account name.");
    }
    public async Task<BuildModel> LatestAsync(string token)
    {
        using var request = Request(new Uri("https://api.github.com/repos/Gorylko/sample-unity-app/releases?per_page=100"), token, "application/vnd.github+json");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await Client.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"GitHub returned {(int)response.StatusCode}. Check your token and repository invitation.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString();
            if (tag == null || !tag.StartsWith("playtest-", StringComparison.Ordinal)) continue;
            BuildModel? build = null;
            ReleaseAsset? manifest = null;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString();
                if ((name != "Build.zip" && name != "Files.json") || asset.GetProperty("state").GetString() != "uploaded") continue;
                var id = asset.GetProperty("id").GetInt64();
                var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                var url = new Uri($"https://api.github.com/repos/Gorylko/sample-unity-app/releases/assets/{id}");
                var size = asset.GetProperty("size").GetInt64();
                if (name == "Build.zip") build = new BuildModel(id, tag, url, size, digest);
                else manifest = new ReleaseAsset(url, size, digest);
            }
            if (build != null) return build with { Manifest = manifest };
        }
        throw new InvalidOperationException("No published release containing Build.zip was found.");
    }
    public async Task<BuildManifest> ReadManifestAsync(ReleaseAsset asset, string token)
    {
        const long maxBytes = 16 * 1024 * 1024;
        if (asset.Size <= 0 || asset.Size > maxBytes || asset.Digest == null || !asset.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            throw new ManifestUnavailableException("The update manifest is missing a valid size or SHA-256 digest.");
        using var request = Request(asset.ApiUrl, token, "application/octet-stream");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync();
        using var buffer = new System.IO.MemoryStream();
        var chunk = new byte[81920]; int read;
        while ((read = await ReadWithTimeoutAsync(input, chunk)) != 0)
        {
            if (buffer.Length + read > asset.Size) throw new InvalidOperationException("The update manifest is too large.");
            await buffer.WriteAsync(chunk.AsMemory(0, read));
        }
        if (buffer.Length != asset.Size || !Convert.ToHexString(SHA256.HashData(buffer.ToArray())).Equals(asset.Digest[7..], StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The update manifest failed its integrity check.");
        return JsonSerializer.Deserialize<BuildManifest>(buffer.ToArray()) ?? throw new InvalidOperationException("The update manifest is empty.");
    }

    internal static byte[] FetchRange(Uri url, string token, long start, long end, long total)
    {
        using var request = Request(url, token, "application/octet-stream");
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start, end);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var response = Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).GetAwaiter().GetResult();
        if (response.StatusCode == System.Net.HttpStatusCode.OK)
            throw new RangeNotSupportedException("The release server does not support partial downloads.");
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != System.Net.HttpStatusCode.PartialContent)
            throw new InvalidOperationException("The server returned an unexpected response to a partial download.");
        var range = response.Content.Headers.ContentRange;
        if (range == null || range.From != start || range.To != end || range.Length != total)
            throw new InvalidOperationException("The server returned an unexpected download range.");
        using var input = response.Content.ReadAsStreamAsync(timeout.Token).GetAwaiter().GetResult();
        var bytes = new byte[checked((int)(end - start + 1))];
        var offset = 0;
        while (offset < bytes.Length)
        {
            var read = input.ReadAsync(bytes.AsMemory(offset), timeout.Token).AsTask().GetAwaiter().GetResult();
            if (read == 0) throw new EndOfStreamException("The download range was incomplete.");
            offset += read;
        }
        return bytes;
    }
    public async Task DownloadAsync(BuildModel build, string token, string path, IProgress<DownloadProgress> progress)
    {
        progress.Report(new DownloadProgress(0, 0, build.Size));
        using var request = Request(build.AssetApiUrl, token, "application/octet-stream");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Download failed: GitHub returned {(int)response.StatusCode}.");
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = new System.IO.FileStream(path, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None, 131072, true);
        var buffer = new byte[131072];
        long total = 0;
        int count;
        var reportTimer = Stopwatch.StartNew();
        while ((count = await ReadWithTimeoutAsync(input, buffer)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, count));
            total += count;
            if (reportTimer.ElapsedMilliseconds < 100 || build.Size <= 0) continue;

            var percent = (int)Math.Min(100, total * 100d / build.Size);
            progress.Report(new DownloadProgress(percent, total, build.Size));
            reportTimer.Restart();
        }
        if (total != build.Size) throw new InvalidOperationException("The download was incomplete. Please retry.");
        progress.Report(new DownloadProgress(100, total, build.Size));
    }
    private static async Task<int> ReadWithTimeoutAsync(System.IO.Stream input, byte[] buffer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        return await input.ReadAsync(buffer.AsMemory(), timeout.Token);
    }
}
internal sealed class ManifestUnavailableException(string message) : Exception(message);
