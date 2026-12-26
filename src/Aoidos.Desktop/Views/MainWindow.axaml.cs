using Aoidos.Desktop.Controls;
using Aoidos.Desktop.Platform;
using Aoidos.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Aoidos.Desktop.Views;

public partial class MainWindow : Window
{
    private WindowsMediaKeyHook? _mediaKeyHook;
    private MainWindowViewModel? _vm;
    private bool _splashStarted;

    public bool AllowActualClose { get; set; }

    public MainWindow()
    {
        InitializeComponent();

        SmoothScroll.Enable(this);
        TitleBarRegion.PointerPressed += OnTitleBarPointerPressed;
        TitleBarRegion.DoubleTapped += OnTitleBarDoubleTapped;
        KeyDown += OnWindowKeyDown;
        DataContextChanged += OnDataContextChanged;
        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PickLocalFolderRequested -= OnPickLocalFolderRequested;
            _vm.CreatePlaylistWindowRequested -= OnCreatePlaylistWindowRequested;
            _vm.UpdateWindowRequested -= OnUpdateWindowRequested;
            _vm.OnboardingWindowRequested -= OnOnboardingWindowRequested;
        }

        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
        {
            _vm.PickLocalFolderRequested += OnPickLocalFolderRequested;
            _vm.CreatePlaylistWindowRequested += OnCreatePlaylistWindowRequested;
            _vm.UpdateWindowRequested += OnUpdateWindowRequested;
            _vm.OnboardingWindowRequested += OnOnboardingWindowRequested;
        }
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (_mediaKeyHook is null && DataContext is MainWindowViewModel vm)
        {
            _mediaKeyHook = new WindowsMediaKeyHook(
                this,
                () => vm.PlayerBar.TogglePlayPauseCommand.Execute(null),
                () => vm.PlayerBar.NextCommand.Execute(null),
                () => vm.PlayerBar.PreviousCommand.Execute(null),
                () => { if (vm.PlayerBar.IsPlaying) vm.PlayerBar.TogglePlayPauseCommand.Execute(null); });
            _mediaKeyHook.Attach();
        }

        if (!_splashStarted)
        {
            _splashStarted = true;
            _ = RunStartupSplashAsync();
        }
    }

    private async Task RunStartupSplashAsync()
    {
        if (StartupSplashOverlay is null)
            return;

        try
        {
            // Beat 1: Thin Warm Sand horizon line draws smoothly from center
            await Task.Delay(50);
            Dispatcher.UIThread.Post(() =>
            {
                SplashHairline.Width = 44;
                SplashHairline.Opacity = 0.50;
            });

            // Beat 2: Intact M1 emblem breathes softly into focus
            await Task.Delay(140);
            Dispatcher.UIThread.Post(() =>
            {
                SplashEmblem.Opacity = 1;
                SplashEmblem.RenderTransform = TransformOperations.Parse("translateY(0px) scale(1)");
            });

            // Beat 3: Clean tracked wordmark fades in quietly beneath the horizon
            await Task.Delay(210);
            Dispatcher.UIThread.Post(() =>
            {
                SplashWordmark.Opacity = 0.92;
                SplashWordmark.RenderTransform = TransformOperations.Parse("translateY(0px)");
            });

            // Hold calmly until initial catalog is ready (min ~1.05s, max ~2.8s cap)
            var minHold = Task.Delay(720);
            var catalogReady = WaitForInitialCatalogAsync(2400);
            await Task.WhenAll(minHold, catalogReady);

            // Pure cross-fade dissolve straight into the loaded workspace
            Dispatcher.UIThread.Post(() =>
            {
                StartupSplashOverlay.IsHitTestVisible = false;
                StartupSplashOverlay.Opacity = 0;
            });

            await Task.Delay(440);
            Dispatcher.UIThread.Post(() =>
            {
                StartupSplashOverlay.IsVisible = false;
                if (_vm is { ShouldShowFirstRunOnboarding: true })
                    OnOnboardingWindowRequested();
            });
        }
        catch
        {
            Dispatcher.UIThread.Post(() => StartupSplashOverlay.IsVisible = false);
        }
    }

    private Task WaitForInitialCatalogAsync(int maxWaitMs)
    {
        if (_vm is null || _vm.IsInitialCatalogReady)
            return Task.CompletedTask;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnReady() => tcs.TrySetResult();

        _vm.InitialCatalogReady += OnReady;
        if (_vm.IsInitialCatalogReady)
        {
            _vm.InitialCatalogReady -= OnReady;
            return Task.CompletedTask;
        }

        return Task.WhenAny(tcs.Task, Task.Delay(maxWaitMs)).ContinueWith(_ =>
        {
            if (_vm is not null)
                _vm.InitialCatalogReady -= OnReady;
        }, TaskScheduler.Default);
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!AllowActualClose && _vm is { MinimizeToTray: true })
        {
            e.Cancel = true;
            if (Application.Current is App trayApp)
                trayApp.HideMainWindowToTray();
            else
                Hide();
            return;
        }

        if (!AllowActualClose && Application.Current is App shutdownApp)
        {
            e.Cancel = true;
            shutdownApp.RequestShutdown();
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _mediaKeyHook?.Dispose();
        _mediaKeyHook = null;
    }

    private async void OnUpdateWindowRequested(Aoidos.Core.Services.UpdateReleaseInfo? release)
    {
        if (_vm is null || !IsVisible)
            return;

        var win = new UpdateWindow(_vm.UpdateService, release, _vm.DismissUpdateVersion);
        await win.ShowDialog(this);
    }

    private async void OnOnboardingWindowRequested()
    {
        if (_vm is null || !IsVisible)
            return;

        var win = new OnboardingWindow(_vm.MarkOnboardingCompleted)
        {
            DataContext = _vm
        };
        await win.ShowDialog(this);
    }

    private async void OnCreatePlaylistWindowRequested()
    {
        if (_vm is null)
            return;

        var dialogVm = _vm.CreateNewPlaylistViewModel();
        var dialog = new CreatePlaylistWindow { DataContext = dialogVm };
        var created = await dialog.ShowDialog<Aoidos.Core.Models.Playlist?>(this);
        if (created is not null)
            await _vm.OnPlaylistCreatedFromWindowAsync(created);
    }

    private async void OnPickLocalFolderRequested()
    {
        if (_vm is null || StorageProvider is null)
            return;

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Selecionar pasta de músicas locais",
            AllowMultiple = false
        });

        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
            await _vm.AddLocalFolderAndSwitchAsync(path);
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is Control source && IsInsideInteractiveControl(source))
            return;

        BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source && IsInsideInteractiveControl(source))
            return;

        ToggleMaximize();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var focused = FocusManager?.GetFocusedElement();
        var isTyping = focused is TextBox;

        if (e.Key == Key.Escape && DataContext is MainWindowViewModel vmModal)
        {
            if (vmModal.IsConnectModalOpen)
            {
                vmModal.CloseConnectModalCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (vmModal.IsEqualizerModalOpen)
            {
                vmModal.CloseEqualizerModalCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (vmModal.IsCreatePlaylistModalOpen)
            {
                vmModal.CloseCreatePlaylistModalCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape && isTyping && DataContext is MainWindowViewModel vmEsc)
        {
            vmEsc.ClearSearchCommand.Execute(null);
            Focus();
            e.Handled = true;
            return;
        }

        if (isTyping)
            return;

        if (e.Key == Key.Space && DataContext is MainWindowViewModel vmSpace)
        {
            vmSpace.PlayerBar.TogglePlayPauseCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.OemQuestion || e.Key == Key.Divide)
        {
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private void OnCloseAppClick(object? sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
            app.RequestShutdown();
        else
            Close();
    }

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) =>
        ToggleMaximize();

    private void OnHideToTrayClick(object? sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
            app.HideMainWindowToTray();
        else
            Hide();
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private static bool IsInsideInteractiveControl(Control control)
    {
        Control? current = control;
        while (current is not null)
        {
            if (current is Button or TextBox)
                return true;
            current = current.Parent as Control;
        }
        return false;
    }
}
