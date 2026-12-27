using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Voblauncher.UI.Models;
using Voblauncher.UI.Services;
using Voblauncher.UI.Stores;

var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "VobLauncherTests"));
var sandbox = Path.GetFullPath(Path.Combine(parent, Guid.NewGuid().ToString("N")));
if (!sandbox.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new Exception("Invalid test directory");
var testRoot = Path.Combine(sandbox, "primary");
var old = Path.Combine(testRoot, "versions", "1");
Directory.CreateDirectory(old);
var same = RandomNumberGenerator.GetBytes(6 * 1024 * 1024);
var updated = RandomNumberGenerator.GetBytes(16000);
File.WriteAllBytes(Path.Combine(old, "Game.exe"), Encoding.UTF8.GetBytes("same-game"));
File.WriteAllBytes(Path.Combine(old, "same.bin"), same);
File.WriteAllText(Path.Combine(old, "changed.bin"), "old");
File.WriteAllText(Path.Combine(old, "removed.bin"), "old extra");
File.WriteAllText(Path.Combine(testRoot, "installed.json"), JsonSerializer.Serialize(new BuildStore.Installed(1,"old")));
var contents = new Dictionary<string, byte[]> { ["Game.exe"] = Encoding.UTF8.GetBytes("same-game"), ["same.bin"] = same, ["changed.bin"] = updated };
byte[] zipBytes;
using (var mem = new MemoryStream())
{
    using (var zip = new ZipArchive(mem, ZipArchiveMode.Create, true))
        foreach (var (name, data) in contents) { var entry = zip.CreateEntry(name, CompressionLevel.Optimal); using var stream = entry.Open(); stream.Write(data); }
    zipBytes = mem.ToArray();
}
string Digest(byte[] bytes) => "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
byte[] Manifest(bool bad) => JsonSerializer.SerializeToUtf8Bytes(new {
    version = 1,
    files = contents.Select(pair => new { path = pair.Key, size = pair.Value.Length,
        sha256 = bad && pair.Key == "changed.bin" ? new string('0',64) : Convert.ToHexString(SHA256.HashData(pair.Value)).ToLowerInvariant() }).ToArray()
});
var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
using var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
long bytesServed = 0;
bool ranges = true;
byte[] manifest = Manifest(false);
var server = Task.Run(async () => {
    while (listener.IsListening)
    {
        HttpListenerContext context;
        try { context = await listener.GetContextAsync(); } catch (HttpListenerException) { break; } catch (ObjectDisposedException) { break; }
        try {
            var bytes = context.Request.Url!.AbsolutePath == "/manifest" ? manifest : zipBytes;
            var range = context.Request.Headers["Range"];
            int begin = 0, end = bytes.Length - 1;
            if (range != null && ranges && bytes == zipBytes)
            {
                var parts = range["bytes=".Length..].Split('-');
                begin = int.Parse(parts[0]); end = int.Parse(parts[1]);
                context.Response.StatusCode = 206;
                context.Response.Headers.Add("Content-Range", $"bytes {begin}-{end}/{bytes.Length}");
            }
            var count = end - begin + 1;
            context.Response.ContentLength64 = count;
            await context.Response.OutputStream.WriteAsync(bytes.AsMemory(begin,count));
            if (bytes == zipBytes) Interlocked.Add(ref bytesServed, count);
        } catch (HttpListenerException) { /* Client closed a full response when range requests were refused. */ }
        catch (IOException) { /* Client closed a full response when range requests were refused. */ }
        finally { context.Response.Close(); }
    }
});
var zipUrl = new Uri($"http://127.0.0.1:{port}/archive");
var manifestUrl = new Uri($"http://127.0.0.1:{port}/manifest");
BuildModel Build(long id, byte[] m) => new(id,"test-"+id,zipUrl,zipBytes.Length,Digest(zipBytes),new ReleaseAsset(manifestUrl,m.Length,Digest(m)));
var store = new BuildStore(testRoot); var service = new GithubBuildService(); var progress = new ProgressLog();
await store.InstallAsync(Build(2, manifest),"test",service,progress);
if (store.GetInstalled()?.Id != 2 || !File.ReadAllBytes(Path.Combine(testRoot,"versions","2","same.bin")).SequenceEqual(same) ||
    !File.ReadAllBytes(Path.Combine(testRoot,"versions","2","changed.bin")).SequenceEqual(updated) ||
    File.Exists(Path.Combine(testRoot,"versions","2","removed.bin"))) throw new Exception("Incremental result mismatch");
if (Directory.Exists(old)) throw new Exception("Previous build was not removed after updating");
if (bytesServed >= zipBytes.Length * 0.75) throw new Exception($"Incremental download too large: {bytesServed}/{zipBytes.Length}");
if (progress.Updates[0] != new DownloadProgress(0, 0, null) ||
    progress.Updates[^1] != new DownloadProgress(100, bytesServed, null) ||
    !progress.Updates.Any(update => update.Percent < 100 && update.DownloadedBytes > 0) ||
    progress.Updates.Any(update => update.TotalBytes != null))
    throw new Exception("Incremental progress did not report the bytes fetched by range requests");
Console.WriteLine($"PASS incremental install: downloaded {bytesServed} of {zipBytes.Length} archive bytes");

manifest = Manifest(true);
try { await store.InstallAsync(Build(3,manifest),"test",service,progress); throw new Exception("Corrupt manifest unexpectedly installed"); }
catch (InvalidOperationException ex) when (ex.Message.Contains("integrity")) { }
if (store.GetInstalled()?.Id != 2) throw new Exception("Failed install changed active version");
Console.WriteLine("PASS corrupt file preserves previous version");

manifest = Manifest(false);
File.WriteAllText(Path.Combine(testRoot,"versions","2","changed.bin"),"damaged");
await store.InstallAsync(Build(2,manifest),"test",service,progress);
var repaired = store.GetInstalled();
if (repaired?.Id != 2 || repaired.Folder == null ||
    !File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(store.GetExecutable(repaired))!,"changed.bin")).SequenceEqual(updated) ||
    Directory.Exists(Path.Combine(testRoot,"versions","2")))
    throw new Exception("Repair did not replace the previous directory");
Console.WriteLine("PASS repair of existing version removes the previous directory");
try { JsonSerializer.Deserialize<LegacyInstalled>(File.ReadAllText(Path.Combine(testRoot,"installed.json"))); throw new Exception("Legacy client accepted a new-format repair marker"); }
catch (JsonException) { }
Console.WriteLine("PASS old launchers fail safely after repair");

manifest = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, files = new[] { new { path = "../outside", size = 1, sha256 = new string('0',64) } } });
try { await store.InstallAsync(Build(3,manifest),"test",service,progress); throw new Exception("Unsafe path unexpectedly installed"); }
catch (InvalidOperationException ex) when (ex.Message.Contains("invalid file entry")) { }
if (store.GetInstalled()?.Folder != repaired.Folder) throw new Exception("Invalid path changed the active version");
Console.WriteLine("PASS unsafe manifest paths are rejected");

ranges = false; manifest = Manifest(false); bytesServed = 0;
progress.Updates.Clear();
await store.InstallAsync(Build(4,manifest),"test",service,progress);
if (store.GetInstalled()?.Id != 4) throw new Exception("Full download fallback failed");
if (!progress.Updates.Contains(new DownloadProgress(0, 0, zipBytes.Length)) ||
    progress.Updates[^1] != new DownloadProgress(100, zipBytes.Length, zipBytes.Length))
    throw new Exception("Full download fallback did not report the archive size");
Console.WriteLine("PASS full archive fallback for server without range support");

var legacyRoot = Path.Combine(sandbox, "legacy");
var legacyStore = new BuildStore(legacyRoot);
await legacyStore.InstallAsync(Build(5,manifest) with { Manifest = null },"test",service,progress);
if (legacyStore.GetInstalled()?.Id != 5) throw new Exception("Legacy archive install failed");
Console.WriteLine("PASS legacy release without manifest");

manifest = Manifest(false);
var missingDigest = Build(6,manifest) with { Manifest = new ReleaseAsset(manifestUrl,manifest.Length,null) };
await store.InstallAsync(missingDigest,"test",service,progress);
if (store.GetInstalled()?.Id != 6) throw new Exception("Missing manifest digest fallback failed");
Console.WriteLine("PASS fallback when manifest digest is unavailable");

manifest = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Manifest(false)).Replace("\"version\":1","\"version\":2"));
await store.InstallAsync(Build(7,manifest),"test",service,progress);
if (store.GetInstalled()?.Id != 7) throw new Exception("Unsupported manifest version fallback failed");
Console.WriteLine("PASS fallback for future manifest version");

listener.Stop(); await server;
Directory.Delete(sandbox, true);

public record LegacyInstalled(long Id, string Tag);

sealed class ProgressLog : IProgress<DownloadProgress>
{
    public List<DownloadProgress> Updates { get; } = [];
    public void Report(DownloadProgress value) => Updates.Add(value);
}
