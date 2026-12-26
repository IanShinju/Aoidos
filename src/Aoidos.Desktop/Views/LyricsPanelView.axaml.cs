using Aoidos.Desktop.Controls;
using Aoidos.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Aoidos.Desktop.Views;

public partial class LyricsPanelView : UserControl
{
    private LyricsPanelViewModel? _vm;

    public LyricsPanelView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        LyricsScrollViewer.AddHandler(PointerWheelChangedEvent, OnManualScroll, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
            _vm.ActiveLineIndexChanged -= ScrollToActiveLine;

        _vm = DataContext as LyricsPanelViewModel;
        if (_vm is not null)
            _vm.ActiveLineIndexChanged += ScrollToActiveLine;
    }

    private void OnManualScroll(object? sender, PointerWheelEventArgs e)
    {
        _vm?.NotifyManualScroll();
    }

    private void ScrollToActiveLine(int index)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (index < 0 || LyricsItemsControl is null || LyricsScrollViewer is null || !IsEffectivelyVisible)
                return;

            LyricsScrollViewer.UpdateLayout(); // lyrics that just arrived have no position yet
            var container = LyricsItemsControl.ContainerFromIndex(index);
            if (container is null)
                return;

            var pos = container.TranslatePoint(new Point(0, 0), LyricsItemsControl);
            if (pos is null)
                return;

            var targetY = Math.Max(0, pos.Value.Y - (LyricsScrollViewer.Viewport.Height * 0.34));
            SmoothScroll.To(LyricsScrollViewer, new Vector(0, targetY), smoothing: 140);
        }, DispatcherPriority.Background);
    }
}
