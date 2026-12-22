// Modified for ASP Assistant Regulation on 2026-11-11; see NOTICE.
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using HongxueCompanion.Core.Interop;
using System.Runtime.InteropServices;
using System.Text;

namespace HongxueCompanion.Core.Services;

public class ScreenCaptureService : IDisposable
{
    public void Dispose() => Connection.Dispose();

    private GameConnectionService _connection;
    private int _reportedForegroundMismatch;

    public ScreenCaptureService(GameConnectionService? connection = null)
        => _connection = connection ?? new GameConnectionService();

    public GameConnectionService Connection => Volatile.Read(ref _connection);

    public void SetConnection(GameConnectionService connection)
    {
        var previous = Interlocked.Exchange(ref _connection, connection);
        previous.Dispose();
    }

    /// <summary>
    /// Maximum capture width in pixels. Screenshots wider than this are scaled down
    /// proportionally before PNG encoding, reducing both encode time and all
    /// downstream MAA decode/processing costs. Has no effect on windows narrower than this.
    /// </summary>
    public int MaxCaptureWidth { get; init; } = 1920;

    /// <summary>
    /// Captures the Arknights game window by reading pixels directly from the screen
    /// via BitBlt (Graphics.CopyFromScreen). This works with hardware-accelerated
    /// renderers (DirectX/Vulkan) that do not honour PrintWindow/GDI capture.
    /// Requires the window to be visible and not fully occluded.
    /// Returns PNG bytes, or null if the window is not found.
    /// </summary>
    public byte[]? CaptureScreen() => CaptureScreen(false, out _);

    public (byte[]? Image, bool Uncovered) CaptureScanFrame()
    {
        var image = CaptureScreen(true, out var uncovered);
        return (image, uncovered);
    }

    private byte[]? CaptureScreen(bool checkCover, out bool uncovered)
    {
        uncovered = false;
        var connection = Connection;
        connection.RefreshAutoSource();
        if (connection.IsAdb) return connection.CaptureAdbScreen(MaxCaptureWidth);
        if (connection.ActiveSource is null) return null;
        return CaptureDesktopScreen(connection, checkCover, out uncovered);
    }

    public byte[]? CaptureRosterWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd) ||
            User32.GetClientRectScreen(hwnd) is not { Width: > 0, Height: > 0 } before) return null;

        using var raw = new Bitmap(before.Width, before.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(raw))
        {
            var dc = graphics.GetHdc();
            try
            {
                const uint clientOnly = 1;
                if (!User32.PrintWindow(hwnd, dc, clientOnly | User32.PW_RENDERFULLCONTENT)) return null;
            }
            finally { graphics.ReleaseHdc(dc); }
        }
        if (User32.IsIconic(hwnd) || !User32.IsWindowVisible(hwnd) ||
            User32.GetClientRectScreen(hwnd) is not { } after ||
            after.Width != before.Width || after.Height != before.Height) return null;

        byte[] bmp;
        if (raw.Width <= MaxCaptureWidth) bmp = ImageBytes.Encode(raw);
        else
        {
            using var scaled = new Bitmap(raw, MaxCaptureWidth, (int)((long)raw.Height * MaxCaptureWidth / raw.Width));
            bmp = ImageBytes.Encode(scaled);
        }
        return bmp.AsSpan(54).ContainsAnyExcept((byte)0) ? bmp : null;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out int value, uint size);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(User32.POINT point, uint flags);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int GetFrameBounds(IntPtr window, uint attribute, out RECT bounds, uint size);

    [DllImport("user32.dll")]
    private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint color, out byte alpha, out uint flags);

    public static bool IsUncoveredGameClient(IntPtr game, RECT bounds, IntPtr overlay = default, IntPtr panel = default,
        bool ignoreClickThrough = false) =>
        IsUncoveredGameClient(game, bounds, overlay, panel, ignoreClickThrough, out _);

    public static bool IsUncoveredGameClient(IntPtr game, RECT bounds, IntPtr overlay, IntPtr panel,
        bool ignoreClickThrough, out IntPtr coveringWindow)
    {
        coveringWindow = IntPtr.Zero;
        if (!User32.IsWindowVisible(game) || User32.IsIconic(game) || bounds.Width <= 0 || bounds.Height <= 0)
            return false;
        var monitor = MonitorFromPoint(new() { X = bounds.Left, Y = bounds.Top }, 0);
        if (monitor == IntPtr.Zero || monitor != MonitorFromPoint(new() { X = bounds.Right - 1, Y = bounds.Bottom - 1 }, 0))
            return false;
        var client = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        const uint previousWindow = 3, cloakedAttribute = 14;
        var seen = new HashSet<IntPtr>();
        for (var window = User32.GetWindow(game, previousWindow); window != IntPtr.Zero; window = User32.GetWindow(window, previousWindow))
        {
            if (!seen.Add(window)) return false; // Z order changed during enumeration.
            if (window == overlay || window == panel) continue;
            if (!User32.IsWindowVisible(window) || User32.IsIconic(window)) continue;
            // Click-through layers can still draw pixels in a desktop capture.
            if (ignoreClickThrough && (User32.GetWindowLong(window, User32.GWL_EXSTYLE) & User32.WS_EX_TRANSPARENT) != 0)
                continue;
            if (ignoreClickThrough && User32.GetWindowThreadProcessId(window, out var pid) != 0 && pid == Environment.ProcessId)
                continue;
            if (GetFrameBounds(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var rect, 16) != 0 &&
                !User32.GetWindowRect(window, out rect)) return false;
            if (!client.IntersectsWith(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom))) continue;
            if (DwmGetWindowAttribute(window, cloakedAttribute, out var cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            if (GetLayeredWindowAttributes(window, out _, out var alpha, out var flags) &&
                (flags & 2 /* LWA_ALPHA */) != 0 && alpha == 0) continue;
            coveringWindow = window;
            return false;
        }
        return true;
    }

    public static string DescribeCoveringWindow(IntPtr window)
    {
        var buffer = new StringBuilder(256);
        var windowClass = User32.GetClassName(window, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "unknown";
        if (windowClass.IndexOfAny(['\\', '/', '\r', '\n']) >= 0) windowClass = "unknown";
        if (User32.GetWindowThreadProcessId(window, out var pid) == 0 || pid == 0) return windowClass;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return $"{process.ProcessName} ({windowClass})";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return windowClass;
        }
    }

    internal byte[]? CaptureUncoveredGameClient(IntPtr game)
    {
        if (User32.GetClientRectScreen(game) is not { } bounds || !IsUncoveredGameClient(game, bounds)) return null;
        using var raw = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(raw);
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, raw.Size);
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
        if (User32.GetClientRectScreen(game) is not { } after || !bounds.Equals(after) ||
            !IsUncoveredGameClient(game, after)) return null;
        if (raw.Width <= MaxCaptureWidth) return ImageBytes.Encode(raw);
        using var scaled = new Bitmap(raw, MaxCaptureWidth, (int)((long)raw.Height * MaxCaptureWidth / raw.Width));
        return ImageBytes.Encode(scaled);
    }

    public byte[]? CaptureCleanGameClient(IntPtr game) => CaptureUncoveredGameClient(game) ?? CaptureRosterWindow(game);

    public byte[]? CaptureBoardWindow(GameConnectionService connection)
    {
        var game = connection.FindGameWindow();
        bool Eligible()
        {
            var foreground = User32.GetForegroundWindow();
            User32.GetWindowThreadProcessId(foreground, out var pid);
            return ReferenceEquals(Connection, connection) && game != IntPtr.Zero && !connection.IsAdb &&
                (foreground == game || pid == Environment.ProcessId);
        }
        if (!Eligible()) return null;
        var frame = CaptureCleanGameClient(game);
        return frame != null && Eligible() && connection.FindGameWindow() == game ? frame : null;
    }

    public byte[]? CaptureEnemyPanelFrame()
    {
        var connection = Connection;
        var hwnd = connection.FindGameWindow();
        if (connection.IsAdb || hwnd == IntPtr.Zero || User32.GetForegroundWindow() != hwnd ||
            User32.IsIconic(hwnd) || User32.GetClientRectScreen(hwnd) is not { } bounds) return null;
        var size = new Size(bounds.Width, bounds.Height);
        var area = RoundEnemyReader.ProbeArea(size);
        if (area.Width <= 0 || area.Height <= 0) return null;
        try
        {
            using var strip = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(strip))
                graphics.CopyFromScreen(bounds.Left + area.X, bounds.Top + area.Y, 0, 0, area.Size);
            if (!RoundEnemyReader.ProbeVisible(strip, size)) return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The window can disappear between the foreground check and CopyFromScreen.
            return null;
        }
        return CaptureDesktopScreen(connection, false, out _);
    }

    private byte[]? CaptureDesktopScreen(GameConnectionService connection, bool checkCover, out bool uncovered)
    {
        uncovered = false;
        var hwnd = connection.FindGameWindow();
        if (connection.IsAdb) return null;
        if (hwnd == IntPtr.Zero)
        {
            AppLogger.Warn("ScreenCapture", "Arknights window not found");
            return null;
        }

        // Skip minimized windows: ClientToScreen returns (-32000,-32000) for them,
        // which causes CopyFromScreen to throw Win32Exception(6) ERROR_INVALID_HANDLE.
        if (User32.IsIconic(hwnd))
        {
            AppLogger.Warn("ScreenCapture", "Arknights window is minimized — skipping capture");
            return null;
        }

        // CopyFromScreen cannot see through another application's foreground window.
        var foreground = User32.GetForegroundWindow();
        if (foreground != hwnd)
        {
            if (Interlocked.Exchange(ref _reportedForegroundMismatch, 1) == 0)
                AppLogger.Warn("ScreenCapture", $"Foreground mismatch: game=0x{hwnd.ToInt64():X}, foreground=0x{foreground.ToInt64():X}");
            return null;
        }
        Interlocked.Exchange(ref _reportedForegroundMismatch, 0);

        var screenRect = User32.GetClientRectScreen(hwnd);
        if (screenRect == null)
        {
            AppLogger.Warn("ScreenCapture", "GetClientRectScreen returned null");
            return null;
        }

        var rect = screenRect.Value;
        int captureWidth  = rect.Width;
        int captureHeight = rect.Height;
        if (captureWidth <= 0 || captureHeight <= 0)
        {
            AppLogger.Warn("ScreenCapture", $"Invalid client rect size: {captureWidth}x{captureHeight}");
            return null;
        }

        try
        {
            // Capture at native resolution.
            using var raw = new Bitmap(captureWidth, captureHeight, PixelFormat.Format24bppRgb);
            bool clearBefore = checkCover && IsUncoveredGameClient(hwnd, rect);
            using (var g = Graphics.FromImage(raw))
                g.CopyFromScreen(rect.Left, rect.Top, 0, 0,
                    new System.Drawing.Size(captureWidth, captureHeight));

            // Reject a frame captured while the user switched apps or resized the game.
            var after = User32.GetClientRectScreen(hwnd);
            if (User32.GetForegroundWindow() != hwnd || after is null
                || after.Value.Left != rect.Left || after.Value.Top != rect.Top
                || after.Value.Width != rect.Width || after.Value.Height != rect.Height)
            {
                AppLogger.Warn("ScreenCapture", "Capture invalidated because foreground or client rect changed during capture");
                return null;
            }

            uncovered = clearBefore && IsUncoveredGameClient(hwnd, rect);
            // Downscale wide windows to reduce the frame size and recognition work.
            Bitmap output = raw;
            bool scaled = captureWidth > MaxCaptureWidth;
            if (scaled)
            {
                float scale = (float)MaxCaptureWidth / captureWidth;
                int scaledW = MaxCaptureWidth;
                int scaledH = (int)(captureHeight * scale);
                var resized = new Bitmap(scaledW, scaledH, PixelFormat.Format24bppRgb);
                using var gr = Graphics.FromImage(resized);
                gr.InterpolationMode = InterpolationMode.Bilinear;
                gr.DrawImage(raw, 0, 0, scaledW, scaledH);
                output = resized;
            }

            try
            {
                var bmp = ImageBytes.Encode(output);
                AppLogger.Info("ScreenCapture", $"Captured {captureWidth}x{captureHeight} ({bmp.Length} bytes)");
                return bmp;
            }
            finally
            {
                if (scaled) output.Dispose();
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // Window state changed between the geometry query and the capture
            // (e.g. minimized mid-capture). Treat as no screenshot available.
            AppLogger.Warn("ScreenCapture", $"Win32Exception during capture (code={ex.NativeErrorCode}): {ex.Message}");
            return null;
        }
    }
}
