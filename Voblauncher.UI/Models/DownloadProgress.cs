namespace Voblauncher.UI.Models;

public readonly record struct DownloadProgress(int Percent, long DownloadedBytes, long? TotalBytes);
