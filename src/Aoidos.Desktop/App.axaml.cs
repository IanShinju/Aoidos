using Aoidos.Audio.Engines;
using Aoidos.Audio.Queue;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;
using Aoidos.Core.Services;
using Aoidos.Desktop.Controls;
using Aoidos.Desktop.ViewModels;
using Aoidos.Desktop.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Aoidos.Desktop;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindowViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private MiniPlayerWindow? _miniPlayer;
    private TrayIcon? _trayIcon;
    private RegisteredWaitHandle? _activateRegistration;
    private bool _isShuttingDown;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var prefsStore = new LocalPreferencesStore();
            var preferences = prefsStore.Load();
            var router = new MusicProviderRouter(preferences, prefsStore);
            var lyrics = new LrcLibLyricsProvider(router.FindYouTubeName);
            var audio = new YouTubeAudioEngine((track, skipYt, ct) =>
                router.ResolvePlaybackFallbackAsync(track, skipYt, ct));
            var queue = new PlaybackQueueManager(
                audio,
                (seed, ct) => router.GetUpNextRadioAsync(seed, ct),
                preferences.AutoplayRadio);
            var discordRpc = new DiscordRichPresenceService(
                audio,
                preferences.EnableDiscordRpc,
                preferences.DiscordApplicationId);

            _mainViewModel = new MainWindowViewModel(router, audio, queue, lyrics, preferences, prefsStore, discordRpc);
            _mainViewModel.MiniPlayerToggleRequested += ToggleMiniPlayer;

            _mainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            desktop.MainWindow = _mainWindow;
            SetupSystemTray(audio);

            if (Program.ActivateWaitHandle is not null)
            {
                _activateRegistration = ThreadPool.RegisterWaitForSingleObject(
                    Program.ActivateWaitHandle,
                    (_, _) => Dispatcher.UIThread.Post(BringActiveWindowToFront),
                    state: null,
                    millisecondsTimeOutInterval: -1,
                    executeOnlyOnce: false);
            }

            desktop.Exit += (_, _) => CleanupResources();

            _ = _mainViewModel.InitializeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Clean, crash-free shutdown safe to call from the Win32 TrayIcon menu, titlebar Close button, or Alt+F4.
    /// Defers teardown onto the next UI dispatcher tick so native menu callbacks unwind safely first.
    /// </summary>
    public void RequestShutdown()
    {
        if (_isShuttingDown)
            return;

        _isShuttingDown = true;

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_trayIcon is not null)
                    _trayIcon.IsVisible = false;

                if (_miniPlayer is not null)
                {
                    _miniPlayer.Hide();
                    _miniPlayer.Close();
                    _miniPlayer = null;
                }

                if (_mainWindow is not null)
                {
                    _mainWindow.AllowActualClose = true;
                    _mainWindow.Close();
                }

                CleanupResources();
                _desktop?.Shutdown(0);
            }
            catch
            {
                Environment.Exit(0);
            }
        }, DispatcherPriority.Background);
    }

    private void CleanupResources()
    {
        try { _activateRegistration?.Unregister(null); } catch { }
        _activateRegistration = null;

        if (_trayIcon is not null)
        {
            try
            {
                _trayIcon.IsVisible = false;
                _trayIcon.Dispose();
            }
            catch { }
            _trayIcon = null;
        }

        if (_mainViewModel is not null)
        {
            try { _mainViewModel.Dispose(); } catch { }
            _mainViewModel = null;
        }
    }

    private void SetupSystemTray(YouTubeAudioEngine audio)
    {
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://Aoidos/Assets/aoidos.ico"));
            var trayMenu = new NativeMenu();

            var openItem = new NativeMenuItem("Abrir Aoidos");
            openItem.Click += (_, _) => RestoreMainWindow();

            var miniItem = new NativeMenuItem("Mini-player flutuante");
            miniItem.Click += (_, _) => ToggleMiniPlayer();

            var playPauseItem = new NativeMenuItem("Reproduzir / Pausar");
            playPauseItem.Click += (_, _) => _mainViewModel?.PlayerBar.TogglePlayPauseCommand.Execute(null);

            var nextItem = new NativeMenuItem("Próxima faixa");
            nextItem.Click += (_, _) => _mainViewModel?.PlayerBar.NextCommand.Execute(null);

            var prevItem = new NativeMenuItem("Faixa anterior");
            prevItem.Click += (_, _) => _mainViewModel?.PlayerBar.PreviousCommand.Execute(null);

            var exitItem = new NativeMenuItem("Sair do Aoidos");
            exitItem.Click += (_, _) => RequestShutdown();

            trayMenu.Add(openItem);
            trayMenu.Add(miniItem);
            trayMenu.Add(new NativeMenuItemSeparator());
            trayMenu.Add(playPauseItem);
            trayMenu.Add(nextItem);
            trayMenu.Add(prevItem);
            trayMenu.Add(new NativeMenuItemSeparator());
            trayMenu.Add(exitItem);

            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "Aoidos",
                Menu = trayMenu,
                IsVisible = true
            };

            _trayIcon.Clicked += (_, _) => RestoreMainWindow();

            audio.TrackChanged += track =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_trayIcon is not null && !_isShuttingDown && track is not null)
                        _trayIcon.ToolTipText = $"Aoidos — {track.Title} · {track.Artist}";
                });
            };
        }
        catch
        {
            // Graceful fallback on non-tray environments
        }
    }

    private void BringActiveWindowToFront()
    {
        if (_isShuttingDown)
            return;

        if (_miniPlayer is { IsVisible: true })
        {
            _miniPlayer.Activate();
            return;
        }

        RestoreMainWindow();
    }

    public void HideMainWindowToTray()
    {
        if (_isShuttingDown)
            return;

        DisposeMiniPlayer();
        if (OperatingSystem.IsLinux() && _mainWindow is not null)
        {
            // Many Linux desktops have no tray, and the window could not be brought back
            MinimizeOnLinux(_mainWindow);
            ArtworkCache.TrimToRecent(10);
            MemoryTrimmer.ScheduleTrim(600);
            return;
        }

        _mainWindow?.Hide();
        _mainViewModel?.SetUiVisible(false);
        ArtworkCache.TrimToRecent(10);
        MemoryTrimmer.ScheduleTrim(600);
    }

    /// <summary>
    /// Not every desktop tells the app that its window is back, and without that news it would stay frozen.
    /// Getting the focus or the mouse is just as good a sign, except for the last movements of the click that minimized it.
    /// </summary>
    private static void MinimizeOnLinux(Window window)
    {
        var previous = window.WindowState;
        var minimizedAt = Environment.TickCount64;
        window.WindowState = WindowState.Minimized;
        window.Activated += OnSignOfLife;
        window.AddHandler(InputElement.PointerMovedEvent, OnSignOfLife, RoutingStrategies.Tunnel, handledEventsToo: true);

        void OnSignOfLife(object? sender, EventArgs e)
        {
            if (Environment.TickCount64 - minimizedAt < 1000)
                return;

            window.Activated -= OnSignOfLife;
            window.RemoveHandler(InputElement.PointerMovedEvent, OnSignOfLife);
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = previous;
        }
    }

    private void DisposeMiniPlayer()
    {
        if (_miniPlayer is null)
            return;

        var mini = _miniPlayer;
        _miniPlayer = null;
        try
        {
            mini.ExpandRequested -= RestoreMainWindow;
            mini.Hide();
            mini.Close();
        }
        catch { }
    }

    private void RestoreMainWindow()
    {
        if (_isShuttingDown)
            return;

        DisposeMiniPlayer();

        if (_mainWindow is null)
            return;

        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _mainViewModel?.SetUiVisible(true);
    }

    private void ToggleMiniPlayer()
    {
        if (_isShuttingDown || _mainViewModel is null)
            return;

        if (_miniPlayer is { IsVisible: true })
        {
            RestoreMainWindow();
            return;
        }

        _mainWindow?.Hide();
        var mini = new MiniPlayerWindow { DataContext = _mainViewModel };
        mini.ExpandRequested += RestoreMainWindow;
        mini.Closed += (_, _) => { if (ReferenceEquals(_miniPlayer, mini)) _miniPlayer = null; };
        _miniPlayer = mini;
        mini.Show();
        mini.Activate();
        _mainViewModel.SetUiVisible(true);
        ArtworkCache.TrimToRecent(12);
        MemoryTrimmer.ScheduleTrim(800);
    }
}
