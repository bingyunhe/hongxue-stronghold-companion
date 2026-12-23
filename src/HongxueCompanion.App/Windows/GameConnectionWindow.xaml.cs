// Modified for ASP Assistant Arknights on 2026-11-12; see NOTICE.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using MaaFramework.Binding;
using Microsoft.Win32;

namespace HongxueCompanion.App.Windows;

/// <summary>
/// Chooses where screenshots come from. ADB is tested first (status strip shows the frame it read);
/// a passing test turns the button into 应用, and editing any field asks for a new test.
/// </summary>
public partial class GameConnectionWindow : Window
{
    private enum Tone { Neutral, Busy, Ok, Error }

    private readonly ScreenCaptureService _capture;
    private readonly SettingsManager _settings;
    private bool _busy;
    private bool _loading = true;
    private bool _manualEdited;
    /// <summary>An ADB connection that passed the test for the current fields.</summary>
    private GameConnectionService? _tested;
    private GameConnectionService? _autoCandidate;
    private readonly Func<GameConnectionSettings, GameConnectionService> _createConnection;

    internal sealed record DeviceChoice(AdbDeviceInfo Device)
    {
        public string Name => Device.Name;
        public string Serial => Device.AdbSerial;
        public EmulatorKind Kind => EmulatorDiscovery.Kind(Device.Name, Device.AdbPath);
    }

    internal sealed record WindowChoice(DesktopWindowInfo Window)
    {
        public string Label => $"{(GameConnectionService.GetWindowKind(Window.Handle) == EmulatorKind.LDPlayer ? "雷电" : "MuMu")} · {Window.Name}";
    }

    public GameConnectionWindow(ScreenCaptureService capture, SettingsManager settings)
        : this(capture, settings, source => new GameConnectionService(source)) { }

    internal GameConnectionWindow(ScreenCaptureService capture, SettingsManager settings,
        Func<GameConnectionSettings, GameConnectionService> createAutoConnection)
    {
        _capture = capture;
        _settings = settings;
        _createConnection = createAutoConnection;
        InitializeComponent();
        WindowUiScale.PrepareCentered(this);
        var saved = capture.Connection.Settings;
        PcCaptureSelector.ItemsSource = new[]
        {
            new { Method = PcCaptureMethod.Auto, Label = "自动（优先 FramePool）" },
            new { Method = PcCaptureMethod.FramePool, Label = "FramePool · 窗口截图" },
            new { Method = PcCaptureMethod.PrintWindow, Label = "PrintWindow · 窗口截图" },
            new { Method = PcCaptureMethod.Legacy, Label = "Legacy · 传统截图" },
        };
        PcCaptureSelector.SelectedValue = Enum.IsDefined(saved.PcCaptureMethod) ? saved.PcCaptureMethod : PcCaptureMethod.Auto;
        AdbPathBox.Text = saved.AdbPath;
        AdbSerialBox.Text = saved.AdbSerial;
        FollowFocusedGameToggle.IsChecked = saved.FollowFocusedGame;
        MuMuEnhancedCaptureToggle.IsChecked = saved.PreferMuMuEnhancedCapture;
        LDPlayerEnhancedCaptureToggle.IsChecked = saved.PreferLDPlayerEnhancedCapture;
        // A saved manual address is only visible in the manual section, so open it.
        ManualToggle.IsChecked = !string.IsNullOrWhiteSpace(saved.AdbSerial);
        RefreshWindows();
        PcMode.IsChecked = saved.Source == GameCaptureSource.Pc;
        AdbMode.IsChecked = saved.Source == GameCaptureSource.Adb;
        AutoMode.IsChecked = saved.Source == GameCaptureSource.Auto;
        _loading = false;
        UpdateMode();
        if (saved.Source != GameCaptureSource.Pc)
        {
            var status = capture.Connection.ConnectionStatus;
            SetStatus(Tone.Neutral, "当前连接", status.CaptureDetails is { } details ? $"{status.Message}\n{details}" : status.Message);
        }
        Closing += (_, e) => e.Cancel = _busy;
        Loaded += async (_, _) => { if (IsAuto) await DetectAutoAsync(); };
        Closed += (_, _) => { _autoCandidate?.Dispose(); _tested?.Dispose(); };
    }

    private bool IsAdb => AdbMode.IsChecked == true;
    private bool IsAuto => AutoMode.IsChecked == true;

    internal void FitContentHeight(double scale)
    {
        var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
        ConnectionTitleBar.Measure(unconstrained);
        ConnectionFooter.Measure(unconstrained);
        ConnectionBody.MaxHeight = Math.Max(0,
            (MaxHeight - 2) / scale - ConnectionTitleBar.DesiredSize.Height - ConnectionFooter.DesiredSize.Height);
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        DragMove();
        WindowUiScale.RefitContentWindow(this);
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (!_busy) Close();
    }

    private async void OnSourceChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateMode();
        if (IsAuto && IsLoaded) await DetectAutoAsync();
    }

    private string? ActivePcDetails()
    {
        var connection = _capture.Connection;
        return connection.ActiveSource == GameCaptureSource.Pc ? connection.ConnectionStatus.CaptureDetails : null;
    }

    private void UpdateMode()
    {
        AdbSettings.Visibility = IsAdb ? Visibility.Visible : Visibility.Collapsed;
        PcCaptureSettings.Visibility = IsAdb ? Visibility.Collapsed : Visibility.Visible;
        PcSettings.Visibility = !IsAdb && !IsAuto ? Visibility.Visible : Visibility.Collapsed;
        AutoSettings.Visibility = IsAuto ? Visibility.Visible : Visibility.Collapsed;
        NoDevicesText.Visibility = DeviceSelector.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateEnhancedCaptureOptions();
        if (IsAuto)
        {
            ApplyButton.Content = "保存并应用";
        }
        else if (IsAdb)
        {
            ApplyButton.Content = _tested is null ? "测试并应用" : "应用";
            if (_tested is null) SetStatus(Tone.Neutral, "还没有测试", "选好实例和游戏窗口后点「测试并应用」，会先读一张画面确认。");
        }
        else
        {
            ApplyButton.Content = "保存并应用";
            using var pc = _createConnection(new GameConnectionSettings { Source = GameCaptureSource.Pc });
            var window = pc.FindGameWindow();
            var rect = pc.GetViewport(window);
            PcWindowText.Text = rect is { } r ? $"当前：明日方舟 · {r.Right - r.Left}×{r.Bottom - r.Top}"
                : window != IntPtr.Zero ? "找到了明日方舟窗口，但它现在最小化了" : "没有找到明日方舟窗口，打开游戏后会自动连接";
            if (rect is not null)
            {
                const string subtitle = "商店、Ban 位和地图识别都从这个窗口截图";
                SetStatus(Tone.Ok, "已找到游戏窗口", ActivePcDetails() is { Length: > 0 } details ? $"{subtitle}\n{details}" : subtitle);
            }
            else SetStatus(Tone.Neutral, "等待游戏窗口", "保存后，打开或恢复明日方舟窗口即可识别");
        }
    }

    private async void OnDetectAuto(object sender, RoutedEventArgs e) => await DetectAutoAsync();

    private async Task DetectAutoAsync()
    {
        if (_busy) return;
        _autoCandidate?.Dispose();
        _autoCandidate = _createConnection(NewSettings(false, null) with { Source = GameCaptureSource.Auto });
        SetBusy(true);
        SetStatus(Tone.Busy, "正在自动检测…", "");
        try
        {
            await _autoCandidate.DetectAutoSourceAsync();
            var source = _autoCandidate.ActiveSource;
            SetStatus(source == null ? Tone.Neutral : Tone.Ok, _autoCandidate.Status,
                source == null ? "保存后会继续检测，也可以在这里重新检测。" :
                source == GameCaptureSource.Pc ? ActivePcDetails() ?? "" : "");
        }
        finally { SetBusy(false); }
    }

    private void SetStatus(Tone tone, string title, string text, BitmapSource? preview = null)
    {
        if (tone == Tone.Error && IsAdb)
            FeedbackReport.RecordConnectionFailure(title, text);
        var (fill, border, icon, glyph, titleBrush) = tone switch
        {
            Tone.Ok => ("SuccessTintBrush", "SuccessBorderBrush", "SuccessBrush", "✓", "SuccessTextBrush"),
            Tone.Error => ("DangerTintBrush", "DangerBorderBrush", "DangerBrush", "!", "TextPrimaryBrush"),
            Tone.Busy => ("AccentTintBrush", "AccentBorderBrush", "AccentBrush", "…", "AccentBrush"),
            _ => ("SectionBackgroundBrush", "BorderBrush", "TextSecondaryBrush", "i", "TextPrimaryBrush"),
        };
        StatusStrip.SetResourceReference(Border.BackgroundProperty, fill);
        StatusStrip.SetResourceReference(Border.BorderBrushProperty, border);
        StatusIcon.SetResourceReference(Border.BackgroundProperty, icon);
        StatusTitle.SetResourceReference(TextBlock.ForegroundProperty, titleBrush);
        StatusGlyph.Text = glyph;
        StatusTitle.Text = title;
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        PreviewImage.Source = preview;
        PreviewFrame.Visibility = preview is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Any edit after a passing test asks for a new one.</summary>
    private void InvalidateTest()
    {
        if (_loading || _busy || _tested is null) return;
        _tested.Dispose();
        _tested = null;
        UpdateMode();
    }

    private void OnInputChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        InvalidateTest();
        if (sender == PcCaptureSelector)
        {
            _autoCandidate?.Dispose();
            _autoCandidate = null;
        }
        if (sender == AdbPathBox || sender == AdbSerialBox)
        {
            _manualEdited = true;
            DeviceSelector.SelectedItem = null;
            DisplaySelector.ItemsSource = null;
            RefreshWindows(reset: true);
        }
        UpdateEnhancedCaptureOptions();
    }

    private EmulatorKind DeviceKind => DeviceSelector.SelectedItem is DeviceChoice { Kind: not EmulatorKind.Unknown } device
        ? device.Kind : EmulatorDiscovery.Kind("", AdbPathBox.Text);

    private EmulatorKind SelectedKind(DesktopWindowInfo? window)
        => window is null ? DeviceKind : GameConnectionService.GetWindowKind(window.Handle);

    private void UpdateEnhancedCaptureOptions()
    {
        var kind = IsAdb ? SelectedKind((WindowSelector.SelectedItem as WindowChoice)?.Window) : EmulatorKind.Unknown;
        MuMuEnhancedCaptureToggle.Visibility = kind == EmulatorKind.MuMu ? Visibility.Visible : Visibility.Collapsed;
        LDPlayerEnhancedCaptureToggle.Visibility = kind == EmulatorKind.LDPlayer ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnManualToggled(object sender, RoutedEventArgs e)
        => ManualPanel.Visibility = ManualToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private async void OnDiscover(object sender, RoutedEventArgs e)
    {
        InvalidateTest();
        SetBusy(true);
        SetStatus(Tone.Busy, "正在查找 ADB 设备…", "");
        try
        {
            var path = AdbPathBox.Text.Trim();
            var devices = await Task.Run(() =>
            {
                return EmulatorDiscovery.FindDevices(path);
            });
            var choices = devices.Select(d => new DeviceChoice(d)).ToList();
            _loading = true;
            DeviceSelector.ItemsSource = choices;
            NoDevicesText.Visibility = choices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoDevicesText.Text = "没有发现设备。确认模拟器已启动，或在下方手动填写路径和地址。";
            DeviceSelector.SelectedItem = choices.FirstOrDefault(c => c.Serial == AdbSerialBox.Text.Trim())
                ?? (choices.Count == 1 ? choices[0] : null);
            _loading = false;
            if (choices.Count == 0)
            {
                ManualToggle.IsChecked = true;
                SetStatus(Tone.Error, "没有发现设备", "确认模拟器已启动，再点「发现设备」；也可以手动填写 ADB 路径和地址。");
            }
            else SetStatus(Tone.Neutral, $"发现 {choices.Count} 个实例", "选中正在运行游戏的那个，再选对应的游戏窗口。");
            RefreshWindows();
        }
        catch (Exception ex) { SetStatus(Tone.Error, "查找设备失败", ex.Message); return; }
        finally { _loading = false; SetBusy(false); }
        if (DeviceSelector.SelectedItem is DeviceChoice selected) await UseDeviceAsync(selected);
    }

    private async void OnDeviceSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _busy) return;
        if (DeviceSelector.SelectedItem is DeviceChoice choice) await UseDeviceAsync(choice);
        else UpdateEnhancedCaptureOptions();
    }

    private async Task UseDeviceAsync(DeviceChoice choice)
    {
        InvalidateTest();
        _loading = true;
        AdbPathBox.Text = choice.Device.AdbPath;
        AdbSerialBox.Text = choice.Device.AdbSerial;
        AdbMode.IsChecked = true;
        DisplaySelector.ItemsSource = null;
        _manualEdited = false;
        _loading = false;
        UpdateMode();
        RefreshWindows(reset: true);
        await RefreshDisplaysAsync();
    }

    private void OnBrowseAdb(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "ADB 程序 (adb.exe)|adb.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) AdbPathBox.Text = dialog.FileName;
    }

    private void OnRefreshWindows(object sender, RoutedEventArgs e) => RefreshWindows();

    private void RefreshWindows(bool reset = false)
    {
        var previous = reset ? IntPtr.Zero : (WindowSelector.SelectedItem as WindowChoice)?.Window.Handle
            ?? _capture.Connection.FindGameWindow();
        var device = DeviceSelector.SelectedItem as DeviceChoice;
        var kind = DeviceKind;
        if (!_manualEdited && device is null && kind == EmulatorKind.Unknown)
            kind = _capture.Connection.Settings.Emulator;
        var choices = GameConnectionService.FindGameWindows()
            .Where(w => kind == EmulatorKind.Unknown || GameConnectionService.GetWindowKind(w.Handle) == kind)
            .Select(w => new WindowChoice(w)).ToList();
        WindowSelector.ItemsSource = choices;
        WindowSelector.SelectedItem = choices.FirstOrDefault(w => w.Window.Handle == previous);
        if (WindowSelector.SelectedItem is null && device is not null)
        {
            var named = choices.Where(w => device.Name.StartsWith(w.Window.Name + "-", StringComparison.Ordinal)).ToList();
            if (named.Count == 1) WindowSelector.SelectedItem = named[0];
        }
        if (WindowSelector.SelectedItem is null && choices.Count == 1) WindowSelector.SelectedIndex = 0;
        UpdateEnhancedCaptureOptions();
    }

    private async void OnRefreshDisplays(object sender, RoutedEventArgs e) => await RefreshDisplaysAsync();

    private bool HasAdbPath(string operation)
    {
        if (!string.IsNullOrWhiteSpace(AdbPathBox.Text)) return true;
        ManualToggle.IsChecked = true;
        SetStatus(Tone.Error, operation, "ADB 路径为空。请先点「发现设备」选择正在运行的模拟器，或点「浏览…」选择该模拟器的 adb.exe。");
        ConnectionBody.ScrollToBottom();
        return false;
    }

    private async Task RefreshDisplaysAsync()
    {
        InvalidateTest();
        if (!HasAdbPath("刷新屏幕失败")) return;
        var previous = DisplaySelector.SelectedItem as AdbGameDisplay;
        var settings = NewSettings(true, (WindowSelector.SelectedItem as WindowChoice)?.Window);
        SetBusy(true);
        SetStatus(Tone.Busy, "正在查找明日方舟屏幕…", "");
        try
        {
            var displays = await Task.Run(() => AdbGameScreens.Find(settings));
            _loading = true;
            DisplaySelector.ItemsSource = displays;
            DisplaySelector.SelectedItem = displays.FirstOrDefault(d => previous is not null && d.DisplayId == previous.DisplayId && d.PackageName == previous.PackageName)
                ?? displays.FirstOrDefault(d => d.IsFocused)
                ?? (displays.Count == 1 ? displays[0] : null);
            _loading = false;
            SetStatus(displays.Count == 0 ? Tone.Error : Tone.Neutral,
                displays.Count == 0 ? "未找到游戏屏幕" : $"发现 {displays.Count} 个游戏屏幕",
                displays.Count == 0 ? "请在所选模拟器打开明日方舟官服或B服，再刷新屏幕。" : "确认游戏窗口和屏幕后，测试画面再应用。");
        }
        catch (Exception ex) { DisplaySelector.ItemsSource = null; SetStatus(Tone.Error, "查找屏幕失败", ex.Message); }
        finally { _loading = false; SetBusy(false); }
    }

    private GameConnectionSettings NewSettings(bool adb, DesktopWindowInfo? window) => new()
    {
        Source = adb ? GameCaptureSource.Adb : GameCaptureSource.Pc,
        PcCaptureMethod = (PcCaptureMethod)PcCaptureSelector.SelectedValue,
        AdbPath = AdbPathBox.Text.Trim(),
        AdbSerial = AdbSerialBox.Text.Trim(),
        WindowTitle = window?.Name ?? _capture.Connection.Settings.WindowTitle,
        Emulator = SelectedKind(window),
        AndroidPackageName = (DisplaySelector.SelectedItem as AdbGameDisplay)?.PackageName ?? "",
        AndroidDisplayId = (DisplaySelector.SelectedItem as AdbGameDisplay)?.DisplayId,
        FollowFocusedGame = FollowFocusedGameToggle.IsChecked == true,
        PreferMuMuEnhancedCapture = MuMuEnhancedCaptureToggle.IsChecked == true,
        PreferLDPlayerEnhancedCapture = LDPlayerEnhancedCaptureToggle.IsChecked == true,
    };

    private GameConnectionService NewCandidate(bool adb, DesktopWindowInfo? window)
        => new(NewSettings(adb, window), window?.Handle ?? IntPtr.Zero);

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (IsAuto)
        {
            await ApplyAsync(_autoCandidate ?? _createConnection(NewSettings(false, null) with { Source = GameCaptureSource.Auto }));
            return;
        }
        if (!IsAdb)
        {
            await ApplyAsync(NewCandidate(false, null));
            return;
        }
        if (_tested is not null)
        {
            await ApplyAsync(_tested);
            return;
        }
        if (!HasAdbPath("测试画面失败")) return;
        var window = (WindowSelector.SelectedItem as WindowChoice)?.Window;
        if (window is null)
        {
            SetStatus(Tone.Error, "还没选游戏窗口", "测试画面前，请打开所选模拟器里的明日方舟，刷新并选择对应窗口。");
            return;
        }
        if (DisplaySelector.SelectedItem is not AdbGameDisplay)
        {
            await RefreshDisplaysAsync();
            if (DisplaySelector.SelectedItem is not AdbGameDisplay)
            {
                ConnectionBody.ScrollToBottom();
                return;
            }
        }
        var candidate = NewCandidate(true, window);
        SetBusy(true);
        SetStatus(Tone.Busy, "正在连接并读取画面", "首次连接需要几秒");
        try
        {
            var png = await candidate.CaptureForConnectionTestAsync(_capture.MaxCaptureWidth);
            if (png is null) throw new IOException(candidate.Status);
            if (candidate.FindGameWindow() == IntPtr.Zero || candidate.GetViewport(window.Handle) is null)
                throw new IOException("游戏显示区域不可用，请恢复对应模拟器窗口后重试。");
            var (preview, width, height) = Decode(png);
            _tested = candidate;
            var status = candidate.ConnectionStatus;
            var summary = preview is null ? status.Message : $"{candidate.CurrentDisplay?.Label} · {width}×{height}";
            SetStatus(Tone.Ok, "已读到画面", $"{summary} · 点「应用」开始使用\n{status.CaptureDetails}", preview);
            ApplyButton.Content = "应用";
        }
        catch (Exception ex)
        {
            candidate.Dispose();
            SetStatus(Tone.Error, "读不到画面", $"{ex.Message} 确认实例已启动、地址正确，再点「发现设备」。");
        }
        finally
        {
            SetBusy(false);
            ConnectionBody.ScrollToBottom();
        }
    }

    private async Task ApplyAsync(GameConnectionService candidate)
    {
        SetBusy(true);
        try
        {
            await _settings.SaveGameConnectionAsync(candidate.Settings);
            _capture.SetConnection(candidate);
            if (ReferenceEquals(_autoCandidate, candidate)) _autoCandidate = null;
            if (!ReferenceEquals(_tested, candidate)) _tested?.Dispose();
            _tested = null;
            _busy = false;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            SetStatus(Tone.Error, "保存失败", ex.Message);
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ApplyButton.IsEnabled = CancelButton.IsEnabled = !busy;
        PcCaptureSelector.IsEnabled = !busy;
        AutoSettings.IsEnabled = AdbSettings.IsEnabled = AutoMode.IsEnabled = PcMode.IsEnabled = AdbMode.IsEnabled = !busy;
    }

    /// <summary>A small preview plus the real frame size.</summary>
    private static (BitmapSource? Image, int Width, int Height) Decode(byte[] png)
    {
        try
        {
            var frame = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var scale = Math.Min(1.0, 256.0 / frame.PixelWidth);
            BitmapSource preview = new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale));
            preview.Freeze();
            return (preview, frame.PixelWidth, frame.PixelHeight);
        }
        catch { return (null, 0, 0); }
    }
}
