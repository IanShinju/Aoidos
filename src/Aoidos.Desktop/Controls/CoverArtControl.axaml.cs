using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Aoidos.Desktop.Controls;

public partial class CoverArtControl : UserControl
{
    private static readonly ConcurrentDictionary<string, LinearGradientBrush> GradientCache = new();
    private string? _loadedUrl;
    private bool _isAttached;

    public static readonly StyledProperty<string?> ImageUrlProperty =
        AvaloniaProperty.Register<CoverArtControl, string?>(nameof(ImageUrl));

    public static readonly StyledProperty<string> StartHexProperty =
        AvaloniaProperty.Register<CoverArtControl, string>(nameof(StartHex), "#2B323D");

    public static readonly StyledProperty<string> EndHexProperty =
        AvaloniaProperty.Register<CoverArtControl, string>(nameof(EndHex), "#101318");

    public static readonly StyledProperty<string> MonogramProperty =
        AvaloniaProperty.Register<CoverArtControl, string>(nameof(Monogram), "AO");

    public static readonly StyledProperty<CornerRadius> ArtCornerRadiusProperty =
        AvaloniaProperty.Register<CoverArtControl, CornerRadius>(nameof(ArtCornerRadius), new CornerRadius(3));

    public static readonly StyledProperty<double> MonogramFontSizeProperty =
        AvaloniaProperty.Register<CoverArtControl, double>(nameof(MonogramFontSize), 15);

    public static readonly StyledProperty<bool> IsLikedCollectionProperty =
        AvaloniaProperty.Register<CoverArtControl, bool>(nameof(IsLikedCollection), false);

    public string? ImageUrl
    {
        get => GetValue(ImageUrlProperty);
        set => SetValue(ImageUrlProperty, value);
    }

    public string StartHex
    {
        get => GetValue(StartHexProperty);
        set => SetValue(StartHexProperty, value);
    }

    public string EndHex
    {
        get => GetValue(EndHexProperty);
        set => SetValue(EndHexProperty, value);
    }

    public string Monogram
    {
        get => GetValue(MonogramProperty);
        set => SetValue(MonogramProperty, value);
    }

    public CornerRadius ArtCornerRadius
    {
        get => GetValue(ArtCornerRadiusProperty);
        set => SetValue(ArtCornerRadiusProperty, value);
    }

    public double MonogramFontSize
    {
        get => GetValue(MonogramFontSizeProperty);
        set => SetValue(MonogramFontSizeProperty, value);
    }

    public bool IsLikedCollection
    {
        get => GetValue(IsLikedCollectionProperty);
        set => SetValue(IsLikedCollectionProperty, value);
    }

    public CoverArtControl()
    {
        InitializeComponent();
        UpdateVisuals();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;

        if (!string.IsNullOrWhiteSpace(ImageUrl) && ArtworkImage?.Source is null)
            _ = LoadImageAsync(ImageUrl);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _isAttached = false;
        _loadedUrl = null;

        if (ArtworkImage is not null)
        {
            ArtworkImage.Source = null;
            ArtworkImage.IsVisible = false;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ImageUrlProperty)
        {
            if (_isAttached)
                _ = LoadImageAsync(ImageUrl);
            return;
        }

        if (change.Property == StartHexProperty ||
            change.Property == EndHexProperty ||
            change.Property == MonogramProperty ||
            change.Property == ArtCornerRadiusProperty ||
            change.Property == MonogramFontSizeProperty ||
            change.Property == IsLikedCollectionProperty)
        {
            UpdateVisuals();
        }
    }

    private void UpdateVisuals()
    {
        if (RootBorder is null)
            return;

        RootBorder.CornerRadius = ArtCornerRadius;
        if (GradientCache.Count > 32)
            GradientCache.Clear();

        var brushKey = $"{StartHex}|{EndHex}";
        RootBorder.Background = GradientCache.GetOrAdd(brushKey, _ =>
        {
            var start = Color.TryParse(StartHex, out var s) ? s : Color.Parse("#2B323D");
            var end = Color.TryParse(EndHex, out var e) ? e : Color.Parse("#101318");
            return new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(start, 0.0),
                    new GradientStop(end, 1.0)
                }
            };
        });

        var hasImage = ArtworkImage?.IsVisible == true;
        var showAoidosEmblem = !hasImage && Monogram == "M1";
        var showLikedGlyph = !hasImage && !showAoidosEmblem && (IsLikedCollection || Monogram is "♥" or "★");

        AoidosEmblemGlyph.IsVisible = showAoidosEmblem;
        AoidosEmblemGlyph.Width = Math.Clamp(MonogramFontSize * 1.35, 14, 54);
        AoidosEmblemGlyph.Height = Math.Clamp(MonogramFontSize * 1.35, 14, 54);

        LikedGlyph.IsVisible = showLikedGlyph;
        LikedGlyph.Width = Math.Clamp(MonogramFontSize * 1.1, 13, 34);
        LikedGlyph.Height = Math.Clamp(MonogramFontSize * 1.1, 13, 34);

        MonogramText.IsVisible = !hasImage && !showAoidosEmblem && !showLikedGlyph;
        MonogramText.Text = Monogram;
        MonogramText.FontSize = MonogramFontSize;
        AccentRing.IsVisible = !hasImage;
    }

    private async Task LoadImageAsync(string? url)
    {
        if (ArtworkImage is null)
            return;

        if (string.IsNullOrWhiteSpace(url))
        {
            _loadedUrl = null;
            ArtworkImage.Source = null;
            ArtworkImage.IsVisible = false;
            UpdateVisuals();
            return;
        }

        if (url == _loadedUrl && ArtworkImage.Source is not null)
            return;

        _loadedUrl = url;
        var targetWidth = !double.IsNaN(Width) && Width > 0 ? Width : 128;
        var decodeWidth = targetWidth switch { <= 64 => 96, <= 180 => 192, <= 320 => 320, _ => 640 };
        var loading = ArtworkCache.GetOrLoadAsync(url, decodeWidth);
        if (loading.IsCompletedSuccessfully && Dispatcher.UIThread.CheckAccess())
        {
            ShowImage(url, loading.Result, fadeIn: false);
            return;
        }

        var bitmap = await loading;
        Dispatcher.UIThread.Post(() => ShowImage(url, bitmap, fadeIn: true));
    }

    // Never share one instance: a Transitions list keeps every control it was given to alive
    private static Transitions CreateFadeIn() =>
    [
        new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = new CubicEaseOut() }
    ];

    private void ShowImage(string url, Bitmap? bitmap, bool fadeIn)
    {
        if (!_isAttached || _loadedUrl != url || ArtworkImage is null)
            return;

        if (bitmap is not null)
        {
            ArtworkImage.Transitions = null;
            ArtworkImage.Opacity = fadeIn ? 0 : 1;
            ArtworkImage.Source = bitmap;
            ArtworkImage.IsVisible = true;
            if (fadeIn)
            {
                ArtworkImage.Transitions = CreateFadeIn();
                ArtworkImage.Opacity = 1;
            }
            AccentRing.IsVisible = false;
            MonogramText.IsVisible = false;
            AoidosEmblemGlyph.IsVisible = false;
            LikedGlyph.IsVisible = false;
        }
        else
        {
            ArtworkImage.Source = null;
            ArtworkImage.IsVisible = false;
            UpdateVisuals();
        }
    }
}
