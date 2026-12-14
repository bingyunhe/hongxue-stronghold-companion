using System.Drawing;
using HongxueCompanion.Core.Interop;

namespace HongxueCompanion.Core.Services;

/// <summary>Scrolls at the specified point in the foreground game window.</summary>
public sealed class MaaScrollService
{
    public bool TryScrollAtWindowCenter(IntPtr hwnd, int dy) => TryScrollAtPoint(hwnd, dy, null);

    public bool TryScrollAtPoint(IntPtr hwnd, int dy, Point? client, int pulses = 1)
    {
        bool Reject(string reason)
        {
            AppLogger.Info("InformationScroll", $"PC wheel dy={dy}, skipped={reason}");
            return false;
        }
        if (hwnd == IntPtr.Zero || !User32.IsWindow(hwnd)) return Reject("MissingWindow");
        if (User32.GetClientRectScreen(hwnd) is not { } rect) return Reject("MissingClientBounds");
        var point = client ?? new Point(rect.Width / 2, rect.Height / 2);
        if (point.X < 0 || point.Y < 0 || point.X >= rect.Width || point.Y >= rect.Height) return Reject("OutsideClient");
        var target = new Point(rect.Left + point.X, rect.Top + point.Y);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        IntPtr hit = IntPtr.Zero;
        var result = Dispatch(hwnd, target, dy, pulses,
            (window, x, y) => User32.CheckClickTarget(window, x, y, out hit),
            () => User32.GetCursorPos(out var p) ? new Point(p.X, p.Y) : null,
            p => User32.SetCursorPos(p.X, p.Y),
            (delta, count) =>
            {
                if (!User32.SendMouseWheel(delta, count)) return false;
                // Keep the pointer over the panel for a game frame. The caller waits for the resulting scroll to settle.
                Thread.Sleep(35);
                return true;
            });
        string cover = "";
        if (result == ClickResult.Covered)
        {
            var windowClass = new System.Text.StringBuilder(256);
            User32.GetClassName(hit, windowClass, windowClass.Capacity);
            User32.GetWindowThreadProcessId(hit, out var pid);
            cover = $", hit=0x{hit:X}, class={windowClass}, pid={pid}";
        }
        AppLogger.Info("InformationScroll", $"PC wheel dy={dy}, pulses={pulses}, result={result}{cover}, elapsed={timer.ElapsedMilliseconds}ms");
        return result == ClickResult.Sent;
    }

    internal static ClickResult Dispatch(IntPtr window, Point target, int delta, int pulses,
        Func<IntPtr, int, int, ClickResult> check, Func<Point?> cursor,
        Func<Point, bool> move, Func<int, int, bool> sendWheel)
    {
        var ready = check(window, target.X, target.Y);
        if (ready != ClickResult.Sent) return ready;
        if (cursor() is not { } previous) return ClickResult.CursorUnavailable;
        if (!move(target)) return ClickResult.CursorMoveRejected;
        try
        {
            ready = check(window, target.X, target.Y);
            if (ready != ClickResult.Sent) return ready;
            if (cursor() is not { } current) return ClickResult.CursorUnavailable;
            if (current != target) return ClickResult.TargetChanged;
            return sendWheel(delta, pulses) ? ClickResult.Sent : ClickResult.WheelRejected;
        }
        finally
        {
            if (cursor() == target && !move(previous))
                AppLogger.Warn("InformationScroll", "wheel cursor restore rejected");
        }
    }
}
