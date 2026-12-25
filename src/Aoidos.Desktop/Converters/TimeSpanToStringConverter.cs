using System.Globalization;
using Avalonia.Data.Converters;

namespace Aoidos.Desktop.Converters;

public sealed class TimeSpanToStringConverter : IValueConverter
{
    public static readonly TimeSpanToStringConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var ts = value switch
        {
            TimeSpan t => t,
            double seconds => TimeSpan.FromSeconds(Math.Max(0, seconds)),
            _ => TimeSpan.Zero
        };

        return ts.TotalHours >= 1
            ? ts.ToString(@"h\:mm\:ss")
            : ts.ToString(@"mm\:ss");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
