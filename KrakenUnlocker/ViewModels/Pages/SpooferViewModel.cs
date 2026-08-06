using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Wpf.Ui.Common;
using Wpf.Ui.Contracts;
using Wpf.Ui.Controls;

namespace KrakenUnlocker.ViewModels.Pages
{
    public partial class SpooferViewModel : ObservableObject
    {
        private readonly ISnackbarService _snackbarService;
        private TimeSpan _snackbarDuration = TimeSpan.FromSeconds(4);
        private Lazy<XboxRestAPI> _xboxRestAPI = new Lazy<XboxRestAPI>(() => new XboxRestAPI(HomeViewModel.XAUTH));

        public SpooferViewModel(ISnackbarService snackbarService)
        {
            _snackbarService = snackbarService;
        }

        public Task OnNavigatedToAsync()
        {
            if (!IsInitialized && HomeViewModel.InitComplete)
                InitializeViewModel();
            return Task.CompletedTask;
        }

        private void InitializeViewModel()
        {
            IsInitialized = true;
        }

        [ObservableProperty] private string _gameName = "";
        [ObservableProperty] private string _gameTitleID = "";
        [ObservableProperty] private string _gamePFN = "";
        [ObservableProperty] private string _gameType = "";
        [ObservableProperty] private string _gameGamepass = "";
        [ObservableProperty] private string _gameDevices = "";
        [ObservableProperty] private string _gameGamerscore = "";
        [ObservableProperty] private string? _gameImage = "pack://application:,,,/Assets/cirno.png";
        [ObservableProperty] private string _gameTime = "";
        [ObservableProperty] private bool _isInitialized = false;
        [ObservableProperty] private string _currentSpoofingID = "";
        [ObservableProperty] private string _newSpoofingID = "";
        [ObservableProperty] private string _spoofingText = "Spoofing Not Started";
        [ObservableProperty] private string _spoofingButtonText = "Start Spoofing";
        [ObservableProperty] private string _spoofDuration = "Off";
        public IReadOnlyList<string> SpoofDurationOptions { get; } = new List<string>
        {
            "Off",
            "30 min",
            "1 hour",
            "1h 30m",
            "2 hours",
            "3 hours",
            "6 hours",
            "12 hours",
            "24 hours"
        };
        private TimeSpan? _activeSpoofDuration;
        private volatile bool SpoofingUpdate = false;
        private volatile bool CurrentlySpoofing = false;
        private GameTitle GameInfoResponse;
        private GameStatsResponse GameStatsResponse;

        private TimeSpan? ParseSpoofDuration()
        {
            return SpoofDuration switch
            {
                "Off" => null,
                "30 min" => TimeSpan.FromMinutes(30),
                "1 hour" => TimeSpan.FromHours(1),
                "1h 30m" => TimeSpan.FromMinutes(90),
                "2 hours" => TimeSpan.FromHours(2),
                "3 hours" => TimeSpan.FromHours(3),
                "6 hours" => TimeSpan.FromHours(6),
                "12 hours" => TimeSpan.FromHours(12),
                "24 hours" => TimeSpan.FromHours(24),
                _ => null
            };
        }

        [RelayCommand]
        public async Task SpooferButtonClicked()
        {
            if (CurrentlySpoofing)
            {
                SpoofingUpdate = true;
                CurrentlySpoofing = false;
                SpoofingText = "Spoofing Not Started";
                SpoofingButtonText = "Start Spoofing";
                //reset game info
                GameName = "";
                GameTitleID = "";
                GamePFN = "";
                GameType = "";
                GameGamepass = "";
                GameDevices = "";
                GameGamerscore = "";
                GameImage = "pack://application:,,,/Assets/cirno.png";
                GameTime = "";
                HomeViewModel.SpoofingStatus = 0;
                await _xboxRestAPI.Value.StopHeartbeatAsync(HomeViewModel.XUIDOnly);
                return;
            }
            HomeViewModel.SpoofedTitleID = NewSpoofingID;

            if (HomeViewModel.SpoofingStatus == 2)
            {
                HomeViewModel.SpoofingStatus = 1;
                AchievementsViewModel.SpoofingUpdate = true;
            }
            HomeViewModel.SpoofingStatus = 1;
            await SpoofGame();
        }

        public async Task SpoofGame()
        {
            CurrentSpoofingID = NewSpoofingID;
            GameInfoResponse = await _xboxRestAPI.Value.GetGameTitleAsync(HomeViewModel.XUIDOnly, NewSpoofingID);
            GameStatsResponse = await _xboxRestAPI.Value.GetGameStatsAsync(HomeViewModel.XUIDOnly, NewSpoofingID);

            if (GameInfoResponse == null || GameStatsResponse == null || !GameInfoResponse.Titles.Any())
            {
                _snackbarService.Show("Error: Unable to acquire game info or stats",
                    $"The game info was invalid.",
                    ControlAppearance.Danger,
                    new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                return;
            }

            try
            {
                GameName = GameInfoResponse.Titles[0].Name;
                GameImage = !string.IsNullOrEmpty(GameInfoResponse.Titles[0].DisplayImage.ToString()) ? GameInfoResponse.Titles[0].DisplayImage.ToString() : "pack://application:,,,/Assets/cirno.png";
                GameTitleID = GameInfoResponse.Titles[0].TitleId;
                GamePFN = GameInfoResponse.Titles[0].Pfn;
                GameType = GameInfoResponse.Titles[0].Type;
                GameGamepass = GameInfoResponse.Titles[0].GamePass?.IsGamePass.ToString() ?? "No";
                GameDevices = "";
                foreach (var device in GameInfoResponse.Titles[0].Devices)
                {
                    GameDevices += device.ToString() + ", ";
                }
                if (GameDevices.Length > 2) GameDevices = GameDevices.Remove(GameDevices.Length - 2);

                GameGamerscore = GameInfoResponse.Titles[0].Achievement?.CurrentGamerscore.ToString() +
                                 " / " + GameInfoResponse.Titles[0].Achievement?.TotalGamerscore.ToString();
                try
                {
                    var timePlayed = TimeSpan.FromMinutes(Convert.ToDouble(GameStatsResponse.StatListsCollection[0].Stats[0].Value));
                    GameTime = $"{timePlayed.Days}d {timePlayed.Hours}h {timePlayed.Minutes}m";
                }
                catch
                {
                    GameTime = "Unknown";
                }

            }
            catch
            {
                GameName = "";
                _snackbarService.Show("Error: Invalid TitleID",
                    $"The TitleID entered is invalid or does not return information from the API",
                    ControlAppearance.Danger,
                    new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                return;
            }

            var duration = ParseSpoofDuration();

            SpoofingUpdate = true;
            CurrentlySpoofing = true;
            SpoofingButtonText = "Stop Spoofing";
            SpoofingText = $"Spoofing {GameInfoResponse.Titles[0].Name}";
            _activeSpoofDuration = duration;
            _ = Task.Run(() => Spoofing());

        }

        public async Task Spoofing()
        {
            Stopwatch stopwatch = new Stopwatch();
            stopwatch.Start();

            var ok = await _xboxRestAPI.Value.SendHeartbeatAsync(HomeViewModel.XUIDOnly, CurrentSpoofingID);
            if (!ok)
            {
                CurrentlySpoofing = false;
                SpoofingUpdate = true;
                SpoofingText = "Spoofing Failed";
                SpoofingButtonText = "Start Spoofing";
                HomeViewModel.SpoofingStatus = 0;
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    _snackbarService.Show("Spoof Failed",
                        "Heartbeat was rejected. Check your login or try again.",
                        ControlAppearance.Danger,
                        new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration));
                return;
            }

            SpoofingText = "Spoofing started...";
            var lastHeartbeat = DateTime.UtcNow;
            SpoofingUpdate = false;
            while (!SpoofingUpdate)
            {
                await Task.Delay(1000);
                if (SpoofingUpdate)
                {
                    HomeViewModel.SpoofingStatus = 0;
                    HomeViewModel.SpoofedTitleID = "0";
                    break;
                }
                var elapsed = stopwatch.Elapsed;
                if (_activeSpoofDuration.HasValue)
                {
                    var remaining = _activeSpoofDuration.Value - elapsed;
                    if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
                    SpoofingText = $"Spoofing {GameInfoResponse.Titles[0].Name} - Stops in: {remaining.ToString(@"hh\:mm\:ss")}";
                }
                else
                {
                    SpoofingText = $"Spoofing {GameInfoResponse.Titles[0].Name} for: {elapsed.ToString(@"hh\:mm\:ss")}";
                }
                if (_activeSpoofDuration.HasValue && elapsed >= _activeSpoofDuration.Value)
                {
                    CurrentlySpoofing = false;
                    SpoofingUpdate = true;
                    HomeViewModel.SpoofingStatus = 0;
                    HomeViewModel.SpoofedTitleID = "0";
                    await _xboxRestAPI.Value.StopHeartbeatAsync(HomeViewModel.XUIDOnly);
                    SpoofingText = "Timed Spoof Finished";
                    SpoofingButtonText = "Start Spoofing";
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                        _snackbarService.Show("Timed Spoof Ended",
                            "Spoof duration reached. Presence restored.",
                            ControlAppearance.Success,
                            new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration));
                    break;
                }
                if ((DateTime.UtcNow - lastHeartbeat).TotalSeconds >= 300)
                {
                    var hb = await _xboxRestAPI.Value.SendHeartbeatAsync(HomeViewModel.XUIDOnly, CurrentSpoofingID);
                    if (!hb)
                    {
                        CurrentlySpoofing = false;
                        SpoofingUpdate = true;
                        SpoofingText = "Heartbeat Lost";
                        SpoofingButtonText = "Start Spoofing";
                        HomeViewModel.SpoofingStatus = 0;
                        System.Windows.Application.Current.Dispatcher.Invoke(() =>
                            _snackbarService.Show("Heartbeat Failed",
                                "Lost connection to Xbox presence. Spoofing stopped.",
                                ControlAppearance.Danger,
                                new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration));
                        break;
                    }
                    lastHeartbeat = DateTime.UtcNow;
                }
            }
        }
    }
}
