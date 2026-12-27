using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Voblauncher.UI.Models;
using Voblauncher.UI.Services;
namespace Voblauncher.UI.Stores;

public sealed class BuildStore
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VobLauncher");
    private readonly string root;
    public BuildStore(string? root = null) { this.root = root ?? Root; }
    private string Marker => Path.Combine(root, "installed.json");
    public record Installed([property: System.Text.Json.Serialization.JsonNumberHandling(System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString)] long Id, string Tag, string? Folder = null);
    public Installed? GetInstalled()
    {
        try { var value = JsonSerializer.Deserialize<Installed>(File.ReadAllText(Marker)); return value != null && IsValidFolder(value) && File.Exists(GetExecutable(value)) ? value : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    public static string Executable(long id) => ExecutableAt(Root, id);
    private static string ExecutableAt(string location, long id) => Path.Combine(location, "versions", id.ToString(), "Game.exe");
    private static bool IsValidFolder(Installed value)
    {
        if (value.Id <= 0) return false;
        if (value.Folder == null) return true;
        var prefix = value.Id.ToString() + "-";
        return value.Folder.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(value.Folder[prefix.Length..], "N", out _);
    }
    public string GetExecutable(Installed value)
    {
        if (!IsValidFolder(value)) throw new InvalidOperationException("The installed version metadata is invalid.");
        return Path.Combine(root, "versions", value.Folder ?? value.Id.ToString(), "Game.exe");
    }

    public async Task InstallAsync(BuildModel build, string token, GithubBuildService service, IProgress<DownloadProgress> progress)
    {
        Directory.CreateDirectory(root);
        var versions = Path.Combine(root, "versions"); Directory.CreateDirectory(versions);
        var temp = Path.Combine(root, "download-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
        try
        {
            var unpack = Path.Combine(temp, "game");
            var previous = GetInstalled();
            if (previous != null && build.Manifest != null)
            {
                try
                {
                    var manifest = await service.ReadManifestAsync(build.Manifest, token);
                    if (manifest.Version != 1) throw new ManifestUnavailableException("Unsupported update manifest version.");
                    await Task.Run(() => InstallIncremental(build, token, manifest, Path.GetDirectoryName(GetExecutable(previous))!, unpack, progress));
                }
                catch (Exception ex) when (ex is ManifestUnavailableException || ex is RangeNotSupportedException || ex is InvalidDataException { InnerException: RangeNotSupportedException })
                {
                    if (build.Digest == null || !build.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("A verified full archive is required for this fallback.");
                    if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
                    await InstallArchiveAsync(build, token, service, temp, unpack, progress);
                }
            }
            else await InstallArchiveAsync(build, token, service, temp, unpack, progress);

            if (!File.Exists(Path.Combine(unpack, "Game.exe"))) throw new InvalidOperationException("The build does not contain Game.exe at its root.");
            string? folder = null;
            var target = Path.Combine(versions, build.Id.ToString());
            if (Directory.Exists(target))
            {
                folder = build.Id + "-" + Guid.NewGuid().ToString("N");
                target = Path.Combine(versions, folder);
            }
            Directory.Move(unpack, target);
            var markerTemp = Path.Combine(root, "installed-" + Guid.NewGuid().ToString("N") + ".json");
            // Legacy launchers ignore Folder; encode Id as a string for this case so
            // they fail closed instead of launching the stale original directory.
            var marker = folder == null
                ? JsonSerializer.Serialize(new Installed(build.Id, build.Tag))
                : JsonSerializer.Serialize(new { Id = build.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Tag = build.Tag, Folder = folder });
            await File.WriteAllTextAsync(markerTemp, marker);
            File.Move(markerTemp, Marker, true);

            if (previous != null)
            {
                var previousDirectory = Path.GetDirectoryName(GetExecutable(previous))!;
                try { Directory.Delete(previousDirectory, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        finally { try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private static async Task InstallArchiveAsync(BuildModel build, string token, GithubBuildService service, string temp, string unpack, IProgress<DownloadProgress> progress)
    {
        var zip = Path.Combine(temp, "Build.zip"); await service.DownloadAsync(build, token, zip, progress);
        if (build.Digest != null && build.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            await using var file = File.OpenRead(zip); var hash = Convert.ToHexString(await SHA256.HashDataAsync(file));
            if (!hash.Equals(build.Digest[7..], StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Downloaded archive failed its SHA-256 integrity check.");
        }
        await Task.Run(() => ZipFile.ExtractToDirectory(zip, unpack));
    }

    private static void InstallIncremental(BuildModel build, string token, BuildManifest manifest, string previous, string unpack, IProgress<DownloadProgress> progress)
    {
        var files = manifest.Files;
        if (manifest.Version != 1 || files == null || files.Count == 0 || files.Count > 100000) throw new InvalidOperationException("Unsupported or empty update manifest.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file.Path == null || file.Path.Length == 0 || file.Path.Contains('\\') || file.Path.Contains(':') || file.Path.StartsWith('/') ||
                file.Path.Split('/').Any(part => part.Length == 0 || part == "." || part == ".." || part.EndsWith(' ') || part.EndsWith('.')) ||
                file.Size < 0 || file.Sha256 == null || file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit) || !paths.Add(file.Path))
                throw new InvalidOperationException("The update manifest contains an invalid file entry.");
        }
        if (!paths.Contains("Game.exe")) throw new InvalidOperationException("The update manifest does not contain Game.exe.");
        Directory.CreateDirectory(unpack);
        var download = new DownloadProgress(0, 0, null);
        progress.Report(download);
        using var remote = new RangeReadStream(build.AssetApiUrl, token, build.Size, downloadedBytes =>
        {
            download = download with { DownloadedBytes = downloadedBytes };
            progress.Report(download);
        });
        using var archive = new ZipArchive(remote, ZipArchiveMode.Read);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
            if (!entries.TryAdd(entry.FullName, entry)) throw new InvalidOperationException("The update archive has duplicate entries.");
        var done = 0;
        foreach (var file in files)
        {
            var relative = file.Path!;
            var target = Path.Combine(unpack, relative.Replace('/', Path.DirectorySeparatorChar));
            var source = Path.Combine(previous, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(source) && new FileInfo(source).Length == file.Size && HashFile(source).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(source, target);
                if (!HashFile(target).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("An installed file changed while preparing the update.");
            }
            else
            {
                if (!entries.TryGetValue(relative, out var entry) || entry.Length != file.Size) throw new InvalidOperationException("The update archive does not match its manifest.");
                using var input = entry.Open(); using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[131072]; long written = 0; int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    written += count; if (written > file.Size) throw new InvalidOperationException("An update file exceeded its expected size.");
                    hash.AppendData(buffer, 0, count); output.Write(buffer, 0, count);
                }
                if (written != file.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("An update file failed its SHA-256 integrity check.");
            }
            var percent = ++done * 100 / files.Count;
            if (percent != download.Percent)
            {
                download = download with { Percent = percent };
                progress.Report(download);
            }
        }
    }
    private static string HashFile(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
}
