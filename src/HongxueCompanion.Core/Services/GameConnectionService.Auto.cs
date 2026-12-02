using HongxueCompanion.Core.Models;
using MaaFramework.Binding;

namespace HongxueCompanion.Core.Services;

public sealed partial class GameConnectionService
{
    internal sealed record AutoEmulator(GameConnectionSettings Settings, EmulatorWindow Window);

    private readonly Func<IntPtr> _findPcWindow;
    private readonly Func<GameConnectionSettings, AutoEmulator?> _findAutoEmulator;
    private volatile GameCaptureSource _autoSource = GameCaptureSource.Auto;
    private IntPtr _autoPcWindow;
    private int _autoWindowLost;
    private DateTimeOffset _nextAutoProbe;
    private Task<AutoEmulator?>? _autoProbe;

    public Task DetectAutoSourceAsync() => Task.Run(() => RefreshAutoSource(waitForDiscovery: true));

    internal void RefreshAutoSource(bool waitForDiscovery = false)
    {
        if (Settings.Source != GameCaptureSource.Auto || !Monitor.TryEnter(_captureLock)) return;
        try
        {
            if (_disposed) return;
            var pc = _findPcWindow();
            if (pc != IntPtr.Zero)
            {
                if (_autoSource != GameCaptureSource.Pc || _autoPcWindow != pc)
                {
                    SwitchAutoSource(GameCaptureSource.Pc);
                    _autoPcWindow = pc;
                    _status = new(GameConnectionState.Pc, "已找到明日方舟 PC 客户端");
                }
                return;
            }

            if (_autoSource == GameCaptureSource.Pc || Interlocked.Exchange(ref _autoWindowLost, 0) != 0)
                SwitchAutoSource(null);
            if (_autoSource == GameCaptureSource.Adb) return;
            if (_autoProbe == null && _clock.GetUtcNow() >= _nextAutoProbe)
            {
                var settings = Settings;
                _autoProbe = Task.Run(() => _findAutoEmulator(settings));
                _status = new(GameConnectionState.Connecting, "未找到 PC 客户端，正在检测模拟器…");
            }
            if (_autoProbe is not { } probe || !(probe.IsCompleted || waitForDiscovery)) return;
            _autoProbe = null;
            _nextAutoProbe = _clock.GetUtcNow().AddSeconds(5);
            AutoEmulator? match;
            try { match = probe.GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or TimeoutException or MaaException)
            {
                AppLogger.Warn("AdbCapture", $"自动检测失败：{ex.Message}");
                match = null;
            }
            if (_findPcWindow() is var appeared && appeared != IntPtr.Zero)
            {
                SwitchAutoSource(GameCaptureSource.Pc);
                _autoPcWindow = appeared;
                _status = new(GameConnectionState.Pc, "已找到明日方舟 PC 客户端");
                return;
            }
            if (match == null)
            {
                _status = new(GameConnectionState.Connecting, "暂未找到可唯一匹配的游戏窗口或模拟器");
                return;
            }
            SwitchAutoSource(GameCaptureSource.Adb, match);
            _status = new(GameConnectionState.Connecting, $"未找到 PC 客户端，已匹配模拟器 · {match.Window.Name}");
        }
        finally { Monitor.Exit(_captureLock); }
    }

    private void SwitchAutoSource(GameCaptureSource? source, AutoEmulator? match = null)
    {
        lock (_windowLock)
        {
            ResetController();
            _display = null;
            _displayRead = null;
            _screenWidth = _screenHeight = 0;
            _nextDisplayRead = _retryAfter = _enhancedRetryAfter = default;
            _nextAutoProbe = default;
            _lastForeground = _confirmedWindow = IntPtr.Zero;
            _awaitingFocusedDisplay = _forceEncode = _useAdbShell = false;
            _autoPcWindow = IntPtr.Zero;
            _autoProbe = null;
            Interlocked.Exchange(ref _autoWindowLost, 0);
            _window = match?.Window.Handle ?? IntPtr.Zero;
            _windowProcessId = match?.Window.ProcessId ?? 0;
            _windowKind = match?.Window.Kind ?? EmulatorKind.Unknown;
            if (match != null)
            {
                Settings = match.Settings;
                _windowTitle = match.Window.Name;
            }
            _autoSource = source ?? GameCaptureSource.Auto;
            Interlocked.Exchange(ref _captureRevision, Interlocked.Increment(ref _nextRevision));
        }
    }

    private AutoEmulator? FindAutoEmulator(GameConnectionSettings settings)
    {
        var windows = FindEmulatorWindows().ToArray();
        return windows.Length == 0 ? null :
            MatchAutoEmulator(settings, windows, EmulatorDiscovery.FindDevices(settings.AdbPath), _findDisplays);
    }

    internal static AutoEmulator? MatchAutoEmulator(GameConnectionSettings settings, IReadOnlyList<EmulatorWindow> windows,
        IReadOnlyList<AdbDeviceInfo> discovered, Func<GameConnectionSettings, IReadOnlyList<AdbGameDisplay>> findDisplays)
    {
        var devices = discovered
            .Select(device => (Device: device, Kind: EmulatorDiscovery.Kind(device.Name, device.AdbPath))).ToArray();
        var matches = new List<AutoEmulator>();
        foreach (var (device, kind) in devices)
        {
            if (kind == EmulatorKind.Unknown) continue;
            var candidates = windows.Where(window => window.Kind == kind).ToArray();
            var named = candidates.Where(window => device.Name.StartsWith(window.Name + "-", StringComparison.Ordinal)).ToArray();
            if (named.Length == 1) candidates = named;
            else if (named.Length != 0 || devices.Count(candidate => candidate.Kind == kind) != 1) continue;
            if (candidates.Length != 1) continue;
            var window = candidates[0];
            bool sameDevice = device.AdbSerial == settings.AdbSerial && kind == settings.Emulator;
            var found = settings with
            {
                AdbPath = device.AdbPath, AdbSerial = device.AdbSerial, Emulator = kind, WindowTitle = window.Name,
                AndroidPackageName = sameDevice ? settings.AndroidPackageName : "",
                AndroidDisplayId = sameDevice ? settings.AndroidDisplayId : null,
            };
            try
            {
                if (findDisplays(found).Count > 0) matches.Add(new(found, window));
            }
            catch (IOException ex) { AppLogger.Info("AdbCapture", $"自动检测实例未就绪：{ex.Message}"); }
        }
        if (matches.Count == 1) return matches[0];
        var preferred = matches.Where(match => match.Settings.AdbSerial == settings.AdbSerial &&
            match.Window.Name == settings.WindowTitle).ToArray();
        return preferred.Length == 1 ? preferred[0] : null;
    }
}
