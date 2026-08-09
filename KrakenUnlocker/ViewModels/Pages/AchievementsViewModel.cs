using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wpf.Ui.Common;
using Wpf.Ui.Contracts;
using Wpf.Ui.Controls;
using System.Threading;
using KrakenUnlocker.AutoUnlock;
using KrakenUnlocker.Services;
using KrakenUnlocker.Services.AutoUnlock;
// System.Windows.Forms é importado globalmente; fixa "Application" no WPF para evitar ambiguidade.
using Application = System.Windows.Application;

namespace KrakenUnlocker.ViewModels.Pages
{
    public partial class AchievementsViewModel : ObservableObject// , INavigationAware
    {
        [ObservableProperty] private bool _isInitialized = false;
        [ObservableProperty] private string _titleIDOverride = "0";
        [ObservableProperty] private bool _unlockable = false;
        [ObservableProperty] private bool _titleIDEnabled = false;
        [ObservableProperty] private ObservableCollection<OneCoreAchievementResponse> _achievements = new ObservableCollection<OneCoreAchievementResponse>();
        [ObservableProperty] private ObservableCollection<DGAchievement> _dGAchievements = new ObservableCollection<DGAchievement>();
        [ObservableProperty] public string _gameInfo = "";
        [ObservableProperty] private string _gameName = "";
        [ObservableProperty] private bool _isUnlockAllEnabled = false;
        [ObservableProperty] private bool _isAutoUnlockerEnabled = false;
        [ObservableProperty] private string _searchText = "";
        public static string TitleID = "0";
        private bool IsTitleIDValid = false;
        public static bool NewGame = false;
        public static bool IsSelectedGame360;
        private AchievementsResponse AchievementResponse = new AchievementsResponse();
        private Xbox360AchievementResponse Xbox360AchievementResponse = new Xbox360AchievementResponse();
        private Dictionary<int, DGAchievement> _unlockedAchievements = new Dictionary<int, DGAchievement>();

        private GameTitle GameInfoResponse = new GameTitle();
        // Protege todo acesso a Titles[0] contra lista vazia.
        private string CurrentGameName => GameInfoResponse.Titles.Any() ? GameInfoResponse.Titles[0].Name : GameName;
        // TODO: precisa ser atualizado se o idioma mudar
        private Lazy<XboxRestAPI> _xboxRestAPI = new Lazy<XboxRestAPI>(() => new XboxRestAPI(HomeViewModel.XAUTH));

        public static bool SpoofingUpdate = false;
        private bool IsFiltered = false;
        private bool _isEventBased = false;
        public bool IsEventBased
        {
            get => _isEventBased;
            set
            {
                if (_isEventBased == value) return;
                _isEventBased = value;
                OnPropertyChanged();
            }
        }
        private dynamic EventsData = (dynamic)(new JObject());
        public static string EventsToken;

        public AchievementsViewModel(ISnackbarService snackbarService, IContentDialogService contentDialogService)
        {
            _snackbarService = snackbarService;
            _contentDialogService = contentDialogService;
        }

        private readonly IContentDialogService _contentDialogService;
        private readonly ISnackbarService _snackbarService;
        private TimeSpan _snackbarDuration = TimeSpan.FromSeconds(4);
        private TimeSpan _snackbarWarningDuration = TimeSpan.FromSeconds(8);
        // Jogos para os quais já oferecemos retomar o unlock nesta sessão.
        private readonly HashSet<string> _resumePrompted = new HashSet<string>();

        public class DGAchievement
        {
            public int Index { get; set; }
            public int ID { get; set; }
            public string? Name { get; set; }
            public string? Description { get; set; }
            public bool IsSecret { get; set; }
            public DateTime DateUnlocked { get; set; }
            public int Gamerscore { get; set; }
            public float RarityPercentage { get; set; }
            public string? RarityCategory { get; set; }
            public string? ProgressState { get; set; }
            public bool IsUnlockable { get; set; }
            // Rótulo "Easy Unlock"/"Hard Unlock" (vazio em jogos comuns).
            public string Category { get; set; } = "";
            // Marca de verificação: "" / "◐" (pendente) / "◆" (confirmado).
            public string VerifyState { get; set; } = "";
            public bool IsUnlocking { get; set; }
            public bool IsJustUnlocked { get; set; }
        }
        public async Task OnNavigatedToAsync()
        {
            if (HomeViewModel.Settings.AutoSpooferEnabled)
            {

                if (!GameInfoResponse.Titles.Any() && !String.IsNullOrWhiteSpace(GameInfoResponse.Xuid))
                {
                    _snackbarService.Show("Error: Game Info Response Contained No Titles", $"There were no titles returned from the API", ControlAppearance.Danger,
                        new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                    return;
                }
                else
                {
                    if (HomeViewModel.SpoofingStatus == 1 && !!string.IsNullOrWhiteSpace(GameInfo))
                    {
                        if (HomeViewModel.SpoofedTitleID == TitleIDOverride)
                        {
                            GameInfo = "Manually Spoofing";
                            GameName = CurrentGameName;
                        }
                        else
                        {
                            GameInfo = "Spoofing Another Game";
                            GameName = CurrentGameName;
                        }

                    }
                    else if (HomeViewModel.SpoofingStatus == 0 && !string.IsNullOrWhiteSpace(GameInfo))
                    {
                        SpoofGame();
                    }
                }
            }

            if (IsInitialized && NewGame)
                await RefreshAchievements();
            if (TitleID != "0")
            {
                TitleIDOverride = TitleID;
                TitleID = "0";
            }
            if (HomeViewModel.InitComplete && TitleIDOverride == "0")
                TitleIDEnabled = true;
            if (!IsInitialized && HomeViewModel.InitComplete && TitleIDOverride != "0")
                InitializeViewModel();
        }

        public Task OnNavigatedFromAsync() { return Task.CompletedTask; }

        private async void InitializeViewModel()
        {
            if (IsSelectedGame360)
                Unlockable = false;
            await LoadGameInfo();
            await LoadAchievements();
            if (HomeViewModel.Settings.AutoSpooferEnabled)
                SpoofGame();
            TitleIDEnabled = true;
            IsInitialized = true;
            NewGame = false;
            await CheckResumeAsync();
        }


        private async Task LoadGameInfo()
        {
            if (TitleID != "0")
            {
                TitleIDOverride = TitleID;
                TitleID = "0";
            }

            GameInfo = string.Empty;

            var gameInfoResponse = await _xboxRestAPI.Value.GetGameTitleAsync(HomeViewModel.XUIDOnly, TitleIDOverride);

            if (gameInfoResponse?.Titles?.Any() != true)
            {
                GameName = "Error";
                IsTitleIDValid = false;
                return;
            }

            // Campo lido pela UI de spoof (SpoofGame / OnNavigatedTo); sem isto, indexavam Titles vazio e quebravam.
            GameInfoResponse = gameInfoResponse;

            var gameTitle = gameInfoResponse.Titles.FirstOrDefault();
            if (gameTitle != null)
            {
                IsSelectedGame360 = gameTitle.Devices.Contains("Xbox360") || gameTitle.Devices.Contains("Mobile");
                GameName = gameTitle.Name;
                IsTitleIDValid = true;
            }
        }

        private async void SpoofGame()
        {
            if (HomeViewModel.SpoofingStatus == 1)
            {
                if (HomeViewModel.SpoofedTitleID == TitleIDOverride)
                {
                    GameInfo = "Manually Spoofing";
                    GameName = CurrentGameName;
                }
                else
                {
                    GameInfo = "Spoofing Another Game";
                    GameName = CurrentGameName;
                }
            }
            else
            {
                HomeViewModel.AutoSpoofedTitleID = TitleIDOverride;
                HomeViewModel.SpoofingStatus = 2;
                GameInfo = "Auto Spoofing";
                if (GameInfoResponse.Titles.Any())
                {
                    GameName = CurrentGameName;
                }

                await Task.Run(() => Spoofing());
                if (HomeViewModel.SpoofingStatus == 1)
                {
                    if (HomeViewModel.SpoofedTitleID == HomeViewModel.AutoSpoofedTitleID)
                    {
                        GameInfo = "Manually Spoofing";
                        GameName = CurrentGameName;
                    }
                    else
                    {
                        GameInfo = "Spoofing Another Game";
                        GameName = CurrentGameName;
                    }
                }
                HomeViewModel.AutoSpoofedTitleID = "0";
            }


        }

        public async Task Spoofing()
        {
            await _xboxRestAPI.Value.SendHeartbeatAsync(HomeViewModel.XUIDOnly, HomeViewModel.AutoSpoofedTitleID);
            var i = 0;
            Thread.Sleep(1000);
            SpoofingUpdate = false;
            while (!SpoofingUpdate)
            {
                if (i == 300)
                {
                    await _xboxRestAPI.Value.SendHeartbeatAsync(HomeViewModel.XUIDOnly, HomeViewModel.AutoSpoofedTitleID);
                    i = 0;
                }
                else
                {
                    if (SpoofingUpdate)
                    {

                        break;
                    }
                    i++;
                }
                Thread.Sleep(1000);
            }
        }

        private async Task LoadAchievements()
        {

            Achievements.Clear();
            DGAchievements.Clear();
            _unlockedAchievements.Clear();
            IsAutoUnlockerEnabled = false;
            if (!IsTitleIDValid)
                return;
            if (!IsSelectedGame360)
            {
                Unlockable = true;
                AchievementResponse = await _xboxRestAPI.Value.GetAchievementsForTitleAsync(HomeViewModel.XUIDOnly, TitleIDOverride);
                try
                {
                    if (AchievementResponse.achievements[0].progression.requirements.Any())
                    {
                        if (AchievementResponse.achievements[0].progression.requirements[0].id !=
                            StringConstants.ZeroUid)
                        {
                            Unlockable = false;
                        }
                        else
                        {
                            Unlockable = true;
                        }
                    }
                }
                catch
                {
                    _snackbarService.Show("Error: No Achievements", $"There were no achievements returned from the API", ControlAppearance.Danger,
                        new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                    return;
                }
                for (int i = 0; i < AchievementResponse.achievements.Count; i++)
                {
                    if (AchievementResponse.achievements[i].progression.requirements.Any())
                    {
                        if (AchievementResponse.achievements[i].progression.requirements[0].id !=
                            StringConstants.ZeroUid)
                        {
                            Unlockable = false;
                            IsEventBased = true;
                        }
                        else
                        {
                            Unlockable = true;
                            IsEventBased = false;
                        }
                    }
                    var rewardnameplaceholder = "";
                    var rewarddescriptionplaceholder = "";
                    var rewardvalueplaceholder = "";
                    var rewardtypeplaceholder = "";
                    var rewardmediaAssetplaceholder = "";
                    var rewardvalueTypeplaceholder = "";
                    try
                    {
                        rewardnameplaceholder = AchievementResponse.achievements[i].rewards[0].name;
                        rewarddescriptionplaceholder = AchievementResponse.achievements[i].rewards[0].description;
                        rewardvalueplaceholder = AchievementResponse.achievements[i].rewards[0].value;
                        rewardtypeplaceholder = AchievementResponse.achievements[i].rewards[0].type;
                        rewardvalueTypeplaceholder = AchievementResponse.achievements[i].rewards[0].valueType;
                    }
                    catch
                    {
                        rewardnameplaceholder = "N/A";
                        rewarddescriptionplaceholder = "N/A";
                        rewardvalueplaceholder = "N/A";
                        rewardtypeplaceholder = "N/A";
                        rewardmediaAssetplaceholder = "N/A";
                        rewardvalueTypeplaceholder = "N/A";
                    }

                    var mediaAsset = new MediaAsset
                    {
                        name = AchievementResponse.achievements[i].mediaAssets[0].name,
                        type = AchievementResponse.achievements[i].mediaAssets[0].type,
                        url = AchievementResponse.achievements[i].mediaAssets[0].url
                    };
                    var titleAssociation = new TitleAssociation
                    {
                        name = AchievementResponse.achievements[i].titleAssociations[0].name,
                        id = AchievementResponse.achievements[i].titleAssociations[0].id
                    };
                    var progression = new AchievementProgression
                    {
                        timeUnlocked = AchievementResponse.achievements[i].progression.timeUnlocked
                    };
                    var rewards = new AchievementRewards
                    {
                        name = rewardnameplaceholder,
                        description = rewarddescriptionplaceholder,
                        value = rewardvalueplaceholder,
                        type = rewardtypeplaceholder,
                        mediaAsset = mediaAsset,
                        valueType = rewardvalueTypeplaceholder
                    };


                    Achievements.Add(new OneCoreAchievementResponse()
                    {
                        id = AchievementResponse.achievements[i].id,
                        serviceConfigId = AchievementResponse.achievements[i].serviceConfigId,
                        name = AchievementResponse.achievements[i].name,
                        titleAssociations = new List<TitleAssociation>() { titleAssociation },
                        progressState = AchievementResponse.achievements[i].progressState,
                        progression = progression,
                        mediaAssets = new List<MediaAsset>() { mediaAsset },
                        platforms = AchievementResponse.achievements[i].platforms,
                        isSecret = AchievementResponse.achievements[i].isSecret,
                        description = AchievementResponse.achievements[i].description,
                        lockedDescription = AchievementResponse.achievements[i].lockedDescription,
                        productId = AchievementResponse.achievements[i].productId,
                        achievementType = AchievementResponse.achievements[i].achievementType,
                        participationType = AchievementResponse.achievements[i].participationType,
                        timeWindow = AchievementResponse.achievements[i].timeWindow,
                        rewards = new List<AchievementRewards>() { rewards },
                        estimatedTime = AchievementResponse.achievements[i].estimatedTime,
                        deeplink = AchievementResponse.achievements[i].deeplink,
                        isRevoked = AchievementResponse.achievements[i].isRevoked,
                        raritycurrentCategory = AchievementResponse.achievements[i].rarity.currentCategory,
                        raritycurrentPercentage = AchievementResponse.achievements[i].rarity.currentPercentage
                    }
                    );
                }
                foreach (var achievement in Achievements)
                {
                    var gamerscore = 0;
                    if (achievement.rewards[0].type == StringConstants.Gamerscore)
                    {
                        gamerscore = int.Parse(achievement.rewards[0].value);
                    }
                    DGAchievements.Add(new DGAchievement()
                    {
                        Index = Achievements.IndexOf(achievement),
                        ID = int.Parse(achievement.id),
                        Name = achievement.name,
                        Description = achievement.description,
                        IsSecret = achievement.isSecret,
                        DateUnlocked = DateTime.Parse(achievement.progression.timeUnlocked),
                        Gamerscore = gamerscore,
                        RarityPercentage = float.Parse(achievement.raritycurrentPercentage, CultureInfo.InvariantCulture),
                        RarityCategory = achievement.raritycurrentCategory,
                        ProgressState = achievement.progressState,
                        IsUnlockable = achievement.progressState != StringConstants.Achieved && Unlockable && !IsEventBased
                    });
                }
            }
            else
            {
                Unlockable = false;
                Xbox360AchievementResponse = await _xboxRestAPI.Value.GetAchievementsFor360TitleAsync(HomeViewModel.XUIDOnly, TitleIDOverride);
                if (Xbox360AchievementResponse?.achievements.Count == 0)
                {
                    IsSelectedGame360 = false;
                    LoadAchievements();
                    return;
                }
                // Versão reduzida: exibe informação mínima das conquistas do 360.
                for (int i = 0; i < Xbox360AchievementResponse?.achievements.Count; i++)
                {
                    var rewards = new AchievementRewards
                    {
                        value = Xbox360AchievementResponse.achievements[i].gamerscore.ToString(),
                        valueType = "N/a"
                    };
                    var progression = new AchievementProgression
                    {
                        timeUnlocked = Xbox360AchievementResponse.achievements[i].timeUnlocked
                    };

                    Achievements.Add(new OneCoreAchievementResponse()
                    {
                        id = Xbox360AchievementResponse.achievements[i].id.ToString(),
                        name = Xbox360AchievementResponse.achievements[i].name,
                        isSecret = Xbox360AchievementResponse.achievements[i].isSecret,
                        description = Xbox360AchievementResponse.achievements[i].description,
                        rewards = new List<AchievementRewards>() { rewards },
                        raritycurrentCategory = Xbox360AchievementResponse.achievements[i].rarity.currentCategory,
                        raritycurrentPercentage = Xbox360AchievementResponse.achievements[i].rarity.currentPercentage,
                        progression = progression
                    }
                    );
                }
                foreach (var achievement in Achievements)
                {
                    var gamerscore = 0;
                    if (achievement.rewards[0].type == "Gamerscore")
                    {
                        gamerscore = int.Parse(achievement.rewards[0].value);
                    }
                    DGAchievements.Add(new DGAchievement()
                    {
                        Index = Achievements.IndexOf(achievement),
                        ID = int.Parse(achievement.id),
                        Name = achievement.name,
                        Description = achievement.description,
                        IsSecret = achievement.isSecret,
                        DateUnlocked = DateTime.Parse(achievement.progression.timeUnlocked),
                        Gamerscore = gamerscore,
                        RarityPercentage = float.Parse(achievement.raritycurrentPercentage, CultureInfo.InvariantCulture),
                        RarityCategory = achievement.raritycurrentCategory,
                        ProgressState = achievement.progressState,
                        IsUnlockable = achievement.progressState != StringConstants.Achieved && Unlockable
                    });
                }
            }

            if (IsSelectedGame360)
            {
                _snackbarService.Show("Warning: Unsupported Game", $"This tool does not/will not support Xbox 360 titles. To unlock 360 achievements, you can try https://www.wemod.com/horizon", ControlAppearance.Caution,
                    new SymbolIcon(SymbolRegular.Warning24), _snackbarWarningDuration);
                IsUnlockAllEnabled = false;

                return;
            }

            if (IsEventBased)
            {
                string DataPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) + "\\KrakenXboxUnlocker\\Events\\Data.json";
                if (!File.Exists(DataPath))
                    await HomeViewModel.EnsureEventsDataAsync();

                if (File.Exists(DataPath))
                {
                    var data = JObject.Parse(File.ReadAllText(DataPath));
                    JArray SupportedGamesJ = (JArray)data["SupportedTitleIDs"];
                    List<int> SupportedGames = SupportedGamesJ.ToObject<List<int>>();
                    if (SupportedGames.Contains(int.Parse(TitleIDOverride)))
                    {
                        Unlockable = true;
                        EventsData = (dynamic)(JObject)data[TitleIDOverride];
                        var gameNode = (JObject)data[TitleIDOverride];
                        var achNode = gameNode?["Achievements"] as JObject;
                        int noDataCount = 0;
                        foreach (var achievement in DGAchievements)
                        {
                            var achId = achievement.ID.ToString();
                            bool hasData = achNode != null && achNode[achId] != null;

                            if (hasData && achievement.ProgressState != StringConstants.Achieved)
                                achievement.IsUnlockable = true;

                            // Coluna Category: vazio se já obtida, "No Data" sem entrada no template, senão Easy/Hard.
                            if (achievement.ProgressState == StringConstants.Achieved)
                                achievement.Category = "";
                            else if (!hasData)
                            {
                                achievement.Category = "Not Supported";
                                noDataCount++;
                            }
                            else
                                achievement.Category = CategoryDetector.Label(CategoryDetector.Detect(achNode[achId]));
                        }

                        if (noDataCount > 0)
                            _snackbarService.Show("Some achievements are not supported",
                                $"{noDataCount} achievement(s) are not supported and may not unlock. They're marked \"Not Supported\".",
                                ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);

                        // Pré-aquece o token de eventos em background (login WAM ~10-15s):
                        // o primeiro unlock da sessão já chega com o token cacheado.
                        _ = HomeViewModel.GetFreshEventsTokenAsync(HomeViewModel.XUIDOnly);
                    }
                    else
                    {
                        foreach (var achievement in DGAchievements)
                        {
                            if (achievement.ProgressState != StringConstants.Achieved)
                                achievement.Category = "Not Supported";
                        }
                        _snackbarService.Show("Game not in supported list",
                            $"TitleID {TitleIDOverride} is not in the events supported games list. This title may be added in a future update.",
                            ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                    }
                }
                else
                {
                    foreach (var achievement in DGAchievements)
                    {
                        if (achievement.ProgressState != StringConstants.Achieved)
                            achievement.Category = "Not Supported";
                    }
                    _snackbarService.Show("Events data unavailable",
                        "Could not download events data. Check your internet connection and try again.",
                        ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                }
                CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
            }



            if (!Unlockable)
            {
                string extra = IsEventBased ? $" (TitleID: {TitleIDOverride} not in supported list)" : "";
                _snackbarService.Show("Warning: Unsupported Game", $"This tool does not support this title.{extra}", ControlAppearance.Caution,
                    new SymbolIcon(SymbolRegular.Warning24), _snackbarWarningDuration);
            }
            else if (IsEventBased && EventsData.FullySupported == false)
            {
                _snackbarService.Show("Partially Unsupported Game", $"This tool does not fully support this title. Not all achievements are unlockable. Event achievements are not supported.", ControlAppearance.Caution,
                                       new SymbolIcon(SymbolRegular.Warning24), _snackbarWarningDuration);
            }

            if (HomeViewModel.Settings.UnlockAllEnabled && Unlockable && !IsEventBased)
                IsUnlockAllEnabled = Unlockable;
            else
                IsUnlockAllEnabled = false;

            IsAutoUnlockerEnabled = IsTitleIDValid && !IsSelectedGame360 && DGAchievements.Count > 0;
            AutoHasOrder = IsAutoUnlockerEnabled && OrderRepository.Exists(TitleIDOverride);
        }

        public async void UnlockAchievement(int AchievementIndex)
        {
            // Hard block — 2+ versions behind, all features locked
            if (KrakenUnlocker.Services.UpdateBlocker.IsHardBlocked)
            {
                KrakenUnlocker.Services.UpdateBlocker.ForceUpdateWindow();
                return;
            }

            // Gate de integridade: barato quando já verificamos online nesta sessão
            // (a checagem de startup marca o timestamp); build adulterado nunca executa
            // a ação paga — nem manual nem automático.
            if (!await IntegrityService.EnsureVerifiedAsync())
            {
                _snackbarService.Show("Error: Unverified build",
                    "This build could not be verified. Download the official version from github.com/9bry/KrakenUnlocker",
                    ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                return;
            }

            if (!IsEventBased)
            {
                try
                {
                    DGAchievements[AchievementIndex].IsUnlocking = true;
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();

                    await _xboxRestAPI.Value.UnlockTitleBasedAchievementAsync(AchievementResponse.achievements[0].serviceConfigId, AchievementResponse.achievements[0].titleAssociations[0].id, HomeViewModel.XUIDOnly, DGAchievements[AchievementIndex].ID.ToString());

                    _snackbarService.Show("Achievement Unlocked", $"{DGAchievements[AchievementIndex].Name} has been unlocked",
                        ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                    DGAchievements[AchievementIndex].IsUnlocking = false;
                    DGAchievements[AchievementIndex].IsJustUnlocked = true;
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();

                    await Task.Delay(1500);

                    DGAchievements[AchievementIndex].IsJustUnlocked = false;
                    DGAchievements[AchievementIndex].IsUnlockable = false;
                    DGAchievements[AchievementIndex].ProgressState = StringConstants.Achieved;
                    DGAchievements[AchievementIndex].DateUnlocked = DateTime.Now;

                    // Adiciona ao dicionário para corrigir o estado de unlockable na busca/filtro.
                    var unlockedAchievement = DGAchievements[AchievementIndex];
                    unlockedAchievement.IsUnlockable = false;
                    unlockedAchievement.ProgressState = StringConstants.Achieved;
                    unlockedAchievement.DateUnlocked = DateTime.Now;

                    if (!_unlockedAchievements.ContainsKey(unlockedAchievement.ID))
                    {
                        _unlockedAchievements.Add(unlockedAchievement.ID, unlockedAchievement);
                    }

                    // Verifica se realmente aplicou (marca ◐ ao confirmar).
                    DGAchievements[AchievementIndex].VerifyState = "◐";
                    _ = VerifyAndMarkBatchAsync(new List<string> { unlockedAchievement.ID.ToString() }, eventBased: false, announce: false);

                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                }
                catch (HttpRequestException ex)
                {
                    DGAchievements[AchievementIndex].IsUnlocking = false;
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                    _snackbarService.Show("Error: Achievement Not Unlocked",
                        $"{DGAchievements[AchievementIndex].Name} was not unlocked", ControlAppearance.Danger,
                        new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                }
            }
            else
            {
                if (EventsToken == null)
                {
                    ContentDialogResult result = await _contentDialogService.ShowSimpleDialogAsync(
                        new SimpleContentDialogCreateOptions()
                        {
                            Title = "Error: You have not set an events token",
                            Content = "To unlock event based games you must supply an events token. Please refer to the guide for more information.\nPressing the \"Open Guide\" button will open the documentation and guide in your default browser.",
                            PrimaryButtonText = "Open Guide",
                            CloseButtonText = "Close",
                        });

                    switch (result)
                    {
                        case ContentDialogResult.Primary:
                            var sInfo = new System.Diagnostics.ProcessStartInfo(OpenableLinks.EventsDocumentationUrl)
                            {
                                UseShellExecute = true,
                            };
                            System.Diagnostics.Process.Start(sInfo);
                            break;
                    }
                    return;
                }

                // O event unlocker monta o corpo (Easy ou Hard) e envia, então unlock manual e automático compartilham o mesmo caminho.
                var achId = DGAchievements[AchievementIndex].ID.ToString();
                try
                {
                    // Spinner imediato: o botão reage na hora; o probe de token roda por baixo.
                    DGAchievements[AchievementIndex].IsUnlocking = true;
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();

                    // Token fresco na hora do unlock: o WAM silencioso é instável e o mint
                    // GDK não credita; re-sonda o WAM agora. Se achar, troca o token global.
                    var freshToken = await HomeViewModel.GetFreshEventsTokenAsync(HomeViewModel.XUIDOnly);
                    if (freshToken != null) EventsToken = freshToken;
                    if (EventsToken == null)
                    {
                        DGAchievements[AchievementIndex].IsUnlocking = false;
                        CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                        _snackbarService.Show("Error: No events token", "Could not obtain an events token. Sign in to the Xbox app and try again.", ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                        return;
                    }

                    // Conquistas de contador (target > 1): sonda, mede e completa até o alvo. As demais usam o multiplicador "Loop ×".
                    if (LooksLikeCounter(achId))
                    {
                        var cu = new CounterUnlocker(_xboxRestAPI.Value, TitleIDOverride, HomeViewModel.XUIDOnly, EventsToken);
                        var cr = await cu.RunAsync(achId, (JObject)EventsData, CancellationToken.None);
                        DGAchievements[AchievementIndex].IsUnlocking = false;
                        if (cr == CounterResult.Failed)
                        {
                            _snackbarService.Show("Error: Achievement Not Unlocked",
                                $"{DGAchievements[AchievementIndex].Name} was not unlocked", ControlAppearance.Danger,
                                new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                            CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                            return;
                        }
                        if (cr != CounterResult.NotCounter)
                        {
                            DGAchievements[AchievementIndex].IsUnlockable = false;
                            if (cr == CounterResult.Achieved)
                            {
                                DGAchievements[AchievementIndex].ProgressState = StringConstants.Achieved;
                                DGAchievements[AchievementIndex].DateUnlocked = DateTime.Now;
                                _snackbarService.Show("Achievement Unlocked", $"{DGAchievements[AchievementIndex].Name} has been unlocked",
                                    ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                                DGAchievements[AchievementIndex].IsJustUnlocked = true;
                            }
                            else
                            {
                                _snackbarService.Show("Counter sent — pending",
                                    $"{DGAchievements[AchievementIndex].Name} events sent; Xbox may still be processing.",
                                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                            }
                            CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                            if (cr == CounterResult.Achieved)
                            {
                                await Task.Delay(1500);
                                DGAchievements[AchievementIndex].IsJustUnlocked = false;
                                CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                            }
                            return;
                        }
                        // NotCounter -> cai no event unlock normal abaixo.
                    }

                    int multiplier = int.TryParse(AutoLoopCount?.Trim(), out var m) && m > 0 ? m : 1;
                    await SendEventUnlockWithRetryAsync(achId, multiplier, CancellationToken.None);

                    _snackbarService.Show("Achievement Unlocked", $"{DGAchievements[AchievementIndex].Name} has been unlocked",
                        ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                    DGAchievements[AchievementIndex].IsUnlocking = false;
                    DGAchievements[AchievementIndex].IsJustUnlocked = true;
                    DGAchievements[AchievementIndex].IsUnlockable = false;
                    DGAchievements[AchievementIndex].ProgressState = StringConstants.Achieved;
                    DGAchievements[AchievementIndex].DateUnlocked = DateTime.Now;
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();

                    await Task.Delay(1500);

                    DGAchievements[AchievementIndex].IsJustUnlocked = false;
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                }
                catch
                {
                    DGAchievements[AchievementIndex].IsUnlocking = false;
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                    _snackbarService.Show("Error: Achievement Not Unlocked",
                        $"{DGAchievements[AchievementIndex].Name} was not unlocked", ControlAppearance.Danger,
                        new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                }

            }

        }

        [RelayCommand]
        public async Task UnlockAll()
        {
            var lockedAchievementIds = Achievements.Where(o => o.progressState != StringConstants.Achieved).Select(o => o.id).ToList();
            try
            {
                await _xboxRestAPI.Value.UnlockTitleBasedAchievementsAsync(serviceConfigId: AchievementResponse.achievements[0].serviceConfigId,
                    titleId: AchievementResponse.achievements[0].titleAssociations[0].id, xuid: HomeViewModel.XUIDOnly, achievementIds: lockedAchievementIds);

                _snackbarService.Show("All Achievements Unlocked", $"All Achievements for this game have been unlocked",
                    ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                var unlocktime = DateTime.Now;
                foreach (DGAchievement achievement in DGAchievements)
                {

                    if (achievement.ProgressState != StringConstants.Achieved)
                    {
                        achievement.IsUnlockable = false;
                        achievement.ProgressState = StringConstants.Achieved;
                        achievement.DateUnlocked = unlocktime;
                        achievement.VerifyState = "◐";
                    }
                }
                CollectionViewSource.GetDefaultView(DGAchievements).Refresh();

                // Verifica se o lote realmente aplicou e reporta quantas confirmaram.
                _ = VerifyAndMarkBatchAsync(lockedAchievementIds, eventBased: false, announce: true);
            }
            catch (HttpRequestException hre)
            {
                _snackbarService.Show("Error: Achievements Not Unlocked",
                                        $"{hre.Message}", ControlAppearance.Danger,
                                        new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
            }
        }

        [RelayCommand]
        public async Task RefreshAchievements()
        {
            _unlockedAchievements.Clear();

            await LoadGameInfo();
            await LoadAchievements();
            NewGame = false;
            if (HomeViewModel.Settings.AutoSpooferEnabled)
                SpoofGame();
        }

        [RelayCommand]
        public async Task SearchAndFilterAchievements()
        {
            try
            {
                if (IsEventBased)
                {
                    string DataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KrakenXboxUnlocker", "Events", "Data.json");
                    if (!File.Exists(DataPath))
                        await HomeViewModel.EnsureEventsDataAsync();

                    if (File.Exists(DataPath))
                    {
                        var data = JObject.Parse(File.ReadAllText(DataPath));
                        JArray SupportedGamesJ = (JArray)data["SupportedTitleIDs"];
                        List<int> SupportedGames = SupportedGamesJ.ToObject<List<int>>();
                        if (SupportedGames.Contains(int.Parse(TitleIDOverride)))
                        {
                            Unlockable = true;
                            EventsData = (dynamic)data[TitleIDOverride];
                        }
                    }
                }

                CollectionViewSource.GetDefaultView(DGAchievements).Refresh();

                if (string.IsNullOrWhiteSpace(SearchText) && !IsFiltered)
                {
                    _snackbarService.Show("Error", $"Please Enter Query Text", ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                    return;
                }

                DGAchievements.Clear();

                if (string.IsNullOrWhiteSpace(SearchText) && IsFiltered)
                {
                    foreach (var achievement in Achievements)
                    {
                        var gamerscore = 0;
                        if (achievement.rewards[0].type == StringConstants.Gamerscore)
                        {
                            gamerscore = int.Parse(achievement.rewards[0].value);
                        }

                        var dgAchievement = new DGAchievement()
                        {
                            Index = DGAchievements.Count,
                            ID = int.Parse(achievement.id),
                            Name = achievement.name,
                            Description = achievement.description,
                            IsSecret = achievement.isSecret,
                            DateUnlocked = DateTime.Parse(achievement.progression.timeUnlocked),
                            Gamerscore = gamerscore,
                            RarityPercentage = float.Parse(achievement.raritycurrentPercentage, CultureInfo.InvariantCulture),
                            RarityCategory = achievement.raritycurrentCategory,
                            ProgressState = achievement.progressState,
                            IsUnlockable = achievement.progressState != StringConstants.Achieved && Unlockable && !IsEventBased
                        };

                        // Sobrescreve com o estado de _unlockedAchievements, se existir.
                        if (_unlockedAchievements.ContainsKey(dgAchievement.ID))
                        {
                            var unlocked = _unlockedAchievements[dgAchievement.ID];
                            dgAchievement.IsUnlockable = unlocked.IsUnlockable;
                            dgAchievement.ProgressState = unlocked.ProgressState;
                            dgAchievement.DateUnlocked = unlocked.DateUnlocked;
                        }

                        DGAchievements.Add(dgAchievement);
                    }

                    if (IsEventBased && Unlockable)
                    {
                        foreach (var achievement in DGAchievements)
                        {
                            if (EventsData.Achievements.ContainsKey(achievement.ID.ToString()) && achievement.ProgressState != StringConstants.Achieved)
                            {
                                achievement.IsUnlockable = true;
                            }
                        }
                        CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                    }
                    IsFiltered = false;
                    return;
                }

                bool achievementsFound = false;

                foreach (var achievement in Achievements)
                {
                    if (achievement.name.Contains(SearchText, StringComparison.OrdinalIgnoreCase) || achievement.description.Contains(SearchText, StringComparison.OrdinalIgnoreCase))
                    {
                        var gamerscore = 0;
                        if (achievement.rewards[0].type == StringConstants.Gamerscore)
                        {
                            gamerscore = int.Parse(achievement.rewards[0].value);
                        }

                        var dgAchievement = new DGAchievement()
                        {
                            Index = DGAchievements.Count,
                            ID = int.Parse(achievement.id),
                            Name = achievement.name,
                            Description = achievement.description,
                            IsSecret = achievement.isSecret,
                            DateUnlocked = DateTime.Parse(achievement.progression.timeUnlocked),
                            Gamerscore = gamerscore,
                            RarityPercentage = float.Parse(achievement.raritycurrentPercentage, CultureInfo.InvariantCulture),
                            RarityCategory = achievement.raritycurrentCategory,
                            ProgressState = achievement.progressState,
                            IsUnlockable = achievement.progressState != StringConstants.Achieved && Unlockable && !IsEventBased
                        };

                        // Sobrescreve com o estado de _unlockedAchievements, se existir.
                        if (_unlockedAchievements.ContainsKey(dgAchievement.ID))
                        {
                            var unlockedAchievement = _unlockedAchievements[dgAchievement.ID];
                            dgAchievement.IsUnlockable = unlockedAchievement.IsUnlockable;
                            dgAchievement.ProgressState = unlockedAchievement.ProgressState;
                            dgAchievement.DateUnlocked = unlockedAchievement.DateUnlocked;
                        }

                        DGAchievements.Add(dgAchievement);
                        achievementsFound = true;
                    }
                }

                if (!achievementsFound)
                {
                    _snackbarService.Show("Error", $"No Achievements Found", ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                }

                if (IsEventBased && Unlockable)
                {
                    foreach (var achievement in DGAchievements)
                    {
                        if (EventsData.Achievements.ContainsKey(achievement.ID.ToString()) && achievement.ProgressState != StringConstants.Achieved)
                        {
                            achievement.IsUnlockable = true;
                        }
                    }
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                }

                IsFiltered = true;
            }
            catch (Exception ex)
            {
                _snackbarService.Show("Error", "An error occurred while searching. Please try again.", ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
            }

            await Task.CompletedTask;
        }

        #region Auto Unlocker

        // Estado do painel do Auto Unlocker (ligado pela barra acima da grade).
        [ObservableProperty] private bool _autoRunning = false;
        [ObservableProperty] private bool _autoPaused = false;
        [ObservableProperty] private bool _autoControlsEnabled = true;
        [ObservableProperty] private bool _autoHasOrder = false;
        [ObservableProperty] private string _autoStartPauseLabel = "Start";
        [ObservableProperty] private string _autoCurrentAchievement = "";
        [ObservableProperty] private string _autoCountdownText = "";
        [ObservableProperty] private string _autoStatusText = "Ready";
        [ObservableProperty] private double _autoProgressValue = 0;
        [ObservableProperty] private string _autoEstimateText = "";
        // Multiplicador de loop para conquistas de contador (padrão 1).
        [ObservableProperty] private string _autoLoopCount = "1";

        private CancellationTokenSource? _autoCts;
        private readonly List<Task> _verifyTasks = new List<Task>();
        private int _confirmedCount, _pendingCount, _failedCount;
        private int _autoIndex, _autoTotal;
        private string _autoFinalMessage = "";
        private HashSet<string> _autoSkip = new HashSet<string>();

        partial void OnAutoRunningChanged(bool value) => AutoControlsEnabled = !value;

        // Botão único Start/Pause/Resume. Start dispara o run sem bloquear (o botão segue
        // respondendo para pausar); durante a execução alterna pause/resume.
        [RelayCommand]
        public async Task ToggleAutoUnlocker()
        {
            if (AutoRunning)
            {
                AutoPaused = !AutoPaused;
                AutoStartPauseLabel = AutoPaused ? "Resume" : "Pause";
                return;
            }

            if (!IsTitleIDValid || IsSelectedGame360)
            {
                _snackbarService.Show("Auto Unlocker", "Load a supported game first.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }
            if (!HomeViewModel.InitComplete)
            {
                _snackbarService.Show("Auto Unlocker", "Sign in before using this.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }
            if (KrakenUnlocker.Services.UpdateBlocker.IsUpdatePending)
            {
                _snackbarService.Show("Update Required", "Please update Kraken to use premium features.",
                    ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ArrowDownload24), _snackbarWarningDuration);
                return;
            }
            if (!KrakenUnlocker.Services.LicenseService.IsPremium)
            {
                _snackbarService.Show("Premium Required", "Auto Unlocker requires premium. Get access at ko-fi.com/bryyz — activate in the Info tab (ℹ)",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.LockClosed24), _snackbarWarningDuration);
                return;
            }
            if (IsEventBased && EventsToken == null)
            {
                ContentDialogResult tokenResult = await _contentDialogService.ShowSimpleDialogAsync(
                    new SimpleContentDialogCreateOptions()
                    {
                        Title = "Error: You have not set an events token",
                        Content = "To unlock event based games you must supply an events token. Please refer to the guide for more information.\nPressing the \"Open Guide\" button will open the documentation and guide in your default browser.",
                        PrimaryButtonText = "Open Guide",
                        CloseButtonText = "Close",
                    });
                if (tokenResult == ContentDialogResult.Primary)
                {
                    var sInfo = new System.Diagnostics.ProcessStartInfo(OpenableLinks.EventsDocumentationUrl)
                    {
                        UseShellExecute = true,
                    };
                    System.Diagnostics.Process.Start(sInfo);
                }
                return;
            }

            var order = OrderRepository.Load(TitleIDOverride);
            if (order == null || order.Items.Count == 0)
            {
                _snackbarService.Show("Auto Unlocker", "No unlock order yet — press \"Get Unlock Order\" first.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }

            // Fire-and-forget: retorna já e mantém o botão vivo para pause/resume. RunWithOrderAsync trata seus próprios erros.
            _ = RunWithOrderAsync(order);
        }

        // Botão "Get Unlock Order". Pede um gamertag de referência e (re)constrói a ordem
        // a partir da timeline real de unlock desse jogador.
        [RelayCommand]
        public async Task GetUnlockOrder()
        {
            if (!IsTitleIDValid || IsSelectedGame360)
            {
                _snackbarService.Show("Auto Unlocker", "Load a supported game first.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }
            if (KrakenUnlocker.Services.UpdateBlocker.IsUpdatePending)
            {
                _snackbarService.Show("Update Required", "Please update Kraken to use premium features.",
                    ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ArrowDownload24), _snackbarWarningDuration);
                return;
            }
            if (!KrakenUnlocker.Services.LicenseService.IsPremium)
            {
                _snackbarService.Show("Premium Required", "Get Unlock Order requires premium. Get access at ko-fi.com/bryyz — activate in the Info tab (ℹ)",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.LockClosed24), _snackbarWarningDuration);
                return;
            }
            if (!HomeViewModel.InitComplete)
            {
                _snackbarService.Show("Auto Unlocker", "Sign in before using this.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }
            if (AutoRunning)
            {
                _snackbarService.Show("Auto Unlocker", "Stop the unlocker before changing the order.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }

            if (OrderRepository.Exists(TitleIDOverride))
            {
                var replace = await _contentDialogService.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions()
                {
                    Title = "Replace existing order?",
                    Content = "An unlock order already exists for this game. Generating a new one will replace it (delays you edited will be lost).",
                    PrimaryButtonText = "Replace",
                    CloseButtonText = "Keep current"
                });
                if (replace != ContentDialogResult.Primary)
                    return;
            }

            var gamertag = await AskReferenceGamertagAsync();
            if (string.IsNullOrWhiteSpace(gamertag))
                return;

            try
            {
                var alreadyEarned = new HashSet<string>(
                    DGAchievements.Where(a => a.ProgressState == StringConstants.Achieved)
                                  .Select(a => a.ID.ToString()));
                var order = await OrderRepository.GenerateFromReferenceAsync(
                    _xboxRestAPI.Value, TitleIDOverride, GameName, gamertag, alreadyEarned);
                OrderRepository.Save(order);

                // Jogos de evento: marca itens sem event data e oferece pular.
                if (IsEventBased)
                {
                    var noData = order.Items.Where(it => !HasEventData(it.Id)).Select(it => it.Id).ToList();
                    if (noData.Count > 0)
                    {
                        var ask = await _contentDialogService.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions()
                        {
                            Title = "Some achievements have no event data",
                            Content = $"{noData.Count} of {order.Items.Count} achievements in this order have no event data and likely won't unlock. Skip them?",
                            PrimaryButtonText = "Skip them",
                            CloseButtonText = "Keep them"
                        });
                        if (ask == ContentDialogResult.Primary)
                        {
                            var skip = OrderRepository.LoadSkip(TitleIDOverride);
                            foreach (var id in noData)
                                skip.Add(id);
                            OrderRepository.SaveSkip(TitleIDOverride, skip);
                        }
                    }
                }

                AutoHasOrder = true;
                AutoStatusText = $"Order ready — {order.Items.Count} achievements";
                _snackbarService.Show("Order created", $"{order.Items.Count} achievements queued. Press Start to begin.",
                    ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
            }
            catch (Exception ex)
            {
                _snackbarService.Show("Could not create the order", ex.Message,
                    ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
            }
        }

        // Confirma um lote de unlocks recém-enviados contra o serviço de conquistas e
        // marca cada linha "✓" quando lê Achieved. Roda em segundo plano; nunca lança.
        private async Task VerifyAndMarkBatchAsync(List<string> ids, bool eventBased, bool announce)
        {
            if (ids == null || ids.Count == 0)
                return;

            var pending = new HashSet<string>(ids);
            var deadline = DateTime.UtcNow + (eventBased ? TimeSpan.FromMinutes(3) : TimeSpan.FromSeconds(45));
            int[] backoff = { 3, 5, 8, 13, 21, 30 };
            int attempt = 0;

            while (pending.Count > 0 && DateTime.UtcNow < deadline)
            {
                var wait = backoff[Math.Min(attempt, backoff.Length - 1)];
                attempt++;
                try { await Task.Delay(TimeSpan.FromSeconds(wait)); } catch { break; }

                AchievementsResponse? resp = null;
                try
                {
                    await XboxRateLimiter.Achievements.WaitAsync(CancellationToken.None);
                    resp = await _xboxRestAPI.Value.GetAchievementsForTitleAsync(HomeViewModel.XUIDOnly, TitleIDOverride);
                }
                catch { continue; }

                var achieved = new HashSet<string>(
                    resp?.achievements?.Where(a => a.progressState == StringConstants.Achieved).Select(a => a.id)
                    ?? Enumerable.Empty<string>());

                Application.Current.Dispatcher.Invoke(() =>
                {
                    foreach (var id in pending.ToList())
                    {
                        if (achieved.Contains(id))
                        {
                            var a = DGAchievements.FirstOrDefault(x => x.ID.ToString() == id);
                            if (a != null) a.VerifyState = "◆";
                            pending.Remove(id);
                        }
                    }
                    CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                });
            }

            if (!announce)
                return;
            int confirmed = ids.Count - pending.Count;
            Application.Current.Dispatcher.Invoke(() =>
            {
                if (pending.Count == 0)
                    _snackbarService.Show("Verified", $"{confirmed} achievement(s) confirmed unlocked.",
                        ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                else
                    _snackbarService.Show("Partly confirmed",
                        $"{confirmed} of {ids.Count} confirmed; {pending.Count} still pending (Xbox may still be processing).",
                        ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
            });
        }

        // Indica se a conquista tem event data utilizável. Jogos comuns sempre "têm";
        // jogos de evento checam a entrada no template Data.json.
        private bool HasEventData(string id)
        {
            if (!IsEventBased)
                return true;
            var node = EventsData as JObject;
            var achs = node?["Achievements"] as JObject;
            return achs != null && achs[id] != null;
        }

        private string ComposeAutoStatus()
        {
            var status = $"{_autoIndex}/{_autoTotal}  •  ✓ {_confirmedCount}";
            if (_pendingCount > 0) status += $"  ⏳ {_pendingCount}";
            if (_failedCount > 0) status += $"  ✗ {_failedCount}";
            return status;
        }

        // Botão "Edit Skip List". Lista as conquistas da ordem com checkboxes
        // (marcado = incluir, desmarcado = pular) e salva os desmarcados na skip list.
        [RelayCommand]
        public async Task EditSkipList()
        {
            if (AutoRunning)
            {
                _snackbarService.Show("Auto Unlocker", "Stop the unlocker before editing the skip list.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }
            await EditSkipListForTitleAsync(TitleIDOverride);
        }

        // Reutilizável pela fila: edita a skip list de um título específico.
        public async Task EditSkipListForTitleAsync(string titleId)
        {
            var order = OrderRepository.Load(titleId);
            if (order == null || order.Items.Count == 0)
            {
                _snackbarService.Show("Auto Unlocker", "No unlock order yet for this game.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }

            var skip = OrderRepository.LoadSkip(titleId);

            var header = new System.Windows.Controls.TextBlock
            {
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8)
            };

            var boxes = new List<(System.Windows.Controls.CheckBox cb, UnlockOrderItem item)>();
            var list = new System.Windows.Controls.StackPanel();
            foreach (var item in order.Items)
            {
                var cb = new System.Windows.Controls.CheckBox
                {
                    Content = $"{item.Name}  —  {FormatTime(item.DelaySeconds)}  •  {item.Gamerscore}G",
                    IsChecked = !skip.Contains(item.Id),
                    Margin = new Thickness(0, 2, 0, 2)
                };
                boxes.Add((cb, item));
                list.Children.Add(cb);
            }

            void UpdateSummary()
            {
                long seconds = 0;
                int included = 0;
                foreach (var (cb, item) in boxes)
                {
                    if (cb.IsChecked == true)
                    {
                        included++;
                        seconds += item.DelaySeconds;
                    }
                }
                header.Text = $"{included} of {order.Items.Count} included  •  estimated time {FormatTime(seconds)}";
            }
            foreach (var (cb, _) in boxes)
            {
                cb.Checked += (_, _) => UpdateSummary();
                cb.Unchecked += (_, _) => UpdateSummary();
            }
            UpdateSummary();

            var scroll = new System.Windows.Controls.ScrollViewer
            {
                Content = list,
                MaxHeight = 320,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
            };
            var panel = new System.Windows.Controls.StackPanel { MinWidth = 400 };
            panel.Children.Add(header);
            panel.Children.Add(scroll);

            var result = await _contentDialogService.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions()
            {
                Title = $"Skip List — {order.GameName}",
                Content = panel,
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel"
            });

            if (result == ContentDialogResult.Primary)
            {
                var newSkip = new HashSet<string>();
                foreach (var (cb, item) in boxes)
                {
                    if (cb.IsChecked != true)
                        newSkip.Add(item.Id);
                }
                OrderRepository.SaveSkip(titleId, newSkip);
                _snackbarService.Show("Skip list saved", $"{newSkip.Count} achievement(s) will be skipped.",
                    ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
            }
        }

        // Botão "Edit Delays". Permite ajustar a espera (em segundos) antes de cada
        // unlock e salva de volta na ordem.
        [RelayCommand]
        public async Task EditDelays()
        {
            if (AutoRunning)
            {
                _snackbarService.Show("Auto Unlocker", "Stop the unlocker before editing delays.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }
            if (KrakenUnlocker.Services.UpdateBlocker.IsUpdatePending)
            {
                _snackbarService.Show("Update Required", "Please update Kraken to use premium features.",
                    ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ArrowDownload24), _snackbarWarningDuration);
                return;
            }
            if (!KrakenUnlocker.Services.LicenseService.IsPremium)
            {
                _snackbarService.Show("Premium Required", "Edit Delays requires premium. Get access at ko-fi.com/bryyz — activate in the Info tab (ℹ)",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.LockClosed24), _snackbarWarningDuration);
                return;
            }
            await EditDelaysForTitleAsync(TitleIDOverride);
        }

        // Reutilizável pela fila: edita os delays de um título específico.
        public async Task EditDelaysForTitleAsync(string titleId)
        {
            var order = OrderRepository.Load(titleId);
            if (order == null || order.Items.Count == 0)
            {
                _snackbarService.Show("Auto Unlocker", "No unlock order yet for this game.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }

            // ── Column headers ─────────────────────────────────────────────
            var redBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 200, 50, 50));
            var headerRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
            headerRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
            headerRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(80) });
            headerRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(85) });
            var emptyHeader = new System.Windows.Controls.TextBlock();
            System.Windows.Controls.Grid.SetColumn(emptyHeader, 0);
            var secHeader = new System.Windows.Controls.TextBlock
            {
                Text = "Seconds",
                Foreground = redBrush,
                FontWeight = System.Windows.FontWeights.Bold,
                TextAlignment = System.Windows.TextAlignment.Right,
                Margin = new Thickness(0, 0, 4, 0)
            };
            System.Windows.Controls.Grid.SetColumn(secHeader, 1);
            var minHeader = new System.Windows.Controls.TextBlock
            {
                Text = "Minutes",
                Foreground = redBrush,
                FontWeight = System.Windows.FontWeights.Bold,
                TextAlignment = System.Windows.TextAlignment.Right,
                Margin = new Thickness(0, 0, 0, 0)
            };
            System.Windows.Controls.Grid.SetColumn(minHeader, 2);
            headerRow.Children.Add(emptyHeader);
            headerRow.Children.Add(secHeader);
            headerRow.Children.Add(minHeader);

            // ── Time until next column ──────────────────────────────────────
            var hint = new System.Windows.Controls.TextBlock
            {
                Text = "Delay before each achievement unlocks. First is usually 0. Editing seconds or minutes syncs both.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.6,
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 10)
            };

            var rows = new List<(System.Windows.Controls.TextBox secBox, System.Windows.Controls.TextBox nextBox, int index, UnlockOrderItem item)>();
            var list = new System.Windows.Controls.StackPanel();

            for (int idx = 0; idx < order.Items.Count; idx++)
            {
                var item = order.Items[idx];
                bool isLast = idx == order.Items.Count - 1;

                var row = new System.Windows.Controls.Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(80) });
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(85) });

                var label = new System.Windows.Controls.TextBlock
                {
                    Text = item.Name,
                    TextTrimming = System.Windows.TextTrimming.CharacterEllipsis,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                System.Windows.Controls.Grid.SetColumn(label, 0);

                var secBox = new System.Windows.Controls.TextBox
                {
                    Text = item.DelaySeconds.ToString(),
                    TextAlignment = System.Windows.TextAlignment.Right,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0),
                    ToolTip = "Seconds"
                };
                System.Windows.Controls.Grid.SetColumn(secBox, 1);

                var nextSecs = item.DelaySeconds;
                var nextBox = new System.Windows.Controls.TextBox
                {
                    Text = FormatHHMMSS(nextSecs),
                    TextAlignment = System.Windows.TextAlignment.Right,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, 170, 170, 170)),
                    ToolTip = "Time until next achievement (hh:mm:ss)"
                };
                System.Windows.Controls.Grid.SetColumn(nextBox, 2);

                row.Children.Add(label);
                row.Children.Add(secBox);
                row.Children.Add(nextBox);
                list.Children.Add(row);
                rows.Add((secBox, nextBox, idx, item));
            }

            // Two-way sync — each row shows its own delay in both formats
            foreach (var (secBox, nextBox, idx, item) in rows)
            {
                bool syncing = false;

                // secBox changed → update this row's nextBox (same delay, different format)
                secBox.TextChanged += (_, _) =>
                {
                    if (syncing) return;
                    syncing = true;
                    try
                    {
                        if (long.TryParse(secBox.Text?.Trim(), out var s) && s >= 0)
                        {
                            item.DelaySeconds = s;
                            nextBox.Text = FormatHHMMSS(s);
                        }
                    }
                    finally { syncing = false; }
                };

                // nextBox changed → parse hh:mm:ss, update this row's secBox
                nextBox.TextChanged += (_, _) =>
                {
                    if (syncing) return;
                    syncing = true;
                    try
                    {
                        var cleaned = nextBox.Text?.Trim();
                        var parts = cleaned?.Split(':');
                        if (parts?.Length == 3
                            && int.TryParse(parts[0], out var h)
                            && int.TryParse(parts[1], out var m)
                            && int.TryParse(parts[2], out var s))
                        {
                            long total = h * 3600 + m * 60 + s;
                            item.DelaySeconds = total;
                            secBox.Text = total.ToString();
                        }
                    }
                    finally { syncing = false; }
                };
            }

            var scroll = new System.Windows.Controls.ScrollViewer
            {
                Content = list,
                MaxHeight = 300,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
            };
            var panel = new System.Windows.Controls.StackPanel { MinWidth = 460 };
            panel.Children.Add(hint);
            panel.Children.Add(headerRow);
            panel.Children.Add(scroll);

            var result = await _contentDialogService.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions()
            {
                Title = $"Edit Delays — {order.GameName}",
                Content = panel,
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel"
            });

            if (result == ContentDialogResult.Primary)
            {
                foreach (var (secBox, nextBox, idx, item) in rows)
                {
                    if (long.TryParse(secBox.Text?.Trim(), out var seconds) && seconds >= 0)
                        item.DelaySeconds = seconds;
                }
                OrderRepository.Save(order);
                _snackbarService.Show("Delays saved", $"Total run time ~{FormatTime(order.TotalDurationSeconds)}.",
                    ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
            }
        }

        // Ao abrir um jogo com unlock em andamento, oferece continuar.
        private async Task CheckResumeAsync()
        {
            if (!IsTitleIDValid || IsSelectedGame360)
                return;
            // Só perguntamos uma vez por jogo nesta sessão.
            if (_resumePrompted.Contains(TitleIDOverride))
                return;
            // Precisa existir ordem salva E um estado em andamento.
            if (!OrderRepository.Exists(TitleIDOverride) || OrderRepository.LoadState(TitleIDOverride) == null)
                return;
            // Jogo de evento sem token válido: não dá para retomar agora.
            if (IsEventBased && EventsToken == null)
                return;

            if (!KrakenUnlocker.Services.LicenseService.IsPremium)
                return;

            _resumePrompted.Add(TitleIDOverride);

            var answer = await _contentDialogService.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions()
            {
                Title = "Continue unlock?",
                Content = $"There is an automatic unlock in progress for \"{GameName}\". Continue from where it stopped?",
                PrimaryButtonText = "Continue",
                CloseButtonText = "Not now"
            });

            if (answer == ContentDialogResult.Primary)
            {
                var order = OrderRepository.Load(TitleIDOverride);
                if (order != null && order.Items.Count > 0)
                    _ = RunWithOrderAsync(order); // controlado pelo painel; não bloqueia a navegação
            }
        }

        // Mostra um diálogo pedindo o gamertag de referência. Retorna o texto ou null se cancelar.
        private async Task<string?> AskReferenceGamertagAsync()
        {
            var box = new Wpf.Ui.Controls.TextBox
            {
                PlaceholderText = "Enter the gamertag",
                MinWidth = 300
            };
            var panel = new System.Windows.Controls.StackPanel();
            panel.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = "Enter the gamertag of a player who has already completed this game. The order will copy their real unlock times so it looks natural.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            panel.Children.Add(box);

            var result = await _contentDialogService.ShowSimpleDialogAsync(new SimpleContentDialogCreateOptions()
            {
                Title = "Create Unlock Order",
                Content = panel,
                PrimaryButtonText = "Generate",
                CloseButtonText = "Cancel"
            });

            return result == ContentDialogResult.Primary ? box.Text?.Trim() : null;
        }

        // Botão "Stop" (visível só durante a execução). Cancela o run; o estado salvo
        // permite retomar depois.
        [RelayCommand]
        public void StopAutoUnlocker()
        {
            _autoCts?.Cancel();
            AutoPaused = false;
            AutoStartPauseLabel = "Start";
            AutoCountdownText = "Stopping...";
        }

        // Executa a ordem e alimenta o painel acima da grade. Não bloqueia: o motor roda
        // em segundo plano, o painel reflete o progresso ao vivo e cada unlock é
        // verificado em background mantendo o ritmo natural enquanto ✓/⏳ se preenchem.
        private RtaAchievementStream? _autoRta;
        private CancellationTokenSource? _spoofCts;
        private Task? _spoofPing;

        // Mantém a presença do jogo spoofado viva durante toda a execução reenviando o
        // heartbeat a cada 5 minutos (a mesma chamada do Auto Spoofer).
        private async Task SpoofPingLoopAsync(string titleId, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromMinutes(5), token); }
                catch (OperationCanceledException) { return; }
                try { await _xboxRestAPI.Value.SendHeartbeatAsync(HomeViewModel.XUIDOnly, titleId); }
                catch { /* best-effort; o próximo ping tenta de novo */ }
            }
        }

        private async Task RunWithOrderAsync(UnlockOrder order, CancellationToken externalToken = default)
        {
            if (AutoRunning)
                return;

            // Liga o cancelamento externo (fila) ao cancelamento interno do run.
            _autoCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            _verifyTasks.Clear();
            _confirmedCount = _pendingCount = _failedCount = 0;
            _autoIndex = 0;
            _autoTotal = order.Items.Count;
            _autoFinalMessage = "";
            _autoSkip = OrderRepository.LoadSkip(TitleIDOverride);

            AutoRunning = true;
            AutoPaused = false;
            AutoStartPauseLabel = "Pause";
            AutoCurrentAchievement = "";
            AutoCountdownText = "Starting...";
            AutoProgressValue = 0;
            AutoStatusText = ComposeAutoStatus();

            // Itens que o motor pula direto: já obtidos + skip list.
            var alreadyUnlocked = new HashSet<string>(
                DGAchievements.Where(a => a.ProgressState == StringConstants.Achieved)
                              .Select(a => a.ID.ToString()));
            alreadyUnlocked.UnionWith(_autoSkip);

            // Pré-aquece o token de eventos em background (login WAM ~10-15s): os
            // itens reusam o cache de 3 min, então o 1º não paga o login. O CTS do
            // run cancela o pré-aquece no Stop.
            if (IsEventBased)
                _ = HomeViewModel.GetFreshEventsTokenAsync(HomeViewModel.XUIDOnly, _autoCts.Token);

            // Stream RTA best-effort para acelerar a verificação (fail-open: null = só polling).
            var scid = AchievementResponse?.achievements?.FirstOrDefault()?.serviceConfigId ?? "";
            try
            {
                _autoRta = await RtaAchievementStream.TryStartAsync(
                    HomeViewModel.XAUTH, HomeViewModel.XUIDOnly, scid, _autoCts.Token);
            }
            catch { _autoRta = null; }

            // Mantém a presença no título durante todo o run: spoof agora, depois ping a
            // cada 5 min (CTS próprio para a verificação não ser cortada no stop).
            _spoofCts = new CancellationTokenSource();
            try { await _xboxRestAPI.Value.SendHeartbeatAsync(HomeViewModel.XUIDOnly, TitleIDOverride); }
            catch { /* best-effort */ }
            _spoofPing = SpoofPingLoopAsync(TitleIDOverride, _spoofCts.Token);

            // Callback de progresso do motor -> painel (thread de UI).
            Action<AutoProgress> report = progress => Application.Current.Dispatcher.Invoke(() =>
            {
                _autoIndex = progress.Index;
                _autoTotal = progress.Total;
                AutoCurrentAchievement = progress.AchievementName ?? "";

                if (!string.IsNullOrEmpty(progress.Message) && progress.Message != "Unlocking")
                    AutoCountdownText = progress.Message;
                else if (progress.SecondsRemaining >= 0)
                    AutoCountdownText = $"Next in {FormatTime(progress.SecondsRemaining)}";
                else
                    AutoCountdownText = "Unlocking...";

                AutoProgressValue = progress.Total > 0 ? (double)progress.Index / progress.Total : 0;
                AutoStatusText = ComposeAutoStatus();

                // Fim estimado = countdown atual + delays dos itens restantes (ignorando a skip list).
                long remaining = progress.SecondsRemaining > 0 ? progress.SecondsRemaining : 0;
                for (int k = progress.Index; k < order.Items.Count; k++)
                    if (!_autoSkip.Contains(order.Items[k].Id))
                        remaining += order.Items[k].DelaySeconds;
                AutoEstimateText = (!progress.Completed && remaining > 0)
                    ? $"Est. finish ~{DateTime.Now.AddSeconds(remaining):HH:mm}"
                    : "";

                if (progress.Completed)
                    _autoFinalMessage = progress.Message;
            });

            var engine = new KrakenUnlocker.Services.AutoUnlock.AutoUnlocker(TitleIDOverride);
            try
            {
                await Task.Run(() => engine.RunAsync(
                    order, UnlockItemAsync, alreadyUnlocked, report, () => AutoPaused, _autoCts.Token));
            }
            catch { /* o motor é seguro a cancelamento; defensivo */ }

            // Deixa as verificações em background pendentes terminarem (ou cancelarem).
            try { await Task.WhenAll(_verifyTasks.ToArray()); } catch { }

            // Para o spoof ping (token separado do run/verify).
            _spoofCts?.Cancel();
            try { if (_spoofPing != null) await _spoofPing; } catch { }
            _spoofCts?.Dispose();
            _spoofCts = null;
            _spoofPing = null;

            // Desmonta RTA + estado do run.
            _autoRta?.Dispose();
            _autoRta = null;
            _autoCts?.Dispose();
            _autoCts = null;

            AutoRunning = false;
            AutoPaused = false;
            AutoStartPauseLabel = "Start";
            AutoCurrentAchievement = "";
            AutoCountdownText = "";
            AutoEstimateText = "";
            AutoStatusText = ComposeAutoStatus();

            // Resumo final.
            if (_autoFinalMessage == "Completed")
                _snackbarService.Show("Auto Unlocker",
                    $"Done — ✓ {_confirmedCount} confirmed" + (_pendingCount > 0 ? $", ⏳ {_pendingCount} still pending" : "") + ".",
                    ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
            else if (!string.IsNullOrEmpty(_autoFinalMessage) && _autoFinalMessage.StartsWith("Failed"))
                _snackbarService.Show("Auto Unlocker", _autoFinalMessage,
                    ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
            else
                _snackbarService.Show("Auto Unlocker", "Stopped — it will continue from where it stopped next time.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
        }

        // Ponto de entrada da fila: roda um título do começo ao fim reaproveitando todo o
        // motor do auto unlocker (ordem, RTA, verificação). Gera a ordem pelo gamertag de
        // referência se ainda não existir. Retorna true quando concluiu por completo.
        public async Task<QueueRunResult> RunQueuedTitleAsync(string titleId, string gamertag, CancellationToken ct)
        {
            if (AutoRunning) return QueueRunResult.Invalid;

            TitleIDOverride = titleId;
            TitleID = "0";
            await LoadGameInfo();
            if (!IsTitleIDValid || IsSelectedGame360) return QueueRunResult.Invalid;
            await LoadAchievements();

            // Já 100%? marca como concluído sem rodar nada.
            if (DGAchievements.Count > 0 && DGAchievements.All(a => a.ProgressState == StringConstants.Achieved))
                return QueueRunResult.AlreadyComplete;

            var order = OrderRepository.Load(titleId);
            if (order == null || order.Items.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(gamertag)) return QueueRunResult.Invalid;
                var earned = new HashSet<string>(
                    DGAchievements.Where(a => a.ProgressState == StringConstants.Achieved)
                                  .Select(a => a.ID.ToString()));
                try
                {
                    order = await OrderRepository.GenerateFromReferenceAsync(
                        _xboxRestAPI.Value, titleId, GameName, gamertag, earned);
                    OrderRepository.Save(order);
                }
                catch { return QueueRunResult.Failed; }
            }
            if (order.Items.Count == 0) return QueueRunResult.AlreadyComplete;

            await RunWithOrderAsync(order, ct);
            return _autoFinalMessage == "Completed" ? QueueRunResult.Completed : QueueRunResult.Failed;
        }

        // Botão "Add to Queue" da tela de Achievements: enfileira o jogo aberto agora.
        // Precisa de uma ordem já gerada (o usuário cria com "Get Unlock Order").
        [RelayCommand]
        public void AddToQueue()
        {
            if (!IsTitleIDValid || IsSelectedGame360)
            {
                _snackbarService.Show("Queue", "Load a supported game first.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }
            if (!OrderRepository.Exists(TitleIDOverride))
            {
                _snackbarService.Show("Queue", "Press \"Get Unlock Order\" first, then add it to the queue.",
                    ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }
            // Resolve a fila pelo container (evita dependência circular no construtor).
            KrakenUnlocker.App.GetService<QueueViewModel>()?.AddGameDirect(TitleIDOverride, GameName);
        }

        // Checagem barata em memória: a conquista tem requisito de contador (target > 1)?
        // Usa o AchievementResponse já carregado, então não-contadores não pagam leitura extra.
        private bool LooksLikeCounter(string id)
        {
            var ach = AchievementResponse?.achievements?.FirstOrDefault(a => a.id == id);
            var req = ach?.progression?.requirements?
                .FirstOrDefault(r => long.TryParse(r.target, out var t) && t > 1);
            return req != null;
        }

        // Envia o unlock de evento e recupera sozinho de token expirado (401/403):
        // renova forçado via WAM e tenta uma única vez com o token novo. O token
        // normal é cacheado (3 min), então o login silencioso de ~10-15s não roda
        // a cada unlock.
        private async Task SendEventUnlockWithRetryAsync(string achievementId, int multiplier, CancellationToken token)
        {
            var unlocker = new EventUnlocker(_xboxRestAPI.Value, TitleIDOverride, HomeViewModel.XUIDOnly, EventsToken);
            try
            {
                await unlocker.UnlockAsync(achievementId, (JObject)EventsData, multiplier, token);
            }
            catch (Exception ex) when (ex.Message.StartsWith("Event token expired"))
            {
                var fresh = await HomeViewModel.GetFreshEventsTokenAsync(HomeViewModel.XUIDOnly, token, force: true);
                if (fresh != null) EventsToken = fresh;
                var retry = new EventUnlocker(_xboxRestAPI.Value, TitleIDOverride, HomeViewModel.XUIDOnly, EventsToken);
                await retry.UnlockAsync(achievementId, (JObject)EventsData, multiplier, token);
            }
        }

        // Envia o unlock de um item da ordem. Retorna o resultado com a razão de falha
        // (se houver) pro motor exibir um erro específico — token expirado, HTTP 429,
        // conquista sem dados de evento, etc. O token cancela a chamada no Stop.
        private async Task<UnlockItemResult> UnlockItemAsync(UnlockOrderItem item, CancellationToken token)
        {
            bool eventBased = IsEventBased;

            // Gate de integridade por item: barato (timestamp em memória) quando já
            // verificamos online nesta sessão. Build adulterado não roda a ação paga.
            bool integrityVerified;
            try { integrityVerified = await IntegrityService.EnsureVerifiedAsync(); }
            catch (Exception ex) { return new UnlockItemResult(false, $"Integrity check error: {ex.Message}"); }
            if (!integrityVerified)
                return new UnlockItemResult(false, "Integrity verification failed");

            // Token fresco para eventos: re-sonda o WAM agora (o mint GDK não credita).
            // O login silencioso é instável, então tenta de novo a cada item da ordem.
            if (eventBased)
            {
                try
                {
                    var freshToken = await HomeViewModel.GetFreshEventsTokenAsync(HomeViewModel.XUIDOnly, token);
                    if (freshToken != null) EventsToken = freshToken;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { return new UnlockItemResult(false, $"Events token refresh error: {ex.Message}"); }
            }

            // Caminho de contador: para conquistas de evento que parecem contador
            // (target > 1), sonda + mede + completa até o alvo. Faz a própria verificação,
            // então marca a linha inline e pula o verify em background.
            if (eventBased && LooksLikeCounter(item.Id))
            {
                CounterResult counter;
                string? counterError = null;
                try
                {
                    var cu = new CounterUnlocker(_xboxRestAPI.Value, TitleIDOverride, HomeViewModel.XUIDOnly, EventsToken);
                    counter = await cu.RunAsync(item.Id, (JObject)EventsData, token);
                }
                catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
                {
                    counter = CounterResult.Failed;
                    counterError = "The Xbox service did not respond in time (timeout).";
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { counter = CounterResult.Failed; counterError = ex.Message; }

                if (counter == CounterResult.Failed)
                    return new UnlockItemResult(false, counterError);

                if (counter != CounterResult.NotCounter)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        var a = DGAchievements.FirstOrDefault(x => x.ID.ToString() == item.Id);
                        if (a != null) a.IsUnlockable = false;
                        if (counter == CounterResult.Achieved)
                        {
                            _confirmedCount++;
                            if (a != null)
                            {
                                a.ProgressState = StringConstants.Achieved; a.DateUnlocked = DateTime.Now; a.VerifyState = "◆";
                                _snackbarService.Show("Achievement Unlocked", $"{a.Name} has been unlocked", ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                            }
                        }
                        else
                        {
                            _pendingCount++;
                            if (a != null) a.VerifyState = "◐";
                        }
                        AutoStatusText = ComposeAutoStatus();
                        CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
                    });
                    return new UnlockItemResult(true);
                }
                // counter == NotCounter -> cai no event unlock normal.
            }

            try
            {
                if (eventBased)
                {
                    int multiplier = int.TryParse(AutoLoopCount?.Trim(), out var m) && m > 0 ? m : 1;
                    await SendEventUnlockWithRetryAsync(item.Id, multiplier, token);
                }
                else
                {
                    // (UnlockTitleBasedAchievementsAsync aplica rate limit internamente.)
                    await _xboxRestAPI.Value.UnlockTitleBasedAchievementAsync(
                        AchievementResponse.achievements[0].serviceConfigId,
                        AchievementResponse.achievements[0].titleAssociations[0].id,
                        HomeViewModel.XUIDOnly, item.Id, token);
                }
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            {
                return new UnlockItemResult(false, "The Xbox service did not respond in time (timeout).");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new UnlockItemResult(false, ex.Message);
            }

            // UI otimista: marca como Achieved já (igual ao unlock manual) com "◐".
            // A verificação em background promove para "◆"; nunca reverte o Achieved.
            Application.Current.Dispatcher.Invoke(() =>
            {
                var targetAch = DGAchievements.FirstOrDefault(a => a.ID.ToString() == item.Id);
                if (targetAch != null)
                {
                    targetAch.IsUnlockable = false;
                    targetAch.ProgressState = StringConstants.Achieved;
                    targetAch.DateUnlocked = DateTime.Now;
                    targetAch.VerifyState = "◐";
                }
                CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
            });

            // Verifica em background para o cronograma manter o ritmo natural.
            _verifyTasks.Add(VerifyAndMarkAsync(item, eventBased, token));
            return new UnlockItemResult(true);
        }

        // Confirmação em background de um unlock via serviço de conquistas
        // (acelerada por RTA quando disponível, senão por polling). Atualiza a linha e os contadores.
        private async Task VerifyAndMarkAsync(UnlockOrderItem item, bool eventBased, CancellationToken token)
        {
            var verifier = new UnlockVerifier(_xboxRestAPI.Value, HomeViewModel.XUIDOnly, TitleIDOverride);
            var outcome = await verifier.WaitForAchievedAsync(item.Id, eventBased, token, _autoRta);

            Application.Current.Dispatcher.Invoke(() =>
            {
                var targetAch = DGAchievements.FirstOrDefault(a => a.ID.ToString() == item.Id);
                switch (outcome)
                {
                    case VerifyOutcome.Confirmed:
                        _confirmedCount++;
                        if (targetAch != null)
                        {
                            targetAch.IsUnlockable = false;
                            targetAch.ProgressState = StringConstants.Achieved;
                            targetAch.DateUnlocked = DateTime.Now;
                            targetAch.VerifyState = "◆";
                            _snackbarService.Show("Achievement Unlocked", $"{targetAch.Name} has been unlocked", ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                        }
                        break;
                    case VerifyOutcome.Pending:
                        _pendingCount++;
                        if (targetAch != null)
                            targetAch.VerifyState = "⏳";
                        break;
                    case VerifyOutcome.Cancelled:
                        if (targetAch != null)
                            targetAch.VerifyState = "⏳";
                        break;
                }
                AutoStatusText = ComposeAutoStatus();
                CollectionViewSource.GetDefaultView(DGAchievements).Refresh();
            });
        }

        // Formata segundos em HH:MM:SS (sempre com horas).
        private static string FormatHHMMSS(long seconds)
        {
            var h = seconds / 3600;
            var m = (seconds % 3600) / 60;
            var s = seconds % 60;
            return $"{h:D2}:{m:D2}:{s:D2}";
        }

        // Formata segundos conforme a preferência do usuário.
        private string FormatTime(long seconds)
        {
            var fmt = HomeViewModel.Settings.TimeFormat ?? "MM:SS";
            var h = seconds / 3600;
            var m = (seconds % 3600) / 60;
            var s = seconds % 60;

            return fmt switch
            {
                "HH:MM:SS" => $"{h:00}:{m:00}:{s:00}",
                "12h" => h > 0
                    ? $"{h}h {m:D2}m"
                    : $"{m}m {s:D2}s",
                _ => h > 0 ? $"{h:00}:{m:00}:{s:00}" : $"{m:00}:{s:00}",  // MM:SS default
            };
        }

        #endregion
    }
}
