// Modified for ASP Assistant Arknights on 2026-11-12; see NOTICE.
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ASPAssistant.Core.Services;

/// <summary>
/// Encoded frames passed between capture, OCR and the readers. With BMP, encoding and decoding an
/// uncompressed bitmap is close to a memory copy, where PNG cost tens of milliseconds per step and every OCR
/// call decoded the frame again. Pixels are identical, so recognition results do not change.
/// </summary>
public static class ImageBytes
{
    /// <summary>Copies a continuous, top-down BGR24 buffer into a bottom-up 24-bit BMP.</summary>
    internal static byte[] EncodeBgr24Bmp(IntPtr rawData, int width, int height)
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
            Marshal.Copy(rawData + y * rowBytes, bmp, headerSize + (height - 1 - y) * stride, rowBytes);
        return bmp;
    }

    /// <summary>Encodes as 24-bit BMP (what MAA / OpenCV and GDI+ both read natively).</summary>
    public static byte[] Encode(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        if (bitmap.PixelFormat == PixelFormat.Format24bppRgb)
            bitmap.Save(ms, ImageFormat.Bmp);
        else
        {
            using var rgb = bitmap.Clone(new Rectangle(0, 0, bitmap.Width, bitmap.Height), PixelFormat.Format24bppRgb);
            rgb.Save(ms, ImageFormat.Bmp);
        }
        return ms.ToArray();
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
