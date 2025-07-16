namespace Voblauncher.UI.Models
{
    public record BuildModel
    {
        public required Uri DownloadUrl { get; init; }

        public required Version Version { get; init; }
    }
}
