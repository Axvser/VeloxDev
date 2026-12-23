using Avalonia.Data.Converters;
using Avalonia.Media;
using System;
using System.Globalization;

namespace Demo;

/// <summary>Turns a hex colour string from the view model into a brush.</summary>
internal sealed class HexColorToBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string text && Color.TryParse(text, out var color))
        {
            return new SolidColorBrush(color);
        }

        return Brushes.Transparent;
    }

    /// <inheritdoc />
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("The tool accent is read-only.");
}
