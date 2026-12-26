using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Aoidos.Desktop.Controls;

/// <summary>
/// Builds its content only while it is near the viewport and keeps its space reserved otherwise.
/// A VirtualizingStackPanel assumes 25px for items it has not drawn yet, which breaks scrolling
/// when items are hundreds of pixels long.
/// </summary>
public sealed class LazySection : ContentControl
{
    // Items this close to the screen are built before the user reaches them
    private const double PreloadDistance = 300;

    public static readonly StyledProperty<object?> ItemProperty =
        AvaloniaProperty.Register<LazySection, object?>(nameof(Item));

    public static readonly StyledProperty<double> EstimatedWidthProperty =
        AvaloniaProperty.Register<LazySection, double>(nameof(EstimatedWidth));

    public static readonly StyledProperty<double> EstimatedHeightProperty =
        AvaloniaProperty.Register<LazySection, double>(nameof(EstimatedHeight));

    private Size? _measuredSize;

    public LazySection()
    {
        EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    protected override Type StyleKeyOverride => typeof(ContentControl);

    public object? Item
    {
        get => GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    public double EstimatedWidth
    {
        get => GetValue(EstimatedWidthProperty);
        set => SetValue(EstimatedWidthProperty, value);
    }

    public double EstimatedHeight
    {
        get => GetValue(EstimatedHeightProperty);
        set => SetValue(EstimatedHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        if (Content is null)
            return _measuredSize ?? new Size(EstimatedWidth, EstimatedHeight);

        _measuredSize = size;
        return size;
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var view = e.EffectiveViewport.Inflate(PreloadDistance);
        var hasView = e.EffectiveViewport is { Width: > 0, Height: > 0 };
        var isNear = hasView && view.Intersects(new Rect(Bounds.Size));

        if (isNear)
            Content = Item;
        else if (!IsKeyboardFocusWithin)
            Content = null;
    }
}
