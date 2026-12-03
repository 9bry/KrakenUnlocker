using System.Windows;

namespace KrakenLauncher
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
        }

        public void SetStatus(string text)
        {
            StatusText.Text = text;
        }

        public void ShowProgress(bool show)
        {
            ProgressBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}