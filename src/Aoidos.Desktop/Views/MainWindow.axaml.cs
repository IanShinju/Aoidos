using Aoidos.Desktop.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aoidos.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        TitleBarRegion.PointerPressed += OnTitleBarPointerPressed;
        TitleBarRegion.DoubleTapped += OnTitleBarDoubleTapped;
        KeyDown += OnWindowKeyDown;
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        // Avoid starting drag when clicking interactive controls inside titlebar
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

        if (e.Key == Key.Escape && DataContext is MainWindowViewModel vmModal && vmModal.IsConnectModalOpen)
        {
            vmModal.CloseConnectModalCommand.Execute(null);
            e.Handled = true;
            return;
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

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) =>
        ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) =>
        Close();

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
