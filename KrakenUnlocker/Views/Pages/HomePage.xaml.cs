using System.Windows;
using Wpf.Ui.Common;
using Wpf.Ui.Contracts;
using Wpf.Ui.Controls;
using KrakenUnlocker.ViewModels.Pages;

namespace KrakenUnlocker.Views.Pages
{
    public partial class HomePage 
    {
        public HomeViewModel ViewModel { get; }

        public HomePage(HomeViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = this;
            InitializeComponent();
        }

        private void BadgeImage_OnImageFailed(object sender, ExceptionRoutedEventArgs e)
        {
            var img = sender as System.Windows.Controls.Image;
            HomeViewModel.EventsLog($"badge image failed: source={(img?.Source?.ToString() ?? "null")} err={e.ErrorException?.Message}");
        }
    }
}
