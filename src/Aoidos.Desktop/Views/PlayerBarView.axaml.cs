using Aoidos.Desktop.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Aoidos.Desktop.Views;

public partial class PlayerBarView : UserControl
{
    private bool _draggingSeek;

    public PlayerBarView()
    {
        InitializeComponent();

        SeekSlider.AddHandler(PointerPressedEvent, OnSeekPointerPressed, RoutingStrategies.Tunnel);
        SeekSlider.AddHandler(PointerMovedEvent, OnSeekPointerMoved, RoutingStrategies.Tunnel);
        SeekSlider.AddHandler(PointerReleasedEvent, OnSeekPointerReleased, RoutingStrategies.Tunnel);
    }

    private void OnSeekPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not PlayerBarViewModel vm)
            return;

        _draggingSeek = true;
        vm.BeginSeek();
        UpdateSliderFromPointer(e, vm);
    }

    private void OnSeekPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_draggingSeek || DataContext is not PlayerBarViewModel vm)
            return;

        UpdateSliderFromPointer(e, vm);
    }

    private async void OnSeekPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_draggingSeek || DataContext is not PlayerBarViewModel vm)
            return;

        _draggingSeek = false;
        var target = ComputeSecondsFromPointer(e);
        await vm.EndSeekAsync(target);
    }

    private void UpdateSliderFromPointer(PointerEventArgs e, PlayerBarViewModel vm)
    {
        var seconds = ComputeSecondsFromPointer(e);
        vm.UpdateSeekPreview(seconds);
    }

    private double ComputeSecondsFromPointer(PointerEventArgs e)
    {
        var width = SeekSlider.Bounds.Width;
        if (width <= 0)
            return SeekSlider.Value;

        var x = Math.Clamp(e.GetPosition(SeekSlider).X, 0, width);
        var ratio = x / width;
        return ratio * SeekSlider.Maximum;
    }
}
