using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aoidos.Desktop.Views;

public partial class MiniPlayerWindow : Window
{
    public event Action? ExpandRequested;

    public MiniPlayerWindow()
    {
        InitializeComponent();
        DragRoot.PointerPressed += OnDragPointerPressed;
    }

    private void OnDragPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is Control c && IsInsideButton(c))
            return;

        BeginMoveDrag(e);
    }

    private void OnExpandClick(object? sender, RoutedEventArgs e)
    {
        ExpandRequested?.Invoke();
    }

    private void OnCloseMiniClick(object? sender, RoutedEventArgs e)
    {
        Hide();
        ExpandRequested?.Invoke();
    }

    private static bool IsInsideButton(Control control)
    {
        Control? curr = control;
        while (curr is not null)
        {
            if (curr is Button)
                return true;
            curr = curr.Parent as Control;
        }
        return false;
    }
}
