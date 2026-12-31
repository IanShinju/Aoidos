using System.Collections.ObjectModel;
using System.Diagnostics;
using Aoidos.Audio.Queue;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;
using Aoidos.Core.Services;
using Aoidos.Core.Spotify;
using Aoidos.Core.YouTube;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aoidos.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly MusicProviderRouter _router;
    private readonly IAudioEngine _engine;
    private readonly PlaybackQueueManager _queue;
    private readonly UserPreferences _preferences;
    private readonly LocalPreferencesStore _prefsStore;
    private readonly DiscordRichPresenceService? _discordRpc;
    private readonly PlayHistoryRecorder _playHistoryRecorder;
    private readonly AppUpdateService _updateService = new();
    private UpdateReleaseInfo? _latestRelease;
    private readonly Stack<NavEntry> _backStack = new();
    private readonly Stack<NavEntry> _forwardStack = new();
    private NavEntry _currentEntry;
    private bool _topPlayedLoaded;
    private int _topPlayedVersion;
    private bool _libraryLoaded;
    private readonly CancellationTokenSource _lifetime = new();

    public MainWindowViewModel(
        MusicProviderRouter router,
        IAudioEngine engine,
        PlaybackQueueManager queue,
        ILyricsProvider lyricsProvider,
        UserPreferences preferences,
        LocalPreferencesStore prefsStore,
        DiscordRichPresenceService? discordRpc = null)
    {
        _router = router;
        _engine = engine;
        _queue = queue;
        _preferences = preferences;
        _prefsStore = prefsStore;
        _discordRpc = discordRpc;
        _minimizeToTray = preferences.MinimizeToTray;
        _autoplayRadio = preferences.AutoplayRadio;
        _enableDiscordRpc = preferences.EnableDiscordRpc;
        _discordApplicationId = preferences.DiscordApplicationId;
        _spotifyClientIdInput = !string.IsNullOrWhiteSpace(preferences.SpotifyClientId)
            ? preferences.SpotifyClientId
            : (router.Spotify.SavedClientId ?? string.Empty);

        Equalizer = new EqualizerViewModel(engine, preferences, prefsStore);
        LyricsPanel = new LyricsPanelViewModel(engine, queue, lyricsProvider, preferences);
        PlayerBar = new PlayerBarViewModel(
            engine,
            queue,
            ToggleLikeAsync,
            () => LyricsPanel.ToggleLyricsPane(),
            () => LyricsPanel.ToggleQueuePane(),
            ToggleEqualizerModal,
            () => MiniPlayerToggleRequested?.Invoke(),
            () => FlowToggleRequested?.Invoke());

        LyricsPanel.PanelStateChanged += () =>
            PlayerBar.SyncRightPanelState(LyricsPanel.IsOpen, LyricsPanel.IsQueueTab);

        HomeViewModel = new HomeViewModel(
            router,
            PlayTrackAsync,
            ToggleLikeAsync,
            OpenPlaylistAsync,
            pl => PlayPlaylistAsync(pl, false),
            NavigateTopPlayed,
            GetPlaybackState);

        TopPlayedViewModel = new TopPlayedViewModel(
            router,
            PlayTrackWithContextAsync,
            PlayTrackListAsync,
            ToggleLikeAsync,
            GetPlaybackState);

        LibraryViewModel = new LibraryViewModel(
            router,
            PlayTrackWithContextAsync,
            ToggleLikeAsync,
            OpenPlaylistAsync,
            pl => PlayPlaylistAsync(pl, false),
            GetPlaybackState);

        SearchViewModel = new SearchViewModel(
            router,
            PlayTrackWithContextAsync,
            ToggleLikeAsync,
            OpenPlaylistAsync,
            pl => PlayPlaylistAsync(pl, false),
            suggestion => SearchQuery = suggestion,
            GetPlaybackState);

        PlaylistDetailViewModel = CreatePlaylistPage();
        _playHistoryRecorder = new PlayHistoryRecorder(engine, router.PlayHistory, () => _preferences.SavePlayHistory);
        _savePlayHistory = preferences.SavePlayHistory;
        _autoFlow = preferences.AutoFlow;
        AudioOutput = new AudioOutputViewModel(engine, preferences, prefsStore);

        _currentEntry = new NavEntry("Home", HomeViewModel, null);
        _currentViewModel = HomeViewModel;

        SyncAccountLabels();

        _engine.TrackChanged += OnEngineTrackChanged;
        _engine.PlaybackStateChanged += OnEnginePlaybackStateChanged;
    }

    public PlayerBarViewModel PlayerBar { get; }
    public LyricsPanelViewModel LyricsPanel { get; }
    public EqualizerViewModel Equalizer { get; }
    public AudioOutputViewModel AudioOutput { get; }
    public HomeViewModel HomeViewModel { get; }
    public TopPlayedViewModel TopPlayedViewModel { get; }
    public LibraryViewModel LibraryViewModel { get; }
    public SearchViewModel SearchViewModel { get; }
    public PlaylistDetailViewModel PlaylistDetailViewModel { get; private set; }

    public ObservableCollection<PlaylistCardViewModel> SidebarPlaylists { get; } = [];

    public event Action? MiniPlayerToggleRequested;
    public event Action? FlowToggleRequested;
    public event Action? PickLocalFolderRequested;
    public event Action? CreatePlaylistWindowRequested;
    public event Action<UpdateReleaseInfo?>? UpdateWindowRequested;
    public event Action? OnboardingWindowRequested;
    public event Action? InitialCatalogReady;
    public bool IsInitialCatalogReady { get; private set; }
    public AppUpdateService UpdateService => _updateService;

    public bool ShouldShowFirstRunOnboarding
    {
        get
        {
            if (_preferences.HasCompletedOnboarding)
                return false;

            // Existing users who already connected YouTube, Spotify, or local folders don't need interruption
            if (IsAccountConnected || IsSpotifyConnected || _preferences.LocalMusicFolders.Count > 0)
            {
                MarkOnboardingCompleted();
                return false;
            }

            return true;
        }
    }

    [ObservableProperty]
    private ViewModelBase _currentViewModel;

    [ObservableProperty]
    private string _activeNav = "Home";

    [ObservableProperty]
    private bool _isHomeActive = true;

    [ObservableProperty]
    private bool _isTopPlayedActive;

    [ObservableProperty]
    private bool _isLibraryActive;

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private double _sidebarWidth = 216;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _hasSearchQuery;

    [ObservableProperty]
    private string _dynamicAmbientHex = "#D4A574";

    [ObservableProperty]
    private bool _canGoBack;

    [ObservableProperty]
    private bool _canGoForward;

    // Multi-Source & Preferences State
    [ObservableProperty]
    private bool _isAccountConnected;

    [ObservableProperty]
    private bool _isSpotifyConnected;

    [ObservableProperty]
    private bool _isActiveSourceReady;

    [ObservableProperty]
    private bool _isUnifiedSourceActive = true;

    [ObservableProperty]
    private bool _isYouTubeSourceActive;

    [ObservableProperty]
    private bool _isSpotifySourceActive;

    [ObservableProperty]
    private bool _isLocalSourceActive;

    [ObservableProperty]
    private bool _isAudiusSourceActive;

    [ObservableProperty]
    private string _accountStatusText = "Hub · Conectar";

    [ObservableProperty]
    private string _youTubeAccountSubtitle = "Conecte com sua conta Google";

    [ObservableProperty]
    private string _spotifyAccountSubtitle = "Conecte para trazer playlists e mais ouvidas";

    [ObservableProperty]
    private string _localSourceSubtitle = "Pastas do PC (FLAC, MP3, M4A, Opus)";

    [ObservableProperty]
    private bool _showSpotifyConnectForm;

    [ObservableProperty]
    private string _spotifyClientIdInput = string.Empty;

    public string SpotifyRedirectUri => Aoidos.Core.Spotify.SpotifyMusicProvider.RedirectUri;

    [ObservableProperty]
    private bool _minimizeToTray = true;

    [ObservableProperty]
    private bool _autoplayRadio = true;

    [ObservableProperty]
    private bool _enableDiscordRpc = true;

    [ObservableProperty]
    private string _discordApplicationId = string.Empty;

    [ObservableProperty]
    private bool _showDiscordIdConfig;

    [ObservableProperty]
    private string _updateSubtitle = $"Versão atual: {AppUpdateService.CurrentVersionLabel}";

    [ObservableProperty]
    private bool _hasPendingUpdate;

    public bool NeedsDiscordAppId =>
        string.IsNullOrWhiteSpace(DiscordRichPresenceService.DefaultApplicationId) &&
        string.IsNullOrWhiteSpace(DiscordApplicationId);

    [ObservableProperty]
    private bool _isConnectModalOpen;

    [ObservableProperty]
    private bool _isEqualizerModalOpen;

    [ObservableProperty]
    private bool _isCreatePlaylistModalOpen;

    [ObservableProperty]
    private string _newPlaylistName = string.Empty;

    [ObservableProperty]
    private string _importPlaylistUrl = string.Empty;

    [ObservableProperty]
    private bool _isImportingPlaylist;

    [ObservableProperty]
    private string? _createPlaylistStatusMessage;

    [ObservableProperty]
    private bool _showManualCookieInput;

    [ObservableProperty]
    private string _cookieInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectSpotifyCommand))]
    private bool _isConnecting;

    /// <summary>The songs of the Spotify playlists are being copied to this PC.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectSpotifyCommand))]
    private bool _isSpotifySyncing;

    [ObservableProperty]
    private string? _connectStatusMessage;

    [ObservableProperty]
    private bool _hasConnectError;

    partial void OnIsSidebarCollapsedChanged(bool value) => SidebarWidth = value ? 56 : 216;

    partial void OnMinimizeToTrayChanged(bool value)
    {
        _preferences.MinimizeToTray = value;
        _prefsStore.Save(_preferences);
    }

    /// <summary>Opens Flow by itself when music plays and nobody touches the app for a few minutes.</summary>
    [ObservableProperty]
    private bool _autoFlow;

    partial void OnAutoFlowChanged(bool value)
    {
        _preferences.AutoFlow = value;
        _prefsStore.Save(_preferences);
    }

    [ObservableProperty]
    private bool _savePlayHistory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClearPlayHistoryLabel))]
    private bool _isConfirmingHistoryClear;

    public string ClearPlayHistoryLabel => IsConfirmingHistoryClear ? "Apagar mesmo?" : "Apagar";
    public bool HasPlayHistory => _router.PlayHistory.Count > 0;
    public string PlayHistorySubtitle => _router.PlayHistory.Count switch
    {
        0 => "Fica só neste PC. Alimenta Mais ouvidas e Seu momento",
        1 => "1 faixa guardada, só neste PC",
        var count => $"{count} faixas guardadas, só neste PC"
    };

    partial void OnSavePlayHistoryChanged(bool value)
    {
        _preferences.SavePlayHistory = value;
        _prefsStore.Save(_preferences);
    }

    // Erasing cannot be undone, so the first click only asks
    [RelayCommand]
    private void ClearPlayHistory()
    {
        if (!IsConfirmingHistoryClear)
        {
            IsConfirmingHistoryClear = true;
            return;
        }

        _router.PlayHistory.Clear();
        _router.GeneratedPlaylists.Clear(); // they were made from it
        HomeViewModel.ShowCached();
        _ = RefreshGeneratedPlaylistsAsync();
        RefreshPlayHistoryLabels();
    }

    private void RefreshPlayHistoryLabels()
    {
        IsConfirmingHistoryClear = false;
        OnPropertyChanged(nameof(HasPlayHistory));
        OnPropertyChanged(nameof(PlayHistorySubtitle));
    }

    partial void OnAutoplayRadioChanged(bool value)
    {
        _preferences.AutoplayRadio = value;
        _queue.AutoplayEnabled = value;
        _prefsStore.Save(_preferences);
    }

    partial void OnEnableDiscordRpcChanged(bool value)
    {
        _preferences.EnableDiscordRpc = value;
        _prefsStore.Save(_preferences);
        _discordRpc?.Configure(value, DiscordApplicationId);
    }

    [RelayCommand]
    private void ToggleDiscordIdConfig() => ShowDiscordIdConfig = !ShowDiscordIdConfig;

    [RelayCommand]
    private void SaveDiscordApplicationId()
    {
        var clean = DiscordApplicationId.Trim();
        _preferences.DiscordApplicationId = clean;
        _prefsStore.Save(_preferences);
        OnPropertyChanged(nameof(NeedsDiscordAppId));
        _discordRpc?.Configure(EnableDiscordRpc, clean);
        ConnectStatusMessage = string.IsNullOrWhiteSpace(clean)
            ? "Discord Application ID removido."
            : "Discord Rich Presence configurado! Dê play numa música com o Discord aberto.";
    }

    partial void OnIsEqualizerModalOpenChanged(bool value)
    {
        PlayerBar.IsEqualizerActive = value;
    }

    partial void OnSearchQueryChanged(string value)
    {
        HasSearchQuery = !string.IsNullOrWhiteSpace(value);
        if (HasSearchQuery)
        {
            if (CurrentViewModel != SearchViewModel)
                NavigateTo(new NavEntry("Search", SearchViewModel, null), pushHistory: true);

            _ = SearchViewModel.SearchAsync(value);
        }
        else if (CurrentViewModel == SearchViewModel)
        {
            NavigateHome();
        }
    }

    public async Task InitializeAsync()
    {
        // Last session's feed is on screen immediately; the accounts are checked and refreshed behind it
        if (HomeViewModel.ShowCached())
        {
            IsInitialCatalogReady = true;
            InitialCatalogReady?.Invoke();
        }

        try
        {
            await _router.YouTube.ValidateSavedSessionOnStartupAsync();
            await ReloadAllCatalogAsync(autoStartQueue: false);
            _ = KeepSpotifyUpdatedAsync();
        }
        finally
        {
            IsInitialCatalogReady = true;
            InitialCatalogReady?.Invoke();
            _ = CheckForUpdatesQuietlyAsync();
        }
    }

    private async Task CheckForUpdatesQuietlyAsync()
    {
        try
        {
            await Task.Delay(4500);
            var release = await _updateService.CheckForUpdatesAsync();
            if (release is null)
                return;

            _latestRelease = release;
            Dispatcher.UIThread.Post(() =>
            {
                if (release.IsUpdateAvailable)
                {
                    HasPendingUpdate = true;
                    UpdateSubtitle = $"Nova versão {release.TagName} disponível (atual: {AppUpdateService.CurrentVersionLabel})";

                    // Show changelog window ONCE per new release; if user clicks "Agora não", never nag again
                    if (!string.Equals(_preferences.DismissedUpdateVersion, release.TagName, StringComparison.OrdinalIgnoreCase))
                        UpdateWindowRequested?.Invoke(release);
                }
                else
                {
                    HasPendingUpdate = false;
                    UpdateSubtitle = $"Atualizado · {AppUpdateService.CurrentVersionLabel}";
                }
            });
        }
        catch { }
    }

    public void DismissUpdateVersion(string tagName)
    {
        _preferences.DismissedUpdateVersion = tagName;
        _prefsStore.Save(_preferences);
    }

    public void MarkOnboardingCompleted()
    {
        if (_preferences.HasCompletedOnboarding)
            return;

        _preferences.HasCompletedOnboarding = true;
        _prefsStore.Save(_preferences);
    }

    [RelayCommand]
    private void OpenOnboardingWindow()
    {
        IsConnectModalOpen = false;
        OnboardingWindowRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenUpdateWindow()
    {
        IsConnectModalOpen = false;
        UpdateWindowRequested?.Invoke(_latestRelease);
    }

    public async Task AddLocalFolderAndSwitchAsync(string folderPath)
    {
        _router.AddLocalFolder(folderPath);
        _router.SelectSource("unified");
        ConnectStatusMessage = $"Pasta adicionada ao Hub: {Path.GetFileName(folderPath)}";
        await ReloadAllCatalogAsync(autoStartQueue: false);
        NavigateHome();
    }

    private async Task ReloadAllCatalogAsync(bool autoStartQueue)
    {
        SyncAccountLabels();
        _topPlayedLoaded = false;
        _libraryLoaded = false;

        await HomeViewModel.LoadAsync();
        await RefreshSidebarPlaylistsAsync();
        SyncAccountLabels();
        _ = RefreshGeneratedPlaylistsAsync();

        var seedTracks = HomeViewModel.SeedTracks.Take(2).ToList();

        // Keep startup cleanly idle (nothing playing), while silently pre-warming the top 2 tracks in local cache
        if (seedTracks.Count > 0)
            _engine.PreloadTracks(seedTracks);

        Aoidos.Core.Services.MemoryTrimmer.ScheduleTrim(1800);
    }

    private async Task RefreshGeneratedPlaylistsAsync()
    {
        if (!await _router.RefreshGeneratedPlaylistsAsync())
            return;

        HomeViewModel.ShowCached();
        Aoidos.Core.Services.MemoryTrimmer.ScheduleTrim(1800);
    }

    private void SyncAccountLabels()
    {
        IsAccountConnected = _router.YouTube.IsConnected;
        IsSpotifyConnected = _router.Spotify.IsConnected;
        IsActiveSourceReady = _router.IsActiveSourceReady;
        IsUnifiedSourceActive = _router.IsUnifiedMode;
        IsYouTubeSourceActive = _router.ActiveSourceId == "youtube-music";
        IsSpotifySourceActive = _router.ActiveSourceId == "spotify";
        IsLocalSourceActive = _router.ActiveSourceId == "local";
        IsAudiusSourceActive = _router.ActiveSourceId == "audius";
        AccountStatusText = _router.ActiveSourceBadge;
        YouTubeAccountSubtitle = _router.YouTube.IsConnected
            ? $"Conectado · {_router.YouTube.AccountDisplayName}"
            : "Entre para baixar e tocar as músicas";
        SpotifyAccountSubtitle = DescribeSpotify();
        LocalSourceSubtitle = _router.Local.Subtitle;
    }

    private string DescribeSpotify()
    {
        var spotify = _router.Spotify;
        if (!spotify.IsConnected)
            return "Para trazer suas playlists e curtidas";
        if (spotify.LastSyncedAt is not { } syncedAt)
            return "Clique em Atualizar para trazer suas listas";

        var when = syncedAt.ToLocalTime();
        var day = (DateTime.Today - when.Date).Days switch
        {
            0 => "hoje",
            1 => "ontem",
            _ => $"em {when:dd/MM}"
        };
        return $"{spotify.AccountDisplayName} · atualizado {day} às {when:HH:mm}";
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    private void OpenConnectModal()
    {
        ConnectStatusMessage = null;
        HasConnectError = false;
        ShowManualCookieInput = false;
        ShowSpotifyConnectForm = false;
        IsEqualizerModalOpen = false;
        IsCreatePlaylistModalOpen = false;
        RefreshPlayHistoryLabels();
        if (!IsSpotifySyncing)
            SyncAccountLabels();
        _ = AudioOutput.RefreshAsync();
        IsConnectModalOpen = true;
    }

    [RelayCommand]
    private void CloseConnectModal()
    {
        IsConnectModalOpen = false;
        ConnectStatusMessage = null;
        HasConnectError = false;
    }

    [RelayCommand]
    private void ToggleEqualizerModal()
    {
        IsConnectModalOpen = false;
        IsCreatePlaylistModalOpen = false;
        IsEqualizerModalOpen = !IsEqualizerModalOpen;
    }

    [RelayCommand]
    private void CloseEqualizerModal()
    {
        IsEqualizerModalOpen = false;
    }

    public CreatePlaylistViewModel CreateNewPlaylistViewModel() => new(_router);

    public async Task OnPlaylistCreatedFromWindowAsync(Playlist created)
    {
        await RefreshSidebarPlaylistsAsync();
        HomeViewModel.ShowCached();
        await OpenPlaylistAsync(created);
    }

    public void ReorderSidebarPlaylist(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= SidebarPlaylists.Count)
            return;

        newIndex = Math.Clamp(newIndex, 0, SidebarPlaylists.Count - 1);
        if (oldIndex == newIndex)
            return;

        SidebarPlaylists.Move(oldIndex, newIndex);
        _router.SavePlaylistOrder(SidebarPlaylists.Select(p => p.Id).ToList());
    }

    [RelayCommand]
    private void OpenCreatePlaylistModal()
    {
        IsConnectModalOpen = false;
        IsEqualizerModalOpen = false;
        CreatePlaylistWindowRequested?.Invoke();
    }

    [RelayCommand]
    private void CloseCreatePlaylistModal()
    {
        IsCreatePlaylistModalOpen = false;
        CreatePlaylistStatusMessage = null;
    }

    [RelayCommand]
    private async Task CreateOrImportPlaylistAsync()
    {
        if (IsImportingPlaylist)
            return;

        IsImportingPlaylist = true;
        CreatePlaylistStatusMessage = string.IsNullOrWhiteSpace(ImportPlaylistUrl)
            ? "Criando playlist..."
            : "Importando faixas do link...";

        try
        {
            var result = await _router.CreateOrImportPlaylistAsync(NewPlaylistName, ImportPlaylistUrl);
            CreatePlaylistStatusMessage = result.Message;

            if (!result.Success || result.Playlist is null)
                return;

            await RefreshSidebarPlaylistsAsync();
            HomeViewModel.ShowCached();
            IsCreatePlaylistModalOpen = false;
            await OpenPlaylistAsync(result.Playlist);
        }
        finally
        {
            IsImportingPlaylist = false;
        }
    }

    [RelayCommand]
    private async Task SelectUnifiedSourceAsync()
    {
        _router.SelectSource("unified");
        await ReloadAllCatalogAsync(autoStartQueue: false);
        NavigateHome();
        IsConnectModalOpen = false;
    }

    [RelayCommand]
    private async Task SelectYouTubeSourceAsync()
    {
        _router.SelectSource("youtube-music");
        await ReloadAllCatalogAsync(autoStartQueue: false);
        NavigateHome();
        IsConnectModalOpen = false;
    }

    [RelayCommand]
    private async Task SelectSpotifySourceAsync()
    {
        _router.SelectSource("spotify");
        await ReloadAllCatalogAsync(autoStartQueue: false);
        NavigateHome();
        IsConnectModalOpen = false;
    }

    [RelayCommand]
    private void ToggleSpotifyConnectForm() => _ = ConnectSpotifyAsync();

    /// <summary>
    /// Opens the Spotify window, reads the library and closes it. The same button updates the lists later on.
    /// The sign-in lasts about an hour, during which <see cref="KeepSpotifyUpdatedAsync"/> needs no window.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanConnectSpotify))]
    private async Task ConnectSpotifyAsync()
    {
        if (!CanConnectSpotify)
            return;

        var helperPath = FindAuthHelperExecutable();
        var browserPath = helperPath is null ? SignInBrowser.Find() : null;
        if (helperPath is null && browserPath is null)
        {
            HasConnectError = true;
            ConnectStatusMessage = "Para entrar no Spotify, instale o Chrome, Chromium, Brave ou Edge.";
            return;
        }

        var isUpdate = IsSpotifyConnected;
        IsConnecting = true;
        HasConnectError = false;
        ConnectStatusMessage = isUpdate ? "Abrindo o Spotify para atualizar suas listas..." : "Aguardando login na janela do Spotify...";

        try
        {
            var signedIn = browserPath is not null
                ? await SpotifyBrowserSignIn.SignInAsync(browserPath)
                : await RunSignInHelperAsync(helperPath!, "--spotify");
            if (!signedIn)
            {
                ConnectStatusMessage = isUpdate ? "Atualização cancelada. Suas listas continuam como estavam." : "Login do Spotify cancelado.";
                return;
            }

            var result = _router.Spotify.ReloadSavedSession();
            if (!result.Success)
            {
                HasConnectError = true;
                ConnectStatusMessage = result.ErrorMessage;
                return;
            }

            ConnectStatusMessage = "Lendo suas playlists e curtidas...";
            if (!await _router.Spotify.SyncAsync())
            {
                HasConnectError = true;
                ConnectStatusMessage = "O Spotify não respondeu. Tente atualizar de novo daqui a pouco.";
                SyncAccountLabels();
                return;
            }

            if (!isUpdate)
                _router.ForgetHomeFeed("spotify");
            _router.SelectSource("unified");
            await ReloadAllCatalogAsync(autoStartQueue: false);
            _ = SyncSpotifyTracksAsync();

            ConnectStatusMessage = isUpdate ? "Listas do Spotify atualizadas." : $"Spotify conectado ({result.DisplayName}).";
            if (!isUpdate)
            {
                NavigateHome();
                IsConnectModalOpen = false;
            }
        }
        catch (Exception ex)
        {
            HasConnectError = true;
            ConnectStatusMessage = $"Erro ao abrir login do Spotify: {ex.Message}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private async Task KeepSpotifyUpdatedAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(4));
        var step = ResumeSpotifySyncAsync;
        do
        {
            try
            {
                await step();
            }
            catch (Exception)
            {
                // The lists stay as they were, and the next turn tries again
            }

            step = RefreshSpotifyIfDueAsync;
        }
        while (await NextTickAsync(timer));

        async Task<bool> NextTickAsync(PeriodicTimer t)
        {
            try
            {
                return await t.WaitForNextTickAsync(_lifetime.Token);
            }
            catch (OperationCanceledException)
            {
                return false; // the app is closing
            }
        }
    }

    /// <summary>Only the sidebar changes at once. The home page picks it up on the next visit, so nothing moves under the pointer.</summary>
    private async Task RefreshSpotifyIfDueAsync()
    {
        if (!CanConnectSpotify || !_router.Spotify.IsRefreshDue(DateTimeOffset.UtcNow))
            return;

        IsSpotifySyncing = true;
        try
        {
            if (!await _router.Spotify.RefreshAsync(_lifetime.Token))
                return;

            await _router.ReloadSpotifyHomeAsync(_lifetime.Token);
            await RefreshSidebarPlaylistsAsync();
            _libraryLoaded = false;
        }
        finally
        {
            IsSpotifySyncing = false;
            SyncAccountLabels();
        }

        await SyncSpotifyTracksAsync();
    }

    private bool CanConnectSpotify => !IsConnecting && !IsSpotifySyncing;

    /// <summary>The app was closed before every playlist was copied, or was updated from a version that did not copy them.</summary>
    private async Task ResumeSpotifySyncAsync()
    {
        if (!_router.Spotify.CanResumeSync)
            return;

        if (_router.Spotify.LastSyncedAt is null)
        {
            if (!await _router.Spotify.SyncAsync())
                return;
            await ReloadAllCatalogAsync(autoStartQueue: false);
        }

        await SyncSpotifyTracksAsync();
    }

    private async Task SyncSpotifyTracksAsync()
    {
        IsSpotifySyncing = true;
        try
        {
            await _router.Spotify.SyncPlaylistTracksAsync(new Progress<(int Done, int Total)>(p =>
            {
                if (IsSpotifySyncing)
                    SpotifyAccountSubtitle = $"Guardando playlists neste PC · {p.Done} de {p.Total}";
            }));
        }
        finally
        {
            IsSpotifySyncing = false;
            SyncAccountLabels();
            Aoidos.Core.Services.MemoryTrimmer.ScheduleTrim(1800);
        }
    }

    [RelayCommand]
    private async Task DisconnectSpotifyAsync()
    {
        _router.Spotify.Disconnect();
        _router.ForgetHomeFeed("spotify");
        await ReloadAllCatalogAsync(autoStartQueue: false);
        NavigateHome();
    }

    [RelayCommand]
    private async Task SelectLocalSourceAsync()
    {
        _router.SelectSource("local");
        await ReloadAllCatalogAsync(autoStartQueue: false);
        NavigateHome();
        IsConnectModalOpen = false;
    }

    [RelayCommand]
    private async Task SelectAudiusSourceAsync()
    {
        _router.SelectSource("audius");
        ConnectStatusMessage = "Carregando catálogo aberto do Audius...";
        await ReloadAllCatalogAsync(autoStartQueue: false);
        NavigateHome();
        IsConnectModalOpen = false;
    }

    [RelayCommand]
    private void PickLocalFolder()
    {
        PickLocalFolderRequested?.Invoke();
    }

    [RelayCommand]
    private void ToggleManualCookieInput() => ShowManualCookieInput = !ShowManualCookieInput;

    [RelayCommand]
    private async Task SignInWithGoogleAsync()
    {
        var helperPath = FindAuthHelperExecutable();
        var browserPath = helperPath is null ? SignInBrowser.Find() : null;
        if (helperPath is null && browserPath is null)
        {
            HasConnectError = true;
            ConnectStatusMessage = "Para entrar, instale o Chrome, Chromium, Brave ou Edge. Ou use o modo manual abaixo.";
            ShowManualCookieInput = true;
            return;
        }

        IsConnecting = true;
        HasConnectError = false;
        ConnectStatusMessage = "Aguardando login na janela do Google...";

        try
        {
            var signedIn = browserPath is not null
                ? await YouTubeBrowserSignIn.SignInAsync(browserPath)
                : await RunSignInHelperAsync(helperPath!);
            if (!signedIn)
            {
                ConnectStatusMessage = "Login cancelado.";
                return;
            }

            var result = await _router.YouTube.ReloadSavedSessionAsync();
            if (!result.Success)
            {
                HasConnectError = true;
                ConnectStatusMessage = result.ErrorMessage ?? "Sessão não pôde ser validada.";
                return;
            }

            _router.ForgetHomeFeed("youtube-music");
            _router.SelectSource("youtube-music");
            ConnectStatusMessage = $"Conectado como {result.AccountName}!";
            await ReloadAllCatalogAsync(autoStartQueue: false);
            NavigateHome();
            IsConnectModalOpen = false;
        }
        catch (Exception ex)
        {
            HasConnectError = true;
            ConnectStatusMessage = $"Erro ao abrir login: {ex.Message}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private static async Task<bool> RunSignInHelperAsync(string helperPath, string arguments = "")
    {
        using var proc = Process.Start(new ProcessStartInfo { FileName = helperPath, Arguments = arguments, UseShellExecute = true })
            ?? throw new InvalidOperationException("a janela não abriu");
        await proc.WaitForExitAsync();
        return proc.ExitCode == 0;
    }

    [RelayCommand]
    private async Task ConnectAccountAsync()
    {
        if (string.IsNullOrWhiteSpace(CookieInput))
        {
            HasConnectError = true;
            ConnectStatusMessage = "Cole o Cookie ou comando cURL de music.youtube.com.";
            return;
        }

        IsConnecting = true;
        HasConnectError = false;
        ConnectStatusMessage = "Validando sessão...";

        try
        {
            var result = await _router.YouTube.ConnectWithCookieAsync(CookieInput);
            if (!result.Success)
            {
                HasConnectError = true;
                ConnectStatusMessage = result.ErrorMessage ?? "Não foi possível validar a conta.";
                return;
            }

            CookieInput = string.Empty;
            _router.ForgetHomeFeed("youtube-music");
            _router.SelectSource("youtube-music");
            await ReloadAllCatalogAsync(autoStartQueue: false);
            NavigateHome();
            IsConnectModalOpen = false;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    private async Task DisconnectAccountAsync()
    {
        _router.YouTube.Disconnect();
        _router.ForgetHomeFeed("youtube-music");
        CookieInput = string.Empty;
        await ReloadAllCatalogAsync(autoStartQueue: false);
        NavigateHome();
        IsConnectModalOpen = false;
    }

    [RelayCommand]
    private void NavigateHome()
    {
        if (!string.IsNullOrEmpty(SearchQuery))
            SearchQuery = string.Empty;

        NavigateTo(new NavEntry("Home", HomeViewModel, null), pushHistory: true);
    }

    [RelayCommand]
    private void NavigateTopPlayed()
    {
        NavigateTo(new NavEntry("TopPlayed", TopPlayedViewModel, null), pushHistory: true);
        if (!_topPlayedLoaded || _topPlayedVersion != _router.PlayHistory.Version)
        {
            _topPlayedLoaded = true;
            _topPlayedVersion = _router.PlayHistory.Version;
            _ = TopPlayedViewModel.LoadAsync();
        }
    }

    [RelayCommand]
    private void NavigateLibrary()
    {
        NavigateTo(new NavEntry("Library", LibraryViewModel, null), pushHistory: true);
        if (!_libraryLoaded)
        {
            _libraryLoaded = true;
            _ = LibraryViewModel.LoadAsync();
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    [RelayCommand]
    private void GoBack()
    {
        if (_backStack.Count == 0) return;
        _forwardStack.Push(_currentEntry);
        ApplyNavEntry(_backStack.Pop());
    }

    [RelayCommand]
    private void GoForward()
    {
        if (_forwardStack.Count == 0) return;
        _backStack.Push(_currentEntry);
        ApplyNavEntry(_forwardStack.Pop());
    }

    private Task OpenPlaylistAsync(Playlist playlist)
    {
        var isAlreadyOpen = _currentEntry.NavKey == "Playlist" && _currentEntry.PlaylistId == playlist.Id;
        if (isAlreadyOpen)
            return LoadPlaylistPageAsync(PlaylistDetailViewModel, _currentEntry);

        NavigateTo(new NavEntry("Playlist", null, playlist), pushHistory: true);
        return Task.CompletedTask;
    }

    private PlaylistDetailViewModel CreatePlaylistPage() =>
        new(PlayTrackWithContextAsync, PlayPlaylistAsync, ToggleLikeAsync, GetPlaybackState,
            _router.IsPlaylistSaved, ToggleSavedPlaylist);

    private bool ToggleSavedPlaylist(Playlist playlist)
    {
        var isSaved = _router.ToggleSavedPlaylist(playlist);
        _libraryLoaded = false; // the next visit to the library lists it
        _ = RefreshSidebarPlaylistsAsync();
        return isSaved;
    }

    /// <summary>Opens on the header right away. Each visit has its own page, so a slow answer never lands on another playlist.</summary>
    private PlaylistDetailViewModel ShowPlaylistPage(NavEntry entry)
    {
        var page = CreatePlaylistPage();
        page.Load(entry.Playlist!);
        PlaylistDetailViewModel = page;

        // Going back to a page that was already loaded needs no request, except for lists that change inside the app
        var isLocalList = entry.PlaylistId!.StartsWith("aoidos:", StringComparison.OrdinalIgnoreCase);
        if (!entry.IsLoaded || isLocalList)
            _ = LoadPlaylistPageAsync(page, entry);

        return page;
    }

    private async Task LoadPlaylistPageAsync(PlaylistDetailViewModel page, NavEntry entry)
    {
        page.IsLoading = page.Tracks.Count == 0;
        try
        {
            if (await _router.GetPlaylistByIdAsync(entry.PlaylistId!) is { } fresh)
            {
                entry.Playlist = fresh;
                entry.IsLoaded = true;
                page.Load(fresh);
            }
        }
        catch (Exception)
        {
            page.EmptyMessage = "Não foi possível carregar as faixas. Verifique sua conexão e abra a playlist de novo.";
        }
        finally
        {
            page.IsLoading = false;
        }
    }

    private void NavigateTo(NavEntry next, bool pushHistory)
    {
        if (_currentEntry.NavKey == next.NavKey &&
            _currentEntry.PlaylistId == next.PlaylistId &&
            ReferenceEquals(_currentEntry.ViewModel, next.ViewModel))
        {
            return;
        }

        if (pushHistory)
        {
            _backStack.Push(_currentEntry);
            _forwardStack.Clear();
        }

        ApplyNavEntry(next);
    }

    public void SetUiVisible(bool visible)
    {
        PlayerBar.SetUiVisible(visible);
        LyricsPanel.SetUiVisible(visible);
    }

    private void ApplyNavEntry(NavEntry entry)
    {
        var previousNav = _currentEntry.NavKey;
        _currentEntry = entry;
        ActiveNav = entry.NavKey;
        if (entry.NavKey == "Home")
        {
            HomeViewModel.ShowCached(); // picks up what was played meanwhile, without any request
            _ = RefreshGeneratedPlaylistsAsync(); // the app can stay open for days
        }

        CurrentViewModel = entry.ViewModel ?? ShowPlaylistPage(entry);
        IsHomeActive = entry.NavKey == "Home";
        IsTopPlayedActive = entry.NavKey == "TopPlayed";
        IsLibraryActive = entry.NavKey == "Library";

        if (previousNav == "Search" && entry.NavKey != "Search")
            SearchViewModel.ClearResults();

        foreach (var pl in SidebarPlaylists)
            pl.IsSelected = entry.NavKey == "Playlist" && pl.Id == entry.PlaylistId;

        CanGoBack = _backStack.Count > 0;
        CanGoForward = _forwardStack.Count > 0;
    }

    private async Task RefreshSidebarPlaylistsAsync()
    {
        var playlists = await _router.GetUserPlaylistsAsync();
        SidebarPlaylists.SyncTo(playlists.Select(pl => FindSidebarCard(pl) ?? CreateSidebarCard(pl)).ToList());
    }

    private PlaylistCardViewModel? FindSidebarCard(Playlist playlist) => SidebarPlaylists.FirstOrDefault(card =>
        card.Id == playlist.Id &&
        card.Title == playlist.Title &&
        card.Subtitle == playlist.Subtitle &&
        card.Playlist.TrackCount == playlist.TrackCount &&
        card.ArtworkUrl == playlist.ArtworkUrl);

    private PlaylistCardViewModel CreateSidebarCard(Playlist playlist) =>
        new(playlist, OpenPlaylistAsync, p => PlayPlaylistAsync(p, false))
        {
            IsSelected = _currentEntry.NavKey == "Playlist" && _currentEntry.PlaylistId == playlist.Id
        };

    private Task PlayTrackAsync(Track track, IReadOnlyList<Track>? context, bool startRadio) =>
        _queue.PlayTrackAsync(track, context, startRadio);

    private Task PlayTrackWithContextAsync(Track track, IReadOnlyList<Track> context) =>
        _queue.PlayTrackAsync(track, context, startRadio: false);

    private Task PlayTrackListAsync(IReadOnlyList<Track> tracks, bool shuffle)
    {
        if (tracks.Count == 0) return Task.CompletedTask;
        var list = tracks.ToList();
        if (shuffle)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = Random.Shared.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
        return _queue.LoadInitialQueueAsync(list, 0, autoPlay: true);
    }

    private async Task PlayPlaylistAsync(Playlist playlist, bool shuffle)
    {
        var resolved = playlist.Tracks.Count > 0
            ? playlist
            : await _router.GetPlaylistByIdAsync(playlist.Id) ?? playlist;

        await _queue.PlayPlaylistAsync(resolved, shuffle);
    }

    private async Task ToggleLikeAsync(Track track)
    {
        var isNowLiked = _router.ToggleLikeTrack(track);
        PlayerBar.SyncLikedState(track.Id, isNowLiked);
        HomeViewModel.SyncLikedState(track.Id, isNowLiked);
        TopPlayedViewModel.SyncLikedState(track.Id, isNowLiked);
        SearchViewModel.SyncLikedState(track.Id, isNowLiked);
        PlaylistDetailViewModel.SyncLikedState(track.Id, isNowLiked);
        if (_libraryLoaded)
            await LibraryViewModel.SyncLikedStateAsync(track.Id, isNowLiked);
        if (_currentEntry.PlaylistId == "aoidos:liked")
        {
            var refreshed = await _router.GetPlaylistByIdAsync("aoidos:liked");
            if (refreshed is not null)
                PlaylistDetailViewModel.Load(refreshed);
        }
        await RefreshSidebarPlaylistsAsync();
    }

    private (string? TrackId, bool IsPlaying) GetPlaybackState() =>
        (_engine.CurrentTrack?.Id, _engine.IsPlaying);

    private void OnEngineTrackChanged(Track? track)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (track is not null)
                DynamicAmbientHex = track.AccentHex;

            SyncAllPlaybackIndicators();
        });
    }

    private void OnEnginePlaybackStateChanged(bool _) => Dispatcher.UIThread.Post(SyncAllPlaybackIndicators);

    private void SyncAllPlaybackIndicators()
    {
        var (id, playing) = GetPlaybackState();
        HomeViewModel.SyncPlaybackState(id, playing);
        TopPlayedViewModel.SyncPlaybackState(id, playing);
        LibraryViewModel.SyncPlaybackState(id, playing);
        SearchViewModel.SyncPlaybackState(id, playing);
        PlaylistDetailViewModel.SyncPlaybackState(id, playing);
    }

    private static string? FindAuthHelperExecutable()
    {
        var baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, "Aoidos.AuthHelper.exe");
        if (File.Exists(direct))
            return direct;

        var dir = new DirectoryInfo(baseDir);
        while (dir is not null)
        {
            var srcDir = Path.Combine(dir.FullName, "src", "Aoidos.AuthHelper", "bin");
            if (Directory.Exists(srcDir))
            {
                var found = Directory
                    .EnumerateFiles(srcDir, "Aoidos.AuthHelper.exe", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (found is not null)
                    return found;
            }
            dir = dir.Parent;
        }

        return null;
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _engine.TrackChanged -= OnEngineTrackChanged;
        _engine.PlaybackStateChanged -= OnEnginePlaybackStateChanged;
        _playHistoryRecorder.Dispose();
        PlayerBar.Dispose();
        LyricsPanel.Dispose();
        _discordRpc?.Dispose();
        _updateService.Dispose();
        _queue.Dispose();
        _engine.Dispose();
        _router.Dispose();
    }

    /// <summary>A page in the back/forward history. Playlists have no fixed view model: a page is built on each visit.</summary>
    private sealed class NavEntry(string navKey, ViewModelBase? viewModel, Playlist? playlist)
    {
        public string NavKey { get; } = navKey;
        public ViewModelBase? ViewModel { get; } = viewModel;
        public Playlist? Playlist { get; set; } = playlist;
        public string? PlaylistId { get; } = playlist?.Id;
        public bool IsLoaded { get; set; }
    }
}
