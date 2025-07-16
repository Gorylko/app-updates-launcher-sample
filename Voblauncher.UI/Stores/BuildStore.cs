using System.IO;
using System.IO.Compression;

namespace Voblauncher.UI.Stores
{
    public class BuildStore
    {
        public async Task StoreAsync(Stream file, Version version)
        {
            var versionDir = Path.Combine("Downloads", version.ToString());

            if (!Directory.Exists(versionDir))
            {
                Directory.CreateDirectory(versionDir);
            }

            var zipPath = Path.Combine(versionDir, "Build.zip");

            await using (var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
            {
                await file.CopyToAsync(fileStream);
            }

            var extractDir = Path.Combine(versionDir, "Game");
            if (Directory.Exists(extractDir))
            {
                Directory.Delete(extractDir, true);
            }

            ZipFile.ExtractToDirectory(zipPath, extractDir);

            File.Delete(zipPath);
        }
    }
}
