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

/// <summary>
/// Loads a local image file (e.g. Steam's cached game artwork) as a bitmap, decoded at the width it's shown at
/// (ConverterParameter, default 640) and cached, so scrolling a library never re-decodes full-size images.
/// </summary>
public sealed class PathToBitmapConverter : IValueConverter
{
    private static readonly Dictionary<(string, int), Avalonia.Media.Imaging.Bitmap?> Cache = [];

    public static PathToBitmapConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || path.Length == 0)
        {
            return null;
        }

        var width = parameter is string p && int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) ? w : 640;
        lock (Cache)
        {
            if (Cache.TryGetValue((path, width), out var cached))
            {
                return cached;
            }

            Avalonia.Media.Imaging.Bitmap? bitmap = null;
            try
            {
                if (File.Exists(path))
                {
                    using var stream = File.OpenRead(path);
                    using var original = new Avalonia.Media.Imaging.Bitmap(stream);
                    if (original.PixelSize.Width * 3 <= width)
                    {
                        // Small pixel art: enlarge with hard edges so it stays crisp instead of blurring when shown big.
                        var scale = width / original.PixelSize.Width;
                        bitmap = original.CreateScaledBitmap(new Avalonia.PixelSize(original.PixelSize.Width * scale, original.PixelSize.Height * scale),
                            Avalonia.Media.Imaging.BitmapInterpolationMode.None);
                    }
                    else
                    {
                        stream.Position = 0;
                        bitmap = original.PixelSize.Width > width ? Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, width) : new Avalonia.Media.Imaging.Bitmap(stream);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or NullReferenceException)
            {
                bitmap = null; // a broken or undecodable file just means no picture
            }

            if (Cache.Count >= 160)
            {
                Cache.Clear(); // bounded: pictures viewed long ago are decoded again if shown again
            }

            Cache[(path, width)] = bitmap;
            return bitmap;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
