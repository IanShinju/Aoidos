using Aoidos.Desktop.Platform;
using Aoidos.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Aoidos.Desktop.Views;

public partial class MainWindow : Window
{
    private WindowsMediaKeyHook? _mediaKeyHook;
    private MainWindowViewModel? _vm;

    public bool AllowActualClose { get; set; }

    public MainWindow()
    {
        InitializeComponent();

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
            _vm.PickLocalFolderRequested -= OnPickLocalFolderRequested;

        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
            _vm.PickLocalFolderRequested += OnPickLocalFolderRequested;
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
