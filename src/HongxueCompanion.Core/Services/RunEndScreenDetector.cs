namespace HongxueCompanion.Core.Services;

internal static class RunEndScreenDetector
{
    internal static bool HasHomeButton(BmpPixels pixels)
    {
        int teal = 0;
        for (int y = 88; y <= 94; y += 2)
        for (int x = 78; x <= 96; x += 3)
        {
            int color = pixels.Color(x * pixels.Width / 100, y * pixels.Height / 100);
            int red = color >> 16, green = color >> 8 & 255, blue = color & 255;
            if (green >= 120 && blue >= 105 && green - red >= 70 && blue - red >= 55)
                teal++;
        }
        return teal >= 12;
    }

    internal static async Task<bool> ReadHomeButtonAsync(IOcrEngine ocr, byte[] frame, int width, int height)
    {
        var button = await ocr.RecognizeRegionAsync(frame, width * 77 / 100, height * 86 / 100,
            width * 22 / 100, height * 11 / 100);
        return string.Concat(button.Select(t => t.Text.Replace(" ", ""))).Contains("返回主页", StringComparison.Ordinal);
    }

    internal static async Task<bool> ConfirmAsync(IOcrEngine ocr, byte[] frame, int width, int height)
    {
        if (!await ReadHomeButtonAsync(ocr, frame, width, height)) return false;
        var result = await ocr.RecognizeRegionAsync(frame, width * 2 / 100, height * 25 / 100,
            width * 34 / 100, height * 19 / 100);
        var text = string.Concat(result.Select(t => t.Text.Replace(" ", "")));
        return text.Contains("模拟完成", StringComparison.Ordinal) || text.Contains("模拟结束", StringComparison.Ordinal) ||
            text.Contains("模拟失败", StringComparison.Ordinal) || text.Contains("通过回合", StringComparison.Ordinal);
    }
}
