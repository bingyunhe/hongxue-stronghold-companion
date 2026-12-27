using HongxueCompanion.Core.Data;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace HongxueCompanion.App.Converters;

/// <summary>
/// Converts a relative <c>data/</c>-directory path string (e.g.
/// <c>icons/enemies/enemy_1041_lazerd.png</c>) to a WPF <see cref="BitmapImage"/>.
///
/// Relative paths follow the active data generation.
/// Returns <c>null</c> when the path is empty or the file does not exist.
/// </summary>
[ValueConversion(typeof(string), typeof(BitmapImage))]
public sealed class LocalPathToImageConverter : IValueConverter
{
    /// <summary>
    /// Icons are frozen and shared: lists and planner results re-create their templates often
    /// (filters, re-plans, tooltips), and each one used to read and decode the PNG from disk again.
    /// </summary>
    private static readonly Dictionary<string, Lazy<BitmapImage?>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static DataAssetResolver _resolver = DataAssetResolver.Builtin;

    public static void UseResolver(DataAssetResolver resolver, IEnumerable<string> changed)
    {
        lock (Cache)
        {
            _resolver = resolver;
            Invalidate(changed);
        }
    }

    public static void Invalidate(IEnumerable<string> relativePaths)
    {
        lock (Cache)
            foreach (var path in relativePaths) Cache.Remove(path);
    }

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string iconPath || string.IsNullOrEmpty(iconPath))
            return null;
        return LoadCached(iconPath);
    }

    /// <summary>Cached, frozen icon for a <c>data/</c>-relative path (null when empty or missing).</summary>
    public static BitmapImage? LoadCached(string? iconPath)
    {
        if (string.IsNullOrEmpty(iconPath)) return null;
        Lazy<BitmapImage?> entry;
        lock (Cache)
        {
            if (!Cache.TryGetValue(iconPath, out entry!))
            {
                var resolver = _resolver;
                Cache[iconPath] = entry = new(() => Load(iconPath, resolver));
            }
        }
        // Decoding stays outside the lock. An invalidated in-flight load cannot repopulate the cache.
        return entry.Value;
    }

    private static BitmapImage? Load(string iconPath, DataAssetResolver resolver)
    {
        try
        {
            var fullPath = Path.IsPathFullyQualified(iconPath) ? iconPath : resolver.TryResolvePath(iconPath);
            if (fullPath == null) return null;
            using var stream = File.OpenRead(fullPath);
            var header = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            int width = header.PixelWidth;
            stream.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = stream;
            if (width > 128) bmp.DecodePixelWidth = 128;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public object? ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
