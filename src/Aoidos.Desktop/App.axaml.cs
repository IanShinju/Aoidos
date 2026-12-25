using Aoidos.Audio.Engines;
using Aoidos.Audio.Queue;
using Aoidos.Core.Models;
using Aoidos.Core.Services;
using Aoidos.Core.YouTube;
using Aoidos.Desktop.ViewModels;
using Aoidos.Desktop.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Aoidos.Desktop;

public partial class App : Application
{
    private MainWindowViewModel? _mainViewModel;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var client = new AdaptiveYtMusicClient();
            var lyrics = new LrcLibLyricsProvider();
            var audio = new YouTubeAudioEngine();
            var queue = new PlaybackQueueManager(audio);
            var preferences = new UserPreferences();

            _mainViewModel = new MainWindowViewModel(client, audio, queue, lyrics, preferences);

            var mainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += (_, _) => _mainViewModel?.Dispose();

            _ = _mainViewModel.InitializeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
