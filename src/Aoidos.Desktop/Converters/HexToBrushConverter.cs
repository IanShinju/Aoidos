using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Aoidos.Desktop.Converters;

public sealed class HexToBrushConverter : IValueConverter
{
    public static readonly HexToBrushConverter Instance = new();
    private static readonly ConcurrentDictionary<string, SolidColorBrush> Cache = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            return Cache.GetOrAdd(hex, static h =>
                Color.TryParse(h, out var color)
                    ? new SolidColorBrush(color)
                    : new SolidColorBrush(Color.Parse("#E8A855")));
        }

        return Cache.GetOrAdd("#E8A855", static h => new SolidColorBrush(Color.Parse(h)));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class HexToAmbientBrushConverter : IValueConverter
{
    public static readonly HexToAmbientBrushConverter Instance = new();
    private static readonly ConcurrentDictionary<string, RadialGradientBrush> Cache = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value is string s && !string.IsNullOrWhiteSpace(s) ? s : "#E8A855";
        return Cache.GetOrAdd(key, static h =>
        {
            var c = Color.TryParse(h, out var parsed) ? parsed : Color.Parse("#E8A855");
            var softTop = Color.FromArgb(30, c.R, c.G, c.B);
            var softMid = Color.FromArgb(10, c.R, c.G, c.B);
            var clear = Color.FromArgb(0, c.R, c.G, c.B);

            return new RadialGradientBrush
            {
                Center = new RelativePoint(0.32, 0.0, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.32, 0.0, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.75, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(1.0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(softTop, 0.0),
                    new GradientStop(softMid, 0.55),
                    new GradientStop(clear, 1.0)
                }
            };
        });
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
