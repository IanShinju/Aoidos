using Aoidos.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Aoidos.Desktop.Views;

public partial class SidebarView : UserControl
{
    private const double DragThresholdPx = 6.0;
    private const double PlaylistRowStride = 44.0; // Button Height 42 + Margin 0,1 (top+bottom 2)

    private PlaylistCardViewModel? _dragItem;
    private Control? _dragVisual;
    private Point _dragStartPoint;
    private bool _isDragging;
    private int _dropTargetIndex = -1;

    public SidebarView()
    {
        InitializeComponent();

        PlaylistsItemsControl.AddHandler(PointerPressedEvent, OnPlaylistsPointerPressed, RoutingStrategies.Tunnel);
        PlaylistsItemsControl.AddHandler(PointerMovedEvent, OnPlaylistsPointerMoved, RoutingStrategies.Tunnel);
        PlaylistsItemsControl.AddHandler(PointerReleasedEvent, OnPlaylistsPointerReleased, RoutingStrategies.Tunnel);
        PlaylistsItemsControl.PointerCaptureLost += (_, _) => CancelDrag();
    }

    private void OnPlaylistsPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(PlaylistsItemsControl).Properties.IsLeftButtonPressed)
            return;

        var button = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        if (button?.DataContext is not PlaylistCardViewModel item)
            return;

        _dragItem = item;
        _dragVisual = button;
        _dragStartPoint = e.GetPosition(PlaylistsItemsControl);
        _isDragging = false;
        _dropTargetIndex = -1;
    }

    private void OnPlaylistsPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragItem is null || DataContext is not MainWindowViewModel vm)
            return;

        if (!e.GetCurrentPoint(PlaylistsItemsControl).Properties.IsLeftButtonPressed)
        {
            CancelDrag();
            return;
        }

        var pos = e.GetPosition(PlaylistsItemsControl);
        if (!_isDragging)
        {
            if (Math.Abs(pos.Y - _dragStartPoint.Y) < DragThresholdPx)
                return;

            _isDragging = true;
            e.Pointer.Capture(PlaylistsItemsControl);
            if (_dragVisual is not null)
                _dragVisual.Opacity = 0.42;
        }

        var count = vm.SidebarPlaylists.Count;
        if (count <= 1)
            return;

        var idx = (int)Math.Round(pos.Y / PlaylistRowStride);
        _dropTargetIndex = Math.Clamp(idx, 0, count);

        DropIndicatorLine.Margin = new Thickness(6, Math.Max(0, _dropTargetIndex * PlaylistRowStride - 1), 6, 0);
        DropIndicatorLine.IsVisible = true;
        e.Handled = true;
    }

    private void OnPlaylistsPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragItem is null)
            return;

        if (_isDragging && DataContext is MainWindowViewModel vm && _dropTargetIndex >= 0)
        {
            var dragged = _dragItem;
            var target = _dropTargetIndex;
            CancelDrag();
            e.Pointer.Capture(null);

            var oldIndex = vm.SidebarPlaylists.IndexOf(dragged);
            if (oldIndex >= 0)
            {
                var insertIndex = target > oldIndex ? target - 1 : target;
                vm.ReorderSidebarPlaylist(oldIndex, insertIndex);
            }

            // Suppress the underlying Button.Click so dropping never navigates away unintentionally
            e.Handled = true;
            return;
        }

        CancelDrag();
    }

    private void CancelDrag()
    {
        if (_dragVisual is not null)
            _dragVisual.Opacity = 1.0;

        DropIndicatorLine.IsVisible = false;
        _dragItem = null;
        _dragVisual = null;
        _isDragging = false;
        _dropTargetIndex = -1;
    }
}
