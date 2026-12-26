using System.ComponentModel;
using Aoidos.Core.Services;
using Aoidos.Desktop.Controls;
using Aoidos.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace Aoidos.Desktop.Views;

/// <summary>
/// Full screen "now playing" for a TV or a second monitor: big cover, lyrics and colors taken from the album.
/// It only exists while open, and nothing in it moves on its own except the lyrics following the song.
/// </summary>
public partial class FlowView : UserControl
{
    private static readonly TimeSpan HideControlsAfter = TimeSpan.FromSeconds(3);
    private static readonly Cursor HiddenCursor = new(StandardCursorType.None);
    private readonly DispatcherTimer _hideControlsTimer;
    private MainWindowViewModel? _vm;
    private Point? _lastPointer;
    private string? _paletteUrl;
    private AlbumPalette _palette = AlbumPalette.Neutral;

    public FlowView()
    {
        InitializeComponent();
        ApplyPalette();
        _hideControlsTimer = new DispatcherTimer(HideControlsAfter, DispatcherPriority.Background, (_, _) => HideControls());
        PointerMoved += OnPointerMoved;
        AddHandler(PointerWheelChangedEvent, OnWheel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm = DataContext as MainWindowViewModel;
        if (_vm is null)
            return;

        _vm.PlayerBar.PropertyChanged += OnPlayerChanged;
        _vm.LyricsPanel.PropertyChanged += OnLyricsChanged;
        _vm.LyricsPanel.ActiveLineIndexChanged += ScrollToLine;
        _ = UpdatePaletteAsync();
        ShowControls();
        Dispatcher.UIThread.Post(() =>
        {
            Opacity = 1;
            _vm?.LyricsPanel.ResumeAutoScrollCommand.Execute(null);
        }, DispatcherPriority.Background);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _hideControlsTimer.Stop();
        if (_vm is null)
            return;

        _vm.PlayerBar.PropertyChanged -= OnPlayerChanged;
        _vm.LyricsPanel.PropertyChanged -= OnLyricsChanged;
        _vm.LyricsPanel.ActiveLineIndexChanged -= ScrollToLine;
        _vm = null;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ArrangeForScreen();
    }

    /// <summary>Everything scales with the screen, so it reads the same on a laptop and across the room on a TV.</summary>
    private void ArrangeForScreen()
    {
        var (width, height) = (Bounds.Width, Bounds.Height);
        if (width <= 0 || height <= 0)
            return;

        var hasLyrics = _vm?.LyricsPanel.HasLyrics == true;
        LyricsArea.IsVisible = hasLyrics;
        PaintBackdrop();
        Grid.SetColumnSpan(NowPlaying, hasLyrics ? 1 : 2);

        var cover = Math.Round(Math.Min(height * 0.56, width * (hasLyrics ? 0.34 : 0.5)));
        Cover.Width = Cover.Height = NowPlaying.Width = cover;

        Resources["FlowLyricSize"] = Math.Round(Math.Clamp(height * 0.036, 22, 80));
        Resources["FlowTitleSize"] = Math.Round(Math.Clamp(height * 0.030, 20, 64));
        Resources["FlowArtistSize"] = Math.Round(Math.Clamp(height * 0.020, 14, 44));
        Resources["FlowTimeSize"] = Math.Round(Math.Clamp(height * 0.014, 12, 30));

        FadeTop.Height = FadeBottom.Height = Math.Round(height * 0.16);
        // Lets the first and the last line reach the middle of the screen.
        // Not the scroll viewer's Padding: Avalonia leaves it out of the scrollable height
        LyricsItemsControl.Margin = new Thickness(0, Math.Round(height * 0.42));

        if (_vm is { LyricsPanel.IsAutoScrollPaused: false })
            ScrollToLine(_vm.LyricsPanel.ActiveLineIndex);
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerBarViewModel.CoverImageUrl))
            _ = UpdatePaletteAsync();
    }

    private void OnLyricsChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Goes off and on again when the next song's lyrics arrive, so only the final value counts
        if (e.PropertyName == nameof(LyricsPanelViewModel.HasLyrics))
            Dispatcher.UIThread.Post(ArrangeForScreen, DispatcherPriority.Background);
    }

    private async Task UpdatePaletteAsync()
    {
        var url = _vm?.PlayerBar.CoverImageUrl;
        _paletteUrl = url;
        // The same small picture the player bar already keeps in memory
        var cover = string.IsNullOrWhiteSpace(url) ? null : await ArtworkCache.GetOrLoadAsync(url, 96);
        if (_vm is null || _paletteUrl != url)
            return;

        _palette = cover is null ? AlbumPalette.Neutral : AlbumPalette.FromCover(cover);
        ApplyPalette();
        // Frees the previous full screen cover, which would otherwise pile up over a long session
        MemoryTrimmer.ScheduleTrim(3000);
    }

    private void ApplyPalette()
    {
        var p = _palette;
        void Set(Color color, params string[] keys)
        {
            var brush = new ImmutableSolidColorBrush(color);
            foreach (var key in keys)
                Resources[key] = brush;
        }

        Set(p.Text, "BrushTextPrimary", "BrushLyricActive", "BrushControlIconHover");
        Set(p.TextSoft, "BrushTextSecondary", "BrushLyricUpcoming", "BrushControlIcon");
        Set(p.TextDim, "BrushTextMuted", "BrushLyricPast");
        Set(p.Accent, "BrushAccent", "BrushSliderFill", "BrushPlayFabBg");
        Set(p.AccentHover, "BrushPlayFabBgHover");
        Set(p.AccentPressed, "BrushPlayFabBgPressed");
        Set(p.Background, "BrushPlayFabIcon");
        Set(p.Rail, "BrushSliderTrack", "BrushBorderDefault", "BrushBorderSubtle");

        PaintBackdrop();
    }

    /// <summary>The album's color glows behind the cover. Behind the lyrics it is flat: scrolling stays cheap and the edges can fade out.</summary>
    private void PaintBackdrop()
    {
        var p = _palette;
        var clear = new Color(0, p.Background.R, p.Background.G, p.Background.B);
        Backdrop.Background = LyricsArea.IsVisible
            ? Gradient(horizontal: true, (p.Tint, 0), (p.Background, 0.45), (p.Background, 1))
            : Gradient(horizontal: true, (p.Background, 0), (p.Tint, 0.5), (p.Background, 1));
        FadeTop.Background = Gradient(horizontal: false, (p.Background, 0), (clear, 1));
        FadeBottom.Background = Gradient(horizontal: false, (clear, 0), (p.Background, 1));
    }

    private static LinearGradientBrush Gradient(bool horizontal, params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = horizontal ? new RelativePoint(1, 0, RelativeUnit.Relative) : new RelativePoint(0, 1, RelativeUnit.Relative)
        };
        foreach (var (color, offset) in stops)
            brush.GradientStops.Add(new GradientStop(color, offset));
        return brush;
    }

    private void ScrollToLine(int index) => Dispatcher.UIThread.Post(() =>
    {
        // Lyrics that just arrived have no position yet
        LyricsScrollViewer.UpdateLayout();
        if (index < 0 || LyricsItemsControl.ContainerFromIndex(index) is not { } line)
            return;

        var center = line.Bounds.Center.Y + LyricsItemsControl.Margin.Top;
        SmoothScroll.To(LyricsScrollViewer, new Vector(0, center - LyricsScrollViewer.Bounds.Height * 0.46), smoothing: 180);
    }, DispatcherPriority.Background);

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        // Windows also reports a "move" when the content under a still pointer changes
        var position = e.GetPosition(this);
        var hasMoved = _lastPointer is { } last && ((Vector)(position - last)).Length > 3;
        if (_lastPointer is not null && !hasMoved)
            return;

        _lastPointer = position;
        if (hasMoved)
            ShowControls();
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        _vm?.LyricsPanel.NotifyManualScroll();
        ShowControls();
    }

    private void ShowControls()
    {
        SetControlsShown(true);
        _hideControlsTimer.Stop();
        _hideControlsTimer.Start();
    }

    private void HideControls()
    {
        _hideControlsTimer.Stop();
        SetControlsShown(false);
        if (_vm?.LyricsPanel.IsAutoScrollPaused == true)
            _vm.LyricsPanel.ResumeAutoScrollCommand.Execute(null);
    }

    private void SetControlsShown(bool shown)
    {
        TransportControls.Classes.Set("shown", shown);
        ExitControls.Classes.Set("shown", shown);
        LyricsArea.IsHitTestVisible = shown; // lines passing under a forgotten pointer must not light up
        Cursor = shown ? Cursor.Default : HiddenCursor;
    }
}
