using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using HongxueCompanion.Core.Services;
using MaaFramework.Binding.Buffers;

namespace HongxueCompanion.Tests.Services;

[Collection("Native OCR")]
public sealed class RecognitionFrameTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task RepeatedAndConcurrentOcrKeepsResultsAndPrivateMemoryBounded()
    {
        var png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "shop-tier2-color.png"));
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var names = await ocr.RecognizeRegionAsync(png, 60, 840, 1820, 240);
        var boxes = names.DistinctBy(r => r.Text).Take(2).Select(r => r.Box).ToArray();
        Assert.Equal(2, boxes.Length);
        Task<IReadOnlyList<OcrTextResult>> Read(int i)
        {
            var (x, y, w, h) = boxes[i];
            return ocr.RecognizeLineAsync(png, x, y, w, h);
        }
        var expected = await Task.WhenAll(Read(0), Read(1));
        Assert.All(expected, matches => Assert.NotEmpty(matches));
        Assert.NotEqual(expected[0][0].Text, expected[1][0].Text);
        async Task Batch()
        {
            var actual = await Task.WhenAll(Read(0), Read(1), Read(0), Read(1));
            for (int i = 0; i < actual.Length; i++) Assert.Equal(expected[i % 2], actual[i]);
        }
        for (int i = 0; i < 4; i++) await Batch();
        using var process = Process.GetCurrentProcess();
        long start = process.PrivateMemorySize64;
        for (int i = 0; i < 16; i++) Assert.Equal(expected[i % 2], await Read(i % 2));
        process.Refresh();
        long sequential = process.PrivateMemorySize64;
        for (int i = 0; i < 8; i++) await Batch();
        process.Refresh();
        long end = process.PrivateMemorySize64;
        output.WriteLine($"Private MiB (warm, +16 serial, +32 concurrent): {start / 1048576d:F1}, {sequential / 1048576d:F1}, {end / 1048576d:F1}");
        Assert.True(Math.Max(sequential, end) - start < 64L * 1024 * 1024);
        var tasker = (MaaFramework.Binding.MaaTasker)typeof(MaaOcrEngine).GetField("_tasker",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(ocr)!;
        Assert.False(tasker.GetTaskDetail(tasker.LastJob!.Id, out _, out _, out _));
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    public void BmpRegionIsClippedAndCopiedAsContinuousTopDownBgr(int width, bool topDown)
    {
        using var bitmap = new Bitmap(width, 4, PixelFormat.Format24bppRgb);
        PaintPixels(bitmap);
        var bmp = SaveBmp(bitmap);
        if (topDown)
        {
            int offset = BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(10));
            int stride = (width * 3 + 3) & ~3;
            var rows = bmp.AsSpan(offset, stride * bitmap.Height).ToArray();
            for (int y = 0; y < bitmap.Height; y++)
                rows.AsSpan((bitmap.Height - 1 - y) * stride, stride).CopyTo(bmp.AsSpan(offset + y * stride));
            BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), -bitmap.Height);
        }

        Assert.True(ImageBytes.TryExtractBgr24Roi(bmp, new Rectangle(1, -1, width, 4), out var bgr, out var crop));
        try
        {
            Assert.Equal(new Rectangle(1, 0, width - 1, 3), crop);
            for (int y = 0; y < crop.Height; y++)
            for (int x = 0; x < crop.Width; x++)
            {
                var expected = bitmap.GetPixel(crop.X + x, crop.Y + y);
                int index = (y * crop.Width + x) * 3;
                Assert.Equal((expected.B, expected.G, expected.R), (bgr[index], bgr[index + 1], bgr[index + 2]));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bgr);
        }
    }

    [Fact]
    public void BmpRegionRejectsEmptyTruncatedAndUnsupportedInputs()
    {
        using var bitmap = new Bitmap(5, 3, PixelFormat.Format24bppRgb);
        var bmp = SaveBmp(bitmap);
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        using var argb = new Bitmap(5, 3, PixelFormat.Format32bppArgb);
        var region = new Rectangle(0, 0, 2, 2);

        Assert.False(ImageBytes.TryExtractBgr24Roi(png.ToArray(), region, out _, out _));
        Assert.False(ImageBytes.TryExtractBgr24Roi(SaveBmp(argb), region, out _, out _));
        Assert.False(ImageBytes.TryExtractBgr24Roi(bmp[..^1], region, out _, out _));
        Assert.False(ImageBytes.TryExtractBgr24Roi(bmp, new Rectangle(5, 0, 3, 1), out _, out _));
        Assert.False(ImageBytes.TryExtractBgr24Roi(bmp, new Rectangle(1, 0, 0, 1), out _, out _));
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), 1);
        Assert.False(ImageBytes.TryExtractBgr24Roi(bmp, region, out _, out _));
    }

    [Theory]
    [InlineData(5, 7, PixelFormat.Format32bppArgb)]
    [InlineData(131, 65, PixelFormat.Format32bppPArgb)]
    [InlineData(672, 270, PixelFormat.Format32bppArgb)]
    [InlineData(3840, 180, PixelFormat.Format32bppPArgb)]
    public void TransparentBitmapEncodingMatchesGdiAndNativePixels(int width, int height, PixelFormat format)
    {
        using var bitmap = new Bitmap(width, height, format);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var brush = new SolidBrush(Color.FromArgb(120, 45, 130, 200)))
        {
            graphics.Clear(Color.Transparent);
            graphics.FillRectangle(brush, 1, 1, width - 2, height - 2);
            graphics.FillRectangle(Brushes.Sienna, 1, 1, width / 2, height / 2);
        }

        using var rgb = bitmap.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format24bppRgb);
        var expected = SaveBmp(rgb);
        int rowBytes = width * 3, stride = (rowBytes + 3) & ~3;
        int length = 54 + stride * height;
        using var exact = new MemoryStream(length);
        rgb.Save(exact, ImageFormat.Bmp);
        Assert.True(exact.TryGetBuffer(out var segment));
        Assert.NotNull(segment.Array);
        Assert.Equal((0, length, length), (segment.Offset, segment.Count, segment.Array.Length));
        Assert.Equal(expected, segment.Array);

        var actual = ImageBytes.Encode(bitmap);
        Assert.Equal(length, actual.Length);
        Assert.Equal(54, BinaryPrimitives.ReadInt32LittleEndian(actual.AsSpan(10)));
        Assert.Equal(24, BinaryPrimitives.ReadInt16LittleEndian(actual.AsSpan(28)));
        if (stride == rowBytes)
            Assert.Equal(expected, actual);
        else
        {
            // GDI+ may leave row padding uninitialized across independent clones.
            Assert.Equal(expected.AsSpan(0, 54), actual.AsSpan(0, 54));
            for (int y = 0; y < height; y++)
            {
                int offset = 54 + y * stride;
                Assert.Equal(expected.AsSpan(offset, rowBytes), actual.AsSpan(offset, rowBytes));
            }
        }

        var reference = Assert.IsType<BmpPixels>(BmpPixels.TryRead(expected));
        var pixels = Assert.IsType<BmpPixels>(BmpPixels.TryRead(actual));
        Assert.Equal((width, height), (pixels.Width, pixels.Height));
        using var stream = new MemoryStream(actual);
        using var decoded = new Bitmap(stream);
        using var maa = new MaaImageBuffer();
        Assert.True(maa.TrySetEncodedData(actual));
        Assert.True(maa.TryGetRawData(out var raw, out var w, out var h, out var type));
        Assert.Equal((width, height, 16), (w, h, type));
        var native = new byte[width * height * 3];
        Marshal.Copy(raw, native, 0, native.Length);
        for (int y = 0; y < height; y++)
        {
            Assert.Equal(expected.AsSpan(54 + (height - 1 - y) * stride, rowBytes), native.AsSpan(y * rowBytes, rowBytes));
            for (int x = 0; x < width; x++)
            {
                int color = reference.Color(x, y);
                Assert.Equal(color, pixels.Color(x, y));
                Assert.Equal(color, decoded.GetPixel(x, y).ToArgb() & 0xffffff);
            }
        }
    }

    [Theory]
    [InlineData(4, 12)]
    [InlineData(5, 16)]
    [InlineData(5, -16)]
    public void BitmapLockBitsEncodingMatchesGdiAndNativePixels(int width, int stride)
    {
        const int height = 4;
        int rowPitch = Math.Abs(stride);
        var memory = Marshal.AllocHGlobal(rowPitch * height);
        try
        {
            using var bitmap = new Bitmap(width, height, stride, PixelFormat.Format24bppRgb,
                stride < 0 ? memory + (height - 1) * rowPitch : memory);
            PaintPixels(bitmap);
            var legacy = Assert.IsType<BmpPixels>(BmpPixels.TryRead(SaveBmp(bitmap)));
            var bmp = ImageBytes.Encode(bitmap);
            var pixels = Assert.IsType<BmpPixels>(BmpPixels.TryRead(bmp));
            Assert.Equal((width, height), (pixels.Width, pixels.Height));
            using var stream = new MemoryStream(bmp);
            using var decoded = new Bitmap(stream);
            using var maa = new MaaImageBuffer();
            Assert.True(maa.TrySetEncodedData(bmp));
            Assert.True(maa.TryGetRawData(out var raw, out var maaWidth, out var maaHeight, out var type));
            Assert.Equal((width, height, 16), (maaWidth, maaHeight, type));
            var native = new byte[width * height * 3];
            Marshal.Copy(raw, native, 0, native.Length);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var expected = bitmap.GetPixel(x, y);
                int index = (y * width + x) * 3;
                Assert.Equal(legacy.Color(x, y), pixels.Color(x, y));
                Assert.Equal(expected, decoded.GetPixel(x, y));
                Assert.Equal((expected.B, expected.G, expected.R), (native[index], native[index + 1], native[index + 2]));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    [Theory]
    [InlineData("info-ingame-1920x1080.png", 38, 140, 1344, 141)]
    [InlineData("shop-tier2-color.png", 60, 840, 1820, 240)]
    public async Task NativeOcrReturnsTheSameTextAndFullFrameBoxes(string file, int x, int y, int width, int height)
    {
        var (png, bmp) = ReadFrame(file);
        using var ocr = new MaaOcrEngine(Path.Combine(AppContext.BaseDirectory, "data"));
        var expected = await ocr.RecognizeRegionAsync(png, x, y, width, height);

        Assert.NotEmpty(expected);
        Assert.Equal(expected, await ocr.RecognizeRegionAsync(bmp, x, y, width, height));
        Assert.Equal(expected, await ocr.RecognizeRegionAsync(bmp, x - 1920, y - 1080, width, height));
        var line = expected[0].Box;
        var expectedLine = await ocr.RecognizeLineAsync(png, line.X, line.Y, line.W, line.H);
        Assert.NotEmpty(expectedLine);
        Assert.Equal(expectedLine, await ocr.RecognizeLineAsync(bmp, line.X, line.Y, line.W, line.H));
    }

    [Fact]
    public async Task NativeCardDetectionReturnsTheSameFullFrameBoxes()
    {
        var (png, bmp) = ReadFrame("shop-terminal-tier1-color.png");
        using var detector = new MaaCardDetector(Path.Combine(AppContext.BaseDirectory, "data"));
        var expected = await detector.DetectCardsAsync(png, 40, 756, 1880, 324, 1920, 1080);

        Assert.NotEmpty(expected);
        Assert.All(expected, box => Assert.True(box.X >= 40 && box.Y >= 756));
        var batches = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            detector.DetectCardsAsync(bmp, 40, 756, 1880, 324, 1920, 1080)));
        Assert.All(batches, boxes => Assert.Equal(expected, boxes));
    }

    private static (byte[] Png, byte[] Bmp) ReadFrame(string file)
    {
        var png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file));
        using var stream = new MemoryStream(png);
        using var source = new Bitmap(stream);
        using var bitmap = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.DrawImageUnscaled(source, 0, 0);
        return (png, ImageBytes.Encode(bitmap));
    }

    private static byte[] SaveBmp(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Bmp);
        return stream.ToArray();
    }

    private static void PaintPixels(Bitmap bitmap)
    {
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
            bitmap.SetPixel(x, y, Color.FromArgb(x * 31, y * 51, (x + y) * 25));
    }
}
