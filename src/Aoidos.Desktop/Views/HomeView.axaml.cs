using Aoidos.Desktop.Controls;
using Aoidos.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Aoidos.Desktop.Views;

public partial class HomeView : UserControl
{
    // Start fetching the next page a little before the user reaches the end
    private const double LoadMoreDistance = 700;
    private const double CardWidth = 174;

    public HomeView()
    {
        InitializeComponent();
        AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
    }

    // Raised by the page itself and by every carousel inside it
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, PageScroll))
            LoadMoreNearTheEnd();
        else if (e.Source is ScrollViewer { Parent: Panel carousel } viewer && carousel.Classes.Contains("carousel"))
            UpdateArrows(carousel, viewer);
    }

    private void LoadMoreNearTheEnd()
    {
        var remaining = PageScroll.Extent.Height - PageScroll.Viewport.Height - PageScroll.Offset.Y;
        if (DataContext is HomeViewModel vm && PageScroll.Viewport.Height > 0 && remaining < LoadMoreDistance)
            _ = vm.LoadMoreAsync();
    }

    private static void UpdateArrows(Panel carousel, ScrollViewer viewer)
    {
        carousel.Classes.Set("can-go-left", viewer.Offset.X > 1);
        carousel.Classes.Set("can-go-right", viewer.Offset.X < viewer.Extent.Width - viewer.Viewport.Width - 1);
    }

    private void OnCarouselArrowClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Parent: Panel carousel } arrow ||
            carousel.Children.OfType<ScrollViewer>().FirstOrDefault() is not { } viewer)
            return;

        // Move by whole cards, so the first one is never left cut in half
        var cards = Math.Max(1, Math.Floor(viewer.Viewport.Width / CardWidth));
        var direction = arrow.Classes.Contains("left") ? -1 : 1;
        var firstCard = Math.Round(viewer.Offset.X / CardWidth) + direction * cards;
        SmoothScroll.To(viewer, new Vector(firstCard * CardWidth, 0), smoothing: 110);
    }
}
