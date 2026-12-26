// Modified for ASP Assistant Arknights on 2026-11-12; see NOTICE.
using System.Buffers;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MaaFramework.Binding.Buffers;

namespace HongxueCompanion.Core.Services;

/// <summary>
/// Encoded frames passed between capture, OCR and the readers. With BMP, encoding and decoding an
/// uncompressed bitmap is close to a memory copy and recognition can read the requested region directly.
/// </summary>
public static class ImageBytes
{
    /// <summary>Copies a continuous, top-down BGR24 buffer into a bottom-up 24-bit BMP.</summary>
    internal static byte[] EncodeBgr24Bmp(IntPtr rawData, int width, int height) =>
        EncodeBgr24Bmp(rawData, width, height, checked(width * 3));

    private static byte[] EncodeBgr24Bmp(IntPtr rawData, int width, int height, int sourceStride)
    {
        const int headerSize = 54;
        int rowBytes = checked(width * 3);
        int stride = checked(rowBytes + 3) & ~3;
        int pixelBytes = checked(stride * height);
        var bmp = new byte[checked(headerSize + pixelBytes)];

        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40); // BITMAPINFOHEADER
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26), 1); // planes
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28), 24);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(34), pixelBytes);

        for (int y = 0; y < height; y++)
            Marshal.Copy(rawData + y * sourceStride, bmp, headerSize + (height - 1 - y) * stride, rowBytes);
        return bmp;
    }

    /// <summary>Encodes as 24-bit BMP (what MAA / OpenCV and GDI+ both read natively).</summary>
    public static byte[] Encode(Bitmap bitmap)
    {
        var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        if (bitmap.PixelFormat == PixelFormat.Format24bppRgb)
        {
            var pixels = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                return EncodeBgr24Bmp(pixels.Scan0, bounds.Width, bounds.Height, pixels.Stride);
            }
            finally
            {
                bitmap.UnlockBits(pixels);
            }
        }

        int rowBytes = checked(bounds.Width * 3);
        int stride = checked(rowBytes + 3) & ~3;
        int expectedBytes = checked(54 + checked(stride * bounds.Height));
        using var ms = new MemoryStream(expectedBytes);
        using var rgb = bitmap.Clone(bounds, PixelFormat.Format24bppRgb);
        rgb.Save(ms, ImageFormat.Bmp);
        if (ms.TryGetBuffer(out var seg) && seg.Offset == 0 && seg.Array is not null && seg.Count == seg.Array.Length)
            return seg.Array;
        return ms.ToArray();
    }

    /// <summary>
    /// Copies the in-frame portion of a 24-bit BMP region into continuous, top-down BGR pixels.
    /// On success, the first <c>crop.Width * crop.Height * 3</c> bytes hold pixels and the caller returns the array to the pool.
    /// </summary>
    internal static bool TryExtractBgr24Roi(byte[] image, Rectangle requested, out byte[] bgr, out Rectangle crop)
    {
        bgr = [];
        crop = Rectangle.Empty;
        if (image.Length < 54 || image[0] != (byte)'B' || image[1] != (byte)'M')
            return false;

        int offset = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(10));
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(14));
        int width = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(18));
        int signedHeight = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(22));
        long height = Math.Abs((long)signedHeight);
        long stride = (width * 3L + 3) & ~3L;
        if (headerSize < 40 || offset < 14L + headerSize || offset > image.Length
            || width <= 0 || height == 0 || height > (image.Length - offset) / stride
            || BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(26)) != 1
            || BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(28)) != 24
            || BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(30)) != 0)
            return false;

        int left = Math.Max(0, requested.X);
        int top = Math.Max(0, requested.Y);
        long right = Math.Min(width, (long)requested.X + requested.Width);
        long bottom = Math.Min(height, (long)requested.Y + requested.Height);
        if (right <= left || bottom <= top)
            return false;

        crop = new Rectangle(left, top, (int)right - left, (int)bottom - top);
        int rowBytes = crop.Width * 3;
        bgr = ArrayPool<byte>.Shared.Rent(rowBytes * crop.Height);
        for (int y = 0; y < crop.Height; y++)
        {
            long sourceRow = signedHeight > 0 ? height - 1 - (top + y) : top + y;
            int start = (int)(offset + sourceRow * stride + left * 3);
            image.AsSpan(start, rowBytes).CopyTo(bgr.AsSpan(y * rowBytes));
        }
        return true;
    }

    internal static bool TrySetRecognitionImage(MaaImageBuffer buffer, byte[] image, Rectangle requested,
        out Rectangle roi, out Point offset)
    {
        roi = requested;
        offset = Point.Empty;
        // Maa also accepts negative coordinates relative to the far edge of the frame.
        if (requested.X >= 0 && requested.Y >= 0 && TryExtractBgr24Roi(image, requested, out var bgr, out var crop))
        {
            const int cv8Uc3 = 16;
            var pin = GCHandle.Alloc(bgr, GCHandleType.Pinned);
            try
            {
                // Maa copies the pixels into its own buffer before returning.
                if (buffer.TrySetRawData(pin.AddrOfPinnedObject(), crop.Width, crop.Height, cv8Uc3))
                {
                    roi = new Rectangle(Point.Empty, crop.Size);
                    offset = crop.Location;
                    return true;
                }
            }
            finally
            {
                pin.Free();
                ArrayPool<byte>.Shared.Return(bgr);
            }
        }
        return buffer.TrySetEncodedData(image);
    }

    /// <summary>Width and height from a BMP or PNG header (no decoding).</summary>
    public static (int Width, int Height) GetDimensions(byte[] image)
    {
        if (image.Length >= 26 && image[0] == (byte)'B' && image[1] == (byte)'M')
        {
            int w = BitConverter.ToInt32(image, 18);
            int h = BitConverter.ToInt32(image, 22);
            return (w, Math.Abs(h)); // negative height = top-down rows
        }
        if (image.Length >= 24 && image[0] == 0x89 && image[1] == (byte)'P')
        {
            int w = (image[16] << 24) | (image[17] << 16) | (image[18] << 8) | image[19];
            int h = (image[20] << 24) | (image[21] << 16) | (image[22] << 8) | image[23];
            return (w, h);
        }
        return (0, 0);
    }

    /// <summary>PNG copy for saved debug artifacts (a BMP frame would be ~6 MB on disk).</summary>
    public static byte[] ToPng(byte[] image)
    {
        if (image.Length < 2 || image[0] != (byte)'B' || image[1] != (byte)'M') return image;
        using var input = new MemoryStream(image);
        using var bitmap = new Bitmap(input);
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    /// <summary>BMP copy of a frame. BMP input is returned as is.</summary>
    public static byte[] ToBmp(byte[] image)
    {
        if (image.Length >= 2 && image[0] == (byte)'B' && image[1] == (byte)'M') return image;
        using var input = new MemoryStream(image);
        using var bitmap = new Bitmap(input);
        return Encode(bitmap);
    }

    /// <summary>File extension matching the encoded bytes (for saved debug artifacts).</summary>
    public static string Extension(byte[] image) => image.Length > 1 && image[0] == (byte)'B' && image[1] == (byte)'M' ? ".bmp" : ".png";
}
