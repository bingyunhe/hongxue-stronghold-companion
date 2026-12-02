using System.Diagnostics;
using HongxueCompanion.Core.Models;
using MaaFramework.Binding;
using MaaFramework.Binding.Buffers;

namespace HongxueCompanion.Core.Services;

internal sealed record AdbCaptureFrame(byte[]? Bytes, int Width, int Height, long ElapsedMs);

internal interface IGameAdbController : IDisposable
{
    AdbCaptureFrame Capture(int maxWidth);
    bool Swipe(int x1, int y1, int x2, int y2, int duration);
}

internal sealed class GameAdbController(MaaAdbController controller) : IGameAdbController
{
    private const int Cv8Uc3 = 16;

    internal static AdbScreencapMethods ChooseScreencapMethods(AdbGameDisplay display,
        EmulatorCaptureConfig? config, bool forceEncode = false)
    {
        if (config is not null) return AdbScreencapMethods.EmulatorExtras;
        return display.DisplayId == 0 && !forceEncode
            ? AdbScreencapMethods.Default & ~AdbScreencapMethods.EmulatorExtras
            : AdbScreencapMethods.Encode;
    }

    public static GameAdbController? TryConnect(GameConnectionSettings settings, AdbGameDisplay display,
        EmulatorCaptureConfig? config, AdbInputMethods input, AdbScreencapMethods screencap)
    {
        var candidate = new MaaAdbController(settings.AdbPath, settings.AdbSerial,
            screencap, input, AdbGameScreens.ControllerConfig(display, config),
            agentPath: Path.Combine(AppContext.BaseDirectory, "MaaAgentBinary"), link: LinkOption.None);
        try
        {
            if (candidate.LinkStart().Wait() != MaaJobStatus.Succeeded)
            {
                candidate.Dispose();
                return null;
            }
            candidate.SetOption_ScreenshotUseRawSize(true);
            return new(candidate);
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
    }

    public AdbCaptureFrame Capture(int maxWidth)
    {
        var watch = Stopwatch.StartNew();
        if (controller.Screencap().Wait() != MaaJobStatus.Succeeded)
            throw new IOException("ADB 截图失败，请检查模拟器与连接地址");
        using var image = new MaaImageBuffer();
        if (!controller.GetCachedImage(image) || image.IsEmpty)
            throw new IOException("ADB 未返回有效画面");
        var (width, height) = (image.Width, image.Height);
        if (!WindowGeometry.IsSupportedGameAspectRatio(width, height))
            return new(null, width, height, watch.ElapsedMilliseconds);
        if (width > maxWidth && !image.TryResize(maxWidth, (int)Math.Round(height * (double)maxWidth / width)))
            throw new IOException("ADB 画面缩放失败");
        var bytes = EncodeFrame(image);
        return new(bytes, width, height, watch.ElapsedMilliseconds);
    }

    internal static byte[] EncodeFrame(MaaImageBuffer image)
    {
        if (image.TryGetRawData(out var rawData, out var width, out var height, out var type) &&
            type == Cv8Uc3 && rawData != IntPtr.Zero && width > 0 && height > 0)
            return ImageBytes.EncodeBgr24Bmp(rawData, width, height);

        if (!image.TryGetEncodedData(out byte[]? encoded) || encoded is null)
            throw new IOException("ADB 画面编码失败");
        return encoded;
    }

    public bool Swipe(int x1, int y1, int x2, int y2, int duration)
        => controller.Swipe(x1, y1, x2, y2, duration).Wait() == MaaJobStatus.Succeeded;

    public void Dispose() => controller.Dispose();
}
