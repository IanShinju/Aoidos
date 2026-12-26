using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Aoidos.Desktop.Controls;

/// <summary>
/// A readable dark color scheme taken from an album cover: the color that fills most of it paints the background
/// and its most vivid one becomes the accent. Lightness is fixed, so text stays legible on any cover.
/// </summary>
public sealed record AlbumPalette(
    Color Tint, Color Background, Color Rail,
    Color Accent, Color AccentHover, Color AccentPressed,
    Color Text, Color TextSoft, Color TextDim)
{
    private const int SampleSize = 24;
    private const int HueCount = 24;

    public static AlbumPalette Neutral { get; } = Create(new HslColor(1, 215, 0.16, 0.5), new HslColor(1, 32, 0.53, 0.5));

    public static AlbumPalette FromCover(Bitmap cover)
    {
        var area = new HueHistogram();
        var vividness = new HueHistogram();
        double colorfulness = 0;

        foreach (var color in Sample(cover))
        {
            var hsv = color.ToHsv();
            var weight = hsv.S * hsv.V;
            colorfulness += weight;
            area.Add(hsv, weight);
            vividness.Add(hsv, weight * weight * weight);
        }

        // Black and white covers keep a gray scheme instead of amplifying a stray color
        colorfulness /= SampleSize * SampleSize;
        if (colorfulness < 0.04)
            return Create(new HslColor(1, 220, 0.04, 0.5), new HslColor(1, 220, 0.06, 0.5));

        var (mainHue, mainSaturation) = area.Strongest();
        var (accentHue, accentSaturation) = vividness.Strongest();
        return Create(
            new HslColor(1, mainHue, Math.Min(mainSaturation, 0.45) * Math.Min(1, colorfulness / 0.15), 0.5),
            new HslColor(1, accentHue, Math.Clamp(accentSaturation, 0.35, 0.75), 0.5));
    }

    private static AlbumPalette Create(HslColor main, HslColor accent)
    {
        Color Main(double saturation, double lightness) => HslColor.ToRgb(main.H, main.S * saturation, lightness);
        Color Accented(double lightness) => HslColor.ToRgb(accent.H, accent.S, lightness);

        return new AlbumPalette(
            Tint: Main(1, 0.20), Background: Main(0.8, 0.07), Rail: Main(0.6, 0.26),
            Accent: Accented(0.72), AccentHover: Accented(0.79), AccentPressed: Accented(0.62),
            Text: Main(0.4, 0.95), TextSoft: Main(0.4, 0.72), TextDim: Main(0.4, 0.55));
    }

    private static Color[] Sample(Bitmap cover)
    {
        using var small = cover.CreateScaledBitmap(new PixelSize(SampleSize, SampleSize), BitmapInterpolationMode.MediumQuality);
        var pixels = new uint[SampleSize * SampleSize];
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            small.CopyPixels(new PixelRect(small.PixelSize), pinned.AddrOfPinnedObject(), pixels.Length * sizeof(uint), SampleSize * sizeof(uint));
        }
        finally
        {
            pinned.Free();
        }

        var isRgba = small.Format == PixelFormat.Rgba8888;
        return Array.ConvertAll(pixels, p => isRgba
            ? Color.FromRgb((byte)p, (byte)(p >> 8), (byte)(p >> 16))
            : Color.FromRgb((byte)(p >> 16), (byte)(p >> 8), (byte)p));
    }

    private sealed class HueHistogram
    {
        private readonly double[] _weights = new double[HueCount];
        private readonly double[] _saturations = new double[HueCount];

        public void Add(HsvColor color, double weight)
        {
            var hue = (int)(color.H / 360 * HueCount) % HueCount;
            _weights[hue] += weight;
            _saturations[hue] += weight * color.S;
        }

        public (double Hue, double Saturation) Strongest()
        {
            // Neighbors count too, since one color is often split between two slots
            double Around(int i) => _weights[(i + HueCount - 1) % HueCount] / 2 + _weights[i] + _weights[(i + 1) % HueCount] / 2;

            var best = Enumerable.Range(0, HueCount).MaxBy(Around);
            return ((best + 0.5) * 360 / HueCount, _weights[best] > 0 ? _saturations[best] / _weights[best] : 0);
        }
    }
}
