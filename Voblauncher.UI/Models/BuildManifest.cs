using System.Text.Json.Serialization;
namespace Voblauncher.UI.Models;

public sealed class BuildManifest
{
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("files")] public List<ManifestFile>? Files { get; set; }
}

public sealed class ManifestFile
{
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
}
