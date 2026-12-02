using System.Drawing;
using HongxueCompanion.Core.Interop;

namespace HongxueCompanion.Core.Services;

/// <summary>Scrolls at the specified point in the foreground game window.</summary>
public sealed class MaaScrollService
{
    public bool TryScrollAtWindowCenter(IntPtr hwnd, int dy) => TryScrollAtPoint(hwnd, dy, null);

    internal bool TryScrollAtPoint(IntPtr hwnd, int dy, Point? client, int pulses = 1)
    {
        if (hwnd == IntPtr.Zero || !User32.IsWindow(hwnd)) return false;
        if (!client.HasValue && User32.GetForegroundWindow() != hwnd) User32.SetForegroundWindow(hwnd);
        if (User32.GetClientRectScreen(hwnd) is not { } rect) return false;
        var point = client ?? new Point(rect.Width / 2, rect.Height / 2);
        if (point.X < 0 || point.Y < 0 || point.X >= rect.Width || point.Y >= rect.Height) return false;
        var target = new Point(rect.Left + point.X, rect.Top + point.Y);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var sent = Dispatch(hwnd, target, dy, pulses,
            User32.CheckClickTarget,
            () => User32.GetCursorPos(out var p) ? new Point(p.X, p.Y) : null,
            p => User32.SetCursorPos(p.X, p.Y),
            (delta, count) =>
            {
                if (!User32.SendMouseWheel(delta, count)) return false;
                // Keep the pointer over the panel for a game frame. The caller waits for the resulting scroll to settle.
                Thread.Sleep(35);
                return true;
            });
        AppLogger.Info("InformationScroll", $"PC wheel dy={dy}, pulses={pulses}, sent={sent}, elapsed={timer.ElapsedMilliseconds}ms");
        return sent;
    }

    internal static bool Dispatch(IntPtr window, Point target, int delta, int pulses,
        Func<IntPtr, int, int, ClickResult> check, Func<Point?> cursor,
        Func<Point, bool> move, Func<int, int, bool> sendWheel)
    {
        if (check(window, target.X, target.Y) != ClickResult.Sent ||
            cursor() is not { } previous || !move(target)) return false;
        try
        {
            return check(window, target.X, target.Y) == ClickResult.Sent && cursor() == target && sendWheel(delta, pulses);
        }
        finally
        {
            if (cursor() == target) move(previous);
        }
    }
}
