using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Tests.Views;
using MaaFramework.Binding;
using Xunit.Abstractions;

namespace HongxueCompanion.Tests.Services;

[Collection("Window capture")]
public sealed class GameWin32ControllerTests(ITestOutputHelper output)
{
    [Fact]
    public void OldSettingsDefaultToAutoAndMethodsRoundTripByName()
    {
        var old = JsonSerializer.Deserialize<GameConnectionSettings>("""{"Source":"Pc"}""")!;
        Assert.Equal(PcCaptureMethod.Auto, old.PcCaptureMethod);
        foreach (var method in Enum.GetValues<PcCaptureMethod>())
        {
            var settings = old with { PcCaptureMethod = method };
            var json = JsonSerializer.Serialize(settings);
            Assert.Contains($"\"PcCaptureMethod\":\"{method}\"", json);
            Assert.Equal(settings, JsonSerializer.Deserialize<GameConnectionSettings>(json));
        }
    }

    private static byte[] Frame(bool black = false)
    {
        using var bitmap = new Bitmap(5, 3, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        if (!black) bitmap.SetPixel(4, 0, Color.Blue);
        return ImageBytes.Encode(bitmap);
    }

    [Fact]
    public void RejectsBlackOrTruncatedFramesButAcceptsOneColoredPixel()
    {
        Assert.False(GameWin32Controller.HasVisiblePixels(Frame(black: true)));
        Assert.False(GameWin32Controller.HasVisiblePixels(Frame()[..^1]));
        Assert.True(GameWin32Controller.HasVisiblePixels(Frame()));
    }

    [Theory]
    [InlineData(PcCaptureMethod.Auto, Win32ScreencapMethod.FramePool)]
    [InlineData(PcCaptureMethod.FramePool, Win32ScreencapMethod.FramePool)]
    [InlineData(PcCaptureMethod.PrintWindow, Win32ScreencapMethod.PrintWindow)]
    public void ReusesControllerUntilWindowChangesAndMarksScanUncovered(PcCaptureMethod selected, Win32ScreencapMethod expected)
    {
        using var first = new TestWindow();
        using var next = new TestWindow();
        var hwnd = first.Handle;
        var frame = Frame();
        var captures = new List<(IntPtr Window, Win32ScreencapMethod Method, Stub Controller)>();
        using var capture = new ScreenCaptureService(new GameConnectionService(new() { PcCaptureMethod = selected },
            default, _ => [], findPcWindow: () => hwnd, connectWin32: (window, method) =>
            {
                var stub = new Stub(() => frame);
                captures.Add((window, method, stub));
                return stub;
            })) { MaxCaptureWidth = 720 };

        var scan = capture.CaptureScanFrame();
        Assert.Same(frame, scan.Image);
        Assert.True(scan.Uncovered);
        Assert.Same(frame, capture.CaptureCleanGameClient(hwnd));
        var initial = Assert.Single(captures);
        Assert.Equal((hwnd, expected), (initial.Window, initial.Method));
        Assert.Equal(720, initial.Controller.MaxWidth);
        Assert.Contains(expected.ToString(), capture.Connection.ConnectionStatus.CaptureDetails);
        hwnd = next.Handle;
        Assert.Same(frame, capture.CaptureScreen());
        Assert.Equal(2, captures.Count);
        Assert.Equal(hwnd, captures[1].Window);
        Assert.Equal(1, initial.Controller.Disposals);
        capture.Dispose();
        Assert.Equal(1, captures[1].Controller.Disposals);
        Assert.Null(capture.Connection.CapturePcWin32Screen(hwnd, 720));
    }

    [Fact]
    public void LogsModeChangesAndFallbackOnceUntilRecovery()
    {
        using var log = new DiagnosticLog();
        using var window = new TestWindow();
        var clock = new Clock();
        var frame = Frame();
        bool fail = false;
        var marker = Guid.NewGuid().ToString("N");
        using var connection = new GameConnectionService(new(), default, _ => [], clock: clock,
            connectWin32: (_, _) => new Stub(() => fail ? throw new IOException(marker) : frame));
        byte[]? Capture() => connection.CapturePcWin32Screen(window.Handle, 720);
        for (int i = 0; i < 20; i++) Assert.Same(frame, Capture());
        fail = true;
        for (int i = 0; i < 20; i++) Assert.Null(Capture());
        fail = false;
        clock.Seconds = 60;
        for (int i = 0; i < 20; i++) Assert.Same(frame, Capture());
        var lines = log.Lines;
        if (string.Join(Environment.NewLine, lines).Contains(marker)) Assert.Fail("Capture exception message was logged.");
        Assert.Collection(lines,
            line => Assert.EndsWith("[INFO ] [Win32Capture] Capture mode: FramePool", line),
            line => Assert.EndsWith("[WARN ] [Win32Capture] FramePool -> FramePool (retry): capture failed: IOException", line),
            line => Assert.EndsWith("[WARN ] [Win32Capture] FramePool -> Legacy (fallback): capture failed: IOException", line),
            line => Assert.EndsWith("[INFO ] [Win32Capture] Capture mode: Legacy", line),
            line => Assert.EndsWith("[INFO ] [Win32Capture] Capture mode: FramePool", line));
    }

    [Fact]
    public void FailedLinkRetriesOnceAndBlackFrameStartsOneMinuteCooldown()
    {
        using var window = new TestWindow();
        var clock = new Clock();
        var black = new Stub(() => Frame(black: true));
        var recovered = new Stub(() => Frame());
        int links = 0;
        using var connection = new GameConnectionService(new(), default, _ => [], clock: clock,
            connectWin32: (_, _) => ++links switch { 1 => null, 2 => black, _ => recovered });
        Assert.Null(connection.CapturePcWin32Screen(window.Handle, 720));
        Assert.Equal(1, black.Disposals);
        Assert.Contains("回退", connection.ConnectionStatus.CaptureDetails);
        clock.Seconds = 59;
        Assert.Null(connection.CapturePcWin32Screen(window.Handle, 720));
        Assert.Equal(2, links);
        clock.Seconds = 60;
        Assert.NotNull(connection.CapturePcWin32Screen(window.Handle, 720));
        Assert.Equal(3, links);
        Assert.Contains("ms", connection.ConnectionStatus.CaptureDetails);
    }

    [Fact]
    public void ExceptionReconnectsAndAutoSourceLossReleasesRecoveredController()
    {
        using var window = new TestWindow();
        var hwnd = window.Handle;
        var broken = new Stub(() => throw new IOException("capture failed"));
        var recovered = new Stub(() => Frame());
        int links = 0;
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Auto }, default,
            _ => [], findPcWindow: () => hwnd, findAutoEmulator: _ => null,
            connectWin32: (_, _) => ++links == 1 ? broken : recovered);
        connection.RefreshAutoSource();
        Assert.NotNull(connection.CapturePcWin32Screen(hwnd, 720));
        Assert.Equal(1, broken.Disposals);
        hwnd = IntPtr.Zero;
        connection.RefreshAutoSource(waitForDiscovery: true);
        Assert.Equal(1, recovered.Disposals);
    }

    [Fact]
    public void LegacyAndHiddenWindowsDoNotConnect()
    {
        using var window = new TestWindow();
        int links = 0;
        IGameWin32Controller? Connect(IntPtr hwnd, Win32ScreencapMethod method) { links++; return null; }
        using var legacy = new GameConnectionService(new() { PcCaptureMethod = PcCaptureMethod.Legacy },
            default, _ => [], connectWin32: Connect);
        Assert.Null(legacy.CapturePcWin32Screen(window.Handle, 720));
        using var hidden = new TestWindow(visible: false);
        using var pc = new GameConnectionService(new(), default, _ => [], connectWin32: Connect);
        Assert.Null(pc.CapturePcWin32Screen(hidden.Handle, 720));
        Assert.Equal(0, links);
    }

    [Fact]
    public async Task OwnedPopupFallsBackForFramePoolAndNativePrintWindowCapturesScaledClient()
    {
        var start = new ProcessStartInfo(Path.ChangeExtension(typeof(GameWin32ControllerTests).Assembly.Location, ".exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        start.ArgumentList.Add("--covered-client-fixture");
        using var child = Process.Start(start)!;
        var timeout = TimeSpan.FromSeconds(15);
        try
        {
            var hwnd = (IntPtr)long.Parse((await child.StandardOutput.ReadLineAsync().WaitAsync(timeout))!);
            var bounds = User32.GetClientRectScreen(hwnd)!.Value;
            await child.StandardInput.WriteLineAsync("100 150 200");
            Assert.Equal("painted", await child.StandardOutput.ReadLineAsync().WaitAsync(timeout));
            using var log = new DiagnosticLog();
            using var auto = new GameConnectionService();
            for (int i = 0; i < 5; i++) Assert.Null(auto.CapturePcWin32Screen(hwnd, 320));
            Assert.Contains("弹窗", auto.ConnectionStatus.CaptureDetails);
            Assert.Collection(log.Lines,
                line => Assert.EndsWith("[WARN ] [Win32Capture] FramePool -> Legacy (fallback): overlapping owned popup", line),
                line => Assert.EndsWith("[INFO ] [Win32Capture] Capture mode: Legacy", line));
            using var pc = new GameConnectionService(new() { PcCaptureMethod = PcCaptureMethod.PrintWindow },
                default, _ => [], findPcWindow: () => hwnd);
            using var capture = new ScreenCaptureService(pc) { MaxCaptureWidth = 320 };
            var scan = capture.CaptureScanFrame();
            Assert.EndsWith("[INFO ] [Win32Capture] Capture mode: PrintWindow", log.Lines.Last());
            output.WriteLine(pc.ConnectionStatus.CaptureDetails);
            Assert.True(scan.Uncovered, pc.ConnectionStatus.CaptureDetails);
            var (width, height) = ImageBytes.GetDimensions(scan.Image!);
            Assert.Equal((320, (int)Math.Round(bounds.Height * 320d / bounds.Width)), (width, height));
            var at = 54 + ((height - 1 - height / 2) * width + width / 2) * 3;
            Assert.Equal((200, 150, 100), ((int)scan.Image![at], (int)scan.Image[at + 1], (int)scan.Image[at + 2]));
            await child.StandardInput.WriteLineAsync("minimize");
            Assert.Equal("minimized", await child.StandardOutput.ReadLineAsync().WaitAsync(timeout));
            Assert.Null(capture.CaptureScreen());
            Assert.Null(capture.CaptureCleanGameClient(hwnd));
            Assert.True(User32.IsIconic(hwnd));
        }
        finally
        {
            child.StandardInput.Close();
            try { await child.WaitForExitAsync().WaitAsync(timeout); }
            catch (TimeoutException) { if (!child.HasExited) child.Kill(); throw; }
        }
    }

    private sealed class Clock : TimeProvider
    {
        public int Seconds { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }

    private sealed class Stub(Func<byte[]> read) : IGameWin32Controller
    {
        public int Disposals { get; private set; }
        public int MaxWidth { get; private set; }
        public byte[] Capture(int maxWidth) { MaxWidth = maxWidth; return read(); }
        public void Dispose() => Disposals++;
    }

    private sealed class TestWindow(bool visible = true) : IDisposable
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);

        public IntPtr Handle { get; } = CreateWindowEx(0x08000080, "STATIC", "", visible ? 0x90000000 : 0x80000000,
            -20000, -20000, 64, 36, default, default, default, default);
        public void Dispose() => DestroyWindow(Handle);
    }
}

[Collection("WPF")]
public sealed class WindowGameWin32ControllerTests(WpfTestHost ui)
{
    [Fact]
    public Task AutoConnectionShowsPcCaptureOptionsAcrossThemes() =>
        ui.RunAsync(EmulatorFixViewTests.VerifyAutoConnectionLayout, nameof(AutoConnectionShowsPcCaptureOptionsAcrossThemes));

    [Fact]
    public Task SelectorLoadsSavedMethodAndOnlyHidesForAdb() => ui.RunAsync(() =>
    {
        using var capture = new ScreenCaptureService(new GameConnectionService(new() { PcCaptureMethod = PcCaptureMethod.Legacy }));
        var dialog = new GameConnectionWindow(capture, new SettingsManager(Path.Combine(TestOutput.Directory, "pc-selector")));
        var selector = (ComboBox)dialog.FindName("PcCaptureSelector");
        var panel = (StackPanel)dialog.FindName("PcCaptureSettings");
        Assert.Equal(PcCaptureMethod.Legacy, selector.SelectedValue);
        Assert.Equal(4, selector.Items.Count);
        Assert.Equal(System.Windows.Visibility.Visible, panel.Visibility);
        selector.SelectedValue = PcCaptureMethod.PrintWindow;
        ((RadioButton)dialog.FindName("AdbMode")).IsChecked = true;
        Assert.Equal(System.Windows.Visibility.Collapsed, panel.Visibility);
        ((RadioButton)dialog.FindName("AutoMode")).IsChecked = true;
        Assert.Equal(System.Windows.Visibility.Visible, panel.Visibility);
        Assert.Equal(PcCaptureMethod.PrintWindow, selector.SelectedValue);
        dialog.Close();
    }, nameof(SelectorLoadsSavedMethodAndOnlyHidesForAdb));
}
