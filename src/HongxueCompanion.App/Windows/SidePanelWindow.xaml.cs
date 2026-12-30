// Modified for ASP Assistant Regulation on 2026-11-13; see NOTICE.
using System.Collections.ObjectModel;
using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Navigation;
using System.Windows.Threading;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow : Window
{
    public OperatorBrowseViewModel OperatorBrowseVm { get; }
    public EquipmentBrowseViewModel EquipmentBrowseVm { get; }
    internal EquipmentProviderIndex EquipmentProviderIndex { get; private set; }
    private Dictionary<string, Operator> _guideOperators;
    internal Func<string, bool> IsOperatorUnavailable { get; }
    public TrackingViewModel TrackingVm { get; }
    public GameStateViewModel GameStateVm { get; }
    public BanViewModel BanVm { get; }
    public EnemyViewModel EnemyVm { get; }
    public LineupViewModel LineupVm { get; }
    public LineupPlannerViewModel PlannerVm { get; private set; } = null!;

    public event Action? ManualScanRequested;
    public event Action? GameConnectionRequested;
    public event Action? TopmostPreferenceChanged;
    public event Action<string, bool>? BanToggleRequested;

    private void OnProjectAddressNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception)
        {
            ShowToast(e.Uri.Scheme == "mqqapi" ? "未能打开 QQ 客户端，可在 QQ 中搜索群号 1104531618。" : $"无法打开默认浏览器，请手动访问：{e.Uri.AbsoluteUri}");
        }
    }

    private readonly LineupShareService _lineupShareService;
    private IReadOnlyList<Operator> _allOperators;
    private IReadOnlyList<Equipment> _allEquipment;
    private IReadOnlyList<Strategy> _allStrategies;
    private LineupPlanner _lineupPlanner;
    private IReadOnlyList<CovenantInfo> _covenants;
    private readonly DispatcherTimer _toastHideTimer;

    private readonly UpdateService _updateService = new();
    private readonly MirrorChyanCdkStore _mirrorChyanCdk;
    private readonly GitHubTokenStore _githubToken;
    private bool _isCheckingForUpdates;
    private bool _hasCheckedForUpdates;
    private readonly SettingsManager _settingsManager;
    private GameDataReloadCoordinator? _dataReload;
    private HotDataUpdateService? _hotDataService;
    private bool _dataFellBack;
    private bool _hotDataBusy;
    private CancellationTokenSource? _dataCheck;
    private bool _automaticDataCheck;
    internal SklandAccountSession SklandAccount { get; }
    private SidePanelPositionSettings _positionSettings;
    private RECT? _lastGameRect;
    private IntPtr _lastTopmostForeground;
    private bool _atBottom;
    private bool _hadGameWindow;
    internal InformationCaptureVisibility CaptureVisibility { get; } = new();
    internal bool SuppressGameOverlay => IsAssistantHidden && _positionSettings.HideOverlayWithAssistant;
    internal event Action<bool>? FocusHideRequested;
    private MainWindowCloseBehavior _closeBehavior;
    private bool _closeRequestPending;
    public GameShopTheme GameTheme { get; private set; }
    public event Action<GameShopTheme>? GameThemeChanged;
    public event Action<bool>? AutomaticGameThemeChanged;
    public bool AutomaticGameTheme => AutomaticThemeToggle.IsChecked == true;
    private UpdateInfo? _pendingUpdate;
    private Task? _downloadTask;
    private bool _isDownloadReady;
    private UpdateDialog? _openUpdateDialog;
    private double _lastUpdateProgress;
    private string? _downloadError;

    // 用户意图追踪
    private double? _userHeightDip;       // 用户手动设置的逻辑高度，跨 DPI 时不反复取整
    private double _preferredWidthDip;
    private bool _isProgrammaticChange;   // 程序正在设置位置/尺寸，抑制事件响应
    private bool _isRestoring;            // 正在从最小化恢复，抑制事件响应
    private WindowState _previousWindowState;
    private WindowState? _stateBeforeGameMinimized;
    private bool _isUserMovingOrSizing;
    private RECT? _moveStartRect;

    // Global hotkey (Ctrl+Shift+/) for manual screenshot scan
    private const int HotkeyIdManualScan = 0x4153; // 'AS' — arbitrary unique app-scoped ID
    private HwndSource? _hwndSource;

    // 全屏状态追踪
    private bool _wasFullscreen;
    private bool _fullscreenBannerDismissed;

    public SidePanelWindow(
        OperatorBrowseViewModel operatorVm,
        EquipmentBrowseViewModel equipmentVm,
        TrackingViewModel trackingVm,
        GameStateViewModel gameStateVm,
        BanViewModel banVm,
        EnemyViewModel enemyVm,
        LineupViewModel lineupVm,
        LineupShareService lineupShareService,
        IReadOnlyList<Operator> allOperators,
        IReadOnlyList<Equipment> allEquipment,
        IReadOnlyList<Strategy> allStrategies,
        SettingsManager settingsManager,
        GameShopTheme gameTheme,
        SidePanelPositionSettings positionSettings,
        LineupPlanner? lineupPlanner = null,
        IReadOnlyList<CovenantInfo>? covenants = null,
        SidebarAppearance? appearance = null,
        MainWindowCloseBehavior closeBehavior = MainWindowCloseBehavior.Ask)
    {
        _appearance = appearance ?? new SidebarAppearance();
        OperatorBrowseVm = operatorVm;
        EquipmentBrowseVm = equipmentVm;
        TrackingVm = trackingVm;
        GameStateVm = gameStateVm;
        BanVm = banVm;
        EnemyVm = enemyVm;
        LineupVm = lineupVm;
        TrackingVm.SavedLineups = lineupVm.Lineups;
        _lineupShareService = lineupShareService;
        _allOperators = allOperators;
        _allEquipment = allEquipment;
        _allStrategies = allStrategies;
        _lineupPlanner = lineupPlanner ?? new LineupPlanner(allOperators, covenants ?? []);
        _covenants = covenants ?? [];
        _settingsManager = settingsManager;
        _mirrorChyanCdk = new(settingsManager.PreferencesDirectory);
        _githubToken = new(settingsManager.PreferencesDirectory);
        _positionSettings = positionSettings;
        GameTheme = gameTheme;

        InitializeComponent();
        ConfigurationDirectoryText.Text = settingsManager.DirectoryPath;
        _closeBehavior = closeBehavior;
        CloseBehaviorSelector.SelectedIndex = (int)closeBehavior;
        UpdateCloseButtonTooltip();
        CloseBehaviorSelector.SelectionChanged += OnCloseBehaviorChanged;
        InitGameStartSettings(new());
        _preferredWidthDip = Width;
        if (positionSettings.Placement is { } placement)
        {
            _preferredWidthDip = Math.Clamp(placement.WidthDip, MinWidth, MaxWidth);
            Width = _preferredWidthDip;
            _userHeightDip = placement.HeightDip;
        }
        WindowUiScale.Register();
        void RegisterPage(UiScaleTarget target, TabItem tab, CheckBox toggle)
        {
            tab.SetValue(WindowUiScale.PageTargetProperty, target);
            ((DependencyObject)tab.Content).SetValue(WindowUiScale.PageTargetProperty, target);
            var row = (DockPanel)toggle.Parent;
            row.Tag = tab;
            _rows.Add(target.ToString(), row);
        }
        RegisterPage(UiScaleTarget.Codex, CodexTab, CodexNavigationToggle);
        RegisterPage(UiScaleTarget.Tracking, TrackingTab, TrackingNavigationToggle);
        RegisterPage(UiScaleTarget.Lineups, LineupsTab, LineupsNavigationToggle);
        RegisterPage(UiScaleTarget.RunInfo, RunInfoTab, RunInfoNavigationToggle);
        RegisterPage(UiScaleTarget.History, HistoryTab, HistoryNavigationToggle);
        _tabs = new(MainTabs.Items.Cast<TabItem>());
        MainTabs.Items.Clear();
        MainTabs.ItemsSource = _tabs;
        InitNavigation(new());
        SyncUiScaleControls();
        ApplyUiScale();
        UiScaleSlider.ValueChanged += OnUiScaleValueChanged;
        CurrentVersionText.Text = $"v{AppVersion.ToString(3)}";
        RefreshMirrorChyanCdkStatus();
        RefreshGitHubTokenStatus();
        GameThemeSelector.SelectedIndex = (int)gameTheme;
        FollowModeThemeToggle.IsChecked = _appearance.FollowModeTheme;
        UiThemeSelector.SelectedIndex = (int)_appearance.Theme;
        UiThemeSelector.Visibility = _appearance.FollowModeTheme ? Visibility.Collapsed : Visibility.Visible;
        SyncDayNightSelector();
        DayNightSelector.SelectionChanged += OnDayNightChanged;
        FollowModeThemeToggle.Checked += OnFollowModeThemeChanged;
        FollowModeThemeToggle.Unchecked += OnFollowModeThemeChanged;
        trackingVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TrackingViewModel.TerminalLevel) or nameof(TrackingViewModel.IsTerminalLevelRestored))
            {
                UpdateStatusChip();
                RefreshAidPool();
            }
            if (e.PropertyName == nameof(TrackingViewModel.Economy)) UpdateStatusChip();
            if (e.PropertyName == nameof(TrackingViewModel.OperatorProgress)) SklandView.RefreshRunFit();
        };
        UpdateStatusChip();
        MultiLineupTrackingToggle.IsChecked = trackingVm.TrackMultipleLineups;
        HoverEnabledToggle.IsChecked = positionSettings.HoverEnabled;
        HoverSide.SelectedIndex = positionSettings.HoverOnRight ? 1 : 0;
        ApplyHoverPreferences();
        HoverEnabledToggle.Checked += OnHoverPreferencesChanged;
        HoverEnabledToggle.Unchecked += OnHoverPreferencesChanged;
        HoverSide.SelectionChanged += OnHoverPreferencesChanged;
        FreeSidePanelMovementToggle.IsChecked = positionSettings.FreeMovement;
        ForceTopmostToggle.IsChecked = positionSettings.ForceTopmost;
        HideOverlayWithAssistantToggle.IsChecked = positionSettings.HideOverlayWithAssistant;
        FocusLossToggle.IsChecked = positionSettings.FocusLossEnabled;
        FocusLossSelector.SelectedIndex = positionSettings.TrayOnFocusLoss ? 1 : 0;
        FocusLossSelector.Visibility = positionSettings.FocusLossEnabled ? Visibility.Visible : Visibility.Collapsed;
        HideOverlayWithAssistantToggle.Checked += OnVisibilitySettingChanged;
        HideOverlayWithAssistantToggle.Unchecked += OnVisibilitySettingChanged;
        FocusLossToggle.Checked += OnVisibilitySettingChanged;
        FocusLossToggle.Unchecked += OnVisibilitySettingChanged;
        FocusLossSelector.SelectionChanged += OnVisibilitySettingChanged;
        UiThemeSelector.SelectionChanged += OnUiThemeChanged;
        GameThemeSelector.SelectionChanged += OnGameThemeChanged;
        MultiLineupTrackingToggle.Checked += OnMultipleLineupsChanged;
        MultiLineupTrackingToggle.Unchecked += OnMultipleLineupsChanged;
        FreeSidePanelMovementToggle.Checked += OnFreeSidePanelMovementChanged;
        FreeSidePanelMovementToggle.Unchecked += OnFreeSidePanelMovementChanged;
        ForceTopmostToggle.Checked += OnForceTopmostChanged;
        ForceTopmostToggle.Unchecked += OnForceTopmostChanged;

        _toastHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5),
        };
        _toastHideTimer.Tick += (_, _) => HideToast();

        SizeChanged     += OnSizeChanged;
        StateChanged    += OnStateChanged;
        Loaded += (_, _) =>
        {
            ApplyPageScale();
            if (_appearance.UiScale != 1) ApplyUiScale();
            if (!_positionSettings.FreeMovement || _positionSettings.Placement is not { } saved) return;
            _isProgrammaticChange = true;
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                var work = User32.GetMonitorGeometry((int)saved.Left, (int)saved.Top).WorkArea;
                saved = saved with { WidthDip = _preferredWidthDip * _appearance.UiScale };
                // 第一次移动使 HWND 切换到记忆位置所在屏幕，再使用该屏的 DPI 恢复尺寸。
                User32.SetWindowBounds(hwnd, WindowGeometry.RestoreBounds(saved, work, User32.GetWindowDpiScale(hwnd)));
                User32.SetWindowBounds(hwnd, WindowGeometry.RestoreBounds(saved, work, User32.GetWindowDpiScale(hwnd)));
            }
            finally { _isProgrammaticChange = false; }
        };

        trackingVm.GameState = gameStateVm;

        OperatorView.DataContext = operatorVm;
        MergeCustomOperatorsToggle.IsChecked = _appearance.MergeCustomOperatorsInCatalogue;
        operatorVm.MergeCustomOperators = _appearance.MergeCustomOperatorsInCatalogue;
        MergeCustomOperatorsToggle.Checked += OnMergeCustomOperatorsChanged;
        MergeCustomOperatorsToggle.Unchecked += OnMergeCustomOperatorsChanged;
        OperatorView.FilterSectionsChanged += async (sections, button) =>
            await SavePreferenceAsync(() => _settingsManager.SaveOperatorFilterSectionsAsync(sections), button);
        EquipmentView.DataContext = equipmentVm;
        ((ListBoxItem)CodexSegment.Items[0]).Tag = allOperators.Count(o => !o.IsRotatedOut);
        ((ListBoxItem)CodexSegment.Items[1]).Tag = allEquipment.Count;
        ((ListBoxItem)CodexSegment.Items[2]).Tag = allStrategies.Count;
        TrackingView.SetOperators(allOperators);
        TrackingView.SetEquipment(allEquipment);
        TrackingView.SetCovenantCalculator(lineupVm.Calculator);
        TrackingView.DataContext = trackingVm;
        EnemyView.DataContext = enemyVm;
        TrackingView.DeployPage.RoundEnemyPanel.DataContext = enemyVm;
        enemyVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EnemyViewModel.CurrentMode)) VersionView.RefreshMode();
            if (e.PropertyName == nameof(EnemyViewModel.Forecast))
                TrackingView.DeployPage.SetForecast(enemyVm.Forecast);
        };
        enemyVm.RouteRequested += round =>
        {
            if (TrackingTab.Visibility != Visibility.Visible) return;
            MainTabs.SelectedItem = TrackingTab;
            TrackingView.TrackingPageList.SelectedIndex = 2;
            TrackingView.DeployPage.PreviewRound(round);
            TrackingView.DeployPage.BoardCard.BringIntoView();
        };
        SklandAccount = new(new SklandCredentialStore(settingsManager.PreferencesDirectory), settingsManager.DataDirectory);
        HistoryView.Configure(SklandAccount, new SklandHistoryCache(Path.Combine(settingsManager.DataDirectory, "skland-history.json")),
            new SklandAvatarCache(settingsManager.DataDirectory),
            names => new SklandHistoryService(_allOperators, _allEquipment, _allStrategies, lineupVm.Calculator, names),
            () => _codexBosses, () => PlannerVm.CovenantDetails, OpenEditorAsync, PublishLineupToSklandAsync);
        LineupView.DataContext = lineupVm;
        LineupView.SetTracking(trackingVm);
        bool CovenantBlocked(string name) => _allOperators.Any(op => op.Name == name &&
            (CovenantBanRules.HasMissingCovenant(op, banVm.MissingCovenants) || CovenantBanRules.IsExcluded(op, banVm.BannedCovenants)));
        bool Unavailable(string name) => banVm.IsBanned(name) || CovenantBlocked(name);
        EquipmentProviderIndex = new(allOperators, allEquipment);
        IsOperatorUnavailable = Unavailable;
        operatorVm.SetBanChecker(Unavailable);
        _guideOperators = allOperators.GroupBy(op => op.Name).ToDictionary(group => group.Key, group => group.First());
        SklandView.Configure(SklandAccount, _lineupShareService.CreateGuideCatalogue(), () => GameStateVm.CurrentRound,
            (guide, stage) => SklandGuideFit.Analyze(guide, stage, _guideOperators, BanVm,
                PlannerVm.Strategy, LineupVm.HasRunInfo, _customRun), guide =>
        {
            var result = SklandGuideImporter.ParseLineup(guide.Item, guide.Resources, _allOperators, _allStrategies);
            return OpenEditorAsync(result.Lineup, result.Notice);
        }, (kind, key) => kind switch
        {
            "Operator" => _guideOperators.GetValueOrDefault(key),
            "Equipment" => _allEquipment.FirstOrDefault(e => e.Name == key),
            "Strategy" => _allStrategies.FirstOrDefault(s => s.Id == key || s.Name == key),
            "Covenant" => PlannerVm.CovenantDetails.FirstOrDefault(c => c.Name == key),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });
        SklandView.IsVisibleChanged += async (_, e) =>
        {
            if ((bool)e.NewValue) await SklandView.ShowAsync();
        };
        WireLineupView();

        OperatorView.IsTrackedCheck = trackingVm.IsTracked;
        EquipmentView.IsTrackedCheck = trackingVm.IsTracked;

        OperatorView.IsBannedCheck = banVm.IsBanned;
        OperatorView.IsCovenantBannedCheck = CovenantBlocked;
        OperatorView.ManageCustomOperatorsRequested += async () => await EditCustomRosterAsync();
        OperatorView.RecognizeCustomRequested += async () => await RecognizeCustomRosterAsync();
        OperatorView.CarryRequested += ToggleCustomCarry;
        OperatorView.CarryAdviceRequested += ToggleCarryAdvice;
        TrackingVm.SourcesChanged += _ => RefreshVisibleCarryAdvice();
        BanVm.BansChanged += RefreshVisibleCarryAdvice;
        PlannerVm.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(PlannerVm.Strategy))
            {
                RefreshVisibleCarryAdvice();
                SklandView.RefreshRunFit();
            }
        };

        OperatorView.TrackingRequested += (name, type) => trackingVm.AddTracking(name, type);
        OperatorView.UntrackingRequested += name => trackingVm.RemoveTracking(name);
        EquipmentView.TrackingRequested += (name, type) => trackingVm.AddTracking(name, type);
        EquipmentView.UntrackingRequested += name => trackingVm.RemoveTracking(name);
        TrackingView.RemoveTrackingRequested += name => trackingVm.RemoveTracking(name);
        TrackingView.ToggleAcquiredRequested += name => trackingVm.ToggleAcquired(name);
        TrackingView.ClearAllTrackingRequested += () =>
        {
            if (ConfirmDialog.Ask(this, "清空追踪", "清空所有干员和装备追踪目标？已拥有、精锐和数量记录会保留。", "清空追踪", danger: true))
                trackingVm.ClearAllTracking();
        };

        RunBanView.ClearBansRequested += () => banVm.ClearBans();
        RunBanView.ClearRunRequested += () =>
        {
            ClearCustomRun();
            banVm.ClearRunBans();
            operatorVm.ClearCovenantHighlights();
            TrackingView.DeployPage.SetRunCovenants(null, []);
            PlannerVm.OnlyCurrentRun = false;
        };
        RunBanView.ManualScanRequested += () => ManualScanRequested?.Invoke();
        OperatorView.BanToggleRequested += (name, banned) => BanToggleRequested?.Invoke(name, banned);

        banVm.BansChanged += () =>
        {
            Dispatcher.Invoke(() =>
            {
                OperatorView.RefreshBannedStates();
                operatorVm.NotifyBansChanged();
                RefreshAidPool();
                UpdateBanSummary();
                UpdateLineupRunInfo();
            });
        };
        UpdateBanSummary();

        void RefreshTrackingStates()
        {
            OperatorView.RefreshTrackingStates();
            EquipmentView.RefreshTrackingStates();
        }
        trackingVm.StageStateChanged += RefreshTrackingStates;
        trackingVm.SourcesChanged += _ => RefreshTrackingStates();
        trackingVm.TrackedOperators.CollectionChanged += (_, _) =>
        {
            if (!trackingVm.StageTargetsUpdating) RefreshTrackingStates();
        };
        trackingVm.TrackedEquipment.CollectionChanged += (_, _) =>
        {
            if (!trackingVm.StageTargetsUpdating) RefreshTrackingStates();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource.AddHook(WndProc);
        SystemBorder.Hide(hwnd);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0112 && (wParam.ToInt64() & 0xFFF0) == 0xF060) // WM_SYSCOMMAND, SC_CLOSE.
        {
            handled = true;
            Dispatcher.BeginInvoke(new Action(async () => await RequestUserCloseAsync()));
            return IntPtr.Zero;
        }
        if (msg == User32.WM_ENTERSIZEMOVE)
        {
            _isUserMovingOrSizing = true;
            _moveStartRect = User32.ReadWindowRect(hwnd);
        }
        if (msg == User32.WM_EXITSIZEMOVE)
        {
            _isUserMovingOrSizing = false;
            var bounds = User32.ReadWindowRect(hwnd);
            if (_moveStartRect is { } start && bounds.Width == start.Width && bounds.Height == start.Height
                && (bounds.Left != start.Left || bounds.Top != start.Top))
            {
                var work = User32.GetMonitorGeometry(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2).WorkArea;
                User32.SetWindowBounds(hwnd, WindowGeometry.SnapBounds(bounds, work, User32.GetWindowDpiScale(hwnd), _lastGameRect));
            }
            _moveStartRect = null;
            var placement = CaptureSidePanelPlacement();
            _userHeightDip = placement.HeightDip;
            _positionSettings = _positionSettings with
            {
                Placement = placement,
                FollowOffsetDip = !_positionSettings.FreeMovement && _lastGameRect is { } game
                    ? WindowGeometry.CaptureFollowOffset(game, placement, User32.GetWindowDpiScale(hwnd))
                    : _positionSettings.FollowOffsetDip,
            };
            _ = SavePreferenceAsync(() => _settingsManager.SaveSidePanelPositionAsync(_positionSettings), FreeSidePanelMovementToggle);
        }
        if (msg == User32.WM_HOTKEY)
        {
            handled = HandleShortcut(wParam.ToInt32());
            return IntPtr.Zero;
        }
        if (msg == 0x02E0) // Re-evaluate monitor bounds after WPF handles WM_DPICHANGED.
            Dispatcher.BeginInvoke(ApplyUiScale);
        return IntPtr.Zero;
    }

    /// <summary>对局信息 header: banned covenants, banned operators' portraits and the unusable count.</summary>
    private void UpdateBanSummary()
    {
        var byName = _allOperators.GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First());
        var banned = BanVm.BannedNames.Concat(_allOperators.Where(op => CovenantBanRules.IsExcluded(op, BanVm.BannedCovenants)).Select(op => op.Name))
            .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => byName.TryGetValue(n, out var op) ? op : new Operator { Name = n }).ToList();
        TrackingView.DeployPage.SetPoolBans(banned.Select(op => op.Name).ToHashSet(StringComparer.Ordinal));
        var recorded = OperatorBrowseVm.HighlightedCovenants;
        var incomplete = banned.SelectMany(op => op.CoreCovenants).ToHashSet(StringComparer.Ordinal);
        var available = _covenants.Where(c => c.BondType == "SEASON" && !BanVm.IsCovenantBanned(c.Name)
                && !incomplete.Contains(c.Name) && (recorded.Count == 0 || recorded.Contains(c.Name)))
            .Select(c => c.Name).ToList();
        RunBanView.DataContext = recorded.Count > 0 || BanVm.BannedCovenants.Count > 0 ? EnemyVm : null;
        RunBanView.SetBanSummary(BanVm.BannedCovenants, banned, available, recorded.Count > 0);
    }

    public void UpdateManualScanStatus(int pending)
        => RunBanView.UpdateManualScanStatus(pending);

    public void ApplyAutomaticCurrentRunFilters()
    {
        if (AutomaticCurrentRunFiltersToggle.IsChecked != true) return;
        OperatorBrowseVm.OnlyCurrentRun = true;
        PlannerVm.OnlyCurrentRun = true;
    }

    /// <summary>Settings card: source in the title, live status below, icon tinted by state (PC grey, ADB green / red).</summary>
    public void UpdateGameConnectionStatus(GameConnectionStatus status, GameCaptureSource? configured = null, GameCaptureSource? source = null)
    {
        var isAdb = configured == GameCaptureSource.Auto ? source == GameCaptureSource.Adb : status.State != GameConnectionState.Pc;
        var failed = status.State == GameConnectionState.Failed;
        var connected = status.State == GameConnectionState.Connected;
        GameConnectionTitle.Text = configured == GameCaptureSource.Auto ? source switch
        {
            GameCaptureSource.Pc => "截图来源 · 自动（PC 客户端）",
            GameCaptureSource.Adb => "截图来源 · 自动（模拟器 / ADB）",
            _ => "截图来源 · 自动",
        } : isAdb ? "截图来源 · 模拟器 / ADB" : "截图来源 · PC 客户端";
        GameConnectionStatus.Text = status.Message;
        GameConnectionStatus.ToolTip = status.CaptureDetails is { } details ? $"{status.Message}\n{details}" : status.Message;
        GameConnectionGlyph.Text = configured == GameCaptureSource.Auto && source == null ? "…" :
            !isAdb ? "PC" : failed ? "!" : connected ? "✓" : "…";
        var (fill, text) = !isAdb ? ("SectionBackgroundBrush", "TextSecondaryBrush")
            : failed ? ("DangerTintBrush", "DangerBrush")
            : connected ? ("SuccessTintBrush", "SuccessTextBrush") : ("AccentTintBrush", "AccentBrush");
        GameConnectionIcon.SetResourceReference(Border.BackgroundProperty, fill);
        GameConnectionGlyph.SetResourceReference(TextBlock.ForegroundProperty, text);
        GameConnectionStatus.SetResourceReference(TextBlock.ForegroundProperty,
            failed ? "TextPrimaryBrush" : connected ? "SuccessTextBrush" : "TextSecondaryBrush");
        GameConnectionButton.Content = failed ? "重新设置…" : "更改…";
    }

    private void OnGameConnection(object sender, RoutedEventArgs e) => GameConnectionRequested?.Invoke();

    public void SetBanProcessingMaskVisible(bool visible, string? message = null)
    {
        BanProcessingMask.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(message))
            BanProcessingMaskText.Text = message;
    }

    internal void InitOperatorFilterSections(OperatorFilterSections sections) => OperatorView.RestoreFilterSections(sections);

    public async Task StartUpdateCheckAsync()
    {
        await Task.Delay(3000);
        await CheckForUpdatesAsync(isManual: false);
    }

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(isManual: true);
    }

    internal Task<string?> LoadMirrorChyanCdkAsync() => _mirrorChyanCdk.LoadAsync();

    internal void InitHotData(GameDataReloadCoordinator reload, HotDataUpdateService service, bool enabled, bool fellBack)
    {
        _dataReload = reload;
        _hotDataService = service;
        _dataFellBack = fellBack;
        HotDataToggle.IsChecked = enabled;
        reload.SnapshotChanged += OnDataChanged;
        Closed += (_, _) =>
        {
            reload.SnapshotChanged -= OnDataChanged;
            _dataCheck?.Cancel();
            _dataReload = null;
        };
        RefreshHotData(fellBack ? "热更新数据不可用，已回退内置" : "空闲");
    }

    private void OnDataChanged(GameDataSnapshot data)
    {
        _dataFellBack = false;
        RefreshHotData(data.IsHotDataActive ? "已是最新" : "已回退内置");
        ShowToast(data.IsHotDataActive ? $"游戏数据已更新至 {data.DataVersion}" : "游戏数据已回退内置");
    }

    private void RefreshHotData(string? status = null)
    {
        if (_dataReload is not { } reload) return;
        var current = reload.Current;
        HotDataVersion.Text = $"{current.DataVersion}（{(current.IsHotDataActive ? "热更新" : "内置")}）";
        var pending = reload.PendingSnapshot;
        CheckHotDataButton.IsEnabled = !_hotDataBusy && pending == null;
        ApplyHotDataButton.Visibility = pending != null ? Visibility.Visible : Visibility.Collapsed;
        ApplyHotDataButton.IsEnabled = !_hotDataBusy;
        ResetHotDataButton.Visibility = current.IsHotDataActive ? Visibility.Visible : Visibility.Collapsed;
        ResetHotDataButton.IsEnabled = !_hotDataBusy && pending?.IsHotDataActive != false;
        if (pending != null)
            HotDataStatusText.Text = (pending.IsHotDataActive ? $"新数据 {pending.DataVersion}" : "内置数据") +
                " 将在局末或关闭编辑、发布窗口后生效";
        else if (status != null)
            HotDataStatusText.Text = status;
    }

    private async void OnToggleHotData(object sender, RoutedEventArgs e)
    {
        bool enabled = HotDataToggle.IsChecked == true;
        if (!enabled && _automaticDataCheck) _dataCheck?.Cancel();
        await SavePreferenceAsync(() => _settingsManager.SaveHotDataUpdateAsync(enabled), HotDataToggle);
    }

    private async void OnCheckHotData(object sender, RoutedEventArgs e) => await CheckHotDataAsync(manual: true);

    internal async Task<HotDataStatus?> CheckHotDataAsync(bool manual)
    {
        if (_hotDataBusy || _dataReload is not { PendingSnapshot: null } reload || _hotDataService == null) return null;
        if (!manual && (HotDataToggle.IsChecked != true || _updateService.IsDevBuild)) return null;
        var previous = HotDataStatusText.Text;
        _hotDataBusy = true;
        _automaticDataCheck = !manual;
        using var check = _dataCheck = new CancellationTokenSource();
        RefreshHotData("正在检查游戏数据…");
        try
        {
            var result = await _hotDataService.CheckAsync(reload.Current.Resolver, reload.StageAndActivateAsync, check.Token);
            RefreshHotData(result switch
            {
                HotDataStatus.UpToDate => "已是最新",
                HotDataStatus.BadVersion => "已跳过校验失败的数据版本",
                HotDataStatus.RequiresAppUpdate => "有新版数据，请先更新主程序",
                _ => null
            });
            return result;
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { RefreshHotData(previous); }
        catch (Exception ex)
        {
            var reason = ex switch
            {
                OperationCanceledException => "请求超时，请稍后重试",
                HttpRequestException { StatusCode: { } code } => $"服务器返回 {(int)code}，请稍后重试",
                HttpRequestException => "无法连接，请检查网络或代理",
                UriFormatException => "数据源地址无效",
                IOException or UnauthorizedAccessException => "读写失败，请检查磁盘空间和权限",
                _ => "数据校验或加载失败"
            };
            AppLogger.Warn("HotData", $"检查失败（{ex.GetType().Name}）：{reason}");
            RefreshHotData(manual ? $"检查失败（{reason}）" : previous);
        }
        finally
        {
            _dataCheck = null;
            _hotDataBusy = false;
            RefreshHotData();
        }
        return null;
    }

    private async Task CheckHotDataAfterUpdateAsync(GameDataReloadCoordinator reload)
    {
        UpdateStatusText.Text = "已是最新版本，正在检查游戏数据…";
        var result = await CheckHotDataAsync(manual: true);
        if (_dataReload != reload) return;
        if (reload.PendingSnapshot is { } pending)
        {
            UpdateStatusText.Text = pending.IsHotDataActive
                ? "已是最新版本，新游戏数据将在局末生效"
                : "已是最新版本，将在局末回退至内置游戏数据";
            return;
        }
        if (_hotDataBusy) return;
        UpdateStatusText.Text = result switch
        {
            HotDataStatus.Staged => $"已是最新版本，游戏数据已更新至 {reload.Current.DataVersion}",
            HotDataStatus.UpToDate => "已是最新版本，游戏数据已是最新",
            HotDataStatus.BadVersion => "已是最新版本，已跳过校验失败的数据版本",
            HotDataStatus.RequiresAppUpdate => "已是最新版本，但发现新版数据需更新主程序",
            _ => "已是最新版本（游戏数据检查失败，详见下方状态）"
        };
    }

    private void OnApplyHotData(object sender, RoutedEventArgs e)
    {
        if (!_hotDataBusy && _dataReload?.TryApplyPending() == false)
            ShowToast("当前仍在使用游戏数据，空闲后将自动应用");
    }

    private async void OnResetHotData(object sender, RoutedEventArgs e)
    {
        if (_hotDataBusy || _dataReload is not { Current.IsHotDataActive: true } reload) return;
        _hotDataBusy = true;
        RefreshHotData("正在回退内置数据…");
        try { await reload.ResetToBuiltinAsync(); }
        catch (Exception ex)
        {
            AppLogger.Warn("HotData", $"回退失败（{ex.GetType().Name}）");
            RefreshHotData("回退失败，请检查内置数据和目录权限");
        }
        finally
        {
            _hotDataBusy = false;
            RefreshHotData();
        }
    }

    internal async Task CheckForUpdatesAsync(bool isManual)
    {
        if (_isCheckingForUpdates || (!isManual && _hasCheckedForUpdates)) return;
        _hasCheckedForUpdates = true;

        if (_pendingUpdate is not null && (_downloadTask is { IsCompleted: false } || _isDownloadReady))
        {
            UpdateBanner.Visibility = Visibility.Visible;
            UpdateStatusText.Text = _isDownloadReady
                ? $"新版本 {_pendingUpdate.TagName} 已就绪，退出时安装并重新打开，也可点击“立即重启”"
                : $"正在下载新版本 {_pendingUpdate.TagName}…";
            return;
        }

        if (_updateService.IsDevBuild)
        {
            UpdateStatusText.Text = "当前为开发测试版（0.0.0），不检查自动更新";
            return;
        }

        _isCheckingForUpdates = true;
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = "正在检查…";
        UpdateStatusText.Text = "正在检查更新…";
        try
        {
            string? token;
            try { token = await _githubToken.LoadAsync(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                UpdateStatusText.Text = "无法读取本机保存的 GitHub Token，请重新填写或留空保存后重试。";
                return;
            }
            var info = await _updateService.CheckForUpdateAsync(hasMirrorCdk: _mirrorChyanCdk.HasSavedCdk, githubToken: token);
            if (info is null)
            {
                UpdateStatusText.Text = _updateService.LastError is null
                    ? "当前已是最新版本"
                    : _updateService.GitHubAccessNotice ?? $"检查失败：{_updateService.LastError}，请稍后重试";
                if (_updateService.LastError is not null)
                    AppLogger.Warn("Update", $"Update check failed: {FeedbackReport.Sanitize(_updateService.LastError)}");
                else if (isManual && _dataReload is { } reload && _hotDataService != null)
                    await CheckHotDataAfterUpdateAsync(reload);
                return;
            }

            if (_updateService.GitHubAccessNotice is { } notice) ShowToast(notice);
            if (!isManual && await _settingsManager.LoadSkippedVersionAsync() == info.TagName)
            {
                UpdateStatusText.Text = $"已跳过 {info.TagName}，可点击“检查更新”重新查看";
                return;
            }

            PresentAvailableUpdate(info);
        }
        finally
        {
            _isCheckingForUpdates = false;
            CheckUpdateButton.IsEnabled = true;
            CheckUpdateButton.Content = "检查更新";
        }
    }

    internal void PresentAvailableUpdate(UpdateInfo info)
    {
        _pendingUpdate = info;
        _downloadTask = null;
        _isDownloadReady = false;
        _downloadError = null;
        _lastUpdateProgress = 0;
        UpdateBannerText.Text = $"发现新版本 {info.TagName}";
        UpdateStatusText.Text = $"发现新版本 {info.TagName}，可查看说明并选择下载";
        UpdateActionIcon.Text = "↑ ";
        UpdateActionText.Text = "查看更新";
        UpdateBannerProgress.Visibility = Visibility.Collapsed;
        UpdateBannerPercent.Visibility = Visibility.Collapsed;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private bool _installDownloadedUpdateOnExit;

    private void StartUpdateDownload()
    {
        if (_downloadTask is { IsCompleted: false } || _isDownloadReady) return;
        UpdateBannerText.Text = $"正在下载 {_pendingUpdate!.TagName}";
        UpdateStatusText.Text = $"正在下载新版本 {_pendingUpdate.TagName}…";
        UpdateActionText.Text = "查看进度";
        UpdateBannerProgress.Visibility = Visibility.Visible;
        _installDownloadedUpdateOnExit = true;
        _downloadTask = RunBackgroundDownloadAsync(_pendingUpdate);
    }

    private async Task RunBackgroundDownloadAsync(UpdateInfo info)
    {
        _lastUpdateProgress = 0;
        _downloadError = null;
        UpdateBannerProgress.Value = 0;
        UpdateBannerPercent.Text = "0%";
        UpdateBannerPercent.Visibility = Visibility.Visible;
        _openUpdateDialog?.ReportProgress(0);
        bool showingTransferStatus = false;
        var progress = new Progress<double>(value =>
        {
            Dispatcher.Invoke(() =>
            {
                // Only the successful completion below can offer a restart.
                if (value >= 1 || _downloadError is not null || _isDownloadReady) return;
                if (showingTransferStatus && _updateService.TransferStatus is null && !_isDownloadReady)
                {
                    showingTransferStatus = false;
                    UpdateBannerText.Text = $"正在下载 {info.TagName}";
                    UpdateStatusText.Text = $"正在下载新版本 {info.TagName}…";
                }
                _lastUpdateProgress = value;
                UpdateBannerProgress.Value = value * 100;
                UpdateBannerPercent.Text = $"{(int)Math.Round(value * 100)}%";
                if (value >= 0.87 && _updateService.TransferProgress is null && _updateService.TransferStatus is null)
                    _openUpdateDialog?.ReportProgress(value);
            });
        });

        try
        {
            string? cdk = null;
            string? githubToken = null;
            if (info.FromMirrorChyan)
            {
                try { cdk = await _mirrorChyanCdk.LoadAsync(); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                {
                    MirrorChyanCdkStatus.Text = "无法读取已保存的 CDK，请重新填写。";
                }
                try { githubToken = await _githubToken.LoadAsync(); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                {
                    AppLogger.Warn("Update", $"无法读取已保存的 GitHub Token，将回退匿名检查：{ex.Message}");
                }
            }
            void ShowTransferStatus(string text) => Dispatcher.Invoke(() =>
            {
                showingTransferStatus = true;
                UpdateStatusText.Text = text;
                UpdateBannerText.Text = text;
                _openUpdateDialog?.ShowTransferStatus(text);
            });
            void ShowDownloadTransfer(UpdateTransferProgress transfer) =>
                Dispatcher.Invoke(() => _openUpdateDialog?.ReportTransfer(transfer));
            _updateService.TransferStatusChanged += ShowTransferStatus;
            _updateService.TransferProgressChanged += ShowDownloadTransfer;
            try { await _updateService.DownloadAndApplyUpdateAsync(info, progress, mirrorCdk: cdk, githubToken: githubToken); }
            finally
            {
                _updateService.TransferStatusChanged -= ShowTransferStatus;
                _updateService.TransferProgressChanged -= ShowDownloadTransfer;
            }

            _isDownloadReady = true;
            Dispatcher.Invoke(() =>
            {
                UpdateBannerProgress.Visibility = Visibility.Collapsed;
                UpdateBannerPercent.Text = "100%";
                UpdateBannerPercent.Visibility = Visibility.Visible;
                UpdateActionIcon.Text = "↻ ";
                UpdateBannerText.Text = $"新版本 {info.TagName} 已就绪";
                UpdateActionText.Text = "立即重启";
                UpdateStatusText.Text = $"新版本 {info.TagName} 已就绪，退出时安装并重新打开，也可点击“立即重启”";
                if (_updateService.DownloadNotice is { } notice)
                    UpdateStatusText.Text += $"。{notice}，已使用 GitHub Releases 下载。";
                _openUpdateDialog?.ReportProgress(1.0, _updateService.DownloadNotice);
            });
        }
        catch (Exception ex)
        {
            var reason = UpdateService.DescribeError(ex);
            if (ex is UpdateIntegrityException { IsDelta: true } ||
                info.Delta is not null && ex is InvalidDataException or System.Text.Json.JsonException or UpdateIntegrityException or FileNotFoundException)
            {
                _pendingUpdate = info with { Delta = null, ForceFullPackage = true };
                reason += info.FullSize > 0 ? $"。重试将下载完整包（{info.FullSize / 1_000_000d:0.00} MB）" : "。重试将下载完整包";
            }
            _downloadError = reason;
            AppLogger.Warn("Update", $"Download or apply failed: {reason}");
            Dispatcher.Invoke(() =>
            {
                UpdateBannerProgress.Visibility = Visibility.Collapsed;
                UpdateBannerPercent.Visibility = Visibility.Collapsed;
                UpdateBannerText.Text = "下载失败，查看详情";
                UpdateActionIcon.Text = "↺ ";
                UpdateActionText.Text = _updateService.HasSavedDownload ? "继续下载" : "重试";
                UpdateStatusText.Text = $"下载失败：{reason}，可在更新横幅中重试";
                _openUpdateDialog?.ReportFailure(reason, _updateService.HasSavedDownload);
            });
            _isDownloadReady = false;
        }
    }

    internal void InstallPreparedUpdateOnExit()
    {
        if (!_installDownloadedUpdateOnExit || !_isDownloadReady || _updateService.PendingScriptPath is null) return;
        try { _updateService.LaunchPendingUpdateScript(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Update", $"退出时无法启动安装程序：{ex.Message}");
        }
    }

    private void RestartForUpdate()
    {
        // 先让更新脚本接管，再退出本进程；脚本会等本进程结束后替换目录并启动新版。
        try
        {
            if (!_updateService.LaunchPendingUpdateScript())
            {
                UpdateStatusText.Text = "更新文件已失效，请点击“检查更新”重新下载";
                _isDownloadReady = false;
                return;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Update", $"无法启动更新程序：{ex.Message}");
            UpdateStatusText.Text = $"无法启动更新程序：{ex.Message}。辅助未关闭，可点击“立即重启”重试。";
            return;
        }

        UpdateStatusText.Text = "正在退出以完成更新…";
        System.Windows.Application.Current.Shutdown();
    }

    private void OnBannerAction(object sender, RoutedEventArgs e)
    {
        if (_isDownloadReady)
        {
            RestartForUpdate();
            return;
        }

        if (_pendingUpdate is null) return;

        if (_downloadError is not null && _updateService.HasSavedDownload)
        {
            StartUpdateDownload();
            return;
        }
        var dialog = new UpdateDialog(_pendingUpdate) { Owner = this };
        dialog.DownloadRequested += StartUpdateDownload;
        dialog.RestartRequested += RestartForUpdate;
        if (_downloadError is not null) dialog.ReportFailure(_downloadError, _updateService.HasSavedDownload);
        else if (_downloadTask is not null)
            dialog.ReportProgress(_lastUpdateProgress);
        if (_downloadTask is { IsCompleted: false } && _downloadError is null)
        {
            if (_updateService.TransferProgress is { } transfer) dialog.ReportTransfer(transfer);
            else if (_updateService.TransferStatus is { } status) dialog.ShowTransferStatus(status);
        }
        _openUpdateDialog = dialog;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            _openUpdateDialog = null;
        }
    }

    private async void OnSkipVersion(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null) return;
        _installDownloadedUpdateOnExit = false;
        if (_settingsManager is not null)
            await _settingsManager.SaveSkippedVersionAsync(_pendingUpdate.TagName);
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    public void SetGameMinimized(bool minimized)
    {
        if (_positionSettings.FocusLossEnabled) minimized = false;
        WindowState target;
        if (minimized)
        {
            if (WindowState == WindowState.Minimized)
                return;
            _stateBeforeGameMinimized = WindowState;
            target = WindowState.Minimized;
        }
        else
        {
            if (_stateBeforeGameMinimized is not { } previous)
                return;
            _stateBeforeGameMinimized = null;
            if (WindowState != WindowState.Minimized)
                return;
            target = previous;
        }
        _isProgrammaticChange = true;
        try { WindowState = target; }
        finally { _isProgrammaticChange = false; }
    }

    public void ClearGamePosition() => _lastGameRect = null;

    public void UpdateTopmost(IntPtr game, IntPtr foreground)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // A WPF window can have a hidden native owner above the sidebar. Check the entire owner chain.
        var owner = foreground == IntPtr.Zero ? IntPtr.Zero : User32.GetAncestor(foreground, 2);
        var guideHandle = _trackingGuide is null ? IntPtr.Zero : new WindowInteropHelper(_trackingGuide).Handle;
        while (owner != IntPtr.Zero && owner != hwnd && owner != game && owner != guideHandle)
            owner = User32.GetWindow(owner, 4);
        bool ownFocus = owner != IntPtr.Zero && (owner == hwnd || owner == guideHandle);
        bool gameExists = game != IntPtr.Zero && User32.IsWindow(game);
        bool gameVisible = gameExists && !User32.IsIconic(game);
        bool gameFocus = gameVisible && owner == game;
        _hadGameWindow |= gameExists;
        bool lost = _positionSettings.FocusLossEnabled && _hadGameWindow && !ownFocus && !gameFocus;
        if (foreground != IntPtr.Zero || gameExists && !gameVisible || !_positionSettings.FocusLossEnabled)
            FocusHideRequested?.Invoke(lost && _positionSettings.TrayOnFocusLoss);
        if (lost && !_positionSettings.TrayOnFocusLoss && !IsAssistantHidden && WindowState == WindowState.Normal)
        {
            if (!_atBottom || Topmost)
            {
                _atBottom = true;
                Topmost = false;
                User32.SetWindowLayer(hwnd, new IntPtr(1)); // HWND_BOTTOM
            }
            return;
        }
        _atBottom = false;
        var topmost = gameVisible && !lost
            && !IsAssistantHidden && WindowState == WindowState.Normal
            && (_positionSettings.ForceTopmost || gameFocus || ownFocus);
        // A topmost game can move above us when focus changes; raise without activating, once per transition.
        var refreshLayer = topmost && _positionSettings.ForceTopmost && foreground != _lastTopmostForeground;
        _lastTopmostForeground = foreground;
        if (!refreshLayer && Topmost == topmost && ((User32.GetWindowLong(hwnd, User32.GWL_EXSTYLE) & 8) != 0) == topmost) return;
        Topmost = topmost;
        var insertAfter = topmost ? new IntPtr(-1) : new IntPtr(-2);
        if (!topmost && !ownFocus && foreground != IntPtr.Zero && User32.IsWindow(foreground)
            && (User32.GetWindowLong(foreground, User32.GWL_EXSTYLE) & 8) == 0)
            insertAfter = foreground;
        User32.SetWindowLayer(hwnd, insertAfter);
        if (!topmost) return;

        // Windows can promote an owned dialog while leaving its owner behind another app.
        var dialogs = OwnedWindows;
        if (dialogs.Count == 0) return;
        if ((User32.GetWindowLong(hwnd, User32.GWL_EXSTYLE) & 8) == 0)
        {
            foreach (Window dialog in dialogs)
            {
                if (dialog.IsVisible) User32.SetWindowLayer(new WindowInteropHelper(dialog).Handle, new IntPtr(-2));
            }
            User32.SetWindowLayer(hwnd, new IntPtr(-1));
        }
        // A modal dialog disables the sidebar, so it must be raised last on both paths.
        foreach (Window dialog in dialogs)
        {
            if (dialog.IsVisible) User32.SetWindowLayer(new WindowInteropHelper(dialog).Handle, new IntPtr(-1));
        }
    }

    public void UpdatePosition(RECT gameRect, bool isFullscreen)
    {
        _lastGameRect = gameRect;
        if (IsAssistantHidden || WindowState != WindowState.Normal || _isUserMovingOrSizing) return;
        _isProgrammaticChange = true;
        try
        {
            if (isFullscreen != _wasFullscreen)
            {
                if (!_positionSettings.FreeMovement && _positionSettings.Placement is null)
                    _userHeightDip = null;
                _wasFullscreen    = isFullscreen;
                UpdateFullscreenBanner(isFullscreen);
            }

            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            var current = User32.ReadWindowRect(hwnd);
            if (_positionSettings.FreeMovement && _positionSettings.Placement is not null)
            {
                var work = User32.GetMonitorGeometry(current.Left + current.Width / 2, current.Top + current.Height / 2).WorkArea;
                User32.SetWindowBounds(hwnd, WindowGeometry.ClampBounds(current, work));
                return;
            }
            // Free movement without a saved place yet (first start): dock beside the game once, then remember it.
            var firstFreePlacement = _positionSettings.FreeMovement;
            var offset = _positionSettings.FollowOffsetDip;
            var scale = User32.GetWindowDpiScale(hwnd);
            var monitor = offset is null
                ? User32.GetMonitorGeometry(gameRect.Right - 1, gameRect.Top + gameRect.Height / 2)
                : User32.GetMonitorGeometry(
                    (int)Math.Clamp(gameRect.Right + offset.X * scale + current.Width / 2, int.MinValue, int.MaxValue),
                    (int)Math.Clamp(gameRect.Top + offset.Y * scale + current.Height / 2, int.MinValue, int.MaxValue));

            // 先将原生窗口移到目标屏，WPF 处理 DPI 变化后再读取该窗口的真实缩放。
            // 不对虚拟桌面的绝对坐标除以缩放率，避免不同 DPI 和负坐标屏幕错位。
            var centerX = current.Left + current.Width / 2;
            var centerY = current.Top + current.Height / 2;
            if (centerX < monitor.Bounds.Left || centerX >= monitor.Bounds.Right
                || centerY < monitor.Bounds.Top || centerY >= monitor.Bounds.Bottom)
            {
                var left = monitor.Bounds.Left + (monitor.Bounds.Width - current.Width) / 2;
                var top = monitor.Bounds.Top + (monitor.Bounds.Height - current.Height) / 2;
                User32.SetWindowBounds(hwnd, new RECT
                {
                    Left = left, Top = top, Right = left + current.Width, Bottom = top + current.Height,
                });
            }

            scale = User32.GetWindowDpiScale(hwnd);
            var target = offset is null
                ? WindowGeometry.SidePanelBounds(gameRect, monitor.WorkArea, scale, _preferredWidthDip * _appearance.UiScale, _userHeightDip, isFullscreen)
                : WindowGeometry.FollowBounds(gameRect, monitor.WorkArea, scale, _preferredWidthDip * _appearance.UiScale, _userHeightDip, isFullscreen, offset);
            User32.SetWindowBounds(hwnd, target);
            if (firstFreePlacement)
            {
                _positionSettings = _positionSettings with { Placement = CaptureSidePanelPlacement() };
                _ = SavePositionQuietlyAsync();
            }
        }
        finally
        {
            _isProgrammaticChange = false;
        }
    }

    private async Task SavePositionQuietlyAsync()
    {
        try { await _settingsManager.SaveSidePanelPositionAsync(_positionSettings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Settings", $"Could not save side panel position: {ex.Message}");
        }
    }

    private void UpdateFullscreenBanner(bool isFullscreen)
    {
        if (isFullscreen && !_fullscreenBannerDismissed)
            FullscreenBanner.Visibility = Visibility.Visible;
        else
            FullscreenBanner.Visibility = Visibility.Collapsed;
    }

    private void OnDismissFullscreenBanner(object sender, RoutedEventArgs e)
    {
        _fullscreenBannerDismissed = true;
        FullscreenBanner.Visibility = Visibility.Collapsed;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isUserMovingOrSizing || _isProgrammaticChange || _isRestoring) return;
        if (e.HeightChanged) _userHeightDip = e.NewSize.Height;
        if (e.WidthChanged) _preferredWidthDip = e.NewSize.Width / _appearance.UiScale;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized)
            _stateBeforeGameMinimized = null;
        if (_previousWindowState != WindowState.Normal && WindowState == WindowState.Normal)
        {
            _isRestoring = true;
            LayoutUpdated += ClearRestoringFlag;
        }
        _previousWindowState = WindowState;
    }

    private void ClearRestoringFlag(object? sender, EventArgs e)
    {
        _isRestoring = false;
        LayoutUpdated -= ClearRestoringFlag;
    }

    private void OnBrandTitleSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep measuring the title slot, but avoid a lone ellipsis next to the status chip.
        var title = (TextBlock)sender;
        title.Visibility = e.NewSize.Width < title.FontSize + 4 ? Visibility.Hidden : Visibility.Visible;
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnMinimize(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnSettingsCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectedIndex is applied while the later page elements are still being initialized.
        if (!IsInitialized) return;
        int selected = SettingsCategoryList.SelectedIndex;
        GameSettingsPage.Visibility = selected == 0 ? Visibility.Visible : Visibility.Collapsed;
        InterfaceSettingsPage.Visibility = selected == 1 ? Visibility.Visible : Visibility.Collapsed;
        KeySettingsPage.Visibility = selected == 2 ? Visibility.Visible : Visibility.Collapsed;
        AboutSettingsPage.Visibility = selected == 3 ? Visibility.Visible : Visibility.Collapsed;
        SettingsScroll.ScrollToTop();
    }

    internal void OpenHotkeySettings()
    {
        if (IsAssistantHidden) ToggleAssistantVisibilityRequested?.Invoke();
        if (!IsVisible) CaptureVisibility.ShowPanel(this);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (!SettingsOpen) SetSettingsOpen(true);
        SettingsCategoryList.SelectedIndex = 2;
        SettingsScroll.ScrollToTop();
    }

    private bool SettingsOpen => SettingsPanel.Visibility == Visibility.Visible && SettingsPanel.Tag as string != "closing";

    private void OnToggleSettings(object sender, RoutedEventArgs e) => SetSettingsOpen(!SettingsOpen);

    private void SetSettingsOpen(bool open)
    {
        if (open)
        {
            if (ReferenceHost.Content is ReferenceCatalogueView catalogue) catalogue.CloseDetails();
            SettingsPanel.Tag = null;
            SettingsPanel.Visibility = Visibility.Visible;
            PageTransition.SlideIn(SettingsPanel, fromX: 18);
        }
        else
        {
            SettingsPanel.Tag = "closing";
            PageTransition.SlideOut(SettingsPanel, toX: 18, () =>
            {
                if (SettingsPanel.Tag as string != "closing") return;
                SettingsPanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Tag = null;
            });
        }
    }

    private readonly ObservableCollection<TabItem> _tabs;
    private readonly Dictionary<string, DockPanel> _rows = [];

    public void InitNavigation(NavigationVisibility visibility)
    {
        CodexNavigationToggle.IsChecked = visibility.Codex;
        TrackingNavigationToggle.IsChecked = visibility.Tracking;
        LineupsNavigationToggle.IsChecked = visibility.Lineups;
        RunInfoNavigationToggle.IsChecked = visibility.RunInfo;
        HistoryNavigationToggle.IsChecked = visibility.History;
        NavigationRows.Children.Clear();
        foreach (var key in visibility.Order ?? NavigationVisibility.DefaultOrder)
            NavigationRows.Children.Add(_rows[key]);
        ApplyNavigation();
    }

    private void ApplyNavigation()
    {
        var selected = MainTabs.SelectedItem as TabItem;
        int count = _rows.Values.Count(row => row.Children.OfType<CheckBox>().Single().IsChecked == true);
        for (int i = 0; i < NavigationRows.Children.Count; i++)
        {
            var row = (DockPanel)NavigationRows.Children[i];
            var tab = (TabItem)row.Tag;
            var toggle = row.Children.OfType<CheckBox>().Single();
            if (_tabs[i] != tab) _tabs.Move(_tabs.IndexOf(tab), i);
            foreach (var button in row.Children.OfType<Button>())
                button.IsEnabled = (string)button.Tag == "-1" ? i > 0 : i < _tabs.Count - 1;
            bool visible = toggle.IsChecked == true;
            tab.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            toggle.IsEnabled = !visible || count > 1;
            toggle.ToolTip = visible && count == 1 ? "至少保留一个导航栏位" : null;
        }
        MainTabs.SelectedItem = selected is { Visibility: Visibility.Visible }
            ? selected : _tabs.First(tab => tab.Visibility == Visibility.Visible);
    }

    private async void OnMoveNavigation(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var row = (DockPanel)button.Parent;
        int index = NavigationRows.Children.IndexOf(row);
        int destination = index + ((string)button.Tag == "-1" ? -1 : 1);
        NavigationRows.Children.RemoveAt(index);
        NavigationRows.Children.Insert(destination, row);
        ApplyNavigation();
        await SaveNavigationAsync();
    }

    private async void OnResetNavigation(object sender, RoutedEventArgs e)
    {
        InitNavigation(new());
        await SaveNavigationAsync();
    }

    private async void OnNavigationChanged(object sender, RoutedEventArgs e)
    {
        ApplyNavigation();
        await SaveNavigationAsync();
    }

    private Task SaveNavigationAsync()
    {
        var visibility = new NavigationVisibility(CodexNavigationToggle.IsChecked == true, TrackingNavigationToggle.IsChecked == true,
            LineupsNavigationToggle.IsChecked == true, RunInfoNavigationToggle.IsChecked == true, HistoryNavigationToggle.IsChecked == true,
            [.. _tabs.Select(tab => PageTarget(tab).ToString())]);
        return SavePreferenceAsync(() => _settingsManager.SaveNavigationVisibilityAsync(visibility), NavigationOptions);
    }

    private static UiScaleTarget PageTarget(TabItem tab) => (UiScaleTarget)tab.GetValue(WindowUiScale.PageTargetProperty);

    /// <summary>Switching tabs fades the new page in with a short upward slide.</summary>
    private void OnMainTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, MainTabs) || !IsLoaded) return;
        if (MainTabs.SelectedItem is TabItem { Visibility: Visibility.Collapsed })
        {
            MainTabs.SelectedItem = e.RemovedItems.OfType<TabItem>().FirstOrDefault(tab => tab.Visibility == Visibility.Visible)
                ?? MainTabs.Items.Cast<TabItem>().First(tab => tab.Visibility == Visibility.Visible);
            return;
        }
        Dispatcher.BeginInvoke(ApplyPageScale, DispatcherPriority.Loaded);
        if (MainTabs.SelectedItem is TabItem { Content: FrameworkElement page }) PageTransition.SlideIn(page, fromY: 8);
    }

    private void UpdateStatusChip()
    {
        var level = TrackingVm.TerminalLevel;
        var terminal = level <= 0 || (TrackingVm.IsTerminalLevelRestored && TrackingVm.ManualTerminalLevel is null)
            ? "?" : level.ToString();
        var roundText = TrackingVm.Economy?.Round is > 0 and var round ? round.ToString() : "?";
        StatusTerminalText.Text = $"终端 {terminal} · 回合 {roundText}";
        StatusTerminalText.ToolTip = TrackingVm.TerminalLevelText;
    }

    // ── Appearance: 3 mode themes × day / night ────────────────────────────

    private SidebarAppearance _appearance;
    private bool _syncingAppearance;
    private bool _uiScaleChanged;
    private bool _syncingScaleControls;
    private bool _scaleInputDirty;
    private UiScaleTarget? _scaleEditorTarget;

    internal SidebarAppearance Appearance => _appearance;
    internal LoadoutIconIndex? LoadoutIcons { get; set; }
    internal string? DefaultOperatorSkill(string name) => _appearance.DefaultOperatorSkills.GetValueOrDefault(name);

    internal Task SetDefaultOperatorSkillAsync(string name, string skillId, Button button)
    {
        _appearance.DefaultOperatorSkills[name] = skillId;
        return SaveAppearanceAsync(button);
    }

    internal UiScaleTarget? ActiveScaleTarget => SettingsPanel.Visibility == Visibility.Visible || MainTabs.SelectedItem is not TabItem tab
        ? null : PageTarget(tab);

    private double EditedScale => _scaleEditorTarget is { } target ? _appearance.ScaleFor(target, _appearance.UiScale) : _appearance.UiScale;

    private void SyncUiScaleControls()
    {
        _syncingScaleControls = true;
        UiScaleSlider.Value = EditedScale * 100;
        UiScaleValueBox.Text = $"{EditedScale * 100:0}";
        UiScaleFollowToggle.Visibility = _scaleEditorTarget is null ? Visibility.Collapsed : Visibility.Visible;
        UiScaleFollowToggle.Content = _scaleEditorTarget == UiScaleTarget.OperatorPicker ? "跟随来源页面" : "跟随全局";
        UiScaleFollowToggle.IsChecked = _scaleEditorTarget is { } target && !_appearance.ScaleOverrides.ContainsKey(target);
        UiScaleValueBox.ToolTip = _scaleEditorTarget == UiScaleTarget.OperatorPicker && UiScaleFollowToggle.IsChecked == true
            ? "跟随来源时，实际比例在打开窗口时确定；输入数值可单独设置" : "支持75–150之间的整数百分比";
        ResetUiScaleButton.Content = _scaleEditorTarget is null ? "恢复100%" : "恢复跟随";
        UiScaleInputError.Visibility = Visibility.Collapsed;
        _scaleInputDirty = false;
        _syncingScaleControls = false;
    }

    private void ApplyPageScale()
    {
        if (!IsLoaded || MainTabs.SelectedItem is not TabItem tab) return;
        var ratio = _appearance.ScaleFor(PageTarget(tab), _appearance.UiScale) / _appearance.UiScale;
        if (tab.Content is ScaledViewport viewport)
        {
            if (ratio == 1) tab.Content = viewport.Detach();
            else viewport.ContentScale = ratio;
        }
        else if (ratio != 1)
        {
            var child = (FrameworkElement)tab.Content;
            tab.Content = null;
            tab.Content = new ScaledViewport(child, 278, 0) { ContentScale = ratio };
        }
    }

    private void ApplyUiScale()
    {
        var availableWidth = double.PositiveInfinity;
        RECT work = default;
        IntPtr hwnd = IntPtr.Zero;
        if (IsLoaded)
        {
            hwnd = new WindowInteropHelper(this).Handle;
            var bounds = User32.ReadWindowRect(hwnd);
            work = User32.GetMonitorGeometry(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2).WorkArea;
            availableWidth = work.Width / User32.GetWindowDpiScale(hwnd);
        }
        var programmatic = _isProgrammaticChange;
        _isProgrammaticChange = true;
        try
        {
            MinWidth = 0;
            MaxWidth = Math.Min(400 * _appearance.UiScale, availableWidth);
            MinWidth = Math.Min(280 * _appearance.UiScale, availableWidth);
            Width = Math.Min(_preferredWidthDip * _appearance.UiScale, availableWidth);
            SidebarScaleTransform.ScaleX = SidebarScaleTransform.ScaleY = _appearance.UiScale;
            ApplyPageScale();
            WindowUiScale.Refresh(_appearance);
            if (IsLoaded && !_isUserMovingOrSizing)
            {
                if (!_positionSettings.FreeMovement && _lastGameRect is { } game)
                    UpdatePosition(game, _wasFullscreen);
                else
                    User32.SetWindowBounds(hwnd, WindowGeometry.ClampBounds(User32.ReadWindowRect(hwnd), work));
            }
        }
        finally { _isProgrammaticChange = programmatic; }
    }

    private void OnUiScaleValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingScaleControls) return;
        SetEditedScale(e.NewValue / 100);
        SyncUiScaleControls();
    }

    private void SetEditedScale(double scale)
    {
        if (_scaleEditorTarget is { } target) _appearance.ScaleOverrides[target] = scale;
        else _appearance.UiScale = scale;
        _uiScaleChanged = true;
        if (_scaleEditorTarget is null) ApplyUiScale();
        else { ApplyPageScale(); WindowUiScale.Refresh(_appearance); }
    }

    private async void OnUiScaleTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _syncingScaleControls) return;
        if (!TryApplyScaleInput())
        {
            _syncingScaleControls = true;
            UiScaleTargetSelector.SelectedValue = _scaleEditorTarget;
            _syncingScaleControls = false;
            return;
        }
        var saving = CommitUiScaleAsync();
        _scaleEditorTarget = (UiScaleTarget?)UiScaleTargetSelector.SelectedValue;
        SyncUiScaleControls();
        await saving;
    }

    private void OnUiScaleInputChanged(object sender, TextChangedEventArgs e)
    {
        if (!_syncingScaleControls) _scaleInputDirty = true;
    }

    private bool TryApplyScaleInput()
    {
        if (!_scaleInputDirty) return true;
        var text = UiScaleValueBox.Text.Trim();
        if (text.EndsWith('%') || text.EndsWith('％')) text = text[..^1].TrimEnd();
        if (!int.TryParse(text, out var percent) || percent is < 75 or > 150)
        {
            UiScaleInputError.Visibility = Visibility.Visible;
            return false;
        }
        SetEditedScale(percent / 100.0);
        SyncUiScaleControls();
        return true;
    }

    private async void OnUiScaleInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SyncUiScaleControls(); e.Handled = true; return; }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (TryApplyScaleInput()) await CommitUiScaleAsync();
    }

    private async void OnUiScaleInputLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (TryApplyScaleInput()) await CommitUiScaleAsync();
    }

    private async void OnUiScaleFollowChanged(object sender, RoutedEventArgs e)
    {
        if (_scaleEditorTarget is not { } target) return;
        if (UiScaleFollowToggle.IsChecked == true) _appearance.ScaleOverrides.Remove(target);
        else _appearance.ScaleOverrides[target] = EditedScale;
        _uiScaleChanged = true;
        SyncUiScaleControls();
        ApplyPageScale();
        WindowUiScale.Refresh(_appearance);
        await CommitUiScaleAsync();
    }

    // Preview while dragging; persist only the completed gesture, including keyboard and focus changes.
    private async Task CommitUiScaleAsync()
    {
        if (!_uiScaleChanged) return;
        _uiScaleChanged = false;
        await SaveAppearanceAsync(UiScaleSlider);
    }

    private async void OnUiScaleDragCompleted(object sender, DragCompletedEventArgs e) => await CommitUiScaleAsync();
    private async void OnUiScaleMouseUp(object sender, MouseButtonEventArgs e) => await CommitUiScaleAsync();
    private async void OnUiScaleKeyUp(object sender, KeyEventArgs e) => await CommitUiScaleAsync();
    private async void OnUiScaleLostFocus(object sender, KeyboardFocusChangedEventArgs e) => await CommitUiScaleAsync();

    private async void OnResetUiScale(object sender, RoutedEventArgs e)
    {
        if (_scaleEditorTarget is { } target)
        {
            _appearance.ScaleOverrides.Remove(target);
            _uiScaleChanged = true;
            ApplyPageScale();
            WindowUiScale.Refresh(_appearance);
        }
        else SetEditedScale(1);
        SyncUiScaleControls();
        await CommitUiScaleAsync();
    }

    private GameShopTheme CurrentUiTheme => _appearance.ThemeFor(GameTheme);

    private void SyncDayNightSelector()
    {
        _syncingAppearance = true;
        DayNightSelector.SelectedIndex = _appearance.IsNight(CurrentUiTheme) ? 1 : 0;
        _syncingAppearance = false;
    }

    private void ApplyAppearance()
    {
        ThemeManager.Apply(CurrentUiTheme, _appearance.IsNight(CurrentUiTheme));
        SyncDayNightSelector();
    }

    private Task SaveAppearanceAsync(UIElement control)
        => SavePreferenceAsync(() => _settingsManager.SaveSidebarAppearanceAsync(_appearance), control);

    private async void OnDayNightChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingAppearance || DayNightSelector.SelectedIndex < 0) return;
        _appearance.Night[CurrentUiTheme] = DayNightSelector.SelectedIndex == 1;
        ApplyAppearance();
        await SaveAppearanceAsync(DayNightSelector);
    }

    private async void OnFollowModeThemeChanged(object sender, RoutedEventArgs e)
    {
        _appearance.FollowModeTheme = FollowModeThemeToggle.IsChecked == true;
        UiThemeSelector.Visibility = _appearance.FollowModeTheme ? Visibility.Collapsed : Visibility.Visible;
        ApplyAppearance();
        await SaveAppearanceAsync(FollowModeThemeToggle);
    }

    private async void OnMergeCustomOperatorsChanged(object sender, RoutedEventArgs e)
    {
        bool merged = MergeCustomOperatorsToggle.IsChecked == true;
        _appearance.MergeCustomOperatorsInCatalogue = merged;
        if (OperatorView.DataContext is OperatorBrowseViewModel vm)
            vm.MergeCustomOperators = merged;
        await SaveAppearanceAsync(MergeCustomOperatorsToggle);
    }

    private SidePanelPlacement CaptureSidePanelPlacement()
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var rect = User32.ReadWindowRect(hwnd);
        return new SidePanelPlacement(rect.Left, rect.Top, _preferredWidthDip, rect.Height / User32.GetWindowDpiScale(hwnd));
    }

    private async void OnFreeSidePanelMovementChanged(object sender, RoutedEventArgs e)
    {
        var enabled = FreeSidePanelMovementToggle.IsChecked == true;
        if (enabled == _positionSettings.FreeMovement) return; // 重置按钮同步复选框时不重新记录偏移。
        var placement = CaptureSidePanelPlacement();
        _userHeightDip = placement.HeightDip;
        _positionSettings = _positionSettings with
        {
            FreeMovement = enabled,
            Placement = placement,
            FollowOffsetDip = !enabled && _lastGameRect is { } game
                ? WindowGeometry.CaptureFollowOffset(game, placement, User32.GetWindowDpiScale(new WindowInteropHelper(this).Handle))
                : null,
        };
        await SavePreferenceAsync(() => _settingsManager.SaveSidePanelPositionAsync(_positionSettings), FreeSidePanelMovementToggle);
    }

    private async void OnForceTopmostChanged(object sender, RoutedEventArgs e)
    {
        _positionSettings = _positionSettings with { ForceTopmost = ForceTopmostToggle.IsChecked == true };
        TopmostPreferenceChanged?.Invoke();
        await SavePreferenceAsync(() => _settingsManager.SaveSidePanelPositionAsync(_positionSettings), ForceTopmostToggle);
    }

    private void OnToggleHoverSettings(object sender, RoutedEventArgs e) =>
        HoverOptions.Visibility = HoverOptions.IsVisible ? Visibility.Collapsed : Visibility.Visible;

    private void ApplyHoverPreferences()
    {
        bool enabled = _positionSettings.HoverEnabled;
        PanelToolTip.SetPreferences(enabled, _positionSettings.HoverOnRight);
        HoverSide.IsEnabled = enabled;
        HoverSide.Opacity = enabled ? 1 : 0.48;
        HoverSummary.Text = enabled ? (_positionSettings.HoverOnRight ? "优先显示在助手右侧" : "优先显示在助手左侧") : "已关闭";
        HoverHelp.Text = enabled ? "所选一侧空间不足时，临时显示在另一侧。" : "悬停提示已关闭，地图模拟的攻略讲解仍可打开。";
    }

    private async void OnHoverPreferencesChanged(object sender, RoutedEventArgs e)
    {
        _positionSettings = _positionSettings with { HoverEnabled = HoverEnabledToggle.IsChecked == true, HoverOnRight = HoverSide.SelectedIndex == 1 };
        if (ReferenceHost.Content is ReferenceCatalogueView catalogue) catalogue.CloseDetails();
        ApplyHoverPreferences();
        await SavePreferenceAsync(() => _settingsManager.SaveSidePanelPositionAsync(_positionSettings), HoverOptions);
    }

    private async void OnVisibilitySettingChanged(object sender, RoutedEventArgs e)
    {
        _positionSettings = _positionSettings with {
            HideOverlayWithAssistant = HideOverlayWithAssistantToggle.IsChecked == true,
            FocusLossEnabled = FocusLossToggle.IsChecked == true,
            TrayOnFocusLoss = FocusLossSelector.SelectedIndex == 1
        };
        FocusLossSelector.Visibility = _positionSettings.FocusLossEnabled ? Visibility.Visible : Visibility.Collapsed;
        TopmostPreferenceChanged?.Invoke();
        await SavePreferenceAsync(() => _settingsManager.SaveSidePanelPositionAsync(_positionSettings), (UIElement)sender);
    }

    private async void OnResetSidePanelPosition(object sender, RoutedEventArgs e)
    {
        if (_lastGameRect is not { } game)
        {
            ShowToast("未找到明日方舟窗口，暂时无法重置侧边栏位置");
            return;
        }
        _userHeightDip = CaptureSidePanelPlacement().HeightDip;
        _positionSettings = _positionSettings with { FreeMovement = false, FollowOffsetDip = null };
        FreeSidePanelMovementToggle.IsChecked = false;
        UpdatePosition(game, _wasFullscreen);
        _positionSettings = _positionSettings with { Placement = CaptureSidePanelPlacement() };
        await SavePreferenceAsync(() => _settingsManager.SaveSidePanelPositionAsync(_positionSettings), FreeSidePanelMovementToggle);
    }

    private async void OnUiThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UiThemeSelector.SelectedIndex < 0) return;
        _appearance.Theme = (GameShopTheme)UiThemeSelector.SelectedIndex;
        if (_appearance.FollowModeTheme) return;
        ApplyAppearance();
        await SaveAppearanceAsync(UiThemeSelector);
    }

    private async void OnGameThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GameThemeSelector.SelectedIndex < 0) return;
        GameTheme = (GameShopTheme)GameThemeSelector.SelectedIndex;
        GameThemeChanged?.Invoke(GameTheme);
        if (_appearance.FollowModeTheme) ApplyAppearance();
        await SavePreferenceAsync(() => _settingsManager.SaveGameShopThemeAsync(GameTheme), GameThemePanel);
    }

    public void InitAutomaticGameTheme(bool automatic)
    {
        AutomaticThemeToggle.IsChecked = automatic;
        AutomaticThemeToggle.Checked += OnAutomaticGameThemeChanged;
        AutomaticThemeToggle.Unchecked += OnAutomaticGameThemeChanged;
    }

    private async void OnAutomaticGameThemeChanged(object sender, RoutedEventArgs e)
    {
        AutomaticGameThemeChanged?.Invoke(AutomaticGameTheme);
        await SavePreferenceAsync(() => _settingsManager.SaveAutomaticGameThemeAsync(AutomaticGameTheme), AutomaticThemeToggle);
    }

    public void ApplyDetectedGameTheme(GameShopTheme theme)
    {
        if (!AutomaticGameTheme) return;
        GameThemeSelector.SelectedIndex = (int)theme;
    }

    /// <summary>Raised when the user turns the in-game board overlay on or off.</summary>
    public event Action<bool>? BoardOverlayToggled;

    public event Action<bool>? EnemyRouteOverlayToggled;

    public void InitBoardOverlay(bool enabled, bool showRoutes, DeployPoolState deployState)
    {
        var deploy = TrackingView.DeployPage;
        PlacementOverlayToggle.SetBinding(ToggleButton.IsCheckedProperty,
            new Binding(nameof(ToggleButton.IsChecked)) { Source = deploy.InGameToggle, Mode = BindingMode.TwoWay });
        PlacementOverlayToggle.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = deploy.InGameToggle });
        deploy.ShowInGameChanged += async value =>
        {
            deployState.ShowInGame = value;
            await SavePreferenceAsync(() => _settingsManager.SaveDeployPoolAsync(deployState), deploy.InGameToggle);
        };
        EnemyRouteOverlayToggle.IsChecked = showRoutes;
        deploy.EnemyRouteToggle.SetBinding(ToggleButton.IsCheckedProperty,
            new Binding(nameof(ToggleButton.IsChecked)) { Source = EnemyRouteOverlayToggle, Mode = BindingMode.TwoWay });
        deploy.EnemyRouteToggle.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = EnemyRouteOverlayToggle });
        EnemyRouteOverlayToggle.Checked += OnEnemyRoutesChanged;
        EnemyRouteOverlayToggle.Unchecked += OnEnemyRoutesChanged;
        BoardOverlayToggle.IsChecked = enabled;
        BoardOverlayToggle.Checked += OnBoardOverlayChanged;
        BoardOverlayToggle.Unchecked += OnBoardOverlayChanged;
    }

    /// <summary>Shows what the board recognizer currently sees under the overlay toggle.</summary>
    public void SetBoardStatus(string? mapName, bool? shopOpen, bool runEnded) =>
        BoardStatusText.Text = runEnded ? "本局已结束，等待新对局。" : mapName is null
            ? "在游戏内标出地面、特殊地面和高台。"
            : shopOpen == null ? $"当前地图：{mapName} · 等待确认镜头"
            : $"当前地图：{mapName} · 商店{(shopOpen.Value ? "展开" : "收起")}";

    private async void OnEnemyRoutesChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = EnemyRouteOverlayToggle.IsChecked == true;
        EnemyRouteOverlayToggled?.Invoke(enabled);
        await SavePreferenceAsync(() => _settingsManager.SaveShowEnemyRoutesAsync(enabled), EnemyRouteOverlayToggle);
    }

    private async void OnBoardOverlayChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = BoardOverlayToggle.IsChecked == true;
        BoardOverlayToggled?.Invoke(enabled);
        await SavePreferenceAsync(() => _settingsManager.SaveShowBoardOverlayAsync(enabled), BoardOverlayToggle);
    }

    public event Action<bool>? AutoRecognitionChanged;

    public void InitAutoRecognition(bool enabled)
    {
        AutoRecognitionToggle.IsChecked = enabled;
        AutoRecognitionToggle.Checked += OnAutoRecognitionChanged;
        AutoRecognitionToggle.Unchecked += OnAutoRecognitionChanged;
    }

    private async void OnAutoRecognitionChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = AutoRecognitionToggle.IsChecked == true;
        AutoRecognitionChanged?.Invoke(enabled);
        await SavePreferenceAsync(() => _settingsManager.SaveAutoRecognitionEnabledAsync(enabled), AutoRecognitionToggle);
    }

    public event Action<bool>? AutomaticPurchaseTrackingChanged;
    public event Action<bool>? AutomaticRoundEnemiesChanged;

    public void InitAutomaticCurrentRunFilters(bool enabled)
    {
        AutomaticCurrentRunFiltersToggle.IsChecked = enabled;
        AutomaticCurrentRunFiltersToggle.Checked += SaveAutomaticCurrentRunFilters;
        AutomaticCurrentRunFiltersToggle.Unchecked += SaveAutomaticCurrentRunFilters;
    }

    private async void SaveAutomaticCurrentRunFilters(object sender, RoutedEventArgs e)
    {
        bool enabled = AutomaticCurrentRunFiltersToggle.IsChecked == true;
        await SavePreferenceAsync(() => _settingsManager.SaveAutomaticCurrentRunFiltersAsync(enabled), AutomaticCurrentRunFiltersToggle);
    }

    public void InitAutomaticRoundEnemies(bool enabled)
    {
        AutomaticRoundEnemiesToggle.IsChecked = enabled;
        AutomaticRoundEnemiesToggle.Checked += OnAutomaticRoundEnemiesChanged;
        AutomaticRoundEnemiesToggle.Unchecked += OnAutomaticRoundEnemiesChanged;
    }

    private async void OnAutomaticRoundEnemiesChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = AutomaticRoundEnemiesToggle.IsChecked == true;
        AutomaticRoundEnemiesChanged?.Invoke(enabled);
        await SavePreferenceAsync(() => _settingsManager.SaveAutomaticRoundEnemiesAsync(enabled), AutomaticRoundEnemiesToggle);
    }

    public event Action<bool>? StartupInformationChanged;

    public void InitStartupInformation(bool enabled)
    {
        StartupInformationToggle.IsChecked = enabled;
        StartupInformationToggle.Checked += OnStartupInformationChanged;
        StartupInformationToggle.Unchecked += OnStartupInformationChanged;
    }

    private async void OnStartupInformationChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = StartupInformationToggle.IsChecked == true;
        StartupInformationChanged?.Invoke(enabled);
        await SavePreferenceAsync(() => _settingsManager.SaveStartupInformationAsync(enabled), StartupInformationToggle);
    }

    public event Action<bool>? PassiveCaptureChanged;
    private PassiveStatus _passiveStatus = new(CaptureState.Off, 0, null, null, ViewOwnership.Unknown);

    public void InitPassiveCapture(bool enabled)
    {
        PassiveCaptureToggle.IsChecked = enabled;
        ShowPassiveCaptureStatus(new(enabled ? CaptureState.Starting : CaptureState.Off, 0, null, null, ViewOwnership.Unknown));
        PassiveCaptureToggle.Click += async (_, _) =>
        {
            bool active = PassiveCaptureToggle.IsChecked == true;
            ShowPassiveCaptureStatus(new(active ? CaptureState.Starting : CaptureState.Off, 0, null, null, ViewOwnership.Unknown));
            PassiveCaptureChanged?.Invoke(active);
            await SavePreferenceAsync(() => _settingsManager.SavePassiveCaptureEnabledAsync(active), PassiveCaptureToggle);
        };
    }

    public void ShowPassiveCaptureStatus(PassiveStatus status)
    {
        // The dispatcher can still have updates queued when the user switches capture off.
        if (PassiveCaptureToggle.IsChecked != true && status.State != CaptureState.Off) return;
        _passiveStatus = status;
        PassiveCaptureStatus.Text = PassiveCaptureTip.Text = status.Summary;
        if (status.State == CaptureState.Off)
        {
            PassiveCaptureIndicator.Visibility = Visibility.Collapsed;
            return;
        }
        string brush = status.Receiving ? "SuccessBrush" :
            status.Waiting ? "WarningBrush" : "DangerBrush";
        PassiveCaptureLight.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
        PassiveCaptureIndicator.Visibility = Visibility.Visible;
    }

    public void InitAutomaticPurchaseTracking(bool enabled)
    {
        AutomaticPurchaseTrackingToggle.IsChecked = enabled;
        AutomaticPurchaseTrackingToggle.Checked += OnAutomaticPurchaseTrackingChanged;
        AutomaticPurchaseTrackingToggle.Unchecked += OnAutomaticPurchaseTrackingChanged;
    }

    private async void OnAutomaticPurchaseTrackingChanged(object sender, RoutedEventArgs e)
    {
        var enabled = AutomaticPurchaseTrackingToggle.IsChecked == true;
        AutomaticPurchaseTrackingChanged?.Invoke(enabled);
        await SavePreferenceAsync(() => _settingsManager.SaveAutomaticPurchaseTrackingAsync(enabled), AutomaticPurchaseTrackingToggle);
    }

    private async void OnMultipleLineupsChanged(object sender, RoutedEventArgs e)
    {
        TrackingVm.TrackMultipleLineups = MultiLineupTrackingToggle.IsChecked == true;
        await SavePreferenceAsync(() => _settingsManager.SaveTrackMultipleLineupsAsync(TrackingVm.TrackMultipleLineups), MultiLineupTrackingToggle);
    }

    private async Task SavePreferenceAsync(Func<Task> save, UIElement control)
    {
        control.IsEnabled = false;
        try
        {
            await save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Settings", $"Could not save preference: {ex.Message}");
            ShowToast("设置已生效，但保存失败");
        }
        finally
        {
            control.IsEnabled = true;
        }
    }

    private async void OnClose(object sender, RoutedEventArgs e) => await RequestUserCloseAsync();

    private void UpdateCloseButtonTooltip()
    {
        CloseAssistantButton.ToolTip = _closeBehavior switch
        {
            MainWindowCloseBehavior.MinimizeToTray => "收起到托盘（后台识别继续）",
            MainWindowCloseBehavior.Exit => "退出程序（停止后台识别）",
            _ => "关闭助手（每次询问）"
        };
    }

    private async Task SetCloseBehaviorAsync(MainWindowCloseBehavior behavior)
    {
        _closeBehavior = behavior;
        CloseBehaviorSelector.SelectedIndex = (int)behavior;
        UpdateCloseButtonTooltip();
        await SavePreferenceAsync(() => _settingsManager.SaveMainWindowCloseBehaviorAsync(behavior), CloseBehaviorSelector);
    }

    private async void OnCloseBehaviorChanged(object sender, SelectionChangedEventArgs e)
    {
        var behavior = (MainWindowCloseBehavior)CloseBehaviorSelector.SelectedIndex;
        if (behavior == _closeBehavior) return;
        await SetCloseBehaviorAsync(behavior);
    }

    internal async Task RequestUserCloseAsync()
    {
        if (_closeRequestPending) return;
        _closeRequestPending = true;
        try
        {
            var behavior = _closeBehavior;
            if (behavior == MainWindowCloseBehavior.Ask)
            {
                var dialog = new CloseBehaviorDialog { Owner = this };
                if (dialog.ShowDialog() != true) return;
                behavior = dialog.Choice!.Value;
                if (dialog.Remember) await SetCloseBehaviorAsync(behavior);
            }
            if (behavior == MainWindowCloseBehavior.Exit) Application.Current.Shutdown();
            else if (!IsAssistantHidden) ToggleAssistantVisibilityRequested?.Invoke();
        }
        finally { _closeRequestPending = false; }
    }

    // ── Lineup feature wiring ──────────────────────────────────────────────

    private void WireLineupView()
    {
        async Task SaveLineupOrderAsync(Func<Task> move)
        {
            LineupView.IsEnabled = false;
            try { await move(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowToast($"阵容排序保存失败：{ex.Message}");
            }
            finally { LineupView.IsEnabled = true; }
        }
        LineupView.MoveLineupRequested += async (lineup, direction) =>
            await SaveLineupOrderAsync(() => LineupVm.MoveAsync(lineup, direction));
        LineupView.ReorderLineupRequested += async (lineup, index) =>
            await SaveLineupOrderAsync(() => LineupVm.MoveToAsync(lineup, index));
        LineupView.NewLineupRequested += async () => await OpenEditorAsync(null, null);
        LineupView.EditLineupRequested += async lineup => await OpenEditorAsync(lineup, null);
        LineupView.OpenAutoRouteRequested += lineup =>
        {
            if (PlannerVm.OpenSavedAutoRoute(lineup) is { } error) { ShowToast(error); return; }
            ShowLineupsSegment(planner: true);
        };
        LineupView.DeleteLineupRequested += async lineup =>
        {
            if (!ConfirmDialog.Ask(this, "删除阵容", $"确定删除阵容“{lineup.Name}”？此操作不可撤销。", "删除", danger: true))
                return;
            try
            {
                await LineupVm.DeleteAsync(lineup);
                LineupView.RefreshAllBadges();
                ShowToast($"已删除阵容“{lineup.Name}”");
            }
            catch (Exception ex)
            {
                ShowToast($"删除失败：{ex.Message}");
            }
        };

        LineupView.DeleteSelectedRequested += async selected =>
        {
            if (!ConfirmDialog.Ask(this, "批量删除阵容", $"确定删除选中的 {selected.Count} 套阵容？此操作不可撤销。", "删除", danger: true))
                return;
            if (!selected.Select(l => l.Id).ToHashSet().SetEquals(LineupView.SelectedVisible().Select(l => l.Id)))
            {
                ShowToast("筛选结果已变化，请重新核对选中的阵容。");
                return;
            }
            LineupView.IsEnabled = false;
            int deleted = 0;
            try
            {
                foreach (var lineup in selected)
                {
                    await LineupVm.DeleteAsync(lineup);
                    deleted++;
                }
                LineupView.EndSelection();
                ShowToast($"已删除 {deleted} 套阵容");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                LineupView.RefreshAllBadges();
                ShowToast($"批量删除中断，已完成 {deleted} 套：{ex.Message}");
            }
            finally { LineupView.IsEnabled = true; }
        };

        LineupView.PublishLineupRequested += async lineup => await PublishLineupToSklandAsync(lineup);
        LineupView.ShareLineupRequested += async lineup =>
        {
            string url;
            try
            {
                url = await PrepareLineupShareAsync(lineup);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException
                or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
            {
                AppLogger.Warn("Lineup", $"Share failed: {ex.Message}");
                ShowToast($"生成分享链接失败：{ex.Message}");
                return;
            }
            HideToast();
            var shareDialog = new ShareLinkWindow(lineup.Name, url, Clipboard.SetText) { Owner = this };
            shareDialog.SetValue(WindowUiScale.PageTargetProperty, UiScaleTarget.Lineups);
            shareDialog.ShowDialog();
        };

        LineupView.ImportLineupRequested += async () =>
        {
            string clipboard = "";
            try { clipboard = Clipboard.GetText() ?? ""; } catch { /* ignore clipboard race */ }

            var dlg = new InputDialog(
                "导入阵容",
                "粘贴森空岛攻略链接、dpaste.com 短链接或阵容 JSON：",
                clipboard.Trim())
            {
                Owner = this,
                ShowGuideLink = true,
            };
            if (dlg.ShowDialog() != true) return;
            var input = dlg.InputText.Trim();
            if (string.IsNullOrEmpty(input)) return;

            LineupView.IsEnabled = false;
            try
            {
                ShowToast("正在导入…");
                if (SklandGuideImporter.IsOfficialGuideUrl(input))
                {
                    var imported = await _lineupShareService.ImportOfficialGuideAsync(input, _allOperators, _allStrategies);
                    HideToast();
                    await OpenEditorAsync(imported.Lineup, imported.Notice);
                    return;
                }
                var lineup = await _lineupShareService.ImportAsync(input);
                // Avoid id collision with existing lineups by re-id-ing on import.
                lineup.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrWhiteSpace(lineup.Name))
                    lineup.Name = "导入的阵容";
                await LineupVm.AddOrUpdateAsync(lineup);
                LineupView.RefreshAllBadges();
                ShowToast($"已导入阵容“{lineup.Name}”");
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Lineup", $"Import failed: {ex.Message}");
                ShowToast($"导入失败：{ex.Message}");
            }
            finally { LineupView.IsEnabled = true; }
        };

        LineupView.TrackLineupRequested += lineup =>
        {
            try
            {
                if (TrackingVm.IsLineupTracked(lineup.Id))
                {
                    TrackingVm.UntrackLineup(lineup.Id);
                    ShowToast($"已取消追踪阵容“{lineup.Name}”");
                    return;
                }
                var added = TrackingVm.TrackLineup(lineup);
                ShowToast($"已追踪阵容“{lineup.Name}”：新增 {added.Operators} 干员 / {added.Equipment} 装备");
            }
            catch (Exception ex)
            {
                ShowToast($"追踪失败：{ex.Message}");
            }
        };
        LineupView.RepairLineupRequested += rec =>
        {
            ShowLineupsSegment(planner: true);
            PlannerVm.BeginRepair(rec.Lineup, LineupVm.TargetsOf(rec.Lineup), rec.Banned);
        };
        WirePlannerView();
        UpdateLineupRunInfo();
    }

    /// <summary>本局推荐 follows the opening bans: none recorded → no recommendations.</summary>
    private void UpdateLineupRunInfo()
    {
        var bannedCovenants = BanVm.BannedCovenants;
        if (BanVm.BannedNames.Count == 0 && bannedCovenants.Count == 0 && !OperatorBrowseVm.HasRunInfo)
        {
            LineupVm.SetRunInfo(null, null);
            SklandView.RefreshRunFit();
            return;
        }
        var byName = _allOperators.GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First());
        bool Unavailable(string name) => BanVm.IsBanned(name)
            || (byName.TryGetValue(name, out var op) && CovenantBanRules.IsExcluded(op, bannedCovenants));
        LineupVm.SetRunInfo(Unavailable, new HashSet<string>(bannedCovenants),
            [.. BanVm.BannedNames.Concat(byName.Keys.Where(Unavailable)).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)],
            BanVm.MissingCovenants);
        SklandView.RefreshRunFit();
    }

    /// <summary>Opens the 阵容 tab on 我的阵容 (with 本局推荐 in view) or on 规划.</summary>
    public void ShowLineupsSegment(bool planner)
    {
        if (LineupsTab.Visibility != Visibility.Visible) return;
        MainTabs.SelectedItem = LineupsTab;
        LineupsSegment.SelectedIndex = planner ? 1 : 0;
        if (!planner)
        {
            UpdateLineupRunInfo();
            LineupView.ShowRecommendations();
        }
    }

    internal void EnableSklandStartup()
    {
        Loaded += PrefetchSklandOnLoaded;
    }

    private async void PrefetchSklandOnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= PrefetchSklandOnLoaded;
        await Task.Delay(TimeSpan.FromSeconds(1));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (IsLoaded) await SklandView.PrefetchAsync();
    }

    private void OnLineupsSegmentChanged(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (SklandView is null) return;
        FrameworkElement active = LineupsSegment.SelectedIndex switch { 1 => PlannerView, 2 => SklandView, _ => LineupView };
        LineupView.Visibility = active == LineupView ? Visibility.Visible : Visibility.Collapsed;
        PlannerView.Visibility = active == PlannerView ? Visibility.Visible : Visibility.Collapsed;
        SklandView.Visibility = active == SklandView ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded) PageTransition.SlideIn(active, fromY: 8);
        if (active == SklandView) UpdateLineupRunInfo();
    }


    private async Task PublishLineupToSklandAsync(Lineup lineup)
    {
        try
        {
            _ = SklandPublishDraft.FromLineup(lineup);
            await SklandAccount.LoadAsync();
            if (SklandAccount.Current == null)
            {
                if (!await SklandAccount.ManageAsync(this, this) || SklandAccount.Current == null) return;
            }
            var preview = new SklandPublishWindow(lineup, _allStrategies, SklandAccount, LineupVm.Calculator) { Owner = this };
            preview.ShowDialog();
        }
        catch (InvalidDataException ex) { ShowToast(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { ShowToast("无法更新本机凭据，请检查配置目录权限。"); }
    }

    private readonly Dictionary<int, ReferenceCatalogueView> _referencePages = [];
    private IReadOnlyList<BossInfo> _codexBosses = [];
    private IReadOnlyList<CodexTactic> _codexTactics = [];

    internal void ReloadGameData(GameDataSnapshot data)
    {
        _allOperators = data.Operators;
        _allEquipment = data.Equipment;
        _allStrategies = data.Strategies;
        _covenants = data.Covenants;
        _guideOperators = _allOperators.GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First());
        LoadoutIcons = data.LoadoutIcons;
        EquipmentProviderIndex = new(_allOperators, _allEquipment);
        _lineupPlanner = new(_allOperators, _covenants, data.PlacementSamples);
        _lineupShareService.UpdateEquipmentRules(data.CovenantCalculator.EquipmentRules);
        LineupVm.ReloadCalculator(data.CovenantCalculator);
        OperatorBrowseVm.LoadOperators([.. _allOperators]);
        EquipmentBrowseVm.LoadEquipment([.. _allEquipment], data.Operators
            .SelectMany(o => o.CoreCovenants.Concat(o.AdditionalCovenants)).Distinct(),
            data.ManualJobChangeEquipments, data.JobChangeEquipmentToCovenant);
        PlannerVm.ReloadCatalog(_lineupPlanner, _allOperators, data.CovenantCalculator.EquipmentRules);
        TrackingView.SetOperators(_allOperators);
        TrackingView.SetEquipment(_allEquipment);
        TrackingView.SetCovenantCalculator(data.CovenantCalculator);
        TrackingView.DeployPage.ReloadGameData(data);
        EnemyVm.ReloadCatalog(data);
        SetCodexBosses(data.Bosses.Bosses);
        SetCodexTactics(data.Tactics);
        SetVersionChanges(data);
        HistoryView.ReloadGameData(data);
        ((ListBoxItem)CodexSegment.Items[0]).Tag = _allOperators.Count(o => !o.IsRotatedOut);
        ((ListBoxItem)CodexSegment.Items[1]).Tag = _allEquipment.Count;
        ((ListBoxItem)CodexSegment.Items[2]).Tag = _allStrategies.Count;
        foreach (var (index, page) in _referencePages)
        {
            page.CloseDetails();
            _ = PopulateReferenceAsync(index, page);
        }
        UpdateLineupRunInfo();
        RefreshVisibleCarryAdvice();
    }

    public void SetCodexTactics(IReadOnlyList<CodexTactic> tactics)
    {
        _codexTactics = tactics;
        ((ListBoxItem)CodexSegment.Items[4]).Tag = CodexBounty.Load().Length + tactics.Count;
    }

    private void RefreshAidPool() => _referencePages.GetValueOrDefault(4)?.RefreshAidPool();

    public void SetCodexBosses(IReadOnlyList<BossInfo> bosses)
    {
        _codexBosses = bosses;
        ((ListBoxItem)CodexSegment.Items[3]).Tag = bosses.Count;
    }

    internal Operator? FindOperator(string name) => _guideOperators.GetValueOrDefault(name);

    internal event Action? VersionsChanged;

    internal void ShowChange(string versionId, string category, string name)
    {
        if (CodexTab.Visibility != Visibility.Visible) return;
        HoverDetails.Current?.Close();
        PinnedDetails.Current?.Close();
        MainTabs.SelectedItem = CodexTab;
        CodexSegment.SelectedIndex = 5;
        VersionView.ShowChange(versionId, category, name);
    }

    internal void SetVersionChanges(GameDataSnapshot data)
    {
        ((ListBoxItem)CodexSegment.Items[5]).Tag = data.VersionChanges.Count;
        VersionView.Reload(this, data);
        VersionsChanged?.Invoke();
    }

    private void OnCodexWidthChanged(object sender, SizeChangedEventArgs e)
        => ((ListBox)sender).Tag = e.NewSize.Width < 330;

    private Task PopulateReferenceAsync(int index, ReferenceCatalogueView page)
    {
        switch (index)
        {
            case 2: return page.SetStrategiesAsync(_allStrategies);
            case 3: page.SetBosses(_codexBosses, EnemyVm); break;
            case 4: page.SetDecisions(CodexBounty.Load(), _codexTactics, TrackingVm, _allOperators, IsOperatorUnavailable); break;
        }
        return Task.CompletedTask;
    }

    private async void OnCodexSegmentChanged(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (ReferenceHost is null) return;
        int index = CodexSegment.SelectedIndex;
        OperatorView.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        EquipmentView.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        VersionView.Visibility = index == 5 ? Visibility.Visible : Visibility.Collapsed;
        ReferenceHost.Visibility = index is >= 2 and <= 4 ? Visibility.Visible : Visibility.Collapsed;
        Task portraitsReady = Task.CompletedTask;
        if (index is >= 2 and <= 4)
        {
            if (!_referencePages.TryGetValue(index, out var page))
            {
                page = new ReferenceCatalogueView();
                _referencePages.Add(index, page);
                portraitsReady = PopulateReferenceAsync(index, page);
            }
            ReferenceHost.Content = page;
        }
        if (IsLoaded) PageTransition.SlideIn(index switch { 0 => OperatorView, 1 => EquipmentView, 5 => VersionView, _ => ReferenceHost }, fromY: 8);
        await portraitsReady;
    }

    private void WirePlannerView()
    {
        PlannerVm = new LineupPlannerViewModel(_lineupPlanner, _allOperators, BanVm, LineupVm.Calculator.EquipmentRules)
        {
            CurrentTerminalLevel = TrackingVm.TerminalLevel,
            TrackedOperatorsProvider = () => TrackingVm.TrackedOperators.Where(e => e.IsStageActive && !e.IsPlaceholderAlternative).Select(e => e.Name).ToList(),
            RunOnUiThread = action =>
            {
                if (Dispatcher.CheckAccess()) action();
                else Dispatcher.BeginInvoke(action);
            }
        };
        TrackingVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TrackingViewModel.TerminalLevel))
                PlannerVm.CurrentTerminalLevel = TrackingVm.TerminalLevel;
            if (e.PropertyName is nameof(TrackingViewModel.TerminalLevel) or nameof(TrackingViewModel.IsTerminalLevelRestored)
                or nameof(TrackingViewModel.ManualTerminalLevel) or nameof(TrackingViewModel.Economy) or nameof(TrackingViewModel.OperatorProgress))
                PlannerVm.SetAutoRunState(new(TrackingVm.IsTerminalLevelRestored && TrackingVm.ManualTerminalLevel is null
                    ? 0 : TrackingVm.TerminalLevel, TrackingVm.Economy, TrackingVm.OwnedOperatorNames));
        };
        EnemyVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EnemyViewModel.BossName) or nameof(EnemyViewModel.RegulationLevel))
                PlannerVm.SetBossContext(EnemyVm.BossName, EnemyVm.RegulationLevel);
        };
        PlannerVm.SetBossContext(EnemyVm.BossName, EnemyVm.RegulationLevel);
        PlannerVm.SetAutoRunState(new(TrackingVm.IsTerminalLevelRestored && TrackingVm.ManualTerminalLevel is null
            ? 0 : TrackingVm.TerminalLevel, TrackingVm.Economy, TrackingVm.OwnedOperatorNames));
        PlannerVm.SaveRequested += async lineup =>
        {
            try
            {
                await LineupVm.AddOrUpdateAsync(lineup);
                LineupView.RefreshAllBadges();
                ShowToast($"已保存阵容“{lineup.Name}”");
            }
            catch (Exception ex)
            {
                ShowToast($"保存失败：{ex.Message}");
            }
        };
        PlannerVm.OverwriteRequested += async lineup => await SaveEditedLineupAsync(lineup, edited: true);
        PlannerVm.TrackRequested += lineup =>
        {
            try
            {
                var added = TrackingVm.TrackLineup(lineup);
                ShowToast($"已追踪规划阵容：新增 {added.Operators} 名干员");
            }
            catch (Exception ex)
            {
                ShowToast($"追踪失败：{ex.Message}");
            }
        };
        PlannerVm.TrackRouteRequested += route =>
        {
            try
            {
                var added = TrackingVm.TrackRoute(route, LineupVm.Calculator.EquipmentRules);
                ShowToast($"已追踪道中路线：新增 {added.Final} 名成型阵容干员 / {added.Transition} 名过渡干员");
            }
            catch (Exception ex)
            {
                ShowToast($"追踪失败：{ex.Message}");
            }
        };
        PlannerVm.SetAvailableCovenants(OperatorBrowseVm.HighlightedCovenants);
        OperatorBrowseVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OperatorBrowseViewModel.HighlightedCovenants))
                Dispatcher.Invoke(() =>
                {
                    PlannerVm.SetAvailableCovenants(OperatorBrowseVm.HighlightedCovenants);
                    UpdateBanSummary();
                    UpdateLineupRunInfo();
                });
        };
        PlannerVm.ShowAutoPageCommand.Execute(null);
        PlannerView.DataContext = PlannerVm;
        TrackingView.DeployPage.ConnectMapPlanner(PlannerVm, LineupVm);
        TrackingView.DeployPage.GuideRequested += () => ShowTrackingGuide(toggle: false);
        TrackingVm.SourcesChanged += _ => RefreshTrackingGuide();
        TrackingVm.StageStateChanged += RefreshTrackingGuide;
        Closed += (_, _) => _trackingGuide?.Close();
    }

    internal async Task<string> PrepareLineupShareAsync(Lineup lineup)
    {
        if (lineup.SourceUrl is { } source && SklandGuideImporter.IsOfficialGuideUrl(source) && lineup.SourceContentHash is null)
        {
            ShowToast("正在核对森空岛原攻略…");
            try
            {
                var original = await _lineupShareService.ImportOfficialGuideAsync(source, _allOperators, _allStrategies);
                var reference = new LineupEditorViewModel(original.Lineup, _allOperators, _allEquipment, LineupVm.Calculator);
                lineup.SourceContentHash = LineupShareService.ContentFingerprint(reference.ToLineup());
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or ArgumentException)
            {
                // An unavailable source cannot prove the local lineup unchanged; share the local content instead.
                AppLogger.Warn("Lineup", $"Original guide unavailable; sharing the local lineup: {ex.Message}");
            }
        }
        ShowToast("正在准备分享链接…");
        return await _lineupShareService.ExportAsync(lineup);
    }

    internal async Task OpenEditorAsync(Lineup? source, string? importNotice)
    {
        var calc = LineupVm.Calculator;
        var editorVm = new LineupEditorViewModel(source, _allOperators, _allEquipment, calc);
        if (importNotice is not null && source?.SourceUrl is { } url && SklandGuideImporter.IsOfficialGuideUrl(url))
            editorVm.SourceContentHash = LineupShareService.ContentFingerprint(editorVm.ToLineup());
        var window = new LineupEditorWindow(editorVm, _allStrategies) { Owner = this };
        if (importNotice is not null) window.ShowImportNotice(importNotice);
        await MinimizableDialog.ShowAsync(window, PanelContent);
        if (window.Result is null) return;

        await SaveEditedLineupAsync(window.Result, source is not null, source);
    }

    internal async Task SaveEditedLineupAsync(Lineup lineup, bool edited, Lineup? editorSource = null)
    {
        await GuideSaveGate.WaitAsync();
        try
        {
            if (editorSource != null && LineupVm.Lineups.FirstOrDefault(l => l.Id == lineup.Id) is { } latest
                && !ReferenceEquals(latest, editorSource)) MergeGuideNotes(editorSource, latest, lineup);
            await LineupVm.AddOrUpdateAsync(lineup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast($"阵容保存失败：{ex.Message}");
            return;
        }
        finally { GuideSaveGate.Release(); }
        RefreshTrackingGuide();
        LineupView.RefreshAllBadges();
        ShowToast(edited ? "已保存阵容" : "已创建阵容");
        PlannerVm.NotifySavedAutoRouteSourceChanged(lineup);
        if (!edited || !TrackingVm.IsLineupTracked(lineup.Id)) return;
        var dialog = new ConfirmDialog("更新追踪阵容", $"阵容“{lineup.Name}”已保存。是否将修改应用到追踪栏？其他阵容、手动追踪和获取状态会保留。",
            "应用到追踪栏", cancelText: "仅保存") { Owner = this };
        if (dialog.ShowDialog() != true) return;
        TrackingVm.ApplyTrackedLineup(lineup);
        ShowToast("已将阵容修改应用到追踪栏");
    }

    // ── Transient toast ────────────────────────────────────────────────────

    public void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBorder.Visibility = Visibility.Visible;

        var fadeIn = new DoubleAnimation
        {
            From = ToastBorder.Opacity,
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(140),
        };
        ToastBorder.BeginAnimation(UIElement.OpacityProperty, fadeIn);

        _toastHideTimer.Stop();
        _toastHideTimer.Start();
    }

    private void HideToast()
    {
        _toastHideTimer.Stop();

        var fadeOut = new DoubleAnimation
        {
            From = ToastBorder.Opacity,
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(220),
        };
        fadeOut.Completed += (_, _) =>
        {
            ToastBorder.Visibility = Visibility.Collapsed;
        };
        ToastBorder.BeginAnimation(UIElement.OpacityProperty, fadeOut);
    }
}
