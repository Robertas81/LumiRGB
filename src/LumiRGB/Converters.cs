using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace LumiRGB;

/// <summary>Converts a Color into a SolidColorBrush for bindings that expect a Brush.</summary>
public sealed class ColorToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is Color c) return new SolidColorBrush(c);
        if (value is Brush b) return b;
        return Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}