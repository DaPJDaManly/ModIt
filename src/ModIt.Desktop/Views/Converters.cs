using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace ModIt.Desktop.Views;

/// <summary>Resolves an icon resource key (e.g. "IconHome") to its geometry.</summary>
public sealed class IconKeyConverter : IValueConverter
{
    public static IconKeyConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && Application.Current?.TryFindResource(key, out var resource) == true && resource is Geometry g ? g : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Converts a game name into a stable accent color for its artwork placeholder.</summary>
public sealed class NameToBrushConverter : IValueConverter
{
    private static readonly string[] Palette = ["#3B4A8C", "#5B3B8C", "#2F6B5E", "#8C5A2F", "#2F5C8C", "#7A3355", "#4E6B2F", "#355E7A"];

    public static NameToBrushConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var s = value as string ?? "";
        var hash = 0;
        foreach (var ch in s)
        {
            hash = unchecked((hash * 31) + ch);
        }

        var color = Color.Parse(Palette[Math.Abs(hash % Palette.Length)]);
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(color, 0),
                new GradientStop(Color.FromArgb(255, (byte)(color.R / 3), (byte)(color.G / 3), (byte)(color.B / 3)), 1),
            },
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
