using System.Diagnostics;
using System.IO;
using System.Windows;
using Voblauncher.UI.Models;
using Voblauncher.UI.Services;
using Voblauncher.UI.Stores;

namespace Voblauncher.UI;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly GithubBuildService _buildService;
    private readonly GameVersionStore _gameVersionStore;
    private readonly BuildStore _buildStore;

    private IReadOnlyCollection<BuildModel> _builds;
    private Version? _installedVersion;

    public MainWindow()
    {
        _buildService = new GithubBuildService("Gorylko", "sample-unity-app");
        _gameVersionStore = new GameVersionStore();
        _buildStore = new BuildStore();

        InitializeComponent();
    }

    protected override async void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);

        await SyncVersionsAsync();
    }

    private async void CheckVersionsButton_Click(object sender, RoutedEventArgs e)
    {
        DownloadProgressBar.Value = 50;
        await SyncVersionsAsync();
        DownloadProgressBar.Value = 0;
    }
    
    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        var build = _builds.MaxBy(x => x.Version);
        if (build == null)
        {
            return;
        }

        DownloadProgressBar.Value = 0;
        StatusText.Text = $"Downloading {build.Version}...";

        var file = await _buildService.DownloadBuildAsync(build.DownloadUrl);
        DownloadProgressBar.Value = 60;
        await _buildStore.StoreAsync(file, build.Version);

        StatusText.Text = $"Downloaded {build.Version} ✔";

        await _gameVersionStore.SaveVersion(build.Version);

        await SyncVersionsAsync();
        VersionText.Text = $"Version: {build.Version}";
        DownloadProgressBar.Value = 0;
    }

    private async Task SyncVersionsAsync()
    {
        _builds = await _buildService.ListBuildVersionsAsync();

        _installedVersion = await _gameVersionStore.GetInstalledVersionAsync();
        if (_installedVersion != null)
        {
            VersionText.Text = $"Version: {_installedVersion}";
        }

        if (_builds.Any(x => x.Version > _installedVersion))
        {
            DownloadButton.Visibility = Visibility.Visible;
            LaunchGameButton.Visibility = Visibility.Collapsed;
            StatusText.Text = "New versions available!";
        }
        else
        {
            DownloadButton.Visibility = Visibility.Collapsed;
            LaunchGameButton.Visibility = Visibility.Visible;
            StatusText.Text = "You have the latest version.";
        }
    }

    private void LaunchGameButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_installedVersion == null)
        {
            MessageBox.Show("Please download a version first.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var gamePath = Path.Combine("Downloads", _installedVersion.ToString(), "Game", "Builds", "Gavkala1.0.exe");
        if (!File.Exists(gamePath))
        {
            MessageBox.Show("Game executable not found.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        Process.Start(gamePath);
    }
}
