using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace HongxueCompanion.Tests.Views;

internal static class UiVisualAssertions
{
    internal static void AssertCenteredChevron(System.Windows.Shapes.Path arrow, FrameworkElement frame)
    {
        Assert.True(arrow.IsVisible);
        var bounds = arrow.RenderedGeometry.Bounds;
        Assert.False(bounds.IsEmpty);
        var center = arrow.TranslatePoint(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), frame);
        Assert.InRange(Math.Abs(center.Y - frame.ActualHeight / 2), 0, 0.5);
    }

    internal static void AssertImagesEquivalent(BitmapSource expected, BitmapSource actual, int maxDiffPixels,
        int maxRgbDiff, string label = "image", string? context = null, Func<int, int, string>? hitTest = null)
    {
        var before = ReadPixels(expected);
        var after = ReadPixels(actual);
        int width = expected.PixelWidth, height = expected.PixelHeight;
        int newWidth = actual.PixelWidth, newHeight = actual.PixelHeight;
        int diffPixels = 0, rgbDiff = 0, alphaDiff = 0;
        string first = "none";
        int firstX = 0, firstY = 0;
        for (int y = 0; y < Math.Max(height, newHeight); y++)
        for (int x = 0; x < Math.Max(width, newWidth); x++)
        {
            uint? a = x < width && y < height ? before[y * width + x] : null;
            uint? b = x < newWidth && y < newHeight ? after[y * newWidth + x] : null;
            if (a == b) continue;
            if (++diffPixels == 1)
            {
                firstX = x;
                firstY = y;
                first = $"({x},{y}) RGBA {Rgba(a)} -> {Rgba(b)}";
            }
            if (a is not uint left || b is not uint right) continue;
            for (int shift = 0; shift < 24; shift += 8)
                rgbDiff = Math.Max(rgbDiff, Math.Abs((int)(left >> shift & 255) - (int)(right >> shift & 255)));
            alphaDiff = Math.Max(alphaDiff, Math.Abs((int)(left >> 24) - (int)(right >> 24)));
        }
        if (width == newWidth && height == newHeight && diffPixels <= maxDiffPixels &&
            rgbDiff <= maxRgbDiff && alphaDiff == 0) return;

        var diagnostic = $"{label}: {context} Before: {width}x{height}. After: {newWidth}x{newHeight}. " +
            $"diffPixels={diffPixels} (limit {maxDiffPixels}), maxRgbDiff={rgbDiff} (limit {maxRgbDiff}), " +
            $"maxAlphaDiff={alphaDiff}, first={first}";
        var directory = Environment.GetEnvironmentVariable("ASPASSISTANT_TEST_RESULTS_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            try
            {
                var folder = Directory.CreateDirectory(Path.Combine(directory, "ui"));
                var invalid = Path.GetInvalidFileNameChars();
                var name = string.Concat(label.Select(c => invalid.Contains(c) ? '_' : c));
                Save(expected, Path.Combine(folder.FullName, $"failure-{name}-before.png"));
                Save(actual, Path.Combine(folder.FullName, $"failure-{name}-after.png"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or COMException)
            {
                diagnostic += $". Saving failure images failed: {error}";
            }
        }
        if (hitTest != null) diagnostic += $", hit={hitTest(firstX, firstY)}";
        Assert.Fail(diagnostic);

        static uint[] ReadPixels(BitmapSource image)
        {
            var pixels = new uint[image.PixelWidth * image.PixelHeight];
            new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, image.PixelWidth * 4, 0);
            return pixels;
        }

        static string Rgba(uint? pixel) => pixel is uint c
            ? $"({c >> 16 & 255},{c >> 8 & 255},{c & 255},{c >> 24})" : "outside image";
    }

    internal static void EnsureVisibleForContrast(FrameworkElement element, ScrollViewer? scroller = null)
    {
        element.BringIntoView();
        element.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        (scroller ?? element).UpdateLayout();
        if (scroller != null)
            Assert.InRange(element.TranslatePoint(default, scroller).Y, -0.5, scroller.ViewportHeight - element.ActualHeight + 0.5);
    }

    internal static bool ShouldSaveScreenshot(string path, string? group = null)
    {
        var setting = Environment.GetEnvironmentVariable("ASPASSISTANT_SAVE_UI_SHOTS")?.Trim();
        switch (setting?.ToLowerInvariant())
        {
            case null or "" or "0" or "false" or "none" or "off": return false;
            case "1" or "true" or "all" or "*": return true;
        }

        if (group is null)
        {
            var relative = Path.GetRelativePath(TestOutput.Directory, path);
            var separator = relative.IndexOf(Path.DirectorySeparatorChar);
            group = separator < 0 ? Path.GetFileNameWithoutExtension(relative) : relative[..separator];
        }
        foreach (var prefix in setting.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (group.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static void SaveOptional(BitmapSource image, string path, string? group = null)
    {
        if (!ShouldSaveScreenshot(path, group)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Save(image, path);
    }

    internal static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    internal static void VerifyContrast(IDictionary<string, double> ratios, string key, BitmapSource image,
        FrameworkElement element, UIElement root, Brush foreground, Point sample)
    {
        var point = element.TranslatePoint(sample, root);
        Assert.True(point.X >= 0 && point.X < image.PixelWidth && point.Y >= 0 && point.Y < image.PixelHeight,
            $"{key} ({element.Name}) sample {point} outside {image.PixelWidth}×{image.PixelHeight} screenshot.");
        var pixel = new byte[4];
        image.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
        Assert.Equal(255, pixel[3]);
        var ink = Assert.IsType<SolidColorBrush>(foreground).Color;
        static double Linear(double channel) => channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        static double Luminance(double r, double g, double b) => .2126 * Linear(r / 255) + .7152 * Linear(g / 255) + .0722 * Linear(b / 255);
        var alpha = ink.A / 255d;
        var light = Luminance(ink.R * alpha + pixel[2] * (1 - alpha), ink.G * alpha + pixel[1] * (1 - alpha), ink.B * alpha + pixel[0] * (1 - alpha));
        var dark = Luminance(pixel[2], pixel[1], pixel[0]);
        var ratio = (Math.Max(light, dark) + .05) / (Math.Min(light, dark) + .05);
        ratios[key] = Math.Round(ratio, 2);
        Assert.True(ratio >= 4.5, $"{key} contrast {ratio:F2} with ink {ink} and background {Color.FromRgb(pixel[2], pixel[1], pixel[0])}");
    }
}
