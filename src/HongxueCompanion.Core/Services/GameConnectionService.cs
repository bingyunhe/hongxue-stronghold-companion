// Modified for ASP Assistant Arknights on 2026-11-11; see NOTICE.
using System.Diagnostics;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using MaaFramework.Binding;

namespace HongxueCompanion.Core.Services;

public enum GameConnectionState { Pc, Connecting, Connected, Failed }
public sealed record GameConnectionStatus(GameConnectionState State, string Message, string? CaptureDetails = null);

/// <summary>Shares the selected screenshot source and desktop viewport with all consumers.</summary>
public sealed partial class GameConnectionService : IDisposable
{
    private readonly object _captureLock = new();
    private readonly object _windowLock = new();
    private static long _nextRevision;
    private long _captureRevision = Interlocked.Increment(ref _nextRevision);
    private IGameAdbController? _controller;
    private readonly Func<IntPtr, Win32ScreencapMethod, IGameWin32Controller?> _connectWin32;
    private IGameWin32Controller? _win32;
    private Win32CaptureLog _pcLog = new();
    private (IntPtr Window, PcCaptureMethod Method) _pcTarget;
    private DateTimeOffset _pcRetryAfter;
    private EmulatorCaptureConfig? _enhancedConfig;
    private bool _useAdbShell;
    private bool _forceEncode;
    private string? _enhancedFailure;
    private DateTimeOffset _enhancedRetryAfter;
    private DateTimeOffset _retryAfter;
    private IntPtr _window;
    private uint _windowProcessId;
    private EmulatorKind _windowKind;
    private bool _disposed;
    private GameConnectionStatus _status = new(GameConnectionState.Pc, "PC 窗口截图");
    private int _screenWidth;
    private int _screenHeight;
    private string _windowTitle;
    private IntPtr _lastForeground;
    private int _refreshDisplay;
    private DateTimeOffset _nextDisplayRead;
    private AdbGameDisplay? _display;
    private bool _uniquePackage;
    private readonly Func<GameConnectionSettings, IReadOnlyList<AdbGameDisplay>> _findDisplays;
    private readonly Func<EmulatorKind, string, string, (EmulatorCaptureConfig? Config, string Reason)> _findEnhancedConfig;
    private readonly Func<GameConnectionSettings, AdbGameDisplay, EmulatorCaptureConfig?, AdbInputMethods, AdbScreencapMethods, IGameAdbController?> _connect;
    private readonly TimeProvider _clock;
    private Task<(AdbGameDisplay Display, bool UniquePackage)>? _displayRead;
    private long _displayReadRevision;
    private IntPtr _confirmedWindow;
    private bool _awaitingFocusedDisplay;

    public long CaptureRevision => Volatile.Read(ref _captureRevision);
    public AdbGameDisplay? CurrentDisplay => _display;
    internal Task? PendingDisplayRead => _displayRead;

    public GameConnectionSettings Settings { get; private set; }
    public GameCaptureSource? ActiveSource
    {
        get
        {
            var source = Settings.Source == GameCaptureSource.Auto ? _autoSource : Settings.Source;
            return source == GameCaptureSource.Auto ? null : source;
        }
    }
    public bool IsAdb => ActiveSource == GameCaptureSource.Adb;
    public GameConnectionStatus ConnectionStatus => Volatile.Read(ref _status);
    public string Status => ConnectionStatus.Message;
    internal bool IsUsingMuMuEnhancedCapture => Volatile.Read(ref _enhancedConfig) is MuMuCaptureConfig
        && ConnectionStatus.State == GameConnectionState.Connected;
    internal bool IsUsingEnhancedCapture => Volatile.Read(ref _enhancedConfig) is not null
        && ConnectionStatus.State == GameConnectionState.Connected;

    public GameConnectionService(GameConnectionSettings? settings = null, IntPtr selectedWindow = default)
        : this(settings ?? new(), selectedWindow, AdbGameScreens.Find) { }

    internal GameConnectionService(GameConnectionSettings settings, IntPtr selectedWindow,
        Func<GameConnectionSettings, IReadOnlyList<AdbGameDisplay>> findDisplays,
        Func<EmulatorKind, string, string, (EmulatorCaptureConfig? Config, string Reason)>? findEnhancedConfig = null,
        Func<GameConnectionSettings, AdbGameDisplay, EmulatorCaptureConfig?, AdbInputMethods, AdbScreencapMethods, IGameAdbController?>? connect = null,
        TimeProvider? clock = null, Func<IntPtr>? findPcWindow = null,
        Func<GameConnectionSettings, AutoEmulator?>? findAutoEmulator = null,
        Func<IntPtr, Win32ScreencapMethod, IGameWin32Controller?>? connectWin32 = null)
    {
        Settings = settings;
        _findDisplays = findDisplays;
        _findEnhancedConfig = findEnhancedConfig ?? ((kind, path, serial) => kind == EmulatorKind.LDPlayer
            ? (EmulatorDiscovery.FindLDPlayerCaptureConfig(path, serial, out var ldReason), ldReason)
            : (EmulatorDiscovery.FindMuMuCaptureConfig(path, serial, out var mumuReason), mumuReason));
        _connect = connect ?? GameAdbController.TryConnect;
        _connectWin32 = connectWin32 ?? GameWin32Controller.TryConnect;
        _clock = clock ?? TimeProvider.System;
        _findPcWindow = findPcWindow ?? User32.FindArknightsWindow;
        _findAutoEmulator = findAutoEmulator ?? FindAutoEmulator;
        _windowTitle = Settings.WindowTitle;
        _window = selectedWindow;
        if (_window != IntPtr.Zero && ReadEmulatorWindow(_window) is { } window)
        {
            _windowProcessId = window.ProcessId;
            _windowKind = window.Kind;
            UpdateWindowTitle(window.Name);
        }
        if (IsAdb) _status = new(GameConnectionState.Connecting, "等待 ADB 连接");
        if (settings.Source == GameCaptureSource.Auto)
            _status = new(GameConnectionState.Connecting, "等待自动检测游戏窗口");
    }

    private string? EnhancedCaptureName => Settings.Emulator switch
    {
        EmulatorKind.MuMu when Settings.PreferMuMuEnhancedCapture => "MuMu 增强截图",
        EmulatorKind.LDPlayer when Settings.PreferLDPlayerEnhancedCapture => "雷电增强截图",
        _ => null,
    };

    public IntPtr FindGameWindow() => FindGameWindow(User32.GetForegroundWindow());

    internal IntPtr FindGameWindow(IntPtr foreground)
        => FindGameWindow(foreground, FindEmulatorWindows, ReadEmulatorWindow);

    internal IntPtr FindGameWindow(IntPtr foreground, Func<IEnumerable<EmulatorWindow>> findWindows,
        Func<IntPtr, EmulatorWindow?> readWindow)
    {
        if (Settings.Source == GameCaptureSource.Auto)
        {
            RefreshAutoSource();
            if (!IsAdb) return _autoPcWindow;
        }
        else if (!IsAdb) return _findPcWindow();
        lock (_windowLock)
        {
            var followForeground = Settings.FollowFocusedGame && foreground != _lastForeground;
            if (followForeground) _lastForeground = foreground;
            if (_window != IntPtr.Zero)
            {
                // A closed instance must not silently attach to another one with the same title.
                if (readWindow(_window) is not { } current || current.ProcessId != _windowProcessId
                    || current.Kind != _windowKind)
                {
                    if (Settings.Source == GameCaptureSource.Auto) Interlocked.Exchange(ref _autoWindowLost, 1);
                    return IntPtr.Zero;
                }

                // Desktop association is immediate; Android screen confirmation runs separately.
                if (followForeground && foreground != IntPtr.Zero && foreground != _window
                    && readWindow(foreground) is { } focused && focused.ProcessId == _windowProcessId
                    && focused.Kind == _windowKind)
                {
                    _window = foreground;
                    UpdateWindowTitle(focused.Name);
                    _awaitingFocusedDisplay = _window != _confirmedWindow;
                    Interlocked.Exchange(ref _captureRevision, Interlocked.Increment(ref _nextRevision));
                    Interlocked.Exchange(ref _refreshDisplay, 1);
                    return _window;
                }
                UpdateWindowTitle(current.Name);
                return _window;
            }

            var candidates = findWindows().Where(w => Settings.Emulator == EmulatorKind.Unknown || w.Kind == Settings.Emulator).ToList();
            var matches = candidates.Where(w => w.Name == Settings.WindowTitle).ToList();
            if (matches.Count != 1)
                matches = candidates.Where(w => w.Name.Contains("明日方舟", StringComparison.Ordinal)
                    || w.Name.Contains("Arknights", StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1) matches = candidates;
            if (matches.Count != 1) return IntPtr.Zero;

            var matched = matches[0];
            _window = matched.Handle;
            _windowProcessId = matched.ProcessId;
            _windowKind = matched.Kind;
            UpdateWindowTitle(matched.Name);
            return _window;
        }
    }

    private void UpdateWindowTitle(string title)
    {
        _windowTitle = title;
        if (Settings.WindowTitle != title) Settings = Settings with { WindowTitle = title };
    }

    // The injected query is the ADB process boundary; tests can hold it pending without starting an emulator.
    internal bool RefreshDisplay(bool waitForInitialDisplay = false)
    {
        lock (_captureLock)
        {
            if (_disposed) return false;
            if (_displayRead is null && (_display is null || _clock.GetUtcNow() >= _nextDisplayRead || Volatile.Read(ref _refreshDisplay) != 0))
            {
                Interlocked.Exchange(ref _refreshDisplay, 0);
                var settings = Settings;
                _displayReadRevision = CaptureRevision;
                _displayRead = Task.Run(() =>
                {
                    var displays = _findDisplays(settings);
                    var selected = AdbGameScreens.Select(displays, settings);
                    return (selected, displays.Count(display => display.PackageName == selected.PackageName) == 1);
                });
            }
            if (_displayRead is { } read && (read.IsCompleted || waitForInitialDisplay))
            {
                _displayRead = null;
                var (display, uniquePackage) = read.GetAwaiter().GetResult();
                lock (_windowLock)
                {
                    if (_displayReadRevision != CaptureRevision)
                    {
                        Interlocked.Exchange(ref _refreshDisplay, 1);
                        return false;
                    }
                    _nextDisplayRead = _clock.GetUtcNow().AddSeconds(1);
                    if (_awaitingFocusedDisplay && (!display.IsFocused || _display is not null && _confirmedWindow != _window
                        && _display.DisplayId == display.DisplayId && _display.PackageName == display.PackageName && _display.PhysicalDisplayId == display.PhysicalDisplayId))
                    {
                        _status = new(GameConnectionState.Connecting, "窗口已关联，等待 Android 焦点切换…");
                        return false;
                    }
                    bool changedDisplay = _display is null || _display.DisplayId != display.DisplayId || _display.PackageName != display.PackageName
                        || _display.PhysicalDisplayId != display.PhysicalDisplayId;
                    if (changedDisplay) _forceEncode = false;
                    if (changedDisplay || EnhancedCaptureName is not null && _uniquePackage != uniquePackage)
                    {
                        ResetController();
                        Interlocked.Exchange(ref _captureRevision, Interlocked.Increment(ref _nextRevision));
                    }
                    _display = display;
                    _uniquePackage = uniquePackage;
                    _confirmedWindow = _window;
                    _awaitingFocusedDisplay = false;
                    Settings = Settings with { AndroidPackageName = display.PackageName, AndroidDisplayId = display.DisplayId, WindowTitle = _windowTitle };
                }
            }
            if (_awaitingFocusedDisplay || _display is null)
            {
                _status = new(GameConnectionState.Connecting, "窗口已关联，正在后台确认游戏屏幕…");
                return false;
            }
            return true;
        }
    }

    internal readonly record struct EmulatorWindow(IntPtr Handle, string Name, uint ProcessId, EmulatorKind Kind);

    private static EmulatorWindow? ReadEmulatorWindow(IntPtr window)
    {
        if (!User32.IsWindow(window) || User32.GetWindowThreadProcessId(window, out var processId) == 0)
            return null;
        var kind = GetWindowKind(window);
        return kind == EmulatorKind.Unknown ? null : new(window, User32.GetWindowTitle(window), processId, kind);
    }

    private static IEnumerable<EmulatorWindow> FindEmulatorWindows()
    {
        foreach (var window in FindGameWindows())
            if (ReadEmulatorWindow(window.Handle) is { } current)
                yield return current with { Name = window.Name };
    }

    public static IReadOnlyList<DesktopWindowInfo> FindGameWindows()
    {
        using var windows = MaaToolkit.Shared.Desktop.Window.Find();
        return windows.Where(w => User32.IsWindowVisible(w.Handle)
                && GetWindowKind(w.Handle) != EmulatorKind.Unknown)
            .Select(w => new DesktopWindowInfo(w.Handle, w.Name, w.ClassName,
                w.ScreencapMethod, w.MouseMethod, w.KeyboardMethod)).ToList();
    }

    public static EmulatorKind GetWindowKind(IntPtr window)
    {
        var display = User32.FindChildWindow(window, "nemudisplay");
        if (display != IntPtr.Zero && User32.GetAncestor(display, 2) == window) return EmulatorKind.MuMu;
        display = User32.FindChildWindow(window, "TheRender");
        return display != IntPtr.Zero && User32.GetAncestor(display, 2) == window ? EmulatorKind.LDPlayer : EmulatorKind.Unknown;
    }

    public RECT? GetViewport(IntPtr window)
    {
        if (window == IntPtr.Zero || User32.IsIconic(window)) return null;
        if (!IsAdb) return User32.GetClientRectScreen(window);
        var display = User32.FindChildWindow(window, "nemudisplay");
        if (display == IntPtr.Zero) display = User32.FindChildWindow(window, "TheRender");
        var bounds = display == IntPtr.Zero ? null : User32.GetClientRectScreen(display);
        return bounds is { Width: > 0, Height: > 0 } rect
            ? WindowGeometry.FitAspectRatio(rect, 16, 9) : null;
    }

    internal byte[]? CapturePcWin32Screen(IntPtr hwnd, int maxWidth)
    {
        lock (_captureLock)
        {
            if (_disposed || ActiveSource != GameCaptureSource.Pc) return null;
            var selected = Settings.PcCaptureMethod;
            if (_pcTarget != (hwnd, selected))
            {
                ResetPcController();
                _pcTarget = (hwnd, selected);
                _pcLog = new();
                _pcRetryAfter = default;
            }
            if (selected == PcCaptureMethod.Legacy)
            {
                _pcLog.Active(PcCaptureMethod.Legacy);
                _status = _status with { CaptureDetails = "Legacy · 传统截图" };
                return null;
            }
            if (_clock.GetUtcNow() < _pcRetryAfter) return null;
            var mode = selected == PcCaptureMethod.Auto ? PcCaptureMethod.FramePool : selected;
            var method = mode == PcCaptureMethod.PrintWindow
                ? Win32ScreencapMethod.PrintWindow : Win32ScreencapMethod.FramePool;
            // Windows Graphics Capture can composite the target's own popups into the frame.
            const uint enabledPopup = 6;
            var popup = method == Win32ScreencapMethod.FramePool ? User32.GetWindow(hwnd, enabledPopup) : hwnd;
            if (popup != hwnd && User32.IsWindowVisible(popup) && User32.GetWindowRect(popup, out var bounds)
                && User32.GetClientRectScreen(hwnd) is { } client && bounds.Left < client.Right && bounds.Right > client.Left
                && bounds.Top < client.Bottom && bounds.Bottom > client.Top)
            {
                _pcLog.Failed(mode, "overlapping owned popup");
                _status = _status with { CaptureDetails = "FramePool 可能包含游戏弹窗，暂时回退传统截图" };
                return null;
            }
            var watch = Stopwatch.StartNew();
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                // Maa can restore minimized windows. Check again after linking and before each retry.
                if (!CanCapture()) return null;
                var stage = "connection failed";
                try
                {
                    if (_win32 is null)
                    {
                        _win32 = _connectWin32(hwnd, method) ?? throw new IOException("PC 窗口连接失败");
                        if (!CanCapture()) return null;
                    }
                    stage = "capture failed";
                    var bmp = _win32.Capture(maxWidth);
                    if (!CanCapture()) return null;
                    stage = "black or invalid frame";
                    if (!GameWin32Controller.HasVisiblePixels(bmp))
                        throw new IOException("PC 截图全黑或无效");
                    _pcLog.Active(mode, retried: attempt > 1);
                    _status = _status with { CaptureDetails = $"{method} · 截图耗时 · {watch.ElapsedMilliseconds} ms" };
                    return bmp;
                }
                catch (Exception ex)
                {
                    ResetPcController();
                    _pcLog.Failed(mode, stage, ex, retry: attempt == 1);
                }
            }
            _pcRetryAfter = _clock.GetUtcNow().AddSeconds(60);
            _status = _status with { CaptureDetails = $"{method} 失败，已回退传统截图，60 秒后重试" };
            return null;
        }

        bool CanCapture() => User32.IsWindowVisible(hwnd) && !User32.IsIconic(hwnd);
    }

    public Task<byte[]?> CaptureForConnectionTestAsync(int maxWidth)
        => Task.Run(() => CaptureAdbScreen(maxWidth, waitForInitialDisplay: true));

    /// <summary>Captures the selected ADB device; its dimensions also bound information-panel scrolling.</summary>
    public byte[]? CaptureAdbScreen(int maxWidth, bool waitForInitialDisplay = false)
    {
        lock (_captureLock)
        {
            if (_disposed || !IsAdb || _clock.GetUtcNow() < _retryAfter) return null;
            string? fallback = null;
            try
            {
                var window = FindGameWindow();
                if (!IsAdb || Settings.Source == GameCaptureSource.Auto && window == IntPtr.Zero) return null;
                if (_controller is null)
                {
                    if (!File.Exists(Settings.AdbPath))
                        throw new IOException("请选择有效的 adb.exe 路径");
                    if (string.IsNullOrWhiteSpace(Settings.AdbSerial))
                        throw new IOException("请填写 ADB 连接地址或选择发现的设备");
                }
                if (!RefreshDisplay(waitForInitialDisplay)) return null;
                var captureRevision = CaptureRevision;
                var display = _display!;
                AdbCaptureFrame? frame = null;
                var enhancedName = EnhancedCaptureName;
                if (enhancedName is not null)
                {
                    fallback = (display.DisplayId, _uniquePackage) switch
                    {
                        (not 0, _) => "增强截图仅支持屏幕 0",
                        (_, false) => "存在同包名的多个游戏屏幕",
                        _ when _clock.GetUtcNow() < _enhancedRetryAfter => $"{_enhancedFailure}，冷却中",
                        _ => null,
                    };
                    if (fallback is null) frame = CaptureEnhanced(display, maxWidth, enhancedName, out fallback);
                }
                if (frame is null)
                {
                    if (_enhancedConfig is not null) ResetController();
                    frame = CaptureOrdinary(display, maxWidth);
                }

                var (bytes, width, height, elapsedMs) = frame;
                var method = _enhancedConfig is not null ? enhancedName : "普通 ADB";
                var details = fallback is null ? method : $"{method}（{fallback}）";
                details += $" · 截图耗时 · {elapsedMs} ms";
                if (bytes is null)
                {
                    _status = new(GameConnectionState.Failed, $"当前画面 {width}×{height}，请设置为横屏 16∶9", details);
                    return null;
                }
                FindGameWindow();
                if (captureRevision != CaptureRevision) return null;
                _screenWidth = width;
                _screenHeight = height;
                _status = new(GameConnectionState.Connected, $"ADB 已连接 · {display.Label} · {width}×{height} · {method}", details);
                _retryAfter = default;
                return bytes;
            }
            catch (Exception ex)
            {
                var message = waitForInitialDisplay ? ex.Message : $"{ex.Message}（5 秒后重试）";
                _status = new(GameConnectionState.Failed, message, fallback is null ? null : $"普通 ADB（{fallback}）");
                AppLogger.Warn("AdbCapture", message);
                ResetController();
                _forceEncode = false;
                if (_display is not null)
                {
                    _display = null;
                    Interlocked.Exchange(ref _captureRevision, Interlocked.Increment(ref _nextRevision));
                }
                _retryAfter = _clock.GetUtcNow().AddSeconds(5);
                if (Settings.Source == GameCaptureSource.Auto)
                {
                    SwitchAutoSource(null);
                    _nextAutoProbe = _retryAfter = _clock.GetUtcNow().AddSeconds(5);
                }
                return null;
            }
        }
    }

    private AdbCaptureFrame? CaptureEnhanced(AdbGameDisplay display, int maxWidth, string name, out string? fallback)
    {
        fallback = null;
        var config = _enhancedConfig;
        if (config is null)
        {
            (config, fallback) = _findEnhancedConfig(Settings.Emulator, Settings.AdbPath, Settings.AdbSerial);
            if (config is not null) ResetController();
        }
        if (config is not null)
        {
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    var frame = ReadFrame(display, config, maxWidth);
                    if (frame.Bytes is null)
                        throw new IOException($"增强截图返回了 {frame.Width}×{frame.Height}，预期横屏 16∶9");
                    fallback = null;
                    return frame;
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("AdbCapture", $"{name}第 {attempt} 次失败：{ex.Message}");
                    ResetController();
                }
            }
            fallback = $"{name}重连后仍失败";
        }
        _enhancedFailure = fallback;
        _enhancedRetryAfter = _clock.GetUtcNow().AddMinutes(1);
        return null;
    }

    private AdbCaptureFrame CaptureOrdinary(AdbGameDisplay display, int maxWidth)
    {
        try
        {
            return ReadFrame(display, null, maxWidth);
        }
        catch (Exception ex) when (display.DisplayId == 0 && !_forceEncode && ex is IOException or MaaException)
        {
            AppLogger.Warn("AdbCapture", $"主屏 ADB 自动择优失败，切换到 Encode：{ex.Message}");
            _forceEncode = true;
            ResetController();
            return ReadFrame(display, null, maxWidth);
        }
    }

    private AdbCaptureFrame ReadFrame(AdbGameDisplay display, EmulatorCaptureConfig? config, int maxWidth)
    {
        if (_controller is null)
        {
            _status = new(GameConnectionState.Connecting, "正在连接游戏屏幕…");
            ConnectController(display, config);
        }
        return _controller!.Capture(maxWidth);
    }

    private void ConnectController(AdbGameDisplay display, EmulatorCaptureConfig? config)
    {
        var screencap = GameAdbController.ChooseScreencapMethods(display, config, _forceEncode);
        var tryMaaTouch = display.DisplayId == 0 && !_useAdbShell;
        var controller = tryMaaTouch ? _connect(Settings, display, config, AdbInputMethods.Maatouch, screencap) : null;
        if (controller is null)
        {
            controller = _connect(Settings, display, config, AdbInputMethods.AdbShell, screencap)
                ?? throw new IOException("ADB 连接失败，请检查设备与连接地址");
            if (tryMaaTouch)
            {
                _useAdbShell = true;
                AppLogger.Warn("AdbInput", "MaaTouch 连接失败，已切换到 AdbShell");
            }
        }
        _controller = controller;
        Volatile.Write(ref _enhancedConfig, config);
    }

    private void ResetPcController()
    {
        _win32?.Dispose();
        _win32 = null;
    }

    private void ResetController()
    {
        ResetPcController();
        _pcTarget = default;
        _pcRetryAfter = default;
        _controller?.Dispose();
        _controller = null;
        Volatile.Write(ref _enhancedConfig, null);
    }

    public void Dispose()
    {
        lock (_captureLock)
        {
            _disposed = true;
            ResetController();
        }
    }

    public bool ScrollInformationPanelDown(long? expectedRevision = null)
        => SendAdbGesture((width, height) => ((int)(width * .35), (int)(height * .72),
            (int)(width * .35), (int)(height * .64), 200), expectedRevision);

    public bool ScrollInformationPanelUp(long? expectedRevision = null)
        => SendAdbGesture((width, height) => ((int)(width * .35), (int)(height * .30),
            (int)(width * .35), (int)(height * .85), 200), expectedRevision);

    internal bool ScrollEnemyPanel(System.Drawing.Point point, System.Drawing.Size frame, long revision, int pulses)
    {
        if (IsAdb)
            return SendAdbGesture((w, h) =>
            {
                int x = point.X * w / frame.Width, y = point.Y * h / frame.Height;
                return (x, y, x, y - Math.Sign(pulses) * h / 9, 220);
            }, revision);
        var window = FindGameWindow();
        if (CaptureRevision != revision || window == IntPtr.Zero || User32.GetClientRectScreen(window) is not { } bounds
            || Math.Abs(bounds.Width * (double)frame.Height / frame.Width - bounds.Height) > 2) return false;
        var client = new System.Drawing.Point(point.X * bounds.Width / frame.Width, point.Y * bounds.Height / frame.Height);
        return new MaaScrollService().TryScrollAtPoint(window, -480 * Math.Sign(pulses), client, Math.Abs(pulses));
    }

    internal bool CanRetryCapturedPoint(System.Drawing.Point point, int width, int height)
    {
        var window = FindGameWindow();
        return IsAdb || (window != IntPtr.Zero && User32.GetClientRectScreen(window) is { } bounds
            && Math.Abs(bounds.Width * (double)height / width - bounds.Height) <= 2
            && User32.CheckClickTarget(window, bounds.Left + point.X * bounds.Width / width,
                bounds.Top + point.Y * bounds.Height / height) == ClickResult.Sent);
    }

    internal ClickResult ClickCapturedPoint(System.Drawing.Point point, int width, int height, long captureRevision)
    {
        var window = FindGameWindow();
        if (CaptureRevision != captureRevision) return ClickResult.StaleCapture;
        if (IsAdb)
            return SendAdbGesture((nativeWidth, nativeHeight) =>
            {
                int x = point.X * nativeWidth / width, y = point.Y * nativeHeight / height;
                return (x, y, x, y, 35);
            }, captureRevision) ? ClickResult.Sent : ClickResult.AdbUnconfirmed;
        if (window == IntPtr.Zero || User32.GetClientRectScreen(window) is not { } bounds) return ClickResult.MissingWindow;
        if (Math.Abs(bounds.Width * (double)height / width - bounds.Height) > 2) return ClickResult.SizeChanged;
        return User32.ClickClientPoint(window, bounds, point.X * bounds.Width / width, point.Y * bounds.Height / height);
    }

    private bool IsCurrentGestureTarget(AdbGameDisplay display, long revision)
    {
        FindGameWindow();
        if (!_disposed && !_awaitingFocusedDisplay && revision == CaptureRevision)
        {
            try
            {
                var selected = AdbGameScreens.Select(_findDisplays(Settings), Settings);
                FindGameWindow();
                if (!_disposed && !_awaitingFocusedDisplay && revision == CaptureRevision &&
                    selected.DisplayId == display.DisplayId && selected.PackageName == display.PackageName &&
                    selected.PhysicalDisplayId == display.PhysicalDisplayId && (!display.IsFocused || selected.IsFocused))
                    return true;
            }
            catch (IOException ex)
            {
                AppLogger.Warn("AdbInput", ex.Message);
            }
        }
        Interlocked.Exchange(ref _refreshDisplay, 1);
        return false;
    }

    private bool SendAdbGesture(Func<int, int, (int X1, int Y1, int X2, int Y2, int Duration)> gesture, long? expectedRevision = null)
    {
        lock (_captureLock)
        {
            if (_disposed || _controller is null || _display is not { } display) return false;
            var revision = expectedRevision ?? CaptureRevision;
            if (!IsCurrentGestureTarget(display, revision)) return false;
            var (x1, y1, x2, y2, duration) = gesture(_screenWidth, _screenHeight);
            if (_controller.Swipe(x1, y1, x2, y2, duration)) return true;
            if (display.DisplayId != 0 || _useAdbShell || !IsCurrentGestureTarget(display, revision)) return false;

            _useAdbShell = true;
            AppLogger.Warn("AdbInput", "MaaTouch 滑动失败，切换到 AdbShell");
            var config = _enhancedConfig;
            ResetController();
            try
            {
                ConnectController(display, config);
                return IsCurrentGestureTarget(display, revision) && _controller!.Swipe(x1, y1, x2, y2, duration);
            }
            catch (IOException ex)
            {
                AppLogger.Warn("AdbInput", ex.Message);
                return false;
            }
        }
    }
}
