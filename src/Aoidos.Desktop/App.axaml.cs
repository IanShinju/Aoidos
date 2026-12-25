using Aoidos.Audio.Engines;
using Aoidos.Audio.Queue;
using Aoidos.Core.Models;
using Aoidos.Core.Providers;
using Aoidos.Core.Services;
using Aoidos.Desktop.ViewModels;
using Aoidos.Desktop.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Aoidos.Desktop;

public partial class App : Application
{
    private MainWindowViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private MiniPlayerWindow? _miniPlayer;
    private TrayIcon? _trayIcon;
    private RegisteredWaitHandle? _activateRegistration;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var prefsStore = new LocalPreferencesStore();
            var preferences = prefsStore.Load();
            var router = new MusicProviderRouter(preferences, prefsStore);
            var lyrics = new LrcLibLyricsProvider();
            var audio = new YouTubeAudioEngine();
            var queue = new PlaybackQueueManager(audio);

            _mainViewModel = new MainWindowViewModel(router, audio, queue, lyrics, preferences, prefsStore);
            _mainViewModel.MiniPlayerToggleRequested += ToggleMiniPlayer;

            _mainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            desktop.MainWindow = _mainWindow;
            SetupSystemTray(desktop, audio);

            if (Program.ActivateWaitHandle is not null)
            {
                _activateRegistration = ThreadPool.RegisterWaitForSingleObject(
                    Program.ActivateWaitHandle,
                    (_, _) => Dispatcher.UIThread.Post(BringActiveWindowToFront),
                    state: null,
                    millisecondsTimeOutInterval: -1,
                    executeOnlyOnce: false);
            }

            desktop.ShutdownRequested += (_, _) =>
            {
                _activateRegistration?.Unregister(null);
                _trayIcon?.Dispose();
                _miniPlayer?.Close();
                _mainViewModel?.Dispose();
            };

            _ = _mainViewModel.InitializeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupSystemTray(IClassicDesktopStyleApplicationLifetime desktop, YouTubeAudioEngine audio)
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
            exitItem.Click += (_, _) =>
            {
                if (_mainWindow is not null)
                    _mainWindow.AllowActualClose = true;
                desktop.Shutdown();
            };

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
                    if (_trayIcon is not null && track is not null)
                        _trayIcon.ToolTipText = $"Aoidos — {track.Title} · {track.Artist}";
                });
            };
        }
        catch
        {
            // Graceful fallback on headless/non-tray environments
        }
    }

    private void BringActiveWindowToFront()
    {
        if (_miniPlayer is { IsVisible: true })
        {
            _miniPlayer.Activate();
            return;
        }

        RestoreMainWindow();
    }

    private void RestoreMainWindow()
    {
        if (_miniPlayer is { IsVisible: true })
            _miniPlayer.Hide();

        if (_mainWindow is null)
            return;

        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private void ToggleMiniPlayer()
    {
        if (_mainViewModel is null)
            return;

        if (_miniPlayer is null)
        {
            _miniPlayer = new MiniPlayerWindow { DataContext = _mainViewModel };
            _miniPlayer.ExpandRequested += RestoreMainWindow;
        }

        if (_miniPlayer.IsVisible)
        {
            _miniPlayer.Hide();
            RestoreMainWindow();
        }
        else
        {
            _mainWindow?.Hide();
            _miniPlayer.Show();
            _miniPlayer.Activate();
        }
    }
}
