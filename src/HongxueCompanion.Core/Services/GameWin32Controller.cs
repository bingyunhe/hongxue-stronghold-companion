using HongxueCompanion.Core.Models;
using MaaFramework.Binding;
using MaaFramework.Binding.Buffers;

namespace HongxueCompanion.Core.Services;

internal interface IGameWin32Controller : IDisposable
{
    byte[] Capture(int maxWidth);
}

// Per capture target, updated under GameConnectionService's capture lock.
internal sealed class Win32CaptureLog
{
    private PcCaptureMethod? active;
    private (string Reason, Type? Error)? lastRetry;
    private (string Reason, Type? Error)? lastFallback;

    public void Active(PcCaptureMethod method, bool retried = false)
    {
        if (!retried) lastRetry = null;
        if (method != PcCaptureMethod.Legacy) lastFallback = null;
        if (active == method) return;
        active = method;
        AppLogger.Info("Win32Capture", $"Capture mode: {method}");
    }

    public void Failed(PcCaptureMethod source, string reason, Exception? error = null, bool retry = false)
    {
        ref var previous = ref (retry ? ref lastRetry : ref lastFallback);
        var failure = (reason, error?.GetType());
        if (previous != failure)
        {
            previous = failure;
            var target = retry ? source : PcCaptureMethod.Legacy;
            var detail = error == null ? reason : $"{reason}: {error.GetType().Name}";
            AppLogger.Warn("Win32Capture", $"{source} -> {target} ({(retry ? "retry" : "fallback")}): {detail}");
        }
        if (!retry) Active(PcCaptureMethod.Legacy);
    }
}

internal sealed class GameWin32Controller(MaaWin32Controller controller) : IGameWin32Controller
{
    public static GameWin32Controller? TryConnect(IntPtr hwnd, Win32ScreencapMethod method)
    {
        var candidate = new MaaWin32Controller(hwnd, method, Win32InputMethod.None, Win32InputMethod.None, LinkOption.None);
        try
        {
            if (candidate.LinkStart().Wait() != MaaJobStatus.Succeeded)
            {
                candidate.Dispose();
                return null;
            }
            if (!candidate.SetOption_ScreenshotUseRawSize(true))
                throw new IOException("无法启用 PC 原始尺寸截图");
            return new(candidate);
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
    }

    public byte[] Capture(int maxWidth)
    {
        if (controller.Screencap().Wait() != MaaJobStatus.Succeeded)
            throw new IOException("PC 窗口截图失败");
        using var image = new MaaImageBuffer();
        if (!controller.GetCachedImage(image) || image.IsEmpty)
            throw new IOException("PC 窗口未返回有效画面");
        if (image.Width > maxWidth && !image.TryResize(maxWidth, Math.Max(1, (int)Math.Round(image.Height * (double)maxWidth / image.Width))))
            throw new IOException("PC 画面缩放失败");

        const int cv8Uc3 = 16;
        if (!image.TryGetRawData(out var pixels, out var width, out var height, out var type)
            || type != cv8Uc3 || pixels == IntPtr.Zero || width <= 0 || height <= 0)
            throw new IOException("PC 截图未返回有效的 BGR24 画面");
        return ImageBytes.EncodeBgr24Bmp(pixels, width, height);
    }

    internal static bool HasVisiblePixels(byte[] bmp)
    {
        // EncodeBgr24Bmp writes a 54-byte header and zero-filled row padding.
        if (bmp.Length <= 54 || bmp[0] != 'B' || bmp[1] != 'M') return false;
        var (width, height) = ImageBytes.GetDimensions(bmp);
        long stride = (width * 3L + 3) & ~3L;
        return width > 0 && height > 0 && stride * height == bmp.Length - 54
            && bmp.AsSpan(54).ContainsAnyExcept((byte)0);
    }

    public void Dispose() => controller.Dispose();
}
