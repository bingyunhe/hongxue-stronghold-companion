using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HongxueCompanion.App.Windows;

// QR Version 5-L, byte mode, one Reed-Solomon block, mask 0.
internal static class SklandLoginQr
{
    private const int Size = 37, DataBytes = 108, CheckBytes = 26;

    public static WriteableBitmap Render(string scanId)
    {
        var payload = Encoding.UTF8.GetBytes("hypergryph://scan_login?scanId=" + Uri.EscapeDataString(scanId));
        if (payload.Length > DataBytes - 2) throw new InvalidDataException("二维码内容过长，请刷新。");
        var words = new byte[DataBytes + CheckBytes];
        words[0] = (byte)(0x40 | payload.Length >> 4);
        words[1] = (byte)(payload.Length << 4);
        for (int i = 0; i < payload.Length; i++)
        {
            words[i + 1] |= (byte)(payload[i] >> 4);
            words[i + 2] = (byte)(payload[i] << 4);
        }
        for (int i = payload.Length + 2; i < DataBytes; i++)
            words[i] = (i - payload.Length) % 2 == 0 ? (byte)0xec : (byte)0x11;
        AppendCheckBytes(words);

        bool?[,] modules = new bool?[Size, Size];
        void Target(int x, int y, int radius)
        {
            for (int i = Math.Max(0, x - radius); i <= Math.Min(Size - 1, x + radius); i++)
            for (int j = Math.Max(0, y - radius); j <= Math.Min(Size - 1, y + radius); j++)
            {
                int distance = Math.Max(Math.Abs(i - x), Math.Abs(j - y));
                modules[i, j] = radius == 4 ? distance is 0 or 1 or 3 : distance != 1;
            }
        }
        Target(3, 3, 4);
        Target(Size - 4, 3, 4);
        Target(3, Size - 4, 4);
        Target(Size - 7, Size - 7, 2);
        for (int i = 8; i < Size - 8; i++) modules[6, i] = modules[i, 6] = i % 2 == 0;

        const int format = 0x77c4; // Masked BCH format bits for L / 0.
        for (int i = 0; i < 15; i++)
        {
            bool bit = (format & (1 << i)) != 0;
            if (i < 8) modules[8, i < 6 ? i : i + 1] = bit;
            else modules[i == 8 ? 7 : 14 - i, 8] = bit;
            if (i < 8) modules[Size - 1 - i, 8] = bit;
            else modules[8, Size - 15 + i] = bit;
        }
        modules[8, Size - 8] = true;

        int index = 0;
        bool up = true;
        for (int right = Size - 1; right > 0; right -= 2, up = !up)
        {
            if (right == 6) right--;
            for (int row = 0; row < Size; row++)
            for (int x = right; x >= right - 1; x--)
            {
                int y = up ? Size - 1 - row : row;
                if (modules[x, y] != null) continue;
                bool bit = index < words.Length * 8 && (words[index / 8] & (0x80 >> (index % 8))) != 0;
                modules[x, y] = bit ^ ((x + y) % 2 == 0);
                index++;
            }
        }

        const int scale = 5, width = (Size + 8) * scale;
        var pixels = new byte[width * width];
        Array.Fill(pixels, (byte)255);
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
            if (modules[x, y] == true)
                for (int dy = 0; dy < scale; dy++)
                    Array.Clear(pixels, ((y + 4) * scale + dy) * width + (x + 4) * scale, scale);
        var image = new WriteableBitmap(width, width, 96, 96, PixelFormats.Gray8, null);
        image.WritePixels(new Int32Rect(0, 0, width, width), pixels, width, 0);
        image.Freeze();
        return image;
    }

    private static void AppendCheckBytes(byte[] words)
    {
        static int Multiply(int a, int b)
        {
            int result = 0;
            while (b != 0)
            {
                if ((b & 1) != 0) result ^= a;
                b >>= 1;
                a <<= 1;
                if (a >= 256) a ^= 0x11d;
            }
            return result;
        }

        var generator = new int[CheckBytes + 1];
        generator[0] = 1;
        for (int degree = 1, root = 1; degree <= CheckBytes; degree++, root = Multiply(root, 2))
            for (int i = degree; i > 0; i--)
                generator[i] ^= Multiply(generator[i - 1], root);
        var remainder = (byte[])words.Clone();
        for (int i = 0; i < DataBytes; i++)
            for (int j = 1; j <= CheckBytes; j++)
                remainder[i + j] ^= (byte)Multiply(generator[j], remainder[i]);
        Array.Copy(remainder, DataBytes, words, DataBytes, CheckBytes);
    }
}
