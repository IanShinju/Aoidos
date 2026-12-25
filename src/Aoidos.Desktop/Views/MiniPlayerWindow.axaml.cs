using Avalonia;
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
        SizeChanged += OnWindowSizeChanged;
        Opened += (_, _) => ApplyResponsiveLayout(Bounds.Size);
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(e.NewSize);
    }

    private void ApplyResponsiveLayout(Size size)
    {
        if (CompactLayout is null || StandardLayout is null)
            return;

        // Ultra-compact mode: cover + prev/play/next + expand/close ONLY (no title, artist, or lyrics)
        var isCompact = size.Width < 315 || size.Height < 86;
        CompactLayout.IsVisible = isCompact;
        StandardLayout.IsVisible = !isCompact;

        if (!isCompact)
        {
            // Show live lyric ticker only when there is comfortable height & width
            var showLyrics = size.Width >= 355 && size.Height >= 96;
            MiniLyricLine.Opacity = showLyrics ? 1.0 : 0.0;
            MiniLyricLine.Height = showLyrics ? double.NaN : 0;

            // Scale album artwork gently with window height (56px -> 84px)
            var artSize = Math.Clamp(size.Height - 28, 56, 84);
            StandardCover.Width = artSize;
            StandardCover.Height = artSize;
        }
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
