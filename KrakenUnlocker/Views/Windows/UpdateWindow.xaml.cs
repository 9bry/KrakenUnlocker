using System.Diagnostics;
using KrakenUnlocker.Services;

namespace KrakenUnlocker.Views.Windows
{
    public partial class UpdateWindow : System.Windows.Window
    {
        private readonly string _downloadUrl;
        private readonly bool _hardBlock;

        public UpdateWindow(GitHubRelease release, bool hardBlock = false)
        {
            InitializeComponent();

            _hardBlock = hardBlock;

            CurrentVersionText.Text = $"v{UpdateService.CurrentVersion}";
            NewVersionText.Text = release?.TagName ?? "Unknown";

            ChangelogText.Text = string.IsNullOrWhiteSpace(release?.Body)
                ? "No changelog provided."
                : release.Body.Trim();

            _downloadUrl = release?.Assets?.FirstOrDefault(a => a.BrowserDownloadUrl?.EndsWith(".zip") == true)?.BrowserDownloadUrl
                           ?? release?.Assets?.FirstOrDefault(a => a.BrowserDownloadUrl?.EndsWith(".exe") == true)?.BrowserDownloadUrl
                           ?? release?.HtmlUrl
                           ?? $"https://github.com/9bry/KrakenUnlocker/releases/latest";

            if (hardBlock)
            {
                Loaded += (_, _) =>
                {
                    if (FindName("WarningText") is System.Windows.Controls.TextBlock tb)
                        tb.Text = "This app is LOCKED. You cannot use any features until you update.";
                };
            }
        }

        private void Header_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            DragMove();
        }

        private void DownloadButton_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo(_downloadUrl) { UseShellExecute = true });
        }

        private void CloseButton_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // The X keeps enforcement live: UpdateBlocker.IsHardBlocked stays true, so
            // features remain locked; only the nag window goes away.
            base.OnClosing(e);
        }
    }
}
