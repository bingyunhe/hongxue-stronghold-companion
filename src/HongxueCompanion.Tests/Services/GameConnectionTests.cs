// Modified for ASP Assistant Arknights on 2026-11-11; see NOTICE.
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using FluentAssertions;
using MaaFramework.Binding;
using System.Text.Json;

namespace HongxueCompanion.Tests.Services;

[Collection("Native OCR")]
public sealed class GameConnectionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"asp_connection_{Guid.NewGuid():N}");

    [Fact]
    public async Task AutoSettingsRoundTripAndPcTakesPriorityWhenItAppears()
    {
        var manager = new SettingsManager(_directory);
        await manager.SaveGameConnectionAsync(new() { Source = GameCaptureSource.Auto });
        var saved = await manager.LoadGameConnectionAsync();
        Assert.Equal(GameCaptureSource.Auto, saved.Source);
        var pc = new IntPtr(100);
        int discoveries = 0;
        var emulator = new GameConnectionService.EmulatorWindow(new IntPtr(200), "MuMu 1", 201, EmulatorKind.MuMu);
        using var connection = new GameConnectionService(saved, IntPtr.Zero, _ => [],
            findPcWindow: () => pc, findAutoEmulator: settings =>
            {
                discoveries++;
                return new(settings with { Emulator = EmulatorKind.MuMu, AdbSerial = "emulator-test" }, emulator);
            });
        await connection.DetectAutoSourceAsync();
        Assert.Equal(GameCaptureSource.Pc, connection.ActiveSource);
        Assert.Equal(0, discoveries);
        long pcRevision = connection.CaptureRevision;

        pc = IntPtr.Zero;
        await connection.DetectAutoSourceAsync();
        Assert.True(connection.IsAdb);
        Assert.Equal(GameCaptureSource.Auto, connection.Settings.Source);
        Assert.Equal("emulator-test", connection.Settings.AdbSerial);
        Assert.Contains(emulator.Name, connection.Status);
        Assert.Equal(1, discoveries);
        Assert.True(connection.CaptureRevision > pcRevision);
        long adbRevision = connection.CaptureRevision;

        pc = new IntPtr(300);
        Assert.Equal(pc, connection.FindGameWindow(IntPtr.Zero));
        Assert.Equal(GameCaptureSource.Pc, connection.ActiveSource);
        Assert.False(connection.IsAdb);
        Assert.True(connection.CaptureRevision > adbRevision);
    }

    [Fact]
    public async Task MissingSettingsPreservePcCaptureDefault()
    {
        var settings = await new SettingsManager(_directory).LoadGameConnectionAsync();
        using var connection = new GameConnectionService(settings);
        connection.IsAdb.Should().BeFalse();
        connection.Settings.Source.Should().Be(GameCaptureSource.Pc);
        settings.PreferMuMuEnhancedCapture.Should().BeFalse();
        settings.PreferLDPlayerEnhancedCapture.Should().BeFalse();
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Pc);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AdbSettingsRoundTripWithoutPersistingWindowHandles(bool preferMuMu, bool preferLDPlayer)
    {
        var manager = new SettingsManager(_directory);
        var expected = new GameConnectionSettings
        {
            Source = GameCaptureSource.Adb,
            AdbPath = @"C:\模拟器\shell\adb.exe",
            AdbSerial = "127.0.0.1:16384",
            WindowTitle = "MuMu 自定义窗口",
            PreferMuMuEnhancedCapture = preferMuMu,
            PreferLDPlayerEnhancedCapture = preferLDPlayer,
        };
        await manager.SaveGameConnectionAsync(expected);
        (await manager.LoadGameConnectionAsync()).Should().Be(expected);
        Directory.GetFiles(_directory, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
        await File.WriteAllTextAsync(Path.Combine(_directory, "settings", "game-connection.json"), """
            {"Source":"Adb","Emulator":"MuMu","PreferMuMuEnhancedCapture":true}
            """);
        var legacy = await manager.LoadGameConnectionAsync();
        legacy.PreferMuMuEnhancedCapture.Should().BeTrue();
        legacy.PreferLDPlayerEnhancedCapture.Should().BeFalse();
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{broken")]
    [InlineData("{\"Source\":\"Unknown\"}")]
    [InlineData("{\"Source\":99}")]
    [InlineData("{\"AdbPath\":null}")]
    public async Task InvalidSettingsFallBackToPc(string json)
    {
        Directory.CreateDirectory(Path.Combine(_directory, "settings"));
        await File.WriteAllTextAsync(Path.Combine(_directory, "settings", "game-connection.json"), json);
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
    [InlineData("明日方舟")]
    [InlineData("MuMu 主界面")]
    public void StartupAttachesToTheOnlyMuMuAndUpdatesTheSavedTitle(string title)
    {
        using var connection = new GameConnectionService(ConnectionSettings() with { WindowTitle = "碧蓝航线" }, IntPtr.Zero, _ => []);
        var window = new GameConnectionService.EmulatorWindow((IntPtr)1, title, 42, EmulatorKind.MuMu);

        connection.FindGameWindow(IntPtr.Zero, () => [window], _ => null).Should().Be(window.Handle);
        connection.Settings.WindowTitle.Should().Be(title);
    }

    [Theory]
    [InlineData(EmulatorKind.MuMu, "碧蓝航线", "MuMu · 明日方舟", 1)]
    [InlineData(EmulatorKind.MuMu, "MuMu A", "MuMu · 明日方舟", 2)]
    [InlineData(EmulatorKind.MuMu, "MuMu A", "MuMu · aRkNiGhTs", 2)]
    [InlineData(EmulatorKind.MuMu, "MuMu A", "MuMu B", 0)]
    [InlineData(EmulatorKind.MuMu, "碧蓝航线", "碧蓝航线", 0)]
    [InlineData(EmulatorKind.MuMu, "明日方舟", "Arknights", 0)]
    [InlineData(EmulatorKind.Unknown, "MuMu A", "明日方舟", 3)]
    public void StartupChoosesAUniqueWindowInTitlePriorityOrder(EmulatorKind kind, string firstTitle, string secondTitle, int expected)
    {
        const string savedTitle = "碧蓝航线";
        using var connection = new GameConnectionService(ConnectionSettings(kind) with { WindowTitle = savedTitle }, IntPtr.Zero, _ => []);
        GameConnectionService.EmulatorWindow[] windows =
        [
            new((IntPtr)1, firstTitle, 42, EmulatorKind.MuMu),
            new((IntPtr)2, secondTitle, 43, EmulatorKind.MuMu),
            new((IntPtr)3, savedTitle, 44, EmulatorKind.LDPlayer),
        ];

        connection.FindGameWindow(IntPtr.Zero, () => windows, _ => null).Should().Be((IntPtr)expected);
        connection.Settings.WindowTitle.Should().Be(expected == 0 ? savedTitle : windows[expected - 1].Name);
    }

    [Fact]
    public void SwitchingTabsOnTheSameWindowPreservesItsAssociation()
    {
        using var connection = new GameConnectionService(ConnectionSettings(EmulatorKind.Unknown) with { WindowTitle = "碧蓝航线" },
            IntPtr.Zero, _ => []);
        var window = new GameConnectionService.EmulatorWindow((IntPtr)1, "明日方舟", 42, EmulatorKind.MuMu);
        connection.FindGameWindow(IntPtr.Zero, () => [window], _ => null).Should().Be(window.Handle);
        var revision = connection.CaptureRevision;

        window = window with { Name = "碧蓝航线" };
        connection.FindGameWindow(window.Handle, () => [], handle => handle == window.Handle ? window : null).Should().Be(window.Handle);
        connection.Settings.WindowTitle.Should().Be("碧蓝航线");
        connection.CaptureRevision.Should().Be(revision);
    }

    [Theory]
    [InlineData(false, 42, EmulatorKind.MuMu)]
    [InlineData(true, 43, EmulatorKind.MuMu)]
    [InlineData(true, 42, EmulatorKind.LDPlayer)]
    public void ClosedOrReusedWindowCannotSwitchToAnotherInstance(bool isOpen, int processId, EmulatorKind kind)
    {
        using var connection = new GameConnectionService(ConnectionSettings(EmulatorKind.Unknown) with { WindowTitle = "明日方舟" },
            IntPtr.Zero, _ => []);
        var original = new GameConnectionService.EmulatorWindow((IntPtr)1, "明日方舟", 42, EmulatorKind.MuMu);
        var replacement = original with { Handle = (IntPtr)2 };
        connection.FindGameWindow(IntPtr.Zero, () => [original], _ => null).Should().Be(original.Handle);
        var revision = connection.CaptureRevision;

        var reused = original with { ProcessId = (uint)processId, Kind = kind };
        GameConnectionService.EmulatorWindow? ReadWindow(IntPtr handle)
            => handle == replacement.Handle ? replacement : isOpen ? reused : null;
        connection.FindGameWindow(replacement.Handle, () => [replacement], ReadWindow).Should().Be(IntPtr.Zero);
        connection.FindGameWindow(IntPtr.Zero, () => [replacement], ReadWindow).Should().Be(IntPtr.Zero);
        connection.CaptureRevision.Should().Be(revision);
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
        using var enhanced = JsonDocument.Parse(AdbGameScreens.ControllerConfig(screen, new MuMuCaptureConfig("installation", 2, library)));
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
    [InlineData(false, EmulatorKind.LDPlayer, 0, false, null)]
    [InlineData(true, EmulatorKind.Unknown, 0, false, null)]
    [InlineData(true, EmulatorKind.MuMu, 2, false, "屏幕 0")]
    [InlineData(true, EmulatorKind.MuMu, 0, true, "多个游戏屏幕")]
    [InlineData(true, EmulatorKind.LDPlayer, 2, false, "屏幕 0")]
    [InlineData(true, EmulatorKind.LDPlayer, 0, true, "多个游戏屏幕")]
    public async Task IneligibleEnhancementUsesOrdinaryAdb(bool prefer, EmulatorKind kind, int id, bool duplicate, string? reason)
    {
        var screen = new AdbGameDisplay(id, id == 0 ? null : "2345", "com.hypergryph.arknights", true);
        AdbGameDisplay[] screens = duplicate ? [screen, screen with { DisplayId = 3, IsFocused = false }] : [screen];
        using var connection = new GameConnectionService(ConnectionSettings(kind) with
            { PreferMuMuEnhancedCapture = kind != EmulatorKind.MuMu || prefer, PreferLDPlayerEnhancedCapture = prefer },
            IntPtr.Zero, _ => screens,
            (_, _, _) => throw new InvalidOperationException("Ineligible path must not query enhanced capture discovery"),
            (_, selected, config, _, screencap) =>
            {
                selected.Should().Be(screen);
                config.Should().BeNull();
                screencap.Should().Be(id == 0 ? MainScreencapMethods : AdbScreencapMethods.Encode);
                return new StubGameAdbController(() => new([1], 1280, 720, 23));
            });
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Connected);
        var details = connection.ConnectionStatus.CaptureDetails!;
        details.Should().Contain("普通 ADB").And.Contain("截图耗时 · 23 ms");
        if (reason is not null) details.Should().Contain(reason);
    }

    [Theory]
    [InlineData(EmulatorKind.MuMu, true)]
    [InlineData(EmulatorKind.MuMu, false)]
    [InlineData(EmulatorKind.LDPlayer, true)]
    [InlineData(EmulatorKind.LDPlayer, false)]
    public async Task RunningEnhancementReconnectsOnceAndFallsBackUntilCooldownExpires(EmulatorKind kind, bool reconnectWorks)
    {
        var clock = new CaptureClock();
        var screen = new AdbGameDisplay(0, null, "com.hypergryph.arknights", true);
        EmulatorCaptureConfig config = kind == EmulatorKind.MuMu
            ? new MuMuCaptureConfig("installation", 1, "capture.dll") : new LDPlayerCaptureConfig("installation", 1, 42, "capture.dll");
        var name = kind == EmulatorKind.MuMu ? "MuMu 增强截图" : "雷电增强截图";
        var opens = new List<(EmulatorCaptureConfig? Config, StubGameAdbController Controller)>();
        int initialCaptures = 0;
        using var connection = new GameConnectionService(ConnectionSettings(kind), IntPtr.Zero, _ => [screen],
            (requestedKind, _, _) => { requestedKind.Should().Be(kind); return (config, ""); },
            (_, _, requested, _, screencap) =>
            {
                screencap.Should().Be(requested is null ? MainScreencapMethods : AdbScreencapMethods.EmulatorExtras);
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
        connection.Status.Should().Contain(name);
        connection.ConnectionStatus.CaptureDetails.Should().Contain(name).And.Contain("17 ms");
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([reconnectWorks ? (byte)2 : (byte)1]);
        opens[0].Controller.Disposed.Should().BeTrue();
        opens[1].Config.Should().Be(config);
        if (reconnectWorks)
        {
            opens.Should().HaveCount(2);
            connection.IsUsingMuMuEnhancedCapture.Should().Be(kind == EmulatorKind.MuMu);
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
        connection.IsUsingMuMuEnhancedCapture.Should().Be(kind == EmulatorKind.MuMu);
    }

    [Theory]
    [InlineData(EmulatorKind.MuMu)]
    [InlineData(EmulatorKind.LDPlayer)]
    public async Task ChangedPackageUniquenessResetsTheControllerForTheSameDisplay(EmulatorKind kind)
    {
        var clock = new CaptureClock();
        var screen = new AdbGameDisplay(0, null, "com.hypergryph.arknights", true);
        AdbGameDisplay[] displays = [screen];
        var enhanced = new StubGameAdbController(() => new([2], 1280, 720, 10));
        var plain = new StubGameAdbController(() => new([1], 1280, 720, 30));
        using var connection = new GameConnectionService(ConnectionSettings(kind), IntPtr.Zero, _ => displays,
            (_, _, _) => (kind == EmulatorKind.MuMu
                ? new MuMuCaptureConfig("installation", 1, "capture.dll") : new LDPlayerCaptureConfig("installation", 1, 42, "capture.dll"), ""),
            (_, _, config, _, _) => config is null ? plain : enhanced, clock);
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([2]);
        long revision = connection.CaptureRevision;
        displays = [screen, screen with { DisplayId = 3, IsFocused = false }];
        clock.Advance(TimeSpan.FromSeconds(1));
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        enhanced.Disposed.Should().BeTrue();
        connection.CaptureRevision.Should().BeGreaterThan(revision);
        connection.ConnectionStatus.CaptureDetails.Should().Contain("多个游戏屏幕");
    }

    [Theory]
    [InlineData(0, false, false, AdbInputMethods.Maatouch)]
    [InlineData(0, true, false, AdbInputMethods.AdbShell)]
    [InlineData(0, false, true, AdbInputMethods.AdbShell)]
    [InlineData(2, false, false, AdbInputMethods.AdbShell)]
    public async Task GesturesPreferMaaTouchOnMainDisplayAndKeepShellAfterFailure(int displayId,
        bool linkFails, bool swipeFails, AdbInputMethods workingInput)
    {
        var display = new AdbGameDisplay(displayId, displayId == 0 ? null : "2345", "com.hypergryph.arknights", true);
        var enhanced = new LDPlayerCaptureConfig("installation", 0, 42, "ldopengl64.dll");
        var opens = new List<AdbInputMethods>();
        var gestures = new List<(AdbInputMethods Input, int X1, int Y1, int X2, int Y2, int Duration)>();
        StubGameAdbController? maatouch = null;
        using var connection = new GameConnectionService(ConnectionSettings(EmulatorKind.LDPlayer), IntPtr.Zero, _ => [display],
            (_, _, _) => (enhanced, ""),
            (_, selected, config, input, _) =>
            {
                selected.Should().Be(display);
                config.Should().Be(displayId == 0 ? enhanced : null);
                opens.Add(input);
                if (input == AdbInputMethods.Maatouch && linkFails) return null;
                var controller = new StubGameAdbController(() => new([1], 1280, 720, 17), (x1, y1, x2, y2, duration) =>
                {
                    gestures.Add((input, x1, y1, x2, y2, duration));
                    return input != AdbInputMethods.Maatouch || !swipeFails;
                });
                if (input == AdbInputMethods.Maatouch) maatouch = controller;
                return controller;
            });
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        connection.ScrollInformationPanelDown().Should().BeTrue();
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        connection.ScrollInformationPanelDown().Should().BeTrue();
        connection.ScrollInformationPanelUp(connection.CaptureRevision + 1).Should().BeFalse();
        connection.ScrollInformationPanelUp().Should().BeTrue();
        opens.Should().Equal(displayId == 0 && workingInput == AdbInputMethods.AdbShell
            ? [AdbInputMethods.Maatouch, AdbInputMethods.AdbShell] : [workingInput]);
        var sent = (workingInput, 448, 518, 448, 460, 200);
        var backToTop = (workingInput, 448, 216, 448, 612, 200);
        gestures.Should().Equal(swipeFails ? [sent with { Item1 = AdbInputMethods.Maatouch }, sent, sent, backToTop]
            : [sent, sent, backToTop]);
        if (swipeFails) maatouch!.Disposed.Should().BeTrue();
        connection.ConnectionStatus.CaptureDetails.Should().Contain(displayId == 0 ? "雷电增强截图" : "普通 ADB");
    }

    [Theory]
    [InlineData("same")]
    [InlineData("display")]
    [InlineData("package")]
    [InlineData("physical")]
    [InlineData("focus")]
    [InlineData("missing")]
    [InlineData("reconnect")]
    public async Task FailedGestureRetriesOnlyOnTheOriginalScreen(string change)
    {
        var screen = new AdbGameDisplay(0, null, "com.hypergryph.arknights", true);
        AdbGameDisplay[] displays = [screen];
        var swipes = new List<AdbInputMethods>();
        var opens = new List<AdbInputMethods>();
        using var connection = new GameConnectionService(ConnectionSettings(EmulatorKind.Unknown), IntPtr.Zero,
            _ => displays, connect: (_, _, _, input, _) =>
            {
                opens.Add(input);
                if (input == AdbInputMethods.AdbShell && change == "reconnect")
                    displays = [screen with { DisplayId = 2 }];
                return new StubGameAdbController(() => new([1], 1280, 720, 17), (_, _, _, _, _) =>
                {
                    swipes.Add(input);
                    if (input == AdbInputMethods.AdbShell) return true;
                    displays = change switch
                    {
                        "display" => [screen with { DisplayId = 2 }],
                        "package" => [screen with { PackageName = "com.hypergryph.arknights.bilibili" }],
                        "physical" => [screen with { PhysicalDisplayId = "2345" }],
                        "focus" => [screen with { IsFocused = false }],
                        "missing" => [],
                        _ => [screen]
                    };
                    return false;
                });
            });
        Assert.Equal(new byte[] { 1 }, await connection.CaptureForConnectionTestAsync(1920));
        long revision = connection.CaptureRevision;
        Assert.False(connection.ScrollInformationPanelDown(revision + 1));
        Assert.Empty(swipes);
        Assert.Equal(change == "same", connection.ScrollInformationPanelDown(revision));
        Assert.Equal(change is "same" or "reconnect" ? 2 : 1, opens.Count);
        swipes.Should().Equal(change == "same" ? [AdbInputMethods.Maatouch, AdbInputMethods.AdbShell] : [AdbInputMethods.Maatouch]);
    }

    private const AdbScreencapMethods MainScreencapMethods = AdbScreencapMethods.Default & ~AdbScreencapMethods.EmulatorExtras;

    [Fact]
    public void DefaultAdbCaptureOffersRawGzipWithoutRequestingEmulatorExtras()
    {
        var main = new AdbGameDisplay(0, null, "com.hypergryph.arknights", true);
        var ordinary = GameAdbController.ChooseScreencapMethods(main, null);
        ordinary.Should().Be(MainScreencapMethods);
        ordinary.HasFlag(AdbScreencapMethods.RawWithGzip).Should().BeTrue();
        ordinary.HasFlag(AdbScreencapMethods.Encode).Should().BeTrue();
        ordinary.HasFlag(AdbScreencapMethods.EmulatorExtras).Should().BeFalse();
        GameAdbController.ChooseScreencapMethods(main, null, forceEncode: true).Should().Be(AdbScreencapMethods.Encode);
        GameAdbController.ChooseScreencapMethods(main with { DisplayId = 2 }, null).Should().Be(AdbScreencapMethods.Encode);
        GameAdbController.ChooseScreencapMethods(main, new MuMuCaptureConfig("MuMu", 1, "capture.dll"), forceEncode: true)
            .Should().Be(AdbScreencapMethods.EmulatorExtras);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MainCaptureFallsBackToEncodeAfterConnectionOrScreenshotFailure(bool linkFails)
    {
        var clock = new CaptureClock();
        const string officialPackage = "com.hypergryph.arknights";
        var display = new AdbGameDisplay(0, null, officialPackage, true);
        var opens = new List<(AdbScreencapMethods Capture, AdbInputMethods Input)>();
        var workingEncode = new StubGameAdbController(() => new([2], 1280, 720, 15));
        var reconnected = new StubGameAdbController(() => new([3], 1280, 720, 12));
        int attempts = 0;
        var initial = new StubGameAdbController(() => ++attempts == 1 ? new([1], 1280, 720, 11) : throw new MaaException("raw screenshot unavailable"));
        using var connection = new GameConnectionService(ConnectionSettings(EmulatorKind.Unknown), IntPtr.Zero, _ => [display],
            connect: (_, selected, _, input, capture) =>
            {
                opens.Add((capture, input));
                if (selected.PackageName != officialPackage) return reconnected;
                if (capture == AdbScreencapMethods.Encode) return workingEncode;
                return linkFails ? null : initial;
            }, clock: clock);

        if (!linkFails) (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([2]);
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([2]);
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Connected);
        opens.Should().Equal(linkFails
            ? [(MainScreencapMethods, AdbInputMethods.Maatouch), (MainScreencapMethods, AdbInputMethods.AdbShell), (AdbScreencapMethods.Encode, AdbInputMethods.Maatouch)]
            : [(MainScreencapMethods, AdbInputMethods.Maatouch), (AdbScreencapMethods.Encode, AdbInputMethods.Maatouch)]);
        initial.Disposed.Should().Be(!linkFails);

        display = display with { PackageName = "com.hypergryph.arknights.bilibili" };
        clock.Advance(TimeSpan.FromSeconds(1));
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([3]);
        opens[^1].Should().Be((MainScreencapMethods, AdbInputMethods.Maatouch));
        workingEncode.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task LosingTheEncodeFallbackClearsItButPreservesTheInputFallback()
    {
        var clock = new CaptureClock();
        var display = new AdbGameDisplay(0, null, "com.hypergryph.arknights", true);
        var opens = new List<(AdbScreencapMethods Capture, AdbInputMethods Input)>();
        bool disconnected = true;
        using var connection = new GameConnectionService(ConnectionSettings(EmulatorKind.Unknown), IntPtr.Zero, _ => [display],
            connect: (_, _, _, input, capture) =>
            {
                opens.Add((capture, input));
                return input == AdbInputMethods.Maatouch ? null : new StubGameAdbController(() => disconnected
                    ? throw new IOException("device disconnected") : new([1], 1280, 720, 11));
            }, clock: clock);
        (await connection.CaptureForConnectionTestAsync(1920)).Should().BeNull();
        connection.ConnectionStatus.State.Should().Be(GameConnectionState.Failed);
        disconnected = false;
        clock.Advance(TimeSpan.FromSeconds(5));
        (await connection.CaptureForConnectionTestAsync(1920)).Should().Equal([1]);
        opens.Should().Equal((MainScreencapMethods, AdbInputMethods.Maatouch), (MainScreencapMethods, AdbInputMethods.AdbShell),
            (AdbScreencapMethods.Encode, AdbInputMethods.AdbShell), (MainScreencapMethods, AdbInputMethods.AdbShell));
    }

    private static GameConnectionSettings ConnectionSettings(EmulatorKind kind = EmulatorKind.MuMu) => new()
    {
        Source = GameCaptureSource.Adb, Emulator = kind,
        AdbPath = typeof(GameConnectionTests).Assembly.Location, AdbSerial = "probe",
        WindowTitle = "Test ADB connection", PreferMuMuEnhancedCapture = kind == EmulatorKind.MuMu,
        PreferLDPlayerEnhancedCapture = kind == EmulatorKind.LDPlayer,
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

internal sealed class StubGameAdbController(Func<AdbCaptureFrame> capture,
    Func<int, int, int, int, int, bool>? swipe = null) : IGameAdbController
{
    public bool Disposed { get; private set; }
    public AdbCaptureFrame Capture(int maxWidth) => capture();
    public bool Swipe(int x1, int y1, int x2, int y2, int duration) => swipe!(x1, y1, x2, y2, duration);
    public void Dispose() => Disposed = true;
}
