using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Cache;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace Gizmo.Controls;

/// <summary>Turns a cover address into a small picture, loaded in the background.</summary>
public sealed class PictureConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, BitmapImage> Cache = new();

    public static BitmapImage? Get(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https") return null;
        return Cache.GetOrAdd(url, _ =>
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.UriSource = u;
            b.DecodePixelWidth = 160;
            b.UriCachePolicy = new RequestCachePolicy(RequestCacheLevel.CacheIfAvailable);
            b.EndInit();
            return b;
        });
    }

    public object? Convert(object? value, Type type, object? parameter, CultureInfo culture) => Get(value as string);
    public object ConvertBack(object? value, Type type, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
