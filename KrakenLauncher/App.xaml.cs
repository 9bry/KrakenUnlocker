using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace KrakenLauncher
{
    public partial class App : Application
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
        private const string MainExe = "KrakenXboxUnlocker.exe";
        private const string MainZip = "KrakenXboxUnlocker.zip";
        private const string RepoOwner = "9bry";
        private const string RepoName = "KrakenUnlocker";

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (Current.MainWindow is not MainWindow mainWindow) return;
            mainWindow.Show();

            try
            {
                await CheckAndApplyUpdateAsync(mainWindow);
            }
            catch (Exception ex)
            {
                mainWindow.SetStatus("Update check skipped: " + ex.Message);
            }

            var exePath = Path.Combine(AppContext.BaseDirectory, MainExe);
            if (File.Exists(exePath))
            {
                mainWindow.SetStatus("Launching Kraken...");
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = true,
                        WorkingDirectory = AppContext.BaseDirectory
                    });
                }
                catch (Exception ex)
                {
                    mainWindow.SetStatus("Launch failed: " + ex.Message);
                    return;
                }
            }
            else
            {
                mainWindow.SetStatus("KrakenXboxUnlocker.exe not found next to launcher.");
                return;
            }

            // Give the main process a moment to start, then exit the launcher.
            await Task.Delay(1500);
            Current.Shutdown();
        }

        private static async Task CheckAndApplyUpdateAsync(MainWindow window)
        {
            window.SetStatus("Checking for updates...");
            window.ShowProgress(true);

            Http.DefaultRequestHeaders.Clear();
            Http.DefaultRequestHeaders.Add("User-Agent", "KrakenLauncher");

            var latestJson = await Http.GetStringAsync(
                $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest");
            using var doc = JsonDocument.Parse(latestJson);
            var root = doc.RootElement;

            var tagName = root.GetProperty("tag_name").GetString() ?? "v0.0.0";
            var localVersion = "v" + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;

            window.SetStatus($"Latest: {tagName}  |  Local: {localVersion}");

            if (!Version.TryParse(tagName.TrimStart('v'), out var latestVer) ||
                !Version.TryParse(localVersion.TrimStart('v'), out var localVer))
            {
                window.SetStatus("Could not parse versions — launching anyway.");
                return;
            }

            if (latestVer <= localVer)
            {
                window.SetStatus("You're on the latest version.");
                return;
            }

            window.SetStatus($"Update available: {tagName}. Downloading...");

            string? zipUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? "";
                    if (name == MainZip)
                    {
                        zipUrl = asset.GetProperty("browser_download_url").GetString();
                        break;
                    }
                }
            }

            if (zipUrl == null)
            {
                window.SetStatus("No update zip found in release — launching anyway.");
                return;
            }

            var baseDir = AppContext.BaseDirectory;
            var zipPath = Path.Combine(baseDir, MainZip);

            using var zipResp = await Http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead);
            zipResp.EnsureSuccessStatusCode();
            await using var fs = File.Create(zipPath);
            await zipResp.Content.CopyToAsync(fs);

            window.SetStatus("Extracting update...");
            var extractDir = Path.Combine(baseDir, "update_tmp");
            Directory.CreateDirectory(extractDir);
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            // Replace files: move extracted contents over the install dir.
            foreach (var file in Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(extractDir, file);
                var dest = Path.Combine(baseDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, overwrite: true);
            }

            // Cleanup
            try { Directory.Delete(extractDir, true); } catch { }
            try { File.Delete(zipPath); } catch { }

            window.SetStatus("Update applied. Launching...");
        }
    }
}