namespace Voblauncher.UI.Models;
public sealed record ReleaseAsset(Uri ApiUrl, long Size, string? Digest);
public sealed record BuildModel(long Id, string Tag, Uri AssetApiUrl, long Size, string? Digest, ReleaseAsset? Manifest = null);
