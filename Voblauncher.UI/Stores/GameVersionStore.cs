using System.IO;

namespace Voblauncher.UI.Stores
{
    public class GameVersionStore
    {
        private const string VersionFile = "app_version.txt";

        public async Task SaveVersion(Version version)
        {
            await File.WriteAllTextAsync(VersionFile, version.ToString());
        }

        public async ValueTask<Version?> GetInstalledVersionAsync()
        {
            if (!File.Exists(VersionFile))
            {
                return null;
            }

            var versionString = await File.ReadAllTextAsync(VersionFile);
            if (Version.TryParse(versionString, out var version))
            {
                return version;
            }
            else
            {
                return null;
            }
        }
    }

}
