using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Voblauncher.UI.Models;
using Voblauncher.UI.Services;
using Voblauncher.UI.Stores;
namespace Voblauncher.UI;
public partial class MainWindow : Window
{
    private readonly GithubBuildService service = new();
    private readonly BuildStore store = new();
    private BuildModel? latest;
    private string? token;
    private bool busy;

    public MainWindow()
    {
        InitializeComponent();
        RefreshInstalled();
        Busy(false);
        Loaded += async (_, _) => await ConnectCliAsync();
    }
    private void RefreshInstalled()
    {
        var installed = store.GetInstalled();
        VersionText.Text = installed == null ? "No game installed" : $"Installed: {installed.Tag}";
        LaunchGameButton.IsEnabled = !busy && installed != null;
    }
    private void Busy(bool value)
    {
        busy = value;
        LoginButton.IsEnabled = !value;
        TokenButton.IsEnabled = !value;
        TokenBox.IsEnabled = !value;
        CheckButton.IsEnabled = !value && token != null;
        DownloadButton.IsEnabled = !value && latest != null && token != null;
        LaunchGameButton.IsEnabled = !value && store.GetInstalled() != null;
    }
    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (token != null)
        {
            token = null; latest = null;
            LoginButton.Content = "Connect GitHub CLI";
            AccountText.Text = "Connect your GitHub CLI account to access private builds.";
            StatusText.Text = "Signed out of the launcher. GitHub CLI remains signed in.";
            Busy(false);
            return;
        }
        await ConnectCliAsync();
    }
    private async Task ConnectCliAsync()
    {
        if (busy) return;
        Busy(true);
        try
        {
            StatusText.Text = "Connecting to GitHub CLI…";
            var start = new ProcessStartInfo("gh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("auth"); start.ArgumentList.Add("token"); start.ArgumentList.Add("--hostname"); start.ArgumentList.Add("github.com");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start GitHub CLI.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } throw new InvalidOperationException("GitHub CLI took too long to respond."); }
            var value = (await stdout).Trim();
            await stderr;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("GitHub CLI is not signed in. Run 'gh auth login --web' and try again.");
            await ConnectAsync(value);
            await CheckLatestAsync();
        }
        catch (Win32Exception) { StatusText.Text = "GitHub CLI was not found. Install it, run 'gh auth login --web', then try again."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { Busy(false); }
    }
    private async void TokenButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TokenBox.Password)) { StatusText.Text = "Enter your GitHub token first."; return; }
        Busy(true);
        try { await ConnectAsync(TokenBox.Password.Trim()); TokenBox.Clear(); await CheckLatestAsync(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { Busy(false); }
    }
    private async Task ConnectAsync(string value)
    {
        var username = await service.GetUserAsync(value);
        token = value;
        latest = null;
        LoginButton.Content = "Disconnect";
        AccountText.Text = $"Connected as {username}";
        StatusText.Text = "Connected. Checking for updates…";
    }
    private async void CheckVersionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (token == null) { StatusText.Text = "Connect GitHub first."; return; }
        Busy(true);
        try { await CheckLatestAsync(); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { Busy(false); }
    }
    private async Task CheckLatestAsync()
    {
        if (token == null) return;
        latest = null;
        StatusText.Text = "Checking GitHub…";
        latest = await service.LatestAsync(token);
        StatusText.Text = store.GetInstalled()?.Id == latest.Id ? "Your game is up to date." : $"Build {latest.Tag} is ready to install.";
    }
    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (latest == null || token == null) return;
        Busy(true);
        DownloadProgressBar.Value = 0;
        ProgressText.Text = "";
        var installing = true;
        try
        {
            StatusText.Text = "Downloading and installing…";
            var progress = new Progress<DownloadProgress>(download =>
            {
                if (!installing) return;
                DownloadProgressBar.Value = download.Percent;
                var downloaded = FormatSize(download.DownloadedBytes);
                ProgressText.Text = download.TotalBytes is long total
                    ? $"{download.Percent}% · {downloaded} / {FormatSize(total)}"
                    : $"{download.Percent}% of files · {downloaded} downloaded";
            });
            await store.InstallAsync(latest, token, service, progress);
            RefreshInstalled();
            DownloadProgressBar.Value = 100;
            StatusText.Text = "Ready to play.";
            ProgressText.Text = "Installed successfully";
        }
        catch (Exception ex) { StatusText.Text = "Installation failed: " + ex.Message; }
        finally
        {
            installing = false;
            Busy(false);
        }
    }
    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GiB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.##} MiB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.##} KiB",
        _ => $"{bytes} B"
    };
    private void LaunchGameButton_OnClick(object sender, RoutedEventArgs e)
    {
        try { var installed = store.GetInstalled() ?? throw new InvalidOperationException("Install a build first."); var path = store.GetExecutable(installed); Process.Start(new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "Could not start the game: " + ex.Message; }
    }
    private void HelpButton_Click(object sender, RoutedEventArgs e) => MessageBox.Show("Accept your invitation to the private game repository. Install GitHub CLI from cli.github.com, run 'gh auth login --web' in a terminal, then click Connect GitHub CLI. You can also use your own read-only personal access token. The launcher holds the token in memory only.", "Private playtest access", MessageBoxButton.OK, MessageBoxImage.Information);
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
