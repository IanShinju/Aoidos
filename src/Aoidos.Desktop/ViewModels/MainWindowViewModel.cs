using System.Collections.ObjectModel;
using System.Diagnostics;
using Aoidos.Audio.Queue;
using Aoidos.Core.Interfaces;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;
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
    private readonly Stack<NavEntry> _backStack = new();
    private readonly Stack<NavEntry> _forwardStack = new();
    private NavEntry _currentEntry;
    private bool _topPlayedLoaded;
    private bool _libraryLoaded;

    public MainWindowViewModel(
        MusicProviderRouter router,
        IAudioEngine engine,
        PlaybackQueueManager queue,
        ILyricsProvider lyricsProvider,
        UserPreferences preferences,
        LocalPreferencesStore prefsStore)
    {
        _router = router;
        _engine = engine;
        _queue = queue;
        _preferences = preferences;
        _prefsStore = prefsStore;
        _minimizeToTray = preferences.MinimizeToTray;
        _autoplayRadio = preferences.AutoplayRadio;

        Equalizer = new EqualizerViewModel(engine, preferences, prefsStore);
        LyricsPanel = new LyricsPanelViewModel(engine, queue, lyricsProvider, preferences);
        PlayerBar = new PlayerBarViewModel(
            engine,
            queue,
            ToggleLikeAsync,
            () => LyricsPanel.ToggleLyricsPane(),
            () => LyricsPanel.ToggleQueuePane(),
            ToggleEqualizerModal,
            () => MiniPlayerToggleRequested?.Invoke());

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

        PlaylistDetailViewModel = new PlaylistDetailViewModel(
            PlayTrackWithContextAsync,
            PlayPlaylistAsync,
            ToggleLikeAsync,
            GetPlaybackState);

        _currentEntry = new NavEntry("Home", HomeViewModel, null);
        _currentViewModel = HomeViewModel;

        SyncAccountLabels();

        _engine.TrackChanged += OnEngineTrackChanged;
        _engine.PlaybackStateChanged += OnEnginePlaybackStateChanged;
    }

    public PlayerBarViewModel PlayerBar { get; }
    public LyricsPanelViewModel LyricsPanel { get; }
    public EqualizerViewModel Equalizer { get; }
    public HomeViewModel HomeViewModel { get; }
    public TopPlayedViewModel TopPlayedViewModel { get; }
    public LibraryViewModel LibraryViewModel { get; }
    public SearchViewModel SearchViewModel { get; }
    public PlaylistDetailViewModel PlaylistDetailViewModel { get; }

    public ObservableCollection<PlaylistCardViewModel> SidebarPlaylists { get; } = [];

    public event Action? MiniPlayerToggleRequested;
    public event Action? PickLocalFolderRequested;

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
    private bool _isActiveSourceReady;

    [ObservableProperty]
    private bool _isYouTubeSourceActive = true;

    [ObservableProperty]
    private bool _isLocalSourceActive;

    [ObservableProperty]
    private bool _isAudiusSourceActive;

    [ObservableProperty]
    private string _accountStatusText = "Fontes · Conectar";

    [ObservableProperty]
    private string _youTubeAccountSubtitle = "Conecte com sua conta Google";

    [ObservableProperty]
    private string _localSourceSubtitle = "Pastas do PC (FLAC, MP3, M4A, Opus)";

    [ObservableProperty]
    private bool _minimizeToTray = true;

    [ObservableProperty]
    private bool _autoplayRadio = true;

    [ObservableProperty]
    private bool _isConnectModalOpen;

    [ObservableProperty]
    private bool _isEqualizerModalOpen;

    [ObservableProperty]
    private bool _showManualCookieInput;

    [ObservableProperty]
    private string _cookieInput = string.Empty;

    [ObservableProperty]
    private bool _isConnecting;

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

    partial void OnAutoplayRadioChanged(bool value)
    {
        _preferences.AutoplayRadio = value;
        _queue.AutoplayEnabled = value;
        _prefsStore.Save(_preferences);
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
        await _router.YouTube.ValidateSavedSessionOnStartupAsync();
        await ReloadAllCatalogAsync(autoStartQueue: false);
    }

    public async Task AddLocalFolderAndSwitchAsync(string folderPath)
    {
        _router.AddLocalFolder(folderPath);
        _router.SelectSource("local");
        ConnectStatusMessage = $"Pasta adicionada: {Path.GetFileName(folderPath)}";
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

        var seedTracks = HomeViewModel.QuickPicks.Select(t => t.Track).ToList();
        if (seedTracks.Count == 0)
            seedTracks = HomeViewModel.MostPlayed.Select(t => t.Track).ToList();

        // Keep startup cleanly idle (nothing playing), while silently pre-warming the top 2 tracks in local cache
        if (seedTracks.Count > 0)
            _engine.PreloadTracks(seedTracks.Take(2));

        Aoidos.Core.Services.MemoryTrimmer.ScheduleTrim(1800);
    }

    private void SyncAccountLabels()
    {
        IsAccountConnected = _router.YouTube.IsConnected;
        IsActiveSourceReady = _router.IsActiveSourceReady;
        IsYouTubeSourceActive = _router.ActiveSourceId == "youtube-music";
        IsLocalSourceActive = _router.ActiveSourceId == "local";
        IsAudiusSourceActive = _router.ActiveSourceId == "audius";
        AccountStatusText = _router.ActiveSourceBadge;
        YouTubeAccountSubtitle = _router.YouTube.IsConnected
            ? $"Conectado · {_router.YouTube.AccountDisplayName}"
            : "Conecte com sua conta Google";
        LocalSourceSubtitle = _router.Local.Subtitle;
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    private void OpenConnectModal()
    {
        ConnectStatusMessage = null;
        HasConnectError = false;
        ShowManualCookieInput = false;
        IsEqualizerModalOpen = false;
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
        IsEqualizerModalOpen = !IsEqualizerModalOpen;
    }

    [RelayCommand]
    private void CloseEqualizerModal()
    {
        IsEqualizerModalOpen = false;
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
        if (helperPath is null)
        {
            HasConnectError = true;
            ConnectStatusMessage = "Helper de login não encontrado. Use o modo manual abaixo.";
            ShowManualCookieInput = true;
            return;
        }

        IsConnecting = true;
        HasConnectError = false;
        ConnectStatusMessage = "Aguardando login na janela do Google...";

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = helperPath,
                UseShellExecute = true
            });

            if (proc is null)
            {
                HasConnectError = true;
                ConnectStatusMessage = "Não foi possível abrir a janela de login.";
                return;
            }

            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0)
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
        if (!_topPlayedLoaded)
        {
            _topPlayedLoaded = true;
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

    private async Task OpenPlaylistAsync(Playlist playlist)
    {
        var fresh = await _router.GetPlaylistByIdAsync(playlist.Id) ?? playlist;
        PlaylistDetailViewModel.Load(fresh);
        NavigateTo(new NavEntry("Playlist", PlaylistDetailViewModel, fresh.Id), pushHistory: true);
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
        CurrentViewModel = entry.ViewModel;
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
        SidebarPlaylists.Clear();
        foreach (var pl in playlists)
        {
            var vm = new PlaylistCardViewModel(pl, OpenPlaylistAsync, p => PlayPlaylistAsync(p, false))
            {
                IsSelected = _currentEntry.NavKey == "Playlist" && _currentEntry.PlaylistId == pl.Id
            };
            SidebarPlaylists.Add(vm);
        }
    }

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
        var isNowLiked = await _router.ToggleLikeAsync(track.Id);
        PlayerBar.SyncLikedState(track.Id, isNowLiked);
        HomeViewModel.SyncLikedState(track.Id, isNowLiked);
        TopPlayedViewModel.SyncLikedState(track.Id, isNowLiked);
        SearchViewModel.SyncLikedState(track.Id, isNowLiked);
        PlaylistDetailViewModel.SyncLikedState(track.Id, isNowLiked);
        if (_libraryLoaded)
            await LibraryViewModel.SyncLikedStateAsync(track.Id, isNowLiked);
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
        _engine.TrackChanged -= OnEngineTrackChanged;
        _engine.PlaybackStateChanged -= OnEnginePlaybackStateChanged;
        PlayerBar.Dispose();
        LyricsPanel.Dispose();
        _queue.Dispose();
        _engine.Dispose();
        _router.Dispose();
    }

    private sealed record NavEntry(string NavKey, ViewModelBase ViewModel, string? PlaylistId);
}
