using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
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
        using var response = await Client.SendAsync(request);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"GitHub sign-in failed ({(int)response.StatusCode}). Check your account and credentials.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        return document.RootElement.GetProperty("login").GetString() ?? throw new InvalidOperationException("GitHub did not return an account name.");
    }
    public async Task<BuildModel> LatestAsync(string token)
    {
        using var request = Request(new Uri("https://api.github.com/repos/Gorylko/sample-unity-app/releases?per_page=100"), token, "application/vnd.github+json");
        using var response = await Client.SendAsync(request);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"GitHub returned {(int)response.StatusCode}. Check your token and repository invitation.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString();
            if (tag == null || !tag.StartsWith("playtest-", StringComparison.Ordinal)) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != "Build.zip" || asset.GetProperty("state").GetString() != "uploaded") continue;
                var id = asset.GetProperty("id").GetInt64();
                var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                return new BuildModel(id, tag, new Uri($"https://api.github.com/repos/Gorylko/sample-unity-app/releases/assets/{id}"), asset.GetProperty("size").GetInt64(), digest);
            }
        }
        throw new InvalidOperationException("No published release containing Build.zip was found.");
    }
    public async Task DownloadAsync(BuildModel build, string token, string path, IProgress<double> progress)
    {
        using var request = Request(build.AssetApiUrl, token, "application/octet-stream");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Download failed: GitHub returned {(int)response.StatusCode}.");
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = new System.IO.FileStream(path, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None, 131072, true);
        var buffer = new byte[131072]; long total = 0; int count;
        while ((count = await input.ReadAsync(buffer)) > 0) { await output.WriteAsync(buffer.AsMemory(0,count)); total += count; if (build.Size > 0) progress.Report(Math.Min(100, total * 100d / build.Size)); }
        if (total != build.Size) throw new InvalidOperationException("The download was incomplete. Please retry.");
    }
}
