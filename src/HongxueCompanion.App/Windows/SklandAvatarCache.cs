using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using HongxueCompanion.Core;

namespace HongxueCompanion.App.Windows;

internal sealed class SklandAvatarCache(string dataDirectory, HttpClient? client = null)
{
    // Deliberately separate from the authenticated Skland client.
    private static readonly HttpClient PublicImages = new(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false, UseDefaultCredentials = false
    })
    {
        Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 1024 * 1024
    };

    private readonly string directory = Path.Combine(dataDirectory, "skland-avatars");

    private string FileFor(string url) =>
        Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))) + ".img");

    public BitmapImage? Read(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            using var file = File.OpenRead(FileFor(url));
            return Decode(file, url);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn("读取头像缓存", url, ex);
            return null;
        }
    }

    public async Task<BitmapImage?> DownloadChangedAsync(string? previous, string? url)
    {
        if (url == previous || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.IsLoopback) return null;
        var operation = "下载头像";
        try
        {
            var bytes = await (client ?? PublicImages).GetByteArrayAsync(uri).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes);
            var image = Decode(stream, url);
            if (image == null) return null;
            operation = "写入头像缓存";
            Directory.CreateDirectory(directory);
            using var file = new FileStream(FileFor(url), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(bytes);
            return image;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException
            or UnauthorizedAccessException)
        {
            Warn(operation, url, ex);
            return null;
        }
    }

    private static void Warn(string operation, string url, Exception ex)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "";
        AppLogger.Warn("Skland", $"{operation}失败 ({host}): {ex.GetType().Name}");
    }

    private static BitmapImage? Decode(Stream stream, string url)
    {
        if (stream.Length is 0 or > 1024 * 1024) return null;
        try
        {
            var header = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (header.PixelWidth > 4096 || header.PixelHeight > 4096) return null;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.DecodePixelWidth = 96;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is FileFormatException or NotSupportedException or ArgumentException
            or InvalidOperationException or COMException)
        {
            Warn("解码头像", url, ex);
            return null;
        }
    }
}
