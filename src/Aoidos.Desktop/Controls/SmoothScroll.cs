using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Aoidos.Desktop.Controls;

/// <summary>
/// Glides scroll viewers to their destination instead of jumping 50px per mouse wheel notch.
/// Frames are only requested while something is moving, so an idle window costs nothing.
/// A Transition on ScrollViewer.Offset is not an option: it recurses forever with two-way bindings.
/// </summary>
public static class SmoothScroll
{
    private const double PixelsPerNotch = 100;
    private const double WheelSmoothing = 70;

    private static readonly ConditionalWeakTable<ScrollViewer, Glide> Active = new();
    private static readonly bool AnimationsEnabled = ReadSystemAnimationSetting();

    /// <summary>Makes the mouse wheel glide in every scroll viewer of this window.</summary>
    public static void Enable(TopLevel window)
    {
        if (AnimationsEnabled)
            window.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
    }

    /// <summary>Glides to an offset. Higher smoothing (in ms) means a slower, softer movement.</summary>
    public static void To(ScrollViewer viewer, Vector target, double smoothing = WheelSmoothing)
    {
        target = Clamp(viewer, target);
        if (!AnimationsEnabled || TopLevel.GetTopLevel(viewer) is not { } window)
        {
            viewer.Offset = target;
            return;
        }

        var glide = Active.GetValue(viewer, v => new Glide(v));
        glide.MoveTo(window, target, smoothing);
    }

    private static void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        var delta = e.Delta;
        if (e.KeyModifiers == KeyModifiers.Shift && delta.X == 0)
            delta = new Vector(delta.Y, 0);
        else if (e.KeyModifiers != KeyModifiers.None)
            return;

        // Touchpads already send a stream of small, smooth steps
        if (delta.X != Math.Round(delta.X) || delta.Y != Math.Round(delta.Y))
            return;

        for (var visual = e.Source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is not ScrollViewer viewer)
                continue;

            var from = Active.TryGetValue(viewer, out var glide) && glide.IsMoving ? glide.Target : viewer.Offset;
            var target = Clamp(viewer, from - delta * PixelsPerNotch);
            var isAtTheEnd = target == from && viewer.Offset == from;
            if (isAtTheEnd)
                continue;

            To(viewer, target);
            e.Handled = true;
            return;
        }
    }

    private static Vector Clamp(ScrollViewer viewer, Vector offset) => new(
        Math.Clamp(offset.X, 0, Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width)),
        Math.Clamp(offset.Y, 0, Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height)));

    /// <summary>Follows the Windows setting "Efeitos de animação".</summary>
    private static bool ReadSystemAnimationSetting()
    {
        const uint getClientAreaAnimation = 0x1042;
        if (!OperatingSystem.IsWindows())
            return true;

        return !SystemParametersInfo(getClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, out int value, uint flags);

    private sealed class Glide(ScrollViewer viewer)
    {
        private TopLevel? _window;
        private Vector _position;
        private Vector _lastApplied;
        private TimeSpan? _lastFrame;
        private double _smoothing;

        public bool IsMoving { get; private set; }
        public Vector Target { get; private set; }
        private bool WasMovedElsewhere => (viewer.Offset - _lastApplied).Length > 1;

        public void MoveTo(TopLevel window, Vector target, double smoothing)
        {
            Target = target;
            _smoothing = smoothing;
            if (IsMoving)
            {
                // The content changed mid-way (new lyrics, for example): go on from where it is now
                if (WasMovedElsewhere)
                    _position = _lastApplied = viewer.Offset;
                return;
            }

            _window = window;
            _position = _lastApplied = viewer.Offset;
            _lastFrame = null;
            IsMoving = true;
            window.RequestAnimationFrame(OnFrame);
        }

        private void OnFrame(TimeSpan now)
        {
            // Dragging the scrollbar, a new page or a shorter list takes over from the glide
            if (_window is null || !viewer.IsAttachedToVisualTree() || WasMovedElsewhere)
            {
                IsMoving = false;
                return;
            }

            var elapsed = Math.Clamp((now - (_lastFrame ?? now - TimeSpan.FromMilliseconds(16))).TotalMilliseconds, 1, 50);
            _lastFrame = now;

            var remaining = Target - _position;
            // Whole pixels keep text sharp, and moving at least one per frame avoids a long crawl at the end
            var step = Math.Max(remaining.Length * (1 - Math.Exp(-elapsed / _smoothing)), 1);
            var hasArrived = step >= remaining.Length;
            _position = hasArrived ? Target : _position + remaining / remaining.Length * step;

            viewer.Offset = hasArrived ? Target : new Vector(Math.Round(_position.X), Math.Round(_position.Y));
            _lastApplied = viewer.Offset;

            IsMoving = !hasArrived;
            if (IsMoving)
                _window.RequestAnimationFrame(OnFrame);
        }
    }
}
