using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Services;
using Xunit.Abstractions;

namespace HongxueCompanion.Tests.Services;

[CollectionDefinition("Window capture", DisableParallelization = true)]
public sealed class WindowCaptureCollection;

[Collection("Window capture")]
public sealed class ScreenCaptureServiceTests(ITestOutputHelper output)
{
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int kind);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    [Fact]
    [Trait("Layer", "Benchmark")]
    public async Task CoveredClientReturnsEveryNewFrameWithoutRetainingCaptureResources()
    {
        var start = new ProcessStartInfo(Path.ChangeExtension(typeof(ScreenCaptureServiceTests).Assembly.Location, ".exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        start.ArgumentList.Add("--covered-client-fixture");
        using var child = Process.Start(start)!;
        var timeout = TimeSpan.FromSeconds(15);
        try
        {
            var target = (IntPtr)long.Parse((await child.StandardOutput.ReadLineAsync().WaitAsync(timeout))!);
            var bounds = User32.GetClientRectScreen(target)!.Value;
            Assert.False(ScreenCaptureService.IsUncoveredGameClient(target, bounds));
            Assert.False(HongxueCompanion.App.App.CanShowGameOverlay(target, bounds, target, default, default, false, out var cover));
            Assert.NotEqual(IntPtr.Zero, cover);
            using var capture = new ScreenCaptureService();
            using var process = Process.GetCurrentProcess();

            (long Private, long Working, long Managed, int Handles, int Gdi, int User) Sample()
            {
                process.Refresh();
                return (process.PrivateMemorySize64, process.WorkingSet64, GC.GetTotalMemory(false),
                    process.HandleCount, GetGuiResources(process.Handle, 0), GetGuiResources(process.Handle, 1));
            }

            var warm = Sample();
            for (int i = 0; i <= 100; i++)
            {
                var color = Color.FromRgb((byte)(32 + i * 37 % 190), (byte)(32 + i * 73 % 190), (byte)(32 + i * 97 % 190));
                await child.StandardInput.WriteLineAsync($"{color.R} {color.G} {color.B}");
                Assert.Equal("painted", await child.StandardOutput.ReadLineAsync().WaitAsync(timeout));
                var bmp = Assert.IsType<byte[]>(capture.CaptureCleanGameClient(target));
                var (w, h) = ImageBytes.GetDimensions(bmp);
                Assert.Equal((bounds.Width, bounds.Height), (w, h));
                int at = 54 + (h - 1 - h / 2) * ((w * 3 + 3) & ~3) + w / 2 * 3;
                Assert.Equal((color.B, color.G, color.R), (bmp[at], bmp[at + 1], bmp[at + 2]));
                if (i % 25 != 0) continue;

                // Compare retained resources at equivalent GC boundaries. The production heartbeat uses live heap size.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var sample = Sample();
                output.WriteLine($"#{i} private, working set, GC, handles, GDI, USER = {sample}");
                if (i == 25) warm = sample;
                if (i <= 25) continue;
                Assert.True(sample.Private <= warm.Private + (48L << 20), $"Private bytes: {warm} -> {sample}");
                Assert.True(sample.Working <= warm.Working + (48L << 20), $"Working set: {warm} -> {sample}");
                Assert.True(sample.Managed <= warm.Managed + (16L << 20), $"Managed bytes: {warm} -> {sample}");
                Assert.True(sample.Handles <= warm.Handles + 12, $"Handles: {warm} -> {sample}");
                Assert.True(sample.Gdi <= warm.Gdi + 2 && sample.User <= warm.User + 2, $"GUI handles: {warm} -> {sample}");
            }
            User32.SetWindowBounds(target, new RECT { Left = 20, Top = 20, Right = 660, Bottom = 380 });
            Assert.Equal((640, 360), ImageBytes.GetDimensions(capture.CaptureRosterWindow(target)!));
            await child.StandardInput.WriteLineAsync("minimize");
            Assert.Equal("minimized", await child.StandardOutput.ReadLineAsync().WaitAsync(timeout));
            Assert.Null(capture.CaptureRosterWindow(target));
        }
        finally
        {
            child.StandardInput.Close();
            try { await child.WaitForExitAsync().WaitAsync(timeout); }
            catch (TimeoutException) { if (!child.HasExited) child.Kill(); throw; }
        }
        Assert.Equal(0, child.ExitCode);
    }

    internal static int RunFixture()
    {
        var target = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, Background = Brushes.White, Width = 640, Height = 360 };
        target.Show();
        var hwnd = new WindowInteropHelper(target).Handle;
        // Hosted CI desktops may be smaller than the 1080p stress fixture.
        User32.SetWindowBounds(hwnd, new RECT { Right = Math.Min(1920, GetSystemMetrics(0)), Bottom = Math.Min(1080, GetSystemMetrics(1)) });
        User32.SetWindowLayer(hwnd, (IntPtr)1);
        var cover = new Window { Owner = target, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Background = Brushes.Black, Width = 64, Height = 64 };
        cover.Show();
        var bounds = User32.GetClientRectScreen(hwnd)!.Value;
        int x = bounds.Left + bounds.Width / 2, y = bounds.Top + bounds.Height / 2;
        User32.SetWindowBounds(new WindowInteropHelper(cover).Handle,
            new RECT { Left = x - 32, Top = y - 32, Right = x + 32, Bottom = y + 32 });
        var ui = target.Dispatcher;
        // Keep the renderer and its lazy WPF resources out of the process being measured.
        var commands = Task.Run(async () =>
        {
            try
            {
                Console.WriteLine(hwnd.ToInt64());
                while (Console.ReadLine() is { } line)
                {
                    if (line == "minimize")
                    {
                        await ui.InvokeAsync(() => target.WindowState = WindowState.Minimized);
                        Console.WriteLine("minimized");
                        continue;
                    }
                    var rgb = line.Split(' ').Select(byte.Parse).ToArray();
                    await ui.InvokeAsync(() => target.Background = new SolidColorBrush(Color.FromRgb(rgb[0], rgb[1], rgb[2])));
                    await ui.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    DwmFlush();
                    Console.WriteLine("painted");
                }
            }
            finally { ui.BeginInvokeShutdown(DispatcherPriority.Normal); }
        });
        Dispatcher.Run();
        commands.GetAwaiter().GetResult();
        return 0;
    }
}
