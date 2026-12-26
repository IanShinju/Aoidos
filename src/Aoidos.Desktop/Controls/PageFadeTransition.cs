using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Aoidos.Desktop.Controls;

/// <summary>
/// The old page gives way and the new one rises softly into place.
/// A plain cross-fade draws both pages on top of each other, which looks messy with long lists.
/// </summary>
public sealed class PageFadeTransition : IPageTransition
{
    private static readonly Animation Enter = new()
    {
        Duration = TimeSpan.FromMilliseconds(220),
        Easing = new CubicEaseOut(),
        FillMode = FillMode.Both,
        Children =
        {
            new KeyFrame
            {
                Cue = new Cue(0),
                Setters = { new Setter(Visual.OpacityProperty, 0d), new Setter(TranslateTransform.YProperty, 10d) }
            },
            new KeyFrame
            {
                Cue = new Cue(1),
                Setters = { new Setter(Visual.OpacityProperty, 1d), new Setter(TranslateTransform.YProperty, 0d) }
            }
        }
    };

    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (to is not null)
        {
            // Building a long page takes a moment: the old one stays until the new one is ready to move
            to.Opacity = 0;
            to.IsVisible = true;
            await NextFrameAsync(to);
            await NextFrameAsync(to);
        }

        if (!cancellationToken.IsCancellationRequested && from is not null)
            from.IsVisible = false;

        if (to is null)
            return;

        try
        {
            if (!cancellationToken.IsCancellationRequested)
                await Enter.RunAsync(to, cancellationToken);
        }
        finally
        {
            to.Opacity = 1;
        }
    }

    private static Task NextFrameAsync(Visual visual)
    {
        if (TopLevel.GetTopLevel(visual) is not { } window)
            return Task.CompletedTask;

        var frame = new TaskCompletionSource();
        window.RequestAnimationFrame(_ => frame.SetResult());
        return frame.Task;
    }
}
