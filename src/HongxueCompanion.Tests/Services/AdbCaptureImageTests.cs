using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.Core.Services;
using MaaFramework.Binding.Buffers;

namespace HongxueCompanion.Tests.Services;

[Collection("Native OCR")]
public sealed class AdbCaptureImageTests
{
    [Theory]
    [InlineData(5, 3)]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    public void NativeBgr24FrameRoundTripsWithoutChangingPixels(int width, int height)
    {
        var raw = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var i = (y * width + x) * 3;
            raw[i] = (byte)(13 + 7 * x + 17 * y);
            raw[i + 1] = (byte)(37 + 11 * x + 5 * y);
            raw[i + 2] = (byte)(111 + 23 * x + 3 * y);
        }

        using var source = NativeImage(raw, width, height, type: 16);
        var bmp = GameAdbController.EncodeFrame(source);
        int stride = (width * 3 + 3) & ~3;
        Assert.Equal(54 + stride * height, bmp.Length);
        Assert.Equal(bmp.Length, BitConverter.ToInt32(bmp, 2));
        Assert.Equal(54, BitConverter.ToInt32(bmp, 10));
        Assert.Equal(40, BitConverter.ToInt32(bmp, 14));
        Assert.Equal(height, BitConverter.ToInt32(bmp, 22));
        Assert.Equal(1, BitConverter.ToInt16(bmp, 26));
        Assert.Equal(24, BitConverter.ToInt16(bmp, 28));
        Assert.Equal(0, BitConverter.ToInt32(bmp, 30));
        Assert.Equal(stride * height, BitConverter.ToInt32(bmp, 34));
        Assert.Equal((width, height), ImageBytes.GetDimensions(bmp));
        Assert.Equal(".bmp", ImageBytes.Extension(bmp));
        Assert.Same(bmp, ImageBytes.ToBmp(bmp));
        Assert.True(bmp.AsSpan(54, width * 3).SequenceEqual(raw.AsSpan((height - 1) * width * 3, width * 3)));
        if (stride > width * 3)
            for (int y = 0; y < height; y++)
                Assert.True(bmp.AsSpan(54 + y * stride + width * 3, stride - width * 3).IndexOfAnyExcept((byte)0) < 0);

        var pixels = Assert.IsType<BmpPixels>(BmpPixels.TryRead(bmp));
        Assert.Equal((width, height), (pixels.Width, pixels.Height));
        var png = ImageBytes.ToPng(bmp);
        Assert.Equal(".png", ImageBytes.Extension(png));
        Assert.Equal((width, height), ImageBytes.GetDimensions(png));
        using var bmpStream = new MemoryStream(bmp);
        using var pngStream = new MemoryStream(png);
        using var bmpBitmap = new Bitmap(bmpStream);
        using var pngBitmap = new Bitmap(pngStream);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var i = (y * width + x) * 3;
            var rgb = (raw[i + 2] << 16) | (raw[i + 1] << 8) | raw[i];
            if (pixels.Color(x, y) != rgb) Assert.Equal(rgb, pixels.Color(x, y));
            int opaque = unchecked((int)0xFF000000) | rgb;
            var actualBmp = bmpBitmap.GetPixel(x, y).ToArgb();
            var actualPng = pngBitmap.GetPixel(x, y).ToArgb();
            if (actualBmp != opaque) Assert.Equal(opaque, actualBmp);
            if (actualPng != opaque) Assert.Equal(opaque, actualPng);
        }

        using var maa = new MaaImageBuffer();
        Assert.True(maa.TrySetEncodedData(bmp));
        Assert.True(maa.TryGetRawData(out var maaData, out var maaWidth, out var maaHeight, out var maaType));
        Assert.Equal((width, height, 16), (maaWidth, maaHeight, maaType));
        var decoded = new byte[raw.Length];
        Marshal.Copy(maaData, decoded, 0, decoded.Length);
        Assert.True(raw.AsSpan().SequenceEqual(decoded), "MaaFramework BMP decode changed pixels");

        bmpStream.Position = 0;
        var preview = BitmapFrame.Create(bmpStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bgrPreview = new FormatConvertedBitmap(preview, PixelFormats.Bgr24, null, 0);
        bgrPreview.CopyPixels(decoded, width * 3, 0);
        Assert.True(raw.AsSpan().SequenceEqual(decoded), "WPF connection preview changed pixels");
    }

    [Fact]
    public void NativeResizeUsesTheOutputDimensions()
    {
        var raw = new byte[12 * 8 * 3];
        for (int i = 0; i < raw.Length; i += 3)
        {
            raw[i] = 11;
            raw[i + 1] = 61;
            raw[i + 2] = 193;
        }
        using var source = NativeImage(raw, 12, 8, type: 16);
        Assert.True(source.TryResize(5, 3));
        var bytes = GameAdbController.EncodeFrame(source);
        Assert.Equal(".bmp", ImageBytes.Extension(bytes));
        Assert.Equal((5, 3), ImageBytes.GetDimensions(bytes));
        var pixels = Assert.IsType<BmpPixels>(BmpPixels.TryRead(bytes));
        Assert.Equal(0xC13D0B, pixels.Color(4, 2));
    }

    [Fact]
    public void NativeGrayscaleFrameFallsBackToPng()
    {
        byte[] shades = [0, 40, 80, 120, 160, 255];
        using var source = NativeImage(shades, 3, 2, type: 0);
        var bytes = GameAdbController.EncodeFrame(source);
        Assert.Equal(".png", ImageBytes.Extension(bytes));
        Assert.Equal((3, 2), ImageBytes.GetDimensions(bytes));
        var pixels = Assert.IsType<BmpPixels>(BmpPixels.TryRead(ImageBytes.ToBmp(bytes)));
        for (int i = 0; i < shades.Length; i++)
            Assert.Equal(shades[i] * 0x010101, pixels.Color(i % 3, i / 3));
    }

    private static MaaImageBuffer NativeImage(byte[] values, int width, int height, int type)
    {
        var image = new MaaImageBuffer();
        var pinned = GCHandle.Alloc(values, GCHandleType.Pinned);
        try
        {
            Assert.True(image.TrySetRawData(pinned.AddrOfPinnedObject(), width, height, type));
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
        finally { pinned.Free(); }
    }
}
