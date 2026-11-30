// Modified for ASP Assistant Arknights on 2026-11-11; see NOTICE.
using ASPAssistant.Core.Data;
using ASPAssistant.Core.Interop;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;
using FluentAssertions;
using MaaFramework.Binding;
using System.Text.Json;

namespace ASPAssistant.Tests.Services;

[Collection("Native OCR")]
public sealed class GameConnectionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"asp_connection_{Guid.NewGuid():N}");

    [Fact]
    public async Task MissingSettingsPreservePcCaptureDefault()
    {
        var settings = await new SettingsManager(_directory).LoadGameConnectionAsync();
        using var connection = new GameConnectionService(settings);
        connection.IsAdb.Should().BeFalse();
        connection.Settings.Source.Should().Be(GameCaptureSource.Pc);
        settings.PreferMuMuEnhancedCapture.Should().BeFalse();
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Pc);
    }

    [Fact]
    public async Task AdbSettingsRoundTripWithoutPersistingWindowHandles()
    {
        var manager = new SettingsManager(_directory);
        var expected = new GameConnectionSettings
        {
            Source = GameCaptureSource.Adb,
            AdbPath = @"C:\模拟器\shell\adb.exe",
            AdbSerial = "127.0.0.1:16384",
            WindowTitle = "MuMu 自定义窗口",
            PreferMuMuEnhancedCapture = true,
        };
        await manager.SaveGameConnectionAsync(expected);
        (await manager.LoadGameConnectionAsync()).Should().Be(expected);
        File.Exists(Path.Combine(_directory, "game-connection.json.tmp")).Should().BeFalse();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{broken")]
    [InlineData("{\"Source\":\"Unknown\"}")]
    [InlineData("{\"Source\":99}")]
    [InlineData("{\"AdbPath\":null}")]
    public async Task InvalidSettingsFallBackToPc(string json)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "game-connection.json"), json);
        (await new SettingsManager(_directory).LoadGameConnectionAsync()).Source.Should().Be(GameCaptureSource.Pc);
    }

    [Fact]
    public async Task ConcurrentSavesLeaveOneCompleteConfiguration()
    {
        var manager = new SettingsManager(_directory);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => manager.SaveGameConnectionAsync(
            new() { Source = GameCaptureSource.Adb, AdbSerial = $"device-{i}" })));
        (await manager.LoadGameConnectionAsync()).AdbSerial.Should().StartWith("device-");
    }

    [Fact]
    public void InvalidAdbPathReturnsNoFrameAndRetriesWithoutThrowing()
    {
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb,
            AdbPath = Path.Combine(_directory, "missing-adb.exe"), AdbSerial = "offline" });
        var capture = new ScreenCaptureService(connection);
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Connecting);
        capture.CaptureScreen().Should().BeNull();
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Failed);
        connection.Status.Should().Contain("adb.exe");
        capture.CaptureScreen().Should().BeNull();
    }

    [Fact]
    public void ReplacingConnectionDisposesPreviousCaptureSource()
    {
        using var previous = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var capture = new ScreenCaptureService(previous);
        using var next = new GameConnectionService();
        capture.SetConnection(next);
        capture.Connection.Should().BeSameAs(next);
        previous.CaptureAdbScreen(1920).Should().BeNull();
    }

    [Theory]
    [InlineData("nx_device/15.0/shell/sdk")]
    [InlineData("nx_device/12.0/shell/sdk")]
    [InlineData("nx_main/sdk")]
    [InlineData("shell/sdk")]
    public void MuMuDiscoveryAcceptsSdkGenerations(string folder)
    {
        var sdk = Directory.CreateDirectory(Path.Combine(_directory, folder)).FullName;
        var library = Path.Combine(sdk, "external_renderer_ipc.dll");
        File.WriteAllBytes(library, []);
        var device = MuMuDevice(_directory);
        var other = MuMuDevice(Path.Combine(_directory, "other"));
        var config = EmulatorDiscovery.ResolveMuMuCaptureConfig([device, other], device.AdbPath, device.AdbSerial, out var reason);
        config.Should().Be(new MuMuCaptureConfig(_directory, 2, library));
        reason.Should().BeEmpty();
    }

    [Fact]
    public void MuMuDiscoveryRejectsMissingInvalidAndAmbiguousMetadata()
    {
        Directory.CreateDirectory(_directory);
        var missing = MuMuDevice(_directory);
        EmulatorDiscovery.ResolveMuMuCaptureConfig([missing], missing.AdbPath, missing.AdbSerial, out var reason).Should().BeNull();
        reason.Should().Contain("未找到");
        var invalid = MuMuDevice(_directory, @"relative\external_renderer_ipc.dll");
        EmulatorDiscovery.ResolveMuMuCaptureConfig([invalid], invalid.AdbPath, invalid.AdbSerial, out reason).Should().BeNull();
        reason.Should().Contain("无效");
        EmulatorDiscovery.ResolveMuMuCaptureConfig([missing, missing], missing.AdbPath, missing.AdbSerial, out reason).Should().BeNull();
        reason.Should().Contain("唯一");

        var absent = MuMuDevice(Path.Combine(_directory, "not-installed"));
        EmulatorDiscovery.ResolveMuMuCaptureConfig([absent], absent.AdbPath, absent.AdbSerial, out reason).Should().BeNull();
        reason.Should().Contain("安装路径");
    }

    [Fact]
    public void ExplicitMuMuLibraryAndNewestDiscoveredSdkTakePrecedence()
    {
        var device = MuMuDevice(_directory);
        var legacy = Directory.CreateDirectory(Path.Combine(_directory, "nx_main/sdk")).FullName;
        File.WriteAllBytes(Path.Combine(legacy, "external_renderer_ipc.dll"), []);
        var newest = Directory.CreateDirectory(Path.Combine(_directory, "nx_device/15.0/shell/sdk")).FullName;
        var modern = Path.Combine(newest, "external_renderer_ipc.dll");
        File.WriteAllBytes(modern, []);
        EmulatorDiscovery.ResolveMuMuCaptureConfig([device], device.AdbPath, device.AdbSerial, out _)!.LibraryPath.Should().Be(modern);
        var custom = Path.Combine(_directory, "custom-capture.dll");
        File.WriteAllBytes(custom, []);
        device = MuMuDevice(_directory, custom);
        EmulatorDiscovery.ResolveMuMuCaptureConfig([device], device.AdbPath, device.AdbSerial, out _)!.LibraryPath.Should().Be(custom);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("capture.dll")]
    public void NativeControllerConfigPreservesAdbAndAddsOnlyMuMuExtras(string? library)
    {
        var screen = new AdbGameDisplay(0, null, "com.hypergryph.arknights.bilibili", true);
        using var plain = JsonDocument.Parse(AdbGameScreens.ControllerConfig(screen));
        plain.RootElement.TryGetProperty("extras", out _).Should().BeFalse();
        using var enhanced = JsonDocument.Parse(AdbGameScreens.ControllerConfig(screen, new("installation", 2, library)));
        enhanced.RootElement.GetProperty("command").GetRawText().Should().Be(plain.RootElement.GetProperty("command").GetRawText());
        var mumu = enhanced.RootElement.GetProperty("extras").GetProperty("mumu");
        mumu.GetProperty("enable").GetBoolean().Should().BeTrue();
        mumu.GetProperty("path").GetString().Should().Be("installation");
        mumu.GetProperty("index").GetInt32().Should().Be(2);
        mumu.GetProperty("lib").GetString().Should().Be(library ?? "");
        mumu.GetProperty("app_package").GetString().Should().Be(screen.PackageName);
        mumu.GetProperty("app_cloned_index").GetInt32().Should().Be(0);
    }

    [Theory]
    [InlineData(false, EmulatorKind.MuMu, 0, false, null)]
    [InlineData(true, EmulatorKind.LDPlayer, 0, false, "不是 MuMu")]
    [InlineData(true, EmulatorKind.MuMu, 2, false, "屏幕 0")]
    [InlineData(true, EmulatorKind.MuMu, 0, true, "多个游戏屏幕")]
    public async Task IneligibleEnhancementUsesOrdinaryAdb(bool prefer, EmulatorKind kind, int id, bool duplicate, string? reason)
    {
        var screen = new AdbGameDisplay(id, id == 0 ? null : "2345", "com.hypergryph.arknights", true);
        AdbGameDisplay[] screens = duplicate ? [screen, screen with { DisplayId = 3, IsFocused = false }] : [screen];
        using var connection = new GameConnectionService(ConnectionSettings() with { Emulator = kind, PreferMuMuEnhancedCapture = prefer },
            IntPtr.Zero, _ => screens,
            (_, _) => throw new InvalidOperationException("Ineligible path must not query MuMu discovery"),
            (_, selected, config) =>
            {
                selected.Should().Be(screen);
                config.Should().BeNull();
                return new StubGameAdbController(() => new([1], 1280, 720, 23));
            });
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Connected);
        var details = connection.ConnectionStatus.CaptureDetails!;
        details.Should().Contain("普通 ADB").And.Contain("截图耗时 · 23 ms");
        if (reason is not null) details.Should().Contain(reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunningEnhancementReconnectsOnceAndFallsBackUntilCooldownExpires(bool reconnectWorks)
    {
        var clock = new CaptureClock();
        var screen = new AdbGameDisplay(0, null, "com.hypergryph.arknights", true);
        var config = new MuMuCaptureConfig("installation", 1, "capture.dll");
        var opens = new List<(MuMuCaptureConfig? Config, StubGameAdbController Controller)>();
        int initialCaptures = 0;
        using var connection = new GameConnectionService(ConnectionSettings(), IntPtr.Zero, _ => [screen],
            (_, _) => (config, ""),
            (_, _, requested) =>
            {
                var index = opens.Count;
                var controller = new StubGameAdbController(() => index switch
                {
                    0 when ++initialCaptures > 1 => throw new IOException("lost renderer"),
                    1 when !reconnectWorks => throw new IOException("renderer still offline"),
                    _ => new([requested is null ? (byte)1 : (byte)2], 1280, 720, 17),
                });
                opens.Add((requested, controller));
                return controller;
            }, clock);

        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([2]);
        connection.ConnectionStatus.CaptureDetails.Should().Contain("MuMu 增强截图").And.Contain("17 ms");
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([reconnectWorks ? (byte)2 : (byte)1]);
        opens[0].Controller.Disposed.Should().BeTrue();
        opens[1].Config.Should().Be(config);
        if (reconnectWorks)
        {
            opens.Should().HaveCount(2);
            connection.IsUsingMuMuEnhancedCapture.Should().BeTrue();
            return;
        }
        opens.Should().HaveCount(3);
        opens[1].Controller.Disposed.Should().BeTrue();
        opens[2].Config.Should().BeNull();
        connection.ConnectionStatus.CaptureDetails.Should().Contain("普通 ADB").And.Contain("重连后仍失败");
        clock.Advance(TimeSpan.FromSeconds(59));
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        opens.Should().HaveCount(3);
        connection.ConnectionStatus.CaptureDetails.Should().Contain("冷却中");
        clock.Advance(TimeSpan.FromSeconds(1));
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([2]);
        opens.Should().HaveCount(4);
        opens[2].Controller.Disposed.Should().BeTrue();
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Connected);
        connection.IsUsingMuMuEnhancedCapture.Should().BeTrue();
    }

    [Fact]
    public async Task ChangedPackageUniquenessResetsTheControllerForTheSameDisplay()
    {
        var clock = new CaptureClock();
        var screen = new AdbGameDisplay(0, null, "com.hypergryph.arknights", true);
        AdbGameDisplay[] displays = [screen];
        var enhanced = new StubGameAdbController(() => new([2], 1280, 720, 10));
        var plain = new StubGameAdbController(() => new([1], 1280, 720, 30));
        using var connection = new GameConnectionService(ConnectionSettings(), IntPtr.Zero, _ => displays,
            (_, _) => (new("installation", 1, "capture.dll"), ""),
            (_, _, config) => config is null ? plain : enhanced, clock);
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([2]);
        long revision = connection.CaptureRevision;
        displays = [screen, screen with { DisplayId = 3, IsFocused = false }];
        clock.Advance(TimeSpan.FromSeconds(1));
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        enhanced.Disposed.Should().BeTrue();
        connection.CaptureRevision.Should().BeGreaterThan(revision);
        connection.ConnectionStatus.CaptureDetails.Should().Contain("多个游戏屏幕");
    }

    private static GameConnectionSettings ConnectionSettings() => new()
    {
        Source = GameCaptureSource.Adb, Emulator = EmulatorKind.MuMu,
        AdbPath = typeof(GameConnectionTests).Assembly.Location, AdbSerial = "probe",
        WindowTitle = "Test ADB connection", PreferMuMuEnhancedCapture = true,
    };

    private static AdbDeviceInfo MuMuDevice(string path, string? library = null)
    {
        var mumu = new Dictionary<string, object> { ["enable"] = true, ["path"] = path, ["index"] = 2 };
        if (library is not null) mumu["lib"] = library;
        return new("MuMu", Path.Combine(path, "adb.exe"), "127.0.0.1:16384",
            AdbScreencapMethods.Encode, AdbInputMethods.AdbShell, JsonSerializer.Serialize(new { extras = new { mumu } }), "");
    }

    private sealed class CaptureClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }

    [Theory]
    [InlineData(1920, 1080, true)]
    [InlineData(1280, 720, true)]
    [InlineData(2560, 1440, true)]
    [InlineData(1080, 1920, false)]
    [InlineData(2560, 1080, false)]
    [InlineData(1920, 1200, false)]
    [InlineData(0, 0, false)]
    public void AdbAspectRatioIsValidatedBeforeOcr(int width, int height, bool supported)
        => WindowGeometry.IsSupportedGameAspectRatio(width, height).Should().Be(supported);

    [Theory]
    [InlineData(0, 0, 1600, 1000, 0, 50, 1600, 950)]
    [InlineData(-1920, 100, 0, 1180, -1920, 100, 0, 1180)]
    [InlineData(120, 180, 1540, 980, 120, 180, 1540, 979)]
    public void ViewportKeepsPhysicalPixelCoordinatesAndLetterboxing(
        int left, int top, int right, int bottom, int expectedLeft, int expectedTop, int expectedRight, int expectedBottom)
    {
        var viewport = WindowGeometry.FitAspectRatio(new RECT { Left = left, Top = top, Right = right, Bottom = bottom }, 16, 9);
        viewport.Should().BeEquivalentTo(new RECT { Left = expectedLeft, Top = expectedTop, Right = expectedRight, Bottom = expectedBottom });
        var marker = WindowGeometry.ShopMarkerPosition((.5, .9, .1, .03), viewport.Width / 1.5, viewport.Height / 1.5, 27);
        marker.X.Should().BeApproximately(viewport.Width / 1.5 * .6 - 27, .001);
        marker.Y.Should().BeApproximately(viewport.Height / 1.5 * .9 - 29, .001);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}

internal sealed class StubGameAdbController(Func<AdbCaptureFrame> capture) : IGameAdbController
{
    public bool Disposed { get; private set; }
    public AdbCaptureFrame Capture(int maxWidth) => capture();
    public bool Swipe(int x1, int y1, int x2, int y2, int duration) => throw new NotSupportedException();
    public void Dispose() => Disposed = true;
}
