using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Voblauncher.UI.Models;
namespace Voblauncher.UI.Stores;
public sealed class BuildStore
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VobLauncher");
    private static string Marker => Path.Combine(Root, "installed.json");
    public record Installed(long Id, string Tag);
    public Installed? GetInstalled()
    {
        try { var value = JsonSerializer.Deserialize<Installed>(File.ReadAllText(Marker)); return value != null && File.Exists(Executable(value.Id)) ? value : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    public static string Executable(long id) => Path.Combine(Root, "versions", id.ToString(), "Game.exe");
    public async Task InstallAsync(BuildModel build, string token, Services.GithubBuildService service, IProgress<double> progress)
    {
        Directory.CreateDirectory(Root); var versions = Path.Combine(Root, "versions"); Directory.CreateDirectory(versions);
        var temp = Path.Combine(Root, "download-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
        try
        {
            var zip = Path.Combine(temp, "Build.zip"); await service.DownloadAsync(build, token, zip, progress);
            if (build.Digest != null && build.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                await using var file = File.OpenRead(zip); var hash = Convert.ToHexString(await SHA256.HashDataAsync(file));
                if (!hash.Equals(build.Digest[7..], StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Downloaded archive failed its SHA-256 integrity check.");
            }
            var unpack = Path.Combine(temp, "game");
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, unpack));
            if (!File.Exists(Path.Combine(unpack, "Game.exe"))) throw new InvalidOperationException("Build.zip does not contain Game.exe at its root.");
            var target = Path.Combine(versions, build.Id.ToString());
            if (!Directory.Exists(target)) Directory.Move(unpack, target);
            else if (!File.Exists(Path.Combine(target, "Game.exe"))) throw new InvalidOperationException("Existing installation is incomplete. Remove its folder before retrying.");
            var markerTemp = Path.Combine(Root, "installed-" + Guid.NewGuid().ToString("N") + ".json");
            await File.WriteAllTextAsync(markerTemp, JsonSerializer.Serialize(new Installed(build.Id, build.Tag)));
            File.Move(markerTemp, Marker, true);
        }
        finally { try { Directory.Delete(temp, true); } catch (IOException) { } }
    }
}
