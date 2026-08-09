using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wpf.Ui.Common;
using Wpf.Ui.Contracts;
using Wpf.Ui.Controls;

namespace KrakenUnlocker.ViewModels.Pages
{
    public partial class ImageItem : ObservableObject
    {
        [ObservableProperty]
        private ImageSource _imageSource;

        [ObservableProperty]
        private string? _toolTip;
    }

    public partial class HomeViewModel : ObservableObject// , INavigationAware
    {
        public static string ToolVersion = "1.14.3";
        public static string EventsVersion = "1.0";

        private static readonly HttpClient _badgeClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        [ObservableProperty] private string? _gamerPic = "pack://application:,,,/Assets/cirno.png";
        [ObservableProperty] private string? _gamerTag = "Unknown";
        [ObservableProperty] private string? _xuid = "Unknown";
        [ObservableProperty] private string? _gamerScore = "Unknown";
        [ObservableProperty] private string? _profileRep = "Unknown";
        [ObservableProperty] private string? _accountTier = "Unknown";
        [ObservableProperty] private string? _currentlyPlaying = "Unknown";
        [ObservableProperty] private string? _activeDevice = "Unknown";
        [ObservableProperty] private string? _isVerified = "Unknown";
        [ObservableProperty] private string? _location = "Unknown";
        [ObservableProperty] private string? _tenure = "Unknown";
        [ObservableProperty] private string? _following = "Unknown";
        [ObservableProperty] private string? _followers = "Unknown";
        [ObservableProperty] private string? _gamepass = "Unknown";
        [ObservableProperty] private string? _bio = "";
        [ObservableProperty] private string _loginText = "Login";
        [ObservableProperty] public static bool _isLoggedIn = false;
        [ObservableProperty] public static bool _updateAvaliable = false;
        [ObservableProperty] private ObservableCollection<ImageItem> _watermarks = new ObservableCollection<ImageItem>();

        private Lazy<XboxRestAPI> _xboxRestAPI;
        private readonly Lazy<GithubRestApi> _gitHubRestAPI = new Lazy<GithubRestApi>();
        private System.Windows.Threading.DispatcherTimer? _tokenRefreshTimer;
        private global::Windows.Security.Credentials.WebAccount? _currentWamAccount;
        private string? _selectedGdkXuid;  // definido no login via cache do Gaming Services (GDK)

        public static int SpoofingStatus = 0; // 0 = NotSpoofing, 1 = Spoofing, 2 = AutoSpoofing
        public static string SpoofedTitleID = "0";
        public static string AutoSpoofedTitleID = "0";

        public HomeViewModel(ISnackbarService snackbarService, IContentDialogService contentDialogService)
        {
            _snackbarService = snackbarService;
            _contentDialogService = contentDialogService;

            // Assume que XAUTH e o idioma do sistema já estão definidos quando isto é instanciado
            _xboxRestAPI = new Lazy<XboxRestAPI>(() => new XboxRestAPI(XAUTH));
        }
        private readonly ISnackbarService _snackbarService;
        private TimeSpan _snackbarDuration = TimeSpan.FromSeconds(4);
        private readonly IContentDialogService _contentDialogService;

        [RelayCommand]
        private void RefreshProfile()
        {
            GrabProfile();
        }

        public static string XAUTH = "";
        public static string XUIDOnly = "";
        public static bool InitComplete = false;
        // Fires whenever a login succeeds so other ViewModels can react
        public static event Action? LoginCompleted;
        private bool _isInitialized = false;
        string SettingsFilePath = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KrakenXboxUnlocker"), "settings.json");
        string EventsMetaFilePath = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KrakenXboxUnlocker"), "Events", "meta.json");

        // Contas WAM (carregadas na inicialização, escolhidas via popup)
        private List<global::Windows.Security.Credentials.WebAccount> _wamAccounts = new();

        public async Task OnNavigatedToAsync()
        {
            if (!_isInitialized)
                await InitializeViewModel();
        }
        public Task OnNavigatedFromAsync() { return Task.CompletedTask; }

        #region Update
        private async void CheckForToolUpdates()
        {
            if (ToolVersion == "EmptyDevToolVersion")
                return;

            // Pre-release builds are tagged "PRE-<commit>"; everything else is a standard
            // release. Pre-releases look in the prerelease list; standard builds use
            // /releases/latest (which excludes pre-releases, so standard users never get one).
            var isPreRelease = ToolVersion.StartsWith("PRE-");

            try
            {
                GitHubRelease? release;
                try
                {
                    release = isPreRelease
                        ? await _gitHubRestAPI.Value.GetLatestPreReleaseAsync()
                        : await _gitHubRestAPI.Value.GetLatestReleaseAsync();
                }
                catch (Exception ex)
                {
                    EventsLog($"Update check failed: {ex.Message}");
                    _snackbarService.Show("Update check failed", "Could not reach GitHub to check for updates.",
                        ControlAppearance.Caution, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                    return;
                }

                if (release?.TagName == null)
                    return;
                var relNorm = release.TagName.TrimStart('v').Trim();
                var toolNorm = ToolVersion.TrimStart('v').Trim();
                if (string.Equals(relNorm, toolNorm, StringComparison.OrdinalIgnoreCase))
                    return;
                if (Version.TryParse(relNorm, out var relVer) && Version.TryParse(toolNorm, out var toolVer))
                {
                    if (relVer.Major == toolVer.Major && relVer.Minor == toolVer.Minor)
                        return;
                }

                KrakenUnlocker.Services.UpdateBlocker.SetHardBlocked(release);
                var updateWindow = new KrakenUnlocker.Views.Windows.UpdateWindow(release, hardBlock: true);
                updateWindow.ShowDialog();
                System.Windows.Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                EventsLog($"Update check crashed: {ex.Message}");
            }
        }

        private async void CheckForEventUpdates()
        {
            if (EventsVersion == "EmptyDevEventsVersion")
                return;
            EventsUpdateResponse? response = null;
            try
            {
                response = await _gitHubRestAPI.Value.CheckForEventUpdatesAsync();
            }
            catch
            {
                // Events metadata isn't hosted here (or the network is offline) — that's
                // non-fatal, so just skip the update check rather than popping an error.
                return;
            }
            if (response == null)
                return;
            var EventsTimestamp = 0;
            if (File.Exists(EventsMetaFilePath))
            {
                var metaJson = File.ReadAllText(EventsMetaFilePath);
                var meta = JsonConvert.DeserializeObject<EventsUpdateResponse>(metaJson);
                EventsTimestamp = meta.Timestamp;
            }

            if (response.Timestamp > EventsTimestamp && response.DataVersion == EventsVersion)
            {
                _snackbarService.Show("Downloading Events Update...", "Please wait", ControlAppearance.Info, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                UpdateEvents();
            }
        }

        private async void UpdateEvents()
        {
            string KrakenXboxUnlockerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KrakenXboxUnlocker");
            string backupFolderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "KrakenXboxUnlocker", "Events", "Backup");
            Directory.CreateDirectory(backupFolderPath);
            string eventsFolderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "KrakenXboxUnlocker", "Events");
            string[] eventFiles = Directory.GetFiles(eventsFolderPath);
            string[] backupFiles = Directory.GetFiles(backupFolderPath);

            foreach (string file in backupFiles)
            {
                File.Delete(file);
            }
            foreach (string eventFile in eventFiles)
            {
                string fileName = Path.GetFileName(eventFile);
                string destinationPath = Path.Combine(backupFolderPath, fileName);
                File.Move(eventFile, destinationPath, true);
            }

            try
            {
                await DownloadEventsAsync();
                _snackbarService.Show("Events Update Complete", "Events have been updated to the latest version.", ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
            }
            catch
            {
                _snackbarService.Show("Events Update Failed", "Could not download events data. Please check your internet connection.", ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
            }
        }

        /// <summary>
        /// Downloads events data on-demand if Data.json is missing.
        /// Returns true if Data.json exists after the call.
        /// </summary>
        public static async Task<bool> EnsureEventsDataAsync()
        {
            var dataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "KrakenXboxUnlocker", "Events", "Data.json");

            if (File.Exists(dataPath))
            {
                try
                {
                    var json = File.ReadAllText(dataPath);
                    if (json.Length > 100 && json.Contains("SupportedTitleIDs"))
                        return true;
                }
                catch { }
            }

            try
            {
                await DownloadEventsAsync();
                return File.Exists(dataPath);
            }
            catch
            {
                return false;
            }
        }

        private static async Task DownloadEventsAsync()
        {
            string krakenPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "KrakenXboxUnlocker");
            string eventsPath = Path.Combine(krakenPath, "Events");
            string encPath = Path.Combine(krakenPath, "Events.enc");

            Directory.CreateDirectory(eventsPath);

            using (var client = new FileDownloader())
            {
                await client.DownloadFileAsync(EventsUrls.Zip, encPath);
            }

            var encrypted = File.ReadAllBytes(encPath);
            var decrypted = EventDataCryptor.Decrypt(encrypted);
            File.Delete(encPath);

            string zipPath = Path.Combine(krakenPath, "Events.zip");
            File.WriteAllBytes(zipPath, decrypted);
            ZipFile.ExtractToDirectory(zipPath, krakenPath);
            File.Delete(zipPath);

            string metaPath = Path.Combine(eventsPath, "meta.json");
            using (var client = new FileDownloader())
            {
                await client.DownloadFileAsync(EventsUrls.MetaUrl, metaPath);
            }
        }

        private async void CheckForXboxGamesDatabaseUpdate()
        {
            try
            {
                var fileInfo = await _gitHubRestAPI.Value.GetXboxGamesDatabaseInfoAsync();
                if (fileInfo == null)
                {
                    // The title-search database isn't hosted in this repo — that's not an
                    // error worth surfacing, so just skip the update check silently.
                    return;
                }

                string titleSearchPath = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KrakenXboxUnlocker"), "TitleSearch");
                string shaFilePath = Path.Combine(titleSearchPath, "xbox_games_sha.txt");
                string dbFilePath = Path.Combine(titleSearchPath, "xbox_games.db");

                Directory.CreateDirectory(titleSearchPath);

                string currentSha = string.Empty;
                try
                {
                    if (File.Exists(shaFilePath))
                    {
                        currentSha = (await File.ReadAllTextAsync(shaFilePath)).Trim();
                    }
                }
                catch { }

                if (string.IsNullOrEmpty(currentSha) || !currentSha.Equals(fileInfo.Sha, StringComparison.OrdinalIgnoreCase))
                {
                    _snackbarService.Show("Database Update", "New Xbox games database available. Downloading...", ControlAppearance.Info, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);

                    using var client = new HttpClient();
                    var response = await client.GetAsync(fileInfo.DownloadUrl);
                    response.EnsureSuccessStatusCode();

                    var content = await response.Content.ReadAsByteArrayAsync();

                    await File.WriteAllBytesAsync(dbFilePath, content);

                    try
                    {
                        await File.WriteAllTextAsync(shaFilePath, fileInfo.Sha);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to store database SHA: {ex.Message}");
                    }

                    _snackbarService.Show("Success", "Xbox games database updated successfully!", ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
                }
                else
                {
                    Console.WriteLine("Xbox games database is up to date.");
                }
            }
            catch (Exception ex)
            {
                EventsLog($"Database update check failed (non-critical): {ex.Message}");
            }
        }

        #endregion

        private async Task InitializeViewModel()
        {
            CheckForToolUpdates();
            await LoadWamAccounts();
            if (!Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "KrakenXboxUnlocker")))
            {
                Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KrakenXboxUnlocker"));
            }

            if (!Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "KrakenXboxUnlocker\\Events")))
            {
                Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KrakenXboxUnlocker\\Events"));
            }
            if (!File.Exists(SettingsFilePath))
            {
                var defaultSettings = new KrakenSettings
                {
                    SettingsVersion = "2",
                    ToolVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(),
                    UnlockAllEnabled = false,
                    AutoSpooferEnabled = false,
                    AutoLaunchXboxAppEnabled = false,
                    RegionOverride = false,
                    UseAcrylic = false,
                    PrivacyMode = false,
                    TimeFormat = "MM:SS"
                };
                string defaultSettingsJson = JsonConvert.SerializeObject(defaultSettings, Formatting.Indented);
                using (var file = new StreamWriter(SettingsFilePath))
                {
                    file.Write(defaultSettingsJson);
                }
            }
            CheckForEventUpdates();
            CheckForXboxGamesDatabaseUpdate();
            LoadSettings();
            _isInitialized = true;
        }

        #region WamAuth

        private async Task LoadWamAccounts()
        {
            try
            {
                var accounts = await KrakenUnlocker.Services.WamAuthService.GetAccountsAsync();
                _wamAccounts = accounts.Select(a => a.Account).ToList();
            }
            catch (Exception ex)
            {
                EventsLog($"WAM account load failed: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task LoginWithWam()
        {
            // Caminho preferido: a identidade enrolled em cache do Gaming Services no disco
            // (compartilhada por Microsoft Store, app Xbox e jogos GDK). Só esse token é
            // device-enrolled, então só ele faz spoof de presença e desbloqueia title-based.
            // O picker vem desse cache, logo toda conta listada é spoof-capable. Sem WAM, sem popup.
            if (KrakenUnlocker.Services.GdkTokenService.CacheExists)
            {
                var accounts = KrakenUnlocker.Services.GdkTokenService.GetXboxLiveTokens();
                if (accounts.Count == 0)
                {
                    _snackbarService.Show("No Xbox account found", "Sign in to the account you want to use in the Xbox app, then try again.", ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                    return;
                }

                KrakenUnlocker.Services.GdkTokenService.XToken sel;
                if (accounts.Count == 1)
                {
                    sel = accounts[0];
                }
                else
                {
                    var idx = await ShowAccountPickerAsync("Select an account",
                        accounts.Select(a => string.IsNullOrEmpty(a.Gamertag) ? a.Xuid : a.Gamertag).ToList());
                    if (idx < 0) return;
                    sel = accounts[idx];
                }

                LoginText = "Logging in...";
                await ApplyGdkLoginAsync(sel);
                StartTokenRefreshTimer();
                GrabProfile();
                return;
            }

            // Fallback: sem cache do Gaming Services → WAM. Leitura/perfil/eventos funcionam,
            // mas spoof de presença e unlocks title-based NÃO (o token não é enrolled).
            if (_wamAccounts.Count == 0)
            {
                _snackbarService.Show("No accounts found", "Sign in to the Xbox app, or add a Microsoft account in Windows (Settings > Accounts > Email & accounts).", ControlAppearance.Caution, new SymbolIcon(SymbolRegular.Warning24), _snackbarDuration);
                return;
            }

            global::Windows.Security.Credentials.WebAccount selected;
            if (_wamAccounts.Count == 1)
            {
                selected = _wamAccounts[0];
            }
            else
            {
                var idx = await ShowAccountPickerAsync("Select an account", _wamAccounts.Select(a => a.UserName).ToList());
                if (idx < 0) return;
                selected = _wamAccounts[idx];
            }

            LoginText = "Logging in...";
            _currentWamAccount = selected;
            var success = await KrakenUnlocker.Services.WamAuthService.LoginAsync(selected);

            if (success)
            {
                XAUTH = KrakenUnlocker.Services.WamAuthService.GetXblToken()!;
                XUIDOnly = KrakenUnlocker.Services.WamAuthService.Xuid!;
                AchievementsViewModel.EventsToken = KrakenUnlocker.Services.WamAuthService.GetEventsToken();
                _xboxRestAPI = new Lazy<XboxRestAPI>(() => new XboxRestAPI(XAUTH));
                InitComplete = true;
                IsLoggedIn = true;
                LoginText = "Logged In";
                StartTokenRefreshTimer();
                GrabProfile();
                LoginCompleted?.Invoke();
            }
            else
            {
                LoginText = "Login";
                _snackbarService.Show("Login", "Authentication failed. Make sure the account is signed in to Windows.", ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
            }
        }

        // Aplica uma conta do Gaming Services (GDK): xauth enrolled lido do disco + events
        // token mintado do user token em cache da mesma conta. Usado no login e no timer de
        // refresh (tudo relê do disco, sem popup).
        private async Task ApplyGdkLoginAsync(KrakenUnlocker.Services.GdkTokenService.XToken sel)
        {
            // Events token: prefere WAM (device-bound, carrega a claim de xuid — é o que
            // realmente CREDITA unlocks event-based). O mint do Gaming Services é aceito pela
            // telemetria mas não tem a claim, então só ingere, nunca credita. Cai no mint
            // quando a conta não é do Windows (só Store, não adicionada ao Windows).
            string? eventsToken = await TryGetWamEventsTokenAsync(sel.Xuid);
            var eventsSource = eventsToken != null ? "wam" : "none";
            if (eventsToken == null)
            {
                try
                {
                    eventsToken = await KrakenUnlocker.Services.GdkTokenService.MintEventsTokenAsync(sel.Xuid, sel.Uhs);
                    if (eventsToken != null) eventsSource = "gdk-mint (may not credit unlocks)";
                }
                catch (Exception ex) { EventsLog($"events mint failed: {ex.Message}"); }
            }

            // xauth = o token enrolled do Gaming Services (spoof + unlocks title-based).
            // SetExternalToken sobrescreve só xauth/xuid/uhs; o events token WAM em cache acima
            // continua intacto, e a assinatura PoP fica desligada (o token GDK não é PoP-bound).
            KrakenUnlocker.Services.WamAuthService.SetExternalToken(sel.Xbl, sel.Xuid, sel.Uhs);
            XAUTH = sel.Xbl;
            XUIDOnly = sel.Xuid;
            _selectedGdkXuid = sel.Xuid;
            AchievementsViewModel.EventsToken = eventsToken;
            EventsLog($"GDK login: {sel.Gamertag} ({sel.Xuid}) | events={eventsSource}");
            _xboxRestAPI = new Lazy<XboxRestAPI>(() => new XboxRestAPI(XAUTH));
            InitComplete = true;
            IsLoggedIn = true;
            LoginText = "Logged In";
            LoginCompleted?.Invoke();
        }

        // Acha a conta Windows (WAM) cujo login silencioso resolve nesse xuid e retorna o
        // events token device-bound dela, setando _currentWamAccount no match. Só silencioso,
        // nunca abre diálogo. Null quando nenhuma conta Windows bate com o xuid escolhido.
        private async Task<string?> TryGetWamEventsTokenAsync(string xuid)
        {
            _currentWamAccount = null;
            foreach (var acct in _wamAccounts)
            {
                // O WAM silencioso é instável: tenta 3x antes de pular a conta.
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        if (!await KrakenUnlocker.Services.WamAuthService.LoginAsync(acct))
                        {
                            await Task.Delay(1000);
                            continue;
                        }
                        if (KrakenUnlocker.Services.WamAuthService.Xuid == xuid)
                        {
                            _currentWamAccount = acct;
                            return KrakenUnlocker.Services.WamAuthService.GetEventsToken();
                        }
                    }
                    catch (Exception ex) { EventsLog($"wam events probe failed: {ex.Message}"); }
                    await Task.Delay(1000);
                }
            }
            return null;
        }

        // Re-sonda o WAM na hora do unlock: o login silencioso falha de forma intermitente
        // no login inicial, então recarregar as contas e tentar de novo agora costuma achar
        // o events token device-bound que credita (o mint GDK não credita). Retorna o token
        // fresco ou null se nenhuma conta Windows bate com o xuid.
        // O login silencioso do WAM leva ~10-15s. Cacheia o último token bom por alguns
        // minutos e reusa em todos os unlocks do período — o custo de login some do
        // caminho do unlock (manual e automático). force=true renova mesmo dentro da
        // janela (usado quando o OneCollector rejeitou o token cacheado com 401/403).
        private static readonly TimeSpan EventsTokenCacheWindow = TimeSpan.FromMinutes(3);
        private static readonly SemaphoreSlim _eventsTokenLock = new SemaphoreSlim(1, 1);
        private static string? _cachedEventsToken;
        private static string? _cachedEventsTokenXuid;
        private static DateTime _eventsTokenCachedAtUtc;

        public static async Task<string?> GetFreshEventsTokenAsync(string xuid, CancellationToken token = default, bool force = false)
        {
            if (!force
                && _cachedEventsToken != null
                && _cachedEventsTokenXuid == xuid
                && DateTime.UtcNow - _eventsTokenCachedAtUtc < EventsTokenCacheWindow)
                return _cachedEventsToken;

            await _eventsTokenLock.WaitAsync(token);
            try
            {
                // Dupla checagem: outra chamada pode ter preenchido o cache enquanto
                // esperávamos o lock (evita logins WAM paralelos duplicados).
                if (!force
                    && _cachedEventsToken != null
                    && _cachedEventsTokenXuid == xuid
                    && DateTime.UtcNow - _eventsTokenCachedAtUtc < EventsTokenCacheWindow)
                    return _cachedEventsToken;

                try
                {
                    // O login silencioso do WAM pode pendurar quando a sessão do app Xbox está
                    // quebrada; um teto de tempo garante que o auto-unlocker nunca trave aqui.
                    var accounts = await KrakenUnlocker.Services.WamAuthService.GetAccountsAsync()
                        .WaitAsync(TimeSpan.FromSeconds(30), token);
                    foreach (var (_, acct) in accounts)
                    {
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            if (token.IsCancellationRequested)
                                return null;
                            try
                            {
                                var loggedIn = await KrakenUnlocker.Services.WamAuthService.LoginAsync(acct)
                                    .WaitAsync(TimeSpan.FromSeconds(25), token);
                                if (!loggedIn)
                                {
                                    await Task.Delay(1000, token);
                                    continue;
                                }
                                if (KrakenUnlocker.Services.WamAuthService.Xuid == xuid)
                                {
                                    var tok = KrakenUnlocker.Services.WamAuthService.GetEventsToken();
                                    if (tok != null)
                                    {
                                        _cachedEventsToken = tok;
                                        _cachedEventsTokenXuid = xuid;
                                        _eventsTokenCachedAtUtc = DateTime.UtcNow;
                                        return tok;
                                    }
                                }
                            }
                            catch (OperationCanceledException) { return null; }
                            catch (Exception ex) { EventsLog($"wam events refresh failed: {ex.Message}"); }
                            await Task.Delay(1000, token);
                        }
                    }
                }
                catch (OperationCanceledException) { return null; }
                catch (Exception ex) { EventsLog($"wam accounts reload failed: {ex.Message}"); }
                return null;
            }
            finally
            {
                _eventsTokenLock.Release();
            }
        }

        // Diálogo de seleção de conta. Retorna o índice escolhido, ou -1 se cancelado.
        private async Task<int> ShowAccountPickerAsync(string title, List<string> labels)
        {
            var itemContainerStyle = new Style(typeof(System.Windows.Controls.ListBoxItem));
            itemContainerStyle.Setters.Add(new Setter(System.Windows.Controls.ListBoxItem.PaddingProperty, new Thickness(8, 6, 8, 6)));
            itemContainerStyle.Setters.Add(new Setter(System.Windows.Controls.ListBoxItem.MarginProperty, new Thickness(0, 2, 0, 2)));
            itemContainerStyle.Setters.Add(new Setter(System.Windows.Controls.ListBoxItem.BorderThicknessProperty, new Thickness(1)));
            itemContainerStyle.Setters.Add(new Setter(System.Windows.Controls.ListBoxItem.BorderBrushProperty, System.Windows.Media.Brushes.Transparent));
            itemContainerStyle.Setters.Add(new Setter(System.Windows.Controls.ListBoxItem.CursorProperty, System.Windows.Input.Cursors.Hand));
            var hoverTrigger = new Trigger { Property = System.Windows.Controls.ListBoxItem.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(System.Windows.Controls.ListBoxItem.BackgroundProperty,
                new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x20, 0x60, 0xCD, 0xFF))));
            hoverTrigger.Setters.Add(new Setter(System.Windows.Controls.ListBoxItem.BorderBrushProperty,
                new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x40, 0x60, 0xCD, 0xFF))));
            itemContainerStyle.Triggers.Add(hoverTrigger);

            var listBox = new ListBox
            {
                ItemsSource = labels,
                ItemContainerStyle = itemContainerStyle,
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent
            };

            var result = await _contentDialogService.ShowSimpleDialogAsync(
                new SimpleContentDialogCreateOptions()
                {
                    Title = title,
                    Content = new System.Windows.Controls.ScrollViewer { MaxHeight = 300, Content = listBox },
                    PrimaryButtonText = "Select",
                    CloseButtonText = "Cancel"
                });
            if (result != ContentDialogResult.Primary || listBox.SelectedIndex < 0)
                return -1;
            return listBox.SelectedIndex;
        }

        #endregion

        private static readonly string EventsLogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KrakenXboxUnlocker", "events_debug.log");

        public static void EventsLog(string msg)
        {
            var line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(EventsLogPath)!);
                File.AppendAllText(EventsLogPath, line + Environment.NewLine);
            }
            catch { }
        }

        #region Profile
        private async void GrabProfile()
        {
            try
            {
                var profileResponse = await _xboxRestAPI.Value.GetProfileAsync(XUIDOnly);

                if (profileResponse?.People?.Any() != true)
                {
                    _snackbarService.Show("Error", "Failed to grab profile information.", ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
                    return;
                }

                var person = profileResponse.People.FirstOrDefault();
                if (Settings.PrivacyMode)
                {
                    GamerTag = "Hidden";
                    Xuid = "Hidden";
                    GamerPic = "pack://application:,,,/Assets/cirno.png";
                    GamerScore = "Hidden";
                    ProfileRep = "Hidden";
                    AccountTier = "Hidden";
                    CurrentlyPlaying = "Hidden";
                    ActiveDevice = "Hidden";
                    IsVerified = "Hidden";
                    Location = "Hidden";
                    Tenure = "Hidden";
                    Following = "Hidden";
                    Followers = "Hidden";
                    Gamepass = "Hidden";
                    Bio = "";
                }
                else
                {
                    GamerTag = person?.Gamertag ?? "Unknown";
                    Xuid = person?.Xuid ?? "Unknown";
                    GamerPic = (person?.DisplayPicRaw?.Replace("&mode=Padding", "")) ?? "pack://application:,,,/Assets/default.png";
                    GamerScore = person?.GamerScore ?? "Unknown";
                    ProfileRep = person?.XboxOneRep switch
                    {
                        "GoodPlayer" => "Good Player",
                        "NeedsWork" => "Needs Work",
                        "AvoidMe"   => "Avoid Me",
                        var r       => r ?? "Unknown"
                    };
                    AccountTier = person?.Detail?.AccountTier switch
                    {
                        "Silver" => "Free",
                        "Gold"   => "Game Pass",
                        "Platinum" => "Game Pass Ultimate",
                        var t    => t ?? "Unknown"
                    };

                    var presence = person?.PresenceDetails?.FirstOrDefault();
                    if (presence?.TitleId == null)
                    {
                        CurrentlyPlaying = "Not Playing";
                    }
                    else
                    {
                        var gameTitle = await _xboxRestAPI.Value.GetGameTitleAsync(XUIDOnly, presence.TitleId);
                        CurrentlyPlaying = gameTitle?.Titles?.FirstOrDefault()?.Name ?? "Unknown";
                    }

                    try
                    {
                        var gpuResponse = await _xboxRestAPI.Value.GetGamepassMembershipAsync(XUIDOnly);
                        Gamepass = gpuResponse?.GamepassMembership ?? gpuResponse?.Data?.GamepassMembership ?? "None";
                    }
                    catch
                    {
                        Gamepass = "Unknown";
                    }

                    ActiveDevice = presence?.Device switch
                    {
                        "WindowsOneCore" => "Windows",
                        "XboxOne"        => "Xbox One",
                        "Scarlett"       => "Xbox Series X/S",
                        "Win32"          => "Windows",
                        "MoWin"          => "Mobile",
                        var d            => d ?? "Unknown"
                    };

                    if (person?.Detail != null)
                    {
                        IsVerified = person.Detail.IsVerified.ToString();
                        Location = person.Detail.Location ?? "";
                        Tenure = person.Detail.Tenure ?? "0";
                        Following = person.Detail.FollowingCount.ToString();
                        Followers = person.Detail.FollowerCount.ToString();
                        Bio = person.Detail.Bio ?? "";

                        Watermarks.Clear();

                        if (int.TryParse(person.GamerScore, out int gamerScore) && gamerScore > 0)
                        {
                            int gsThreshold = GetGamerscoreThreshold(gamerScore);
                            BitmapImage? gsImage = TryLoadBadgeAsset(gsThreshold);
                            string gsTier = GetGamerscoreTierName(gsThreshold);
                            string gsMilestone = GetGamerscoreMilestoneLabel(gsThreshold);
                            if (gsImage == null)
                            {
                                gsImage = RenderGamerscoreBadge(gamerScore, out gsTier, out gsMilestone);
                            }
                            Watermarks.Add(new ImageItem
                            {
                                ImageSource = gsImage,
                                ToolTip = $"Gamerscore badge — {gsTier} ({gsMilestone} GS)"
                            });
                        }

                        var badgeUrls = new List<string>();

                        if (int.TryParse(person.Detail.Tenure, out int tenureInt))
                        {
                            string tenureBadge = tenureInt.ToString("D2");
                            badgeUrls.Add($@"{BasicXboxAPIUris.WatermarksUrl}tenure/{tenureBadge}.png");
                        }
                        else
                        {
                            Console.WriteLine("The tenure string is not a valid integer.");
                        }

                        if (person.Detail.Watermarks != null)
                        {
                            foreach (var watermark in person.Detail.Watermarks)
                            {
                                badgeUrls.Add($@"{BasicXboxAPIUris.WatermarksUrl}launch/{watermark.ToLower()}.png");
                            }
                        }

                        var badgeItems = new List<ImageItem>();
                        foreach (var url in badgeUrls)
                        {
                            var item = new ImageItem();
                            badgeItems.Add(item);
                            Watermarks.Add(item);
                        }

                        for (int i = 0; i < badgeUrls.Count; i++)
                        {
                            _ = LoadBadgeAsync(badgeItems[i], badgeUrls[i]);
                        }
                    }
                }

                _snackbarService.Show("Success", "Profile information grabbed.", ControlAppearance.Success, new SymbolIcon(SymbolRegular.Checkmark24), _snackbarDuration);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                IsLoggedIn = false;
                StopTokenRefreshTimer();
                _snackbarService.Show("401 Unauthorized", "Something went wrong. Retrying.", ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
            }
            catch (Exception ex)
            {
                _snackbarService.Show("Error", "Failed to grab profile information. " + ex.Message, ControlAppearance.Danger, new SymbolIcon(SymbolRegular.ErrorCircle24), _snackbarDuration);
            }
        }

        private async Task LoadBadgeAsync(ImageItem item, string url)
        {
            try
            {
                byte[] bytes = await _badgeClient.GetByteArrayAsync(url);
                if (IsImageEmpty(bytes))
                {
                    EventsLog($"badge skipped (empty image): {url}");
                    Watermarks.Remove(item);
                }
                else
                {
                    var source = BitmapImageFromBytes(bytes);
                    EventsLog($"badge set: {url} ({source.PixelWidth}x{source.PixelHeight})");
                    item.ImageSource = source;
                }
            }
            catch (Exception ex)
            {
                EventsLog($"badge load failed: {url} : {ex.Message}");
                Watermarks.Remove(item);
            }
        }

        private static bool IsImageEmpty(byte[] bytes)
        {
            var decoder = new PngBitmapDecoder(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
            int stride = converted.PixelWidth * 4;
            var pixels = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] > 20)
                {
                    return false;
                }
            }
            return true;
        }

        private static BitmapImage BitmapImageFromBytes(byte[] bytes)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(bytes);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }

        private static BitmapImage RenderGamerscoreBadge(int score, out string tierName, out string milestoneLabel)
        {
            int[] thresholds = { 1000, 3000, 5000, 10000, 20000, 35000, 50000, 75000, 100000, 200000, 500000, 1000000, 3000000, 5000000, 10000000 };
            string[] labels = { "1K", "3K", "5K", "10K", "20K", "35K", "50K", "75K", "100K", "200K", "500K", "1M", "3M", "5M", "10M" };

            int tierIndex = 0;
            for (int i = 0; i < thresholds.Length; i++)
            {
                if (score >= thresholds[i]) tierIndex = i;
            }
            milestoneLabel = labels[tierIndex];

            System.Windows.Media.Color accent;
            if (score >= 1000000) { tierName = "Platinum"; accent = System.Windows.Media.Color.FromRgb(0xE8, 0xE6, 0xE2); }
            else if (score >= 500000) { tierName = "Gold"; accent = System.Windows.Media.Color.FromRgb(0xFF, 0xD7, 0x00); }
            else if (score >= 100000) { tierName = "Silver"; accent = System.Windows.Media.Color.FromRgb(0xC8, 0xC8, 0xC8); }
            else { tierName = "Bronze"; accent = System.Windows.Media.Color.FromRgb(0xCD, 0x7F, 0x32); }

            const int size = 200;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                double dpi = VisualTreeHelper.GetDpi(visual).PixelsPerDip;
                double center = size / 2.0;

                dc.DrawEllipse(new SolidColorBrush(System.Windows.Media.Color.FromArgb(70, 0x1E, 0xC0, 0x1E)), null, new System.Windows.Point(center, center), size * 0.48, size * 0.48);

                dc.DrawEllipse(null, new System.Windows.Media.Pen(new SolidColorBrush(accent), 6), new System.Windows.Point(center, center), size * 0.46, size * 0.46);

                var body = new RadialGradientBrush();
                body.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromRgb(0x2E, 0xA0, 0x2E), 0.0));
                body.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromRgb(0x14, 0x6B, 0x14), 0.6));
                body.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromRgb(0x0D, 0x52, 0x0D), 1.0));
                dc.DrawEllipse(body, null, new System.Windows.Point(center, center), size * 0.43, size * 0.43);

                var gLogo = new BitmapImage(new Uri("pack://application:,,,/Assets/G.png", UriKind.Absolute));
                double logoSize = size * 0.44;
                dc.DrawImage(gLogo, new System.Windows.Rect(center - logoSize / 2, size * 0.08, logoSize, logoSize));

                var scoreText = new FormattedText(score.ToString("N0", CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                    new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal),
                    size * 0.135, System.Windows.Media.Brushes.White, dpi);
                dc.DrawText(scoreText, new System.Windows.Point((size - scoreText.Width) / 2, size * 0.60));

                var mileText = new FormattedText(milestoneLabel + " GS",
                    CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                    new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    size * 0.095, new SolidColorBrush(accent), dpi);
                dc.DrawText(mileText, new System.Windows.Point((size - mileText.Width) / 2, size * 0.76));
            }

            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return BitmapImageFromBytes(ms.ToArray());
            }
        }

        private static int GetGamerscoreThreshold(int score)
        {
            int[] thresholds = { 1000, 3000, 5000, 10000, 20000, 35000, 50000, 75000, 100000, 200000, 500000, 1000000, 3000000, 5000000, 10000000 };
            int tier = 1000;
            foreach (int t in thresholds)
            {
                if (score >= t) tier = t;
            }
            return tier;
        }

        private static string GetGamerscoreTierName(int threshold)
        {
            if (threshold >= 1000000) return "Platinum";
            if (threshold >= 500000) return "Gold";
            if (threshold >= 100000) return "Silver";
            return "Bronze";
        }

        private static string GetGamerscoreMilestoneLabel(int threshold)
        {
            int[] thresholds = { 1000, 3000, 5000, 10000, 20000, 35000, 50000, 75000, 100000, 200000, 500000, 1000000, 3000000, 5000000, 10000000 };
            string[] labels = { "1K", "3K", "5K", "10K", "20K", "35K", "50K", "75K", "100K", "200K", "500K", "1M", "3M", "5M", "10M" };
            int idx = 0;
            for (int i = 0; i < thresholds.Length; i++)
            {
                if (threshold >= thresholds[i]) idx = i;
            }
            return labels[idx];
        }

        private static BitmapImage? TryLoadBadgeAsset(int threshold)
        {
            try
            {
                var image = new BitmapImage(new Uri($"pack://application:,,,/Assets/Badges/{threshold}.png", UriKind.Absolute));
                image.Freeze();
                return image;
            }
            catch
            {
                return null;
            }
        }

        private void StartTokenRefreshTimer()
        {
            _tokenRefreshTimer?.Stop();
            _tokenRefreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromHours(2)
            };
            _tokenRefreshTimer.Tick += async (_, _) => await RefreshTokens();
            _tokenRefreshTimer.Start();
        }

        private void StopTokenRefreshTimer()
        {
            _tokenRefreshTimer?.Stop();
            _tokenRefreshTimer = null;
        }

        private async Task RefreshTokens()
        {
            // Caminho GDK: relê o xauth enrolled do disco + remint do events token.
            // O Gaming Services mantém o token em disco rotacionado, então pega o mais novo.
            if (_selectedGdkXuid != null)
            {
                var sel = KrakenUnlocker.Services.GdkTokenService.GetXboxLiveTokens().FirstOrDefault(t => t.Xuid == _selectedGdkXuid);
                if (sel == null)
                {
                    EventsLog("refresh: no enrolled token on disk (open the Xbox app to refresh it)");
                    return;
                }
                await ApplyGdkLoginAsync(sel);
                EventsLog("GDK tokens refreshed");
                return;
            }

            if (_currentWamAccount == null) return;

            var success = await KrakenUnlocker.Services.WamAuthService.LoginAsync(_currentWamAccount);
            if (!success)
            {
                EventsLog("Token refresh failed, will retry next interval");
                return;
            }

            XAUTH = KrakenUnlocker.Services.WamAuthService.GetXblToken()!;
            XUIDOnly = KrakenUnlocker.Services.WamAuthService.Xuid!;
            AchievementsViewModel.EventsToken = KrakenUnlocker.Services.WamAuthService.GetEventsToken();
            _xboxRestAPI = new Lazy<XboxRestAPI>(() => new XboxRestAPI(XAUTH));
            EventsLog("Auth tokens refreshed");
        }

        #endregion

        #region Settings

        public static KrakenSettings Settings = new();

        private void LoadSettings()
        {
            var settingsJson = File.ReadAllText(SettingsFilePath);
            var settings = JsonConvert.DeserializeObject<KrakenSettings>(settingsJson);
            if (settings == null)
            {
                _snackbarService.Show(
                    "Error",
                    "Couldn't load settings.",
                    ControlAppearance.Danger,
                    new SymbolIcon(SymbolRegular.ErrorCircle24)
                );
                return;
            }

            Settings.SettingsVersion = settings.SettingsVersion;
            Settings.ToolVersion = settings.ToolVersion;
            Settings.UnlockAllEnabled = settings.UnlockAllEnabled;
            Settings.AutoSpooferEnabled = settings.AutoSpooferEnabled;
            Settings.AutoLaunchXboxAppEnabled = settings.AutoLaunchXboxAppEnabled;
            Settings.LaunchHidden = settings.LaunchHidden;
            Settings.RegionOverride = settings.RegionOverride;
            Settings.UseAcrylic = settings.UseAcrylic;
            Settings.PrivacyMode = settings.PrivacyMode;
            Settings.TimeFormat = settings.TimeFormat ?? "MM:SS";
        }

        #endregion
    }
}
