using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace Demo.Views;

/// <summary>Turns the canvas scale factor into the percentage the status bar shows.</summary>
public sealed class ZoomPercentConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var scale = value switch
        {
            double d => d,
            int i => i,
            _ => 1d,
        };

        return scale > 0
            ? Math.Round(100d / scale).ToString("0", CultureInfo.InvariantCulture) + "%"
            : "—";
    }

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException("The status bar is read-only.");
}

/// <summary>Indents one compiled-structure row by its depth, in pixels.</summary>
public sealed class DepthIndentConverter : IValueConverter
{
    /// <summary>How far one level indents, in pixels.</summary>
    public double Step { get; set; } = 14;

    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, string language)
        => new Thickness(value is int depth && depth > 0 ? depth * Step : 0, 0, 0, 0);

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException("The compiled structure is read-only.");
}

/// <summary>Makes the element visible when the bound count is zero — the empty-state hint.</summary>
public sealed class ZeroToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is int count && count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException("The empty-state hint is read-only.");
}

/// <summary>Turns a hex colour string from the view model into a brush.</summary>
public sealed class HexColorToBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is string text)
        {
            text = text.TrimStart('#');
            if (text.Length == 6) text = "FF" + text;
            if (text.Length == 8 &&
                uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
            {
                return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(
                    (byte)(argb >> 24),
                    (byte)(argb >> 16),
                    (byte)(argb >> 8),
                    (byte)argb));
            }
        }

        return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException("The tool accent is read-only.");
}
