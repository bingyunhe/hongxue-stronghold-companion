using System.Diagnostics;
using System.Runtime.InteropServices;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed class GameWindowLookupTests
{
    private const string UnityClass = "UnityWndClass";
    private const string GameTitle = "明日方舟";
    private static readonly WindowProcedure DefaultProcedure = DefWindowProc;

    [Fact]
    public async Task PcLookupRequiresBothUnityClassAndArknightsTitle()
    {
        var start = new ProcessStartInfo(Path.ChangeExtension(typeof(GameWindowLookupTests).Assembly.Location, ".exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("--game-window-lookup-probe");
        using var probe = Process.Start(start)!;
        var error = probe.StandardError.ReadToEndAsync();
        try { await probe.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException)
        {
            if (!probe.HasExited) probe.Kill();
            throw;
        }
        Assert.True(probe.ExitCode == 0, await error);
    }

    internal static int RunProbe()
    {
        try
        {
            const uint desktopAccess = 0x0001 | 0x0002 | 0x0080; // Read objects, create windows, write objects.
            // CreateDesktop assigns this thread without activating the desktop.
            // Process exit releases the desktop even if Win32 keeps it as the probe's initial desktop.
            Check(CreateDesktop($"HongxueLookup-{Guid.NewGuid():N}", null, 0, 0, desktopAccess, 0) != 0, nameof(CreateDesktop));
            VerifyOnTestDesktop();
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void VerifyOnTestDesktop()
    {
        var windows = new List<nint>();
        var windowClass = new WindowClass { Instance = GetModuleHandle(null), Name = UnityClass, Procedure = DefaultProcedure };
        Check(RegisterClass(in windowClass) != 0, nameof(RegisterClass));
        try
        {
            nint Create(string @class, string title, int width, int height)
            {
                const uint popup = 0x80000000;
                var handle = CreateWindowEx(0, @class, title, popup, 0, 0, width, height, 0, 0, windowClass.Instance, 0);
                Check(handle != 0, nameof(CreateWindowEx));
                windows.Add(handle);
                return handle;
            }

            var launcher = Create("Static", GameTitle, 0, 0);
            Assert.True(User32.GetClientRectScreen(launcher) is { Width: 0, Height: 0 });
            Assert.Equal(launcher, User32.FindWindow(null, GameTitle));
            Create(UnityClass, "另一个 Unity 窗口", 1280, 720);
            Assert.Equal(nint.Zero, User32.FindArknightsWindow());

            var game = Create(UnityClass, GameTitle, 1280, 720);
            Assert.Equal(game, User32.FindArknightsWindow());
            using var connection = new GameConnectionService(new());
            Assert.Equal(game, connection.FindGameWindow());
        }
        finally
        {
            foreach (var window in windows) DestroyWindow(window);
            UnregisterClass(UnityClass, windowClass.Instance);
        }
    }

    private static void Check(bool success, string call)
        => Assert.True(success, $"{call} failed with Win32 error {Marshal.GetLastPInvokeError()}");

    private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public WindowProcedure Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string Name;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktop(string name, string? device, nint mode, uint flags, uint access, nint attributes);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(in WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClass(string name, nint instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string @class, string name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);
}
