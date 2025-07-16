using System.IO;
using System.Net.Http;
using System.Text.Json;
using Voblauncher.UI.Models;

namespace Voblauncher.UI.Services;

public class GithubBuildService
{
    private readonly HttpClient _client;
    private readonly string _owner;
    private readonly string _repo;

    public GithubBuildService(string owner, string repo)
    {
        _owner = owner;
        _repo = repo;

        _client = new HttpClient
        {
            BaseAddress = new Uri("https://api.github.com/"),
        };
        
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("VobLauncher/1.0");
    }

    public async Task<IReadOnlyCollection<BuildModel>> ListBuildVersionsAsync()
    {
        var response = await _client.GetAsync($"repos/{_owner}/{_repo}/releases");
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return json.RootElement.EnumerateArray()
            .Select(release => new BuildModel
            {
                Version = new Version(release.GetProperty("tag_name").GetString() ?? "0.0.0"),
                DownloadUrl = new Uri(
                    release
                        .GetProperty("assets")
                        .EnumerateArray()
                        .FirstOrDefault(x => x
                            .GetProperty("name")
                            .GetString()?
                            .Equals("Build.zip", StringComparison.Ordinal) ?? false)
                        .GetProperty("browser_download_url").GetString() ?? string.Empty)
            })
            .ToList();
    }

    public async Task<Stream> DownloadBuildAsync(Uri fileUrl)
    {
        return await _client.GetStreamAsync(fileUrl);
    }
}
