// Modified for ASP Assistant Regulation on 2026-11-13; see NOTICE.
using System.IO;
using System.Windows;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App;

public partial class App : Application
{
    /// <summary>
    /// UI text font for every window, tooltip and menu: Noto Sans SC (bundled, subset to GB2312 plus the app's own
    /// text, SIL OFL), falling back to the system fonts for anything outside the subset. Number fonts stay per theme.
    /// </summary>
    static App()
    {
        var ui = new System.Windows.Media.FontFamily(
            "pack://application:,,,/HongxueCompanion;component/Resources/Fonts/#Noto Sans SC, Microsoft YaHei UI, Segoe UI");
        foreach (var type in new[] { typeof(Window), typeof(System.Windows.Controls.ToolTip), typeof(System.Windows.Controls.ContextMenu) })
        {
            try
            {
                System.Windows.Documents.TextElement.FontFamilyProperty.OverrideMetadata(type,
                    new FrameworkPropertyMetadata(ui, FrameworkPropertyMetadataOptions.Inherits));
            }
            catch (ArgumentException) { /* this type already overrides it; keep the system font there */ }
        }
    }

    internal GameDataReloadCoordinator? GameDataReload { get; private set; }
    private WindowTrackerService? _windowTracker;
    private OcrScannerService? _ocrScanner;
    private PassiveCaptureCoordinator? _passiveCapture;
    private BanScreenAnalyzer? _banScreenAnalyzer;
    private SidePanelWindow? _sidePanel;
    private AssistantTray? _assistantTray;
    private OverlayWindow? _overlay;
    private SettingsManager? _settingsManager;
    private UpdateStartupNotification? _updateStartup;
    private ScreenCaptureService? _captureService;
    private System.Windows.Threading.DispatcherTimer? _connectionStatusTimer;
    private System.Windows.Threading.DispatcherTimer? _memoryTimer;
    private System.Windows.Threading.DispatcherTimer? _hotDataTimer;
    private readonly SemaphoreSlim _informationScanGate = new(1, 1);
    private List<HongxueCompanion.Core.Models.ShopItem> _lastShopItems = [];
    private List<TrackingEntry> _shopTrackingEntries = [];
    private ShopMarkerSettings _shopMarkers = new();

    internal static bool CanCaptureInformation(IntPtr game, bool manualFocus, Func<IntPtr> foreground, Func<IntPtr, bool> activate) =>
        game != IntPtr.Zero && (foreground() == game || manualFocus && activate(game));

    internal static bool CanShowGameOverlay(IntPtr game, Core.Interop.RECT viewport, IntPtr foreground,
        IntPtr panel, IntPtr overlay, bool isAdb) =>
        CanShowGameOverlay(game, viewport, foreground, panel, overlay, isAdb, out _);

    internal static bool CanShowGameOverlay(IntPtr game, Core.Interop.RECT viewport, IntPtr foreground,
        IntPtr panel, IntPtr overlay, bool isAdb, out IntPtr coveringWindow)
    {
        coveringWindow = IntPtr.Zero;
        return (foreground == game || foreground == panel) &&
            (isAdb || ScreenCaptureService.IsUncoveredGameClient(game, viewport, overlay, panel,
                ignoreClickThrough: true, out coveringWindow));
    }

    internal static void DrawGameOverlay(OverlayWindow overlay, OcrScannerService scanner,
        Core.Models.GarrisonBoardData? boardData, bool showPlan, bool showBoard, bool showRoutes,
        Views.BoardRoutes? routes = null)
    {
        scanner.ShowPlacementOverlay = scanner.AutoRecognitionEnabled && (showPlan || showRoutes || showBoard);
        bool preparation = scanner.CurrentEconomy?.IsPreparation != false;
        var match = scanner.ShowPlacementOverlay && !scanner.BoardMarkersHidden && (preparation || showBoard)
            ? scanner.CurrentBoard : null;
        overlay.UpdateBoard(match?.Map, match == null ? null : match.OverlayProjection ?? boardData?.Cameras[match.Camera],
            showBoard, preparation && showRoutes, match != null && preparation && showRoutes ? routes : null, preparation);
    }

    internal static (System.Drawing.Point Point, int Delta) InformationScrollTarget(int width, int height, int direction) =>
        (new(width * 35 / 100, height * 55 / 100), direction > 0 ? 360 : -240);

    internal static bool WithInformationScrollBypass(OverlayWindow? overlay, Func<bool> scroll)
    {
        if (overlay is null) return scroll();
        overlay.Dispatcher.Invoke(() => overlay.SetClickThroughBypass(true));
        try
        {
            return scroll();
        }
        finally
        {
            overlay.Dispatcher.Invoke(() => overlay.SetClickThroughBypass(false));
        }
    }

    private volatile bool _mainWindowShown;

    private string RecordCrash(Exception error, string source)
    {
        var runtime = _mainWindowShown;
        var report = CrashReportStore.TrySave(_settingsManager?.DirectoryPath, error, source, runtime);
        var stage = runtime ? "运行期间" : "启动阶段";
        AppLogger.Error("App", $"{source} / {stage} / {error.GetType().Name}：{report?.Message}\n{report?.StackTrace}");
        return report == null
            ? $"{stage}发生错误，未能保存崩溃摘要。\n{error.GetType().Name}"
            : $"{stage}发生错误。已保存脱敏崩溃摘要，下次启动助手可直接一键导出诊断包。\n\n{report.ExceptionType}：{report.Message}";
    }

    public App()
    {
        // Catches exceptions before the WPF Dispatcher is running (e.g. DllNotFoundException
        // from MaaFramework native libs if VC++ Runtime is missing, or single-file extraction failures).
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception ?? new Exception("未知异常");
            var summary = RecordCrash(ex, "AppDomain");
            if (_updateStartup?.IsPending == true)
            {
                _updateStartup.ReportFailure(ex.Message);
                return;
            }

            var isDllMissing = ex is DllNotFoundException
                || ex.InnerException is DllNotFoundException
                || args.ExceptionObject?.ToString()?.Contains("DllNotFoundException") == true;

            var message = isDllMissing
                ? "缺少必要的运行库。\n\n" +
                  "请先安装 Microsoft Visual C++ Redistributable（x64），然后重新运行：\n" +
                  "https://aka.ms/vs/17/release/vc_redist.x64.exe\n\n" +
                  summary
                : summary;

            MessageBox.Show(
                message,
                "鸿雪·卫戍助手崩溃",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };

        // Prevents background Task exceptions from being silently swallowed.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLogger.Error("App", "Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            var summary = RecordCrash(args.Exception, "Dispatcher");
            if (_updateStartup?.IsPending == true)
            {
                _updateStartup.ReportFailure(args.Exception.Message);
                args.Handled = true;
                Shutdown(1);
                return;
            }
            MessageBox.Show(
                summary,
                "鸿雪·卫戍助手错误",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
            Shutdown(1);
        };
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        HongxueCompanion.App.Windows.SystemBorder.RegisterForAllWindows();
        HongxueCompanion.App.Controls.PanelToolTip.RegisterForAllElements();
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            var startupResult = Environment.GetEnvironmentVariable(UpdateStartupNotification.ResultVariable);
            Environment.SetEnvironmentVariable(UpdateStartupNotification.ResultVariable, null);
            _updateStartup = new UpdateStartupNotification(startupResult);
            if (await StartupAsync(e))
                _updateStartup.ReportReady();
            else
                _updateStartup.ReportFailure("启动已取消");
        }
        catch (Exception ex)
        {
            var summary = RecordCrash(ex, "Dispatcher");
            if (_updateStartup?.IsPending == true)
            {
                _updateStartup.ReportFailure(ex.Message);
                Shutdown(1);
                return;
            }

            // DllNotFoundException from MaaFramework almost always means the Visual C++
            // Redistributable (vcruntime140_1.dll) is not installed on the user's machine.
            var isDllMissing = ex is DllNotFoundException
                || (ex.InnerException is DllNotFoundException)
                || ex.ToString().Contains("DllNotFoundException");

            var message = isDllMissing
                ? "缺少必要的运行库。\n\n" +
                  "请先安装 Microsoft Visual C++ Redistributable（x64），然后重新运行：\n" +
                  "https://aka.ms/vs/17/release/vc_redist.x64.exe\n\n" +
                  summary
                : summary;

            MessageBox.Show(
                message,
                "鸿雪·卫戍助手错误",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task<bool> StartupAsync(StartupEventArgs e)
    {
        // Paths
        var appDir = AppContext.BaseDirectory;
        var dataDir = Path.Combine(appDir, "data");
        // Initialize file logger as early as possible.
        AppLogger.Initialize(Path.Combine(appDir, "logs"));
        AppLogger.Info("App", $"appDir={appDir}");
        _memoryTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _memoryTimer.Tick += (_, _) => AppLogger.LogMemory();
        _memoryTimer.Start();

        _settingsManager = new SettingsManager(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetEnvironmentVariable("ASPASSISTANT_SETTINGS_DIR"));
        var settingsDir = _settingsManager.DirectoryPath;
        var hadExistingProfile = await Task.Run(() => WhatsNewStateStore.HasExistingProfile(_settingsManager));
        // Program's named mutex excludes another app instance; the short-lived root launcher has the same file name.
        var configurationImport = ConfigurationArchive.ApplyPending(settingsDir);
        // Maa starts external ADB processes internally. Set the inherited directory once before loading it.
        Directory.SetCurrentDirectory(AdbGameScreens.WorkingDirectory);

        // Data layer
        var appearance = await _settingsManager.LoadSidebarAppearanceAsync();
        WindowUiScale.Initialize(appearance);
        ThemeManager.Apply(appearance.Theme, appearance.IsNight(appearance.Theme));
        var savedGameTheme = await _settingsManager.LoadGameShopThemeAsync();
        var automaticGameTheme = await _settingsManager.LoadAutomaticGameThemeAsync();
        if (savedGameTheme is null && automaticGameTheme) savedGameTheme = Core.Models.GameShopTheme.Terminal;
        if (savedGameTheme is null)
        {
            var themeWindow = new ModeThemeWindow();
            if (themeWindow.ShowDialog() != true)
            {
                Shutdown();
                return false;
            }
            savedGameTheme = themeWindow.SelectedTheme;
            try
            {
                await _settingsManager.SaveGameShopThemeAsync(savedGameTheme.Value);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn("Settings", $"Could not save initial theme: {ex.Message}");
                MessageBox.Show("主题已生效，但无法保存设置。下次启动时将再次提示选择。",
                    "模式主题设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        var gameTheme = savedGameTheme.Value;
        var uiTheme = appearance.ThemeFor(gameTheme);
        ThemeManager.Apply(uiTheme, appearance.IsNight(uiTheme));

        var hotData = new HotDataStore(dataDir, settingsDir);
        var appVersion = typeof(App).Assembly.GetName().Version!.ToString();
        var selectedCustom = (await _settingsManager.LoadCustomRosterAsync()).ToDictionary(e => e.Name, StringComparer.Ordinal);
        var prepared = await Task.Run(() => hotData.LoadAtStartupAsync(appVersion,
            resolver => GameDataReloadCoordinator.PrepareAsync(resolver, selectedCustom)));
        GameDataReloadCoordinator.Publish(prepared);
        var data = prepared.Data;
        var operators = data.Operators;
        var equipment = data.Equipment;
        var covenantInfos = data.Covenants;
        var covenantCalculator = data.CovenantCalculator;
        AppLogger.Info("App", $"Data {data.DataVersion}, hot={data.IsHotDataActive}, operators={operators.Count}, equipment={equipment.Count}");
        var trackingState = await _settingsManager.LoadTrackingStateAsync(covenantCalculator.EquipmentRules);
        AppLogger.Info("App", $"Loaded {trackingState.Entries.Count} tracking entries");
        var lineupStore = new LineupStore(Path.Combine(settingsDir, "lineups"), covenantCalculator.EquipmentRules);
        var lineups = await lineupStore.LoadAllAsync();
        AppLogger.Info("App", $"Loaded {lineups.Count} saved lineups");

        var bossDataService = data.Bosses;
        var enemyTypeDataService = data.EnemyTypes;

        // ViewModels
        var banVm   = new BanViewModel();
        var enemyVm = new EnemyViewModel();

        var operatorVm = new OperatorBrowseViewModel
        {
            IncludeUnselectedCustom = true,
            SelectedOperatorSource = OperatorSourceFilter.Default
        };
        operatorVm.LoadOperators([.. operators]);
        operatorVm.SetBanChecker(banVm.IsBanned);
        operatorVm.SetCovenantBanChecker(banVm.IsCovenantBanned);

        var covenantNames = operators
            .SelectMany(o => o.CoreCovenants.Concat(o.AdditionalCovenants))
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct()
            .ToList();

        var equipmentVm = new EquipmentBrowseViewModel();
        equipmentVm.LoadEquipment([.. equipment], covenantNames, data.ManualJobChangeEquipments, data.JobChangeEquipmentToCovenant);

        var trackingVm = new TrackingViewModel
        {
            TrackMultipleLineups = await _settingsManager.LoadTrackMultipleLineupsAsync()
        };
        trackingVm.LoadState(trackingState);
        var stageUpgrades = lineups.Where(l => trackingState.Lineups.Any(t => t.Id == l.Id && t.Stages.Count == 0)).ToList();
        if (stageUpgrades.Count > 0)
        {
            _settingsManager.BackupTrackingBeforeStageMigration();
            foreach (var lineup in stageUpgrades) trackingVm.ApplyTrackedLineup(lineup);
            await _settingsManager.SaveTrackingStateAsync(trackingVm.CaptureState());
        }


        var gameStateVm = new GameStateViewModel();

        var lineupVm = new LineupViewModel(lineupStore, covenantCalculator);
        lineupVm.LoadLineups(lineups);
        var lineupShareService = new LineupShareService(covenantCalculator.EquipmentRules, Path.Combine(_settingsManager.DataDirectory, "share-links"));

        // GameState
        var gameState = new Core.GameState.GameState();

        // Game mode
        var garrisonMode = new GarrisonProtocolMode();

        // Services
        var captureService = _captureService = new ScreenCaptureService(
            new GameConnectionService(await _settingsManager.LoadGameConnectionAsync()));
        var ocrEngine = new MaaOcrEngine(dataDir);
        // The shop reader matches the whole catalogue; highlighting against tracking happens afterwards,
        // so switching the tracked lineup updates markers without waiting for a new scan.
        var shopNames = data.ShopNames;
        var purchaseNames = shopNames.ToHashSet(StringComparer.Ordinal);
        var shopReader = new ShopReader(ocrEngine, shopNames) { Theme = gameTheme };
        var coreCovenantNames = data.CoreNames;
        var additionalCovenantNames = data.AdditionalNames;
        var enemyRecognizer = new EnemyRecognizer(ocrEngine, garrisonMode.OcrStrategy, bossDataService);
        var boardData = data.BoardData;
        var roundRoutes = data.RoundRoutes;
        enemyVm.ConfigureForecast(roundRoutes, enemyTypeDataService);
        _ocrScanner = new OcrScannerService(
            captureService.CaptureScreen, garrisonMode.OcrStrategy, shopReader, ocrEngine, gameState, shopNames,
            intervalMs: 500,
            getConnection: () => captureService.Connection)
        {
            TerminalReader = new TerminalLevelReader(ocrEngine),
            EconomyReader = new ShopEconomyReader(ocrEngine),
            ThemeDetector = data.ThemeDetector,
            AutomaticGameTheme = automaticGameTheme,
            RoundEnemyReader = new RoundEnemyReader(ocrEngine, roundRoutes,
                Views.CodexBounty.Load().Select(b => b.Title).ToHashSet(StringComparer.Ordinal)),
            CaptureEnemyPanelFrame = captureService.CaptureEnemyPanelFrame,
            CaptureScanFrame = captureService.CaptureScanFrame,
            CaptureRosterWindow = captureService.CaptureCleanGameClient,
            CaptureBoardWindow = captureService.CaptureBoardWindow,
            AutoRecognitionEnabled = await _settingsManager.LoadAutoRecognitionEnabledAsync(),
            StartupInformationEnabled = await _settingsManager.LoadStartupInformationAsync(),
            AutomaticRoundEnemies = await _settingsManager.LoadAutomaticRoundEnemiesAsync(),
            AutomaticPurchaseTracking = await _settingsManager.LoadAutomaticPurchaseTrackingAsync(),
            BoardRecognizer = new BoardRecognizer(boardData),
            PurchaseTargets = () => purchaseNames,
            LiveReader = prepared.Reader,
            FieldTiers = operators.Where(o => !o.IsRotatedOut).GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First().Tier),
            RotatedOutFieldOperators = operators.Where(o => o.IsRotatedOut).Select(o => o.Name).ToHashSet(StringComparer.Ordinal),
        };

        _windowTracker = new WindowTrackerService(
            findWindow: () => captureService.Connection.FindGameWindow(),
            getViewport: window => captureService.Connection.GetViewport(window));

        // Windows
        var sidePanelPosition = await _settingsManager.LoadSidePanelPositionAsync();
        var sidePanel = _sidePanel = new SidePanelWindow(
            operatorVm, equipmentVm, trackingVm, gameStateVm, banVm, enemyVm,
            lineupVm, lineupShareService,
            operators, equipment, data.Strategies, _settingsManager, gameTheme, sidePanelPosition,
            new LineupPlanner(operators, covenantInfos, data.PlacementSamples), covenantInfos, appearance: appearance,
            closeBehavior: await _settingsManager.LoadMainWindowCloseBehaviorAsync())
        {
            LoadoutIcons = data.LoadoutIcons
        };
        sidePanel.InitNavigation(await _settingsManager.LoadNavigationVisibilityAsync());
        _shopMarkers = await _settingsManager.LoadShopMarkersAsync();
        sidePanel.ShopMarkers.Initialize(_shopMarkers);
        sidePanel.ShopMarkers.Changed += async settings =>
        {
            _shopMarkers = settings;
            RefreshOverlayTracking(trackingVm, scanIfEmpty: false);
            try { await _settingsManager.SaveShopMarkersAsync(settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn("Settings", $"商店标记保存失败：{ex.Message}");
                sidePanel.ShowToast("商店标记已生效，但保存失败");
            }
        };
        sidePanel.InitAutoRecognition(_ocrScanner.AutoRecognitionEnabled);
        sidePanel.InitUpdateProxy(await _settingsManager.LoadUpdateProxyAsync());
        sidePanel.InitOperatorFilterSections(await _settingsManager.LoadOperatorFilterSectionsAsync());
        sidePanel.EnableSklandStartup();
        sidePanel.SetCodexBosses(bossDataService.Bosses);
        sidePanel.SetCodexTactics(data.Tactics);
        sidePanel.SetVersionChanges(data);
        var effectCatalog = data.EffectCatalog;
        var timelineStore = new LocalRunTimelineStore(_settingsManager.DataDirectory);
        sidePanel.HistoryView.TimelineStore = timelineStore;
        sidePanel.HistoryView.ReloadGameData(data);
        sidePanel.InitGameStartSettings(await _settingsManager.LoadGameStartSettingsAsync());
        if (configurationImport is not null) sidePanel.ShowConfigurationImportResult(configurationImport);
        sidePanel.GameThemeChanged += theme => _ocrScanner.ShopTheme = theme;
        sidePanel.InitAutomaticGameTheme(automaticGameTheme);
        sidePanel.AutomaticGameThemeChanged += automatic => _ocrScanner.AutomaticGameTheme = automatic;
        sidePanel.InitAutomaticPurchaseTracking(_ocrScanner.AutomaticPurchaseTracking);
        var passive = _passiveCapture = new PassiveCaptureCoordinator(
            () => (_ocrScanner.RunRevision, captureService.Connection.CaptureRevision), roundRoutes, timelineStore,
            () => captureService.Connection.ActiveSource)
        {
            CanContinueRun = _ocrScanner.CanContinuePassiveRun,
            Timeline = new(effectCatalog) { ReadBossSide = _ocrScanner.ReadBossSide }
        };
        sidePanel.HistoryView.TimelineCapture = passive;
        passive.RunCompleted += _ => Dispatcher.InvokeAsync(sidePanel.HistoryView.RefreshLocalRuns);
        passive.RunSaveFailed += () => Dispatcher.InvokeAsync(() => sidePanel.ShowToast("本地复盘保存失败，请检查数据目录"));
        passive.StatusChanged += status => Dispatcher.InvokeAsync(() => sidePanel.ShowPassiveCaptureStatus(status));
        sidePanel.PassiveCaptureChanged += enabled =>
        {
            if (enabled) passive.Start();
            else passive.Stop();
        };
        bool passiveEnabled = await _settingsManager.LoadPassiveCaptureEnabledAsync();
        sidePanel.InitPassiveCapture(passiveEnabled);
        sidePanel.InitAutomaticCurrentRunFilters(await _settingsManager.LoadAutomaticCurrentRunFiltersAsync());
        sidePanel.AutomaticPurchaseTrackingChanged += enabled => _ocrScanner.AutomaticPurchaseTracking = enabled;
        sidePanel.InitStartupInformation(_ocrScanner.StartupInformationEnabled);
        sidePanel.StartupInformationChanged += enabled => { if (!enabled) _ocrScanner.CancelStartupInformation(); };
        sidePanel.InitAutomaticRoundEnemies(_ocrScanner.AutomaticRoundEnemies);
        sidePanel.AutomaticRoundEnemiesChanged += enabled => _ocrScanner.AutomaticRoundEnemies = enabled;
        _ocrScanner.GameThemeDetected += theme => Dispatcher.Invoke(() => sidePanel.ApplyDetectedGameTheme(theme));
        var overlay = _overlay = new OverlayWindow()
        {
            FindGameWindow = () => captureService.Connection.FindGameWindow(),
#if DEBUG
            ShowDebugCardBorders = false,
#endif
        };

        sidePanel.ReadOverlayWindow = overlay.CaptureSnapshot;
        sidePanel.DesktopScanner = () => captureService.Connection.IsAdb ? null : _ocrScanner;
        var informationScroll = new MaaScrollService();
        bool automaticInformation = false;
        Action<string>? recordScrollCover = null;
        var customReader = new CustomRosterReader(ocrEngine, operators.Where(o => o.IsCustom).ToList());
        _ocrScanner.CustomRosterReader = customReader;
        sidePanel.ReadCustomRoster = async () =>
        {
            var connection = captureService.Connection;
            var revision = connection.CaptureRevision;
            var (image, _) = await CaptureInformationScreenAsync(0, manualFocus: true);
            if (image == null) return null;
            var result = await Task.Run(async () => BmpPixels.TryRead(ImageBytes.ToBmp(image)) is { } pixels
                ? await customReader.ReadAsync(image, pixels, false) : null);
            return ReferenceEquals(connection,captureService.Connection) && revision == connection.CaptureRevision ? result : null;
        };
        async Task<(byte[]? Frame, bool Settled)> CaptureInformationScreenAsync(int scrollDirection, bool manualFocus, Action<string>? onFocusFailure = null)
        {
            var connection = captureService.Connection;
            if (connection.Settings.Source == GameCaptureSource.Auto) connection.FindGameWindow();
            var revision = connection.CaptureRevision;
            bool Current() => (!automaticInformation || _ocrScanner.AutoRecognitionEnabled) &&
                ReferenceEquals(connection, captureService.Connection) && revision == connection.CaptureRevision;
            Task<byte[]?> Capture() => Task.Run(() => Current() ? captureService.CaptureScreen() : null);
            if (connection.IsAdb)
            {
                if (scrollDirection == 0) return Current() ? (await Capture(), true) : (null, false);
                var before = await Capture();
                if (before is null || !await Task.Run(() => Current() && (scrollDirection > 0
                    ? connection.ScrollInformationPanelUp(revision) : connection.ScrollInformationPanelDown(revision))))
                    return (null, false);
                return await BanScreenAnalyzer.WaitForScrolledFrameAsync(before, Capture, Current);
            }
            var game = await Dispatcher.InvokeAsync(() =>
            {
                var target = connection.FindGameWindow();
                Core.Interop.User32.GetWindowThreadProcessId(Core.Interop.User32.GetForegroundWindow(), out var foregroundPid);
                if (!Current() || !CanCaptureInformation(target, manualFocus && foregroundPid == Environment.ProcessId,
                    Core.Interop.User32.GetForegroundWindow, Core.Interop.User32.SetForegroundWindow))
                {
                    AppLogger.Info("InformationScroll", target == IntPtr.Zero ? "capture blocked: missing window" :
                        !Current() ? "capture blocked: connection changed" : "capture blocked: game not foreground");
                    return IntPtr.Zero;
                }
                return target;
            });
            if (game == IntPtr.Zero || manualFocus && !await OcrScannerService.WaitForGameForegroundAsync(game,
                Core.Interop.User32.GetForegroundWindow, CancellationToken.None))
            {
                if (Current() && manualFocus) onFocusFailure?.Invoke("未能切到游戏前台，请激活游戏后重新录入。");
                return (null, false);
            }
            var dialogEpoch = _ocrScanner.DesktopDialogEpoch;
            bool Active() => (dialogEpoch & 1) == 0 && dialogEpoch == _ocrScanner.DesktopDialogEpoch &&
                Current() && Core.Interop.User32.GetForegroundWindow() == game && connection.FindGameWindow() == game;
            async Task<byte[]?> ReadGameFrame()
            {
                if (!Active()) return null;
                var frame = await Task.Run(() => captureService.CaptureCleanGameClient(game));
                if (!Active()) return null;
                frame ??= await Capture();
                return Active() ? frame : null;
            }
            var initialFrame = await ReadGameFrame();
            if (initialFrame == null || !Active()) return (null, false);
            if (scrollDirection == 0) return (initialFrame, true);
            string? coverOwner = null;
            bool ScrollPanel()
            {
                if (!Active() || Core.Interop.User32.GetClientRectScreen(game) is not { } bounds) return false;
                var (point, delta) = InformationScrollTarget(bounds.Width, bounds.Height, scrollDirection);
                if (informationScroll.TryScrollAtPoint(game, delta, point)) return true;
                if (Active()) coverOwner = OcrScannerService.DesktopCoverAt(connection, point,
                    new(bounds.Width, bounds.Height), revision);
                return false;
            }
            if (!await Task.Run(() => WithInformationScrollBypass(_overlay, ScrollPanel)))
            {
                if (coverOwner != null)
                    recordScrollCover?.Invoke($"对局信息的滚动位置被{coverOwner}遮挡，请移开窗口后重新录入。");
                return (null, false);
            }
            var result = await BanScreenAnalyzer.WaitForScrolledFrameAsync(initialFrame, ReadGameFrame, Active);
            AppLogger.Info("InformationScroll", $"PC wheel sent, panel movement confirmed={result.Settled}");
            return Active() ? result : (null, false);
        }

        _banScreenAnalyzer = new BanScreenAnalyzer(
            async () => (await CaptureInformationScreenAsync(0, manualFocus: false)).Frame, ocrEngine, garrisonMode.OcrStrategy,
            enemyRecognizer, operators,
            coreCovenantNames, additionalCovenantNames);
        _banScreenAnalyzer.ScrollInformationPanelAsync = () => CaptureInformationScreenAsync(-1, manualFocus: false);
        _banScreenAnalyzer.ScrollInformationPanelUpAsync = () => CaptureInformationScreenAsync(1, manualFocus: false);
        _banScreenAnalyzer.CaptureRevisionProvider = () => captureService.Connection.CaptureRevision;
        _banScreenAnalyzer.ScrollRequired += message => Dispatcher.BeginInvoke(() =>
        {
            var connection = captureService.Connection;
            var foreground = Core.Interop.User32.GetForegroundWindow();
            if (!connection.IsAdb && !sidePanel.IsActive && (foreground == IntPtr.Zero || foreground != connection.FindGameWindow()))
                sidePanel.ShowToast(message);
            else
                ConfirmDialog.Tell(sidePanel, "请下拉盟约面板", message);
        });

        sidePanel.GameConnectionRequested += () =>
        {
            if (!_informationScanGate.Wait(0))
            {
                sidePanel.ShowToast("本局信息识别完成后可切换连接");
                return;
            }
            try
            {
                var dialog = new GameConnectionWindow(captureService, _settingsManager) { Owner = sidePanel };
                if (dialog.ShowDialog() == true)
                {
                    _ocrScanner.RefreshPassiveContext();
                    _lastShopItems = [];
                    overlay.UpdateShopItems([]);
                    RefreshConnectionStatus();
                }
            }
            finally { _informationScanGate.Release(); }
        };
        _connectionStatusTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _connectionStatusTimer.Tick += (_, _) =>
        {
            RefreshConnectionStatus();
            _ocrScanner.RefreshPassiveContext();
        };
        _connectionStatusTimer.Start();

        void RefreshConnectionStatus()
        {
            var connection = captureService.Connection;
            sidePanel.UpdateGameConnectionStatus(connection.ConnectionStatus, connection.Settings.Source, connection.ActiveSource);
        }

        void UpdateOverlayPosition(bool refreshShopItems)
        {
            var foreground = Core.Interop.User32.GetForegroundWindow();
            sidePanel.UpdateTopmost(_windowTracker.CurrentGameWindowHandle, foreground);
            if (!_ocrScanner.AutoRecognitionEnabled) return;
            var panelHandle = new System.Windows.Interop.WindowInteropHelper(sidePanel).Handle;
            var viewport = _windowTracker.CurrentViewport;
            var game = _windowTracker.CurrentGameWindowHandle;
            if (sidePanel.SuppressGameOverlay || _windowTracker.IsGameMinimized || viewport is null)
            {
                overlay.HideForGame(sidePanel.SuppressGameOverlay ? "助手收起隐藏" :
                    _windowTracker.IsGameMinimized ? "游戏最小化" : "未连接游戏");
                return;
            }
            if (!CanShowGameOverlay(game, viewport.Value, foreground, panelHandle,
                new System.Windows.Interop.WindowInteropHelper(overlay).Handle, captureService.Connection.IsAdb, out var cover))
            {
                var reason = cover != IntPtr.Zero ? "游戏被遮挡" :
                    foreground != game && foreground != panelHandle ? "游戏失焦" : "无法确认游戏窗口完整可见";
                overlay.HideForGame(reason, cover);
                return;
            }
            overlay.UpdatePosition(viewport.Value);
            if (refreshShopItems)
                overlay.UpdateShopItems(_lastShopItems);
            overlay.ShowForGame();
        }

        // Wire window tracker → window positioning
        sidePanel.Activated += (_, _) => UpdateOverlayPosition(false);
        sidePanel.TopmostPreferenceChanged += () => UpdateOverlayPosition(false);
        sidePanel.Deactivated += (_, _) => Dispatcher.BeginInvoke(() => UpdateOverlayPosition(false));
        _windowTracker.GameWindowFocusChanged += _ => Dispatcher.Invoke(() => UpdateOverlayPosition(false));
        _windowTracker.GameWindowMoved += rect =>
        {
            Dispatcher.Invoke(() =>
            {
                _sidePanel.UpdatePosition(rect, _windowTracker.IsFullscreen);

                UpdateOverlayPosition(refreshShopItems: true);
            });
        };

        _windowTracker.GameWindowPolled += rect =>
        {
            Dispatcher.Invoke(() =>
            {
                _sidePanel.UpdatePosition(rect, _windowTracker.IsFullscreen);
                UpdateOverlayPosition(refreshShopItems: false);
            });
        };

        _windowTracker.GameWindowLost += () =>
        {
            Dispatcher.Invoke(() =>
            {
                _sidePanel.ClearGamePosition();
                _sidePanel.UpdateTopmost(_windowTracker.CurrentGameWindowHandle, Core.Interop.User32.GetForegroundWindow());
                _overlay.HideForGame("未连接游戏");
            });
        };

        _windowTracker.GameWindowMinimizedChanged += minimized =>
        {
            Dispatcher.Invoke(() =>
            {
                if (!_sidePanel.IsAssistantHidden) _sidePanel.SetGameMinimized(minimized);
                if (minimized)
                {
                    _sidePanel.UpdateTopmost(_windowTracker.CurrentGameWindowHandle, Core.Interop.User32.GetForegroundWindow());
                    _overlay.HideForGame("游戏最小化");
                    _overlay.UpdateShopItems([]);
                }
            });
        };

        var operatorNames = operators.Select(o => o.Name).ToHashSet(StringComparer.Ordinal);
        int observedSlots = 0;
        bool poolRefreshPending = false;
        void RefreshShopPool()
        {
            // One scene can change the roster, bans, level and economy in the same dispatcher turn.
            if (poolRefreshPending) return;
            poolRefreshPending = true;
            Dispatcher.InvokeAsync(() =>
            {
                poolRefreshPending = false;
                trackingVm.UpdateShopPool(operators, banVm, passive.Current, _ocrScanner.RunRevision,
                    captureService.Connection.CaptureRevision, _ocrScanner.RunEnded, observedSlots, enemyVm.CurrentMode);
            });
        }
        banVm.BansChanged += RefreshShopPool;
        sidePanel.CustomRunChanged += RefreshShopPool;

        // Wire OCR scanner → GameState → overlay markers
        _ocrScanner.GameStateUpdated += state =>
        {
            Dispatcher.Invoke(() =>
            {
                if (!_ocrScanner.AutoRecognitionEnabled && state.ShopItems.Count != 0) return;
                Core.GameState.GameStateUpdater.UpdateShopTracking(
                    state.ShopItems, _shopTrackingEntries, _shopMarkers);

                _lastShopItems = state.ShopItems;
                int slots = state.ShopItems.Count(item => operatorNames.Contains(item.Name));
                if (observedSlots != slots || _ocrScanner.RunEnded)
                {
                    observedSlots = slots;
                    RefreshShopPool();
                }

                state.CovenantCounts = Core.GameState.GameStateUpdater.ComputeCovenantCounts(
                    [.. state.FieldOperators, .. state.BenchOperators], operators);

                trackingVm.CovenantCounts = state.CovenantCounts;
                gameStateVm.UpdateFromGameState(state);

                _overlay.UpdateShopItems(state.ShopItems);
            });
        };


        // Board recognition → deployment overlay + status under the settings toggle.
        var showBoard = await _settingsManager.LoadShowBoardOverlayAsync();
        var showRoutes = await _settingsManager.LoadShowEnemyRoutesAsync();
        // 追踪 · 站位: placement planning for the recognised map; its plan is drawn on the same board overlay.
        var deployState = await _settingsManager.LoadDeployPoolAsync();
        var deploy = sidePanel.TrackingView.DeployPage;
        void ShowDesktopNotice(string title, string message)
        {
            if (captureService.Connection.IsAdb || (_ocrScanner.DesktopDialogEpoch & 1) != 0) return;
            _ocrScanner.SetDesktopDialogVisible(true);
            try { ConfirmDialog.Tell(sidePanel, title, message); }
            finally { _ocrScanner.SetDesktopDialogVisible(false); }
        }
        var pendingNotices = new List<(string Title, string Message, Func<bool> Current)>();
        void QueueDesktopNotice(string title, string message, Func<bool>? current = null)
        {
            var epoch = _ocrScanner.DesktopDialogEpoch;
            var connection = captureService.Connection;
            var revision = connection.CaptureRevision;
            var run = _ocrScanner.RunRevision;
            if ((epoch & 1) != 0 || connection.IsAdb) return;
            Dispatcher.BeginInvoke(() =>
            {
                bool StillCurrent() => epoch == _ocrScanner.DesktopDialogEpoch && run == _ocrScanner.RunRevision &&
                    ReferenceEquals(connection, captureService.Connection) && revision == connection.CaptureRevision &&
                    (current == null || current());
                pendingNotices.Add((title, message, StillCurrent));
                if (pendingNotices.Count > 1) return;
                Dispatcher.InvokeAsync(() =>
                {
                    var valid = pendingNotices.Where(notice => notice.Current()).ToArray();
                    pendingNotices.Clear();
                    if (valid.Length == 0) return;
                    ShowDesktopNotice(valid.Length == 1 ? valid[0].Title : "画面遮挡",
                        string.Join(Environment.NewLine, valid.Select(notice => notice.Message).Distinct()));
                }, System.Windows.Threading.DispatcherPriority.Background);
            });
        }
        _ocrScanner.PassiveCaptureStatus += message => QueueDesktopNotice("画面遮挡", message);
        _ocrScanner.FieldObstructed += message => QueueDesktopNotice("识别阵容", message);
        _ocrScanner.InformationCaptureStatus += message => QueueDesktopNotice("截屏录入", message);
        _ocrScanner.EnemyObstructed += (run, round, version, message) =>
            QueueDesktopNotice("识别小怪", message, () => _ocrScanner.IsEnemyNoticeCurrent(run, round, version));
        deploy.Initialize(operators.GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First()), covenantInfos,
            boardData, trackingVm, _settingsManager, deployState, deployState.ShowInGame, roundRoutes, data.PlacementSamples);
        sidePanel.InitBoardOverlay(showBoard, showRoutes, deployState);
        sidePanel.InitCustomRun(deployState);
        _ocrScanner.CustomOpeningRead += (reading, capture, run) => Dispatcher.Invoke(() =>
        {
            if (capture != captureService.Connection.CaptureRevision || run != _ocrScanner.RunRevision) return;
            var passiveReading = _ocrScanner.PassiveCustomOpening;
            if (passiveReading != null && !ReferenceEquals(passiveReading, reading)) return;
            sidePanel.ApplyCustomOpening(reading, passiveReading != null);
        });
        deploy.ConnectLiveField(_ocrScanner);
        _ocrScanner.PurchasesDetected += (names, captureRevision, runRevision) => Dispatcher.Invoke(() =>
        {
            if (captureRevision != captureService.Connection.CaptureRevision || runRevision != _ocrScanner.RunRevision) return;
            var purchase = _ocrScanner.LastPurchase;
            deploy.ApplyRecognizedPurchases(names, purchase.OfferedAt, purchase.Round, purchase.Cards);
        });
        void RefreshGameOverlay() => DrawGameOverlay(overlay, _ocrScanner, boardData, deploy.ShowInGame, showBoard, showRoutes,
            deploy.CurrentBoardRoutes);
        deploy.BoardRoutesChanged += RefreshGameOverlay;
        deploy.PlanChanged += plan => overlay.UpdatePlacements(_ocrScanner.AutoRecognitionEnabled ? plan : null);
        void ClearOverlay()
        {
            _lastShopItems = [];
            overlay.HideForGame("已关闭自动识别");
            overlay.UpdateShopItems([]);
            overlay.UpdateBoard(null, null, false, false, null);
            overlay.UpdatePlacements(null);
            overlay.HideBanInputBlockOverlay();
            overlay.HideBanTimedMessageOverlay();
        }
        sidePanel.AutoRecognitionChanged += enabled =>
        {
            _ocrScanner.AutoRecognitionEnabled = enabled;
            if (enabled)
            {
                overlay.UpdatePlacements(deploy.ShowInGame ? deploy.CurrentPlan : null);
                RefreshGameOverlay();
                UpdateOverlayPosition(refreshShopItems: true);
            }
            else ClearOverlay();
            AppLogger.Info("Settings", $"AutoRecognitionEnabled={enabled}");
        };
        RefreshGameOverlay();
        deploy.ShowInGameChanged += _ => RefreshGameOverlay();
        _ocrScanner.BoardChanged += match => Dispatcher.Invoke(() =>
        {
            if (!ReferenceEquals(_ocrScanner.CurrentBoard, match)) return;
            var map = match?.Map ?? _ocrScanner.ManualMap ?? _ocrScanner.ConfirmedMap;
            sidePanel.SetBoardStatus(map?.Name, match == null ? null : match.Camera == Core.Models.BoardCamera.Expanded, _ocrScanner.RunEnded);
            deploy.SetRecognizedBoard(match);
            RefreshGameOverlay();
        });
        _ocrScanner.BoardMarkerVisibilityChanged += () => Dispatcher.Invoke(() =>
        {
            RefreshGameOverlay();
            deploy.UpdateInGameHint();
        });
        sidePanel.EnemyRouteOverlayToggled += enabled =>
        {
            showRoutes = enabled;
            RefreshGameOverlay();
        };
        sidePanel.BoardOverlayToggled += enabled =>
        {
            showBoard = enabled;
            RefreshGameOverlay();
        };

        // Enemy recognition result → update enemy tab (include boss + enemy-type data).
        (int Run, long Capture, EnemyResult Result)? visualOpening = null;
        void UpdateEnemyPage(Core.Models.EnemyResult result)
        {
            Dispatcher.Invoke(() =>
            {
                if (_ocrScanner.PassiveOpeningEnemies is { } current)
                {
                    if (ReferenceEquals(current, result))
                    {
                        if (visualOpening is { } visual && visual.Run == _ocrScanner.RunRevision &&
                            visual.Capture == captureService.Connection.CaptureRevision)
                            result = current.FillMissing(visual.Result);
                        visualOpening = null;
                        enemyVm.Clear();
                    }
                    else
                    {
                        if (current.BossName.Length > 0 && current.EnemyTypes.Count == 3) return;
                        result = current.FillMissing(result);
                    }
                }
                else visualOpening = (_ocrScanner.RunRevision, captureService.Connection.CaptureRevision, result);
                var bossInfo = bossDataService.Lookup(result.BossName);
                var typeEntries = result.EnemyTypes
                    .Select(t => enemyTypeDataService.LookupByTypeName(t.Split('·').Last()))
                    .ToList();
                enemyVm.Update(result, bossInfo, typeEntries, bossDataService.Lookup(result.HiddenBossName));
                if (_ocrScanner.CurrentEconomy?.Mode is { } mode) enemyVm.CurrentMode = mode;
                UpdateRoundContext(_ocrScanner.CurrentEconomy);
            });
        }
        _ocrScanner.OpeningEnemiesDetected += UpdateEnemyPage;
        _banScreenAnalyzer.EnemyDetected += UpdateEnemyPage;

        _banScreenAnalyzer.AnalysisBusyChanged += busy =>
        {
            Dispatcher.Invoke(() =>
            {
                sidePanel.UpdateManualScanStatus(busy ? 1 : 0);
                if (busy && _ocrScanner?.PassiveOpeningEnemies == null) enemyVm.BeginRecognition();
                else if (enemyVm.IsRecognizing)
                    enemyVm.RecognitionFailed("本次未识别到敌人信息，请打开本局信息页后点击“截屏录入”重试。");
                _ocrScanner?.SetBanScreenDetectionPaused(busy);
                _sidePanel?.SetBanProcessingMaskVisible(
                    busy,
                    "ban位识别中，请勿操作鼠标");
                if (busy && _ocrScanner?.AutoRecognitionEnabled == true) _overlay?.ShowBanInputBlockOverlay();
                else _overlay?.HideBanInputBlockOverlay();
            });
        };

        _banScreenAnalyzer.AnalysisFailed += message =>
            Dispatcher.Invoke(() =>
            {
                if (_ocrScanner.PassiveOpeningEnemies == null) enemyVm.RecognitionFailed(message);
                sidePanel.ShowToast(message);
            });

        var passiveBans = new PassiveBanSync(coreCovenantNames, additionalCovenantNames);
        void ApplyCovenants(BanScreenResult result)
        {
            var states = result.CoreCovenants.Concat(result.AdditionalCovenants);
            banVm.SetCovenantBans(states.Where(c => c.IsBanned).Select(c => c.Name), result.MissingCovenants);
            operatorVm.SetAvailableCovenants(states.Where(c => !c.IsBanned).Select(c => c.Name), result.MissingCovenants);
            deploy.SetRunCovenants(result, banVm.BannedNames);
            sidePanel.ApplyAutomaticCurrentRunFilters();
        }

        passive.SnapshotChanged += snapshot =>
        {
            void Apply()
            {
                if (!ReferenceEquals(passive.Current, snapshot) || Dispatcher.HasShutdownStarted) return;
                _ocrScanner.ApplyPassiveSnapshot(snapshot);
                RefreshShopPool();
                if (snapshot.ViewOwnership != ViewOwnership.Unknown && (snapshot.RunRevision != _ocrScanner.RunRevision ||
                    snapshot.CaptureRevision != captureService.Connection.CaptureRevision) && snapshot.Round.Value?.Phase is not (7 or 8)) return;
                sidePanel.UpdateBossDamage(snapshot);
                enemyVm.UpdateForecast(snapshot, effectCatalog);
                if (passiveBans.Take(snapshot, _ocrScanner.RunRevision, captureService.Connection.CaptureRevision) is not { } bans) return;
                passiveBans.ApplyAutomatic(banVm, _banScreenAnalyzer.ComputeAutoBans(bans));
                ApplyCovenants(bans);
            }
            // Stop joins the capture worker on the UI thread. Never block that worker on WPF.
            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.InvokeAsync(Apply);
        };

        // The analyzer publishes its computed list immediately before the matching
        // completed result. Commit both together after merging the visual pool.
        IReadOnlyList<string> visualAutoBans = [];
        _banScreenAnalyzer.AutoBanListComputed += names => visualAutoBans = names;

        _banScreenAnalyzer.AnalysisCompleted += result =>
        {
            _ocrScanner.MarkInformationRecorded();
            Dispatcher.Invoke(() =>
            {
                if (visualOpening is { } visual && visual.Run == _ocrScanner.RunRevision &&
                    visual.Capture == captureService.Connection.CaptureRevision && visual.Result.BossName == result.EnemyFaction)
                {
                    var banned = result.CoreCovenants.Concat(result.AdditionalCovenants)
                        .Where(c => c.IsBanned).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
                    passive.TryRestoreFromVisual(visual.Result, banned, _ocrScanner.CurrentEconomy?.Round);
                }
                var merged = passiveBans.MergeVisual(result, passive.Current, _ocrScanner.RunRevision,
                    captureService.Connection.CaptureRevision);
                passiveBans.ApplyAutomatic(banVm, ReferenceEquals(merged, result)
                    ? visualAutoBans : _banScreenAnalyzer.ComputeAutoBans(merged));
                ApplyCovenants(merged);
                bool missingEnemies = result.EnemyFaction is null && _ocrScanner.PassiveOpeningEnemies == null;
                if (missingEnemies)
                    enemyVm.RecognitionFailed("盟约已录入，本次敌人信息未完整读出，可点击“截屏录入”重试。");
                sidePanel.ShowToast(missingEnemies ? "盟约已录入，敌人信息可重新截屏录入" : "本局信息已录入");
                sidePanel.NavigateAfterGameStart();
            });
        };

        _banScreenAnalyzer.ShowGameOverlayMessageRequested += message =>
        {
            Dispatcher.Invoke(() =>
            {
                if (_ocrScanner.AutoRecognitionEnabled && _windowTracker.IsGameFocused) _overlay?.ShowBanTimedMessageOverlay(message);
            });
        };
        _banScreenAnalyzer.HideGameOverlayMessageRequested += () =>
        {
            Dispatcher.Invoke(() => _overlay?.HideBanTimedMessageOverlay());
        };

        _banScreenAnalyzer.PrepareNewRunAsync = async bansChanged =>
        {
            if (!_ocrScanner.TryStartNewRun(bansChanged)) return;
            _ocrScanner.ResetTerminalLevel();
            _ocrScanner.ResetRegulationLevel();
            _ocrScanner.ResetEconomy();
            await Dispatcher.InvokeAsync(async () =>
            {
                passiveBans.BeginOpening(_ocrScanner.RunRevision, captureService.Connection.CaptureRevision);
                sidePanel.UpdateBossDamage(new());
                sidePanel.StartCustomRun();
                await deploy.StartNewRunAsync();
            }).Task.Unwrap();
            await Dispatcher.InvokeAsync(() =>
            {
                visualOpening = null;
                if (_ocrScanner.PassiveOpeningEnemies == null) enemyVm.Clear();
                sidePanel.PlannerVm.Strategy = PlannerStrategy.Other;
            });
            await _settingsManager.SaveTerminalLevelAsync(0);
            AppLogger.Info("Run", bansChanged ? "Changed Ban set confirmed; progress reset for the new run"
                : "Opening confirmed; progress reset for the new run");
        };

        // Both entry points classify the same captured page before deciding whether to reset progress.
        async Task<bool> RecordInformationAsync(bool showGameResult = true, bool manual = false)
        {
            if ((!manual && !_ocrScanner.AutoRecognitionEnabled) || !_informationScanGate.Wait(0)) return false;
            automaticInformation = !manual;
            try
            {
                var connection = captureService.Connection;
                var revision = connection.CaptureRevision;
                string? notice = null;
                recordScrollCover = message => notice ??= message;
                var recorded = manual
                    ? await _ocrScanner.RecordInformationFromSceneAsync(
                        async () => (await CaptureInformationScreenAsync(0, true, message => notice = message)).Frame,
                        async () => (await CaptureInformationScreenAsync(0, false)).Frame,
                        () => notice == null ? _banScreenAnalyzer.RunAnalysisAsync(showGameResult) : Task.FromResult(false),
                        message => notice = message)
                    : await _banScreenAnalyzer.RunAnalysisAsync(showGameResult);
                if (notice != null && ReferenceEquals(connection, captureService.Connection) && revision == connection.CaptureRevision)
                    await Dispatcher.InvokeAsync(() => ShowDesktopNotice("截屏录入", notice));
                return recorded;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn("Run", $"Failed to save run state: {ex.Message}");
                Dispatcher.Invoke(() => sidePanel.ShowToast($"本局状态保存失败：{ex.Message}"));
                return false;
            }
            finally
            {
                automaticInformation = false;
                recordScrollCover = null;
                _informationScanGate.Release();
            }
        }
        _ocrScanner.RecordStartupInformationAsync = () => RecordInformationAsync(showGameResult: false);
        _ocrScanner.BanScreenDetected += async () =>
        {
            using var markers = _ocrScanner.HideBoardMarkers();
            await RecordInformationAsync();
        };
        void UpdateRoundContext(ShopEconomy? economy)
        {
            enemyVm.UpdateRound(economy?.Round, _ocrScanner.CurrentRoundEnemies);
            if (economy is { Mode: null } && enemyVm.CurrentMode is { } mode)
                economy = economy with { Mode = mode };
            deploy.SetRoundRouteContext(economy, enemyVm.RoundEnemies);
        }
        _ocrScanner.RegulationLevelChanged += () =>
            Dispatcher.Invoke(() =>
            {
                if (_ocrScanner.CurrentEconomy?.Mode is { } mode) enemyVm.CurrentMode = mode;
                else enemyVm.RegulationLevel = _ocrScanner.RegulationLevel;
                RefreshShopPool();
                UpdateRoundContext(_ocrScanner.CurrentEconomy);
            });
        _ocrScanner.RoundEnemiesChanged += () => Dispatcher.Invoke(() => UpdateRoundContext(_ocrScanner.CurrentEconomy));
        enemyVm.RoundEnemyClearRequested += _ocrScanner.ClearRoundEnemies;
        enemyVm.RoundEnemyReadRequested += async () =>
        {
            if (await _ocrScanner.RequestRoundEnemyReadAsync() is { } hint)
                sidePanel.ShowToast(hint);
        };
        _ocrScanner.VisualEconomyChanged += () => Dispatcher.Invoke(() =>
        {
            var economy = _ocrScanner.VisualEconomy;
            if (economy?.Round > 0) sidePanel.ObserveCustomRunStarted();
        });
        _ocrScanner.EconomyChanged += _ => Dispatcher.Invoke(() =>
        {
            var economy = _ocrScanner.CurrentEconomy;
            trackingVm.Economy = economy;
            if (economy is null) enemyVm.CurrentMode = null;
            if (economy?.Mode is { } mode) enemyVm.CurrentMode = mode;
            UpdateRoundContext(economy);
            RefreshGameOverlay();
        });
        _ocrScanner.TerminalLevelChanged += level =>
        {
            Dispatcher.Invoke(() =>
            {
                if (level != gameState.TerminalLevel) return;
                trackingVm.DetectedTerminalLevel = level > 0 ? level : null;
                trackingVm.IsTerminalLevelRestored = _ocrScanner.TerminalLevelRestored;
                _ = _settingsManager!.SaveTerminalLevelAsync(level);
            });
        };
        // Restarted mid-run: start from the saved level until the shop's upgrade card confirms or replaces it.
        if (await _settingsManager!.LoadTerminalLevelAsync() is { } savedLevel)
        {
            _ocrScanner.RestoreTerminalLevel(savedLevel);
            trackingVm.DetectedTerminalLevel = savedLevel;
            trackingVm.IsTerminalLevelRestored = true;
        }
        trackingVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TrackingViewModel.Economy) or nameof(TrackingViewModel.TerminalLevel)
                or nameof(TrackingViewModel.IsTerminalLevelRestored) or nameof(TrackingViewModel.OperatorProgress))
                RefreshShopPool();
            if (e.PropertyName == nameof(TrackingViewModel.TerminalLevel)) RefreshOverlayTracking(trackingVm);
            else if (e.PropertyName == nameof(TrackingViewModel.OperatorProgress) &&
                trackingVm.ShowAllStages && !trackingVm.StageTargetsUpdating)
                RefreshOverlayTracking(trackingVm, scanIfEmpty: false);
        };
        _sidePanel.ManualScanRequested += async () => await RecordInformationAsync(manual: true);

        // Manual ban/unban from operator card button.
        _sidePanel.BanToggleRequested += (name, banned) =>
        {
            banVm.ToggleBan(name);
        };


        // Persist entries and their lineup associations in one atomic snapshot.
        async Task SaveTrackingAsync()
        {
            try { await _settingsManager.SaveTrackingStateAsync(trackingVm.CaptureState()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn("Tracking", $"Failed to save tracking: {ex.Message}");
                sidePanel.ShowToast($"追踪保存失败：{ex.Message}");
            }
        }
        trackingVm.TrackedOperators.CollectionChanged += async (_, _) =>
        {
            if (trackingVm.StageTargetsUpdating) return;
            RefreshOverlayTracking(trackingVm);
            await SaveTrackingAsync();
        };
        trackingVm.TrackedEquipment.CollectionChanged += async (_, _) =>
        {
            if (trackingVm.StageTargetsUpdating) return;
            RefreshOverlayTracking(trackingVm);
            await SaveTrackingAsync();
        };
        trackingVm.StageStateChanged += async () =>
        {
            RefreshOverlayTracking(trackingVm, scanIfEmpty: false);
            await SaveTrackingAsync();
        };
        trackingVm.SourcesChanged += async scanIfEmpty =>
        {
            RefreshOverlayTracking(trackingVm, scanIfEmpty);
            await SaveTrackingAsync();
        };
        trackingVm.UpgradeReminderStateChanged += async () => await SaveTrackingAsync();
        trackingVm.UpgradeReminderRequested += reminder => sidePanel.ShowToast($"{reminder.Title} · {reminder.RangeText}");

        GameDataReload = new(hotData, appVersion, data,
            (next, reader) => passive.TryReloadGameData(next, _ocrScanner, reader),
            next =>
            {
                operators = next.Operators;
                operatorNames = operators.Select(o => o.Name).ToHashSet(StringComparer.Ordinal);
                boardData = next.BoardData;
                bossDataService = next.Bosses;
                enemyTypeDataService = next.EnemyTypes;
                effectCatalog = next.EffectCatalog;
                customReader = _ocrScanner.CustomRosterReader!;
                _banScreenAnalyzer.ReloadCatalog(next);
                passiveBans = new PassiveBanSync(next.CoreNames, next.AdditionalNames);
                sidePanel.ReloadGameData(next);
                RefreshShopPool();
            }, () => _informationScanGate.CurrentCount == 0 || !sidePanel.ConfigurationControls.IsEnabled);

        sidePanel.InitHotData(GameDataReload, new HotDataUpdateService(hotData, appVersion, sidePanel.LoadMirrorChyanCdkAsync),
            await _settingsManager.LoadHotDataUpdateAsync(), hotData.FellBackAtStartup);

        // Show windows and start services
        if (passiveEnabled) passive.Start();
        _shopTrackingEntries = trackingVm.ShopTrackingEntries;
        MainWindow = _sidePanel;
        await sidePanel.InitWhatsNew(hadExistingProfile);
        await sidePanel.InitCrashRecoveryAsync();
        _sidePanel.Show();
        _mainWindowShown = true;
        if (_settingsManager.DeployPoolRecoveryNotice is { } recoveryNotice)
            ConfirmDialog.Tell(_sidePanel, "已恢复干员拥有状态", recoveryNotice);
        if (_ocrScanner.AutoRecognitionEnabled) _overlay.Show();
        else ClearOverlay();
        _assistantTray = new AssistantTray(_sidePanel, _overlay);
        _assistantTray.VisibilityChanged += () =>
        {
            if (!sidePanel.IsAssistantHidden) sidePanel.SetGameMinimized(_windowTracker.IsGameMinimized);
            UpdateOverlayPosition(refreshShopItems: true);
        };
        await _sidePanel.InitRecognitionHotkeyAsync();
        await _sidePanel.InitAssistantHotkeyAsync();
        await _sidePanel.InitGuideHotkeyAsync();
        await _sidePanel.InitEnemyHotkeyAsync();
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        _windowTracker.Start();
        if (_ocrScanner.AutoRecognitionEnabled) _ocrScanner.Start();
        AppLogger.Info("App", "Startup complete");
        AppLogger.SetGamePresenceCheck(() => captureService.Connection.IsAdb || _windowTracker.IsGameFound);

        // Start background update check
        _ = _sidePanel.StartUpdateCheckAsync();
        _hotDataTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        _hotDataTimer.Tick += async (_, _) =>
        {
            _hotDataTimer.Interval = TimeSpan.FromHours(6);
            await sidePanel.CheckHotDataAsync(manual: false);
        };
        _hotDataTimer.Start();
        return true;
    }

    private void RefreshOverlayTracking(TrackingViewModel trackingVm, bool scanIfEmpty = true)
    {
        if (_overlay is null) return;
        _shopTrackingEntries = trackingVm.ShopTrackingEntries;
        Core.GameState.GameStateUpdater.UpdateShopTracking(
            _lastShopItems, _shopTrackingEntries, _shopMarkers);
        Dispatcher.Invoke(() => _overlay.UpdateShopItems(_lastShopItems));
        if (_ocrScanner?.AutoRecognitionEnabled == true && scanIfEmpty && _lastShopItems.Count == 0 && trackingVm.AllEntries.Any(e => !e.IsAcquired))
            _ = _ocrScanner!.ScanNowAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLogger.Info("App", "Shutting down");
        _hotDataTimer?.Stop();
        GameDataReload?.Dispose();
        _passiveCapture?.Dispose();
        _assistantTray?.Dispose();
        _sidePanel?.ReleaseAssistantHotkey();
        _sidePanel?.ReleaseRecognitionHotkey();
        _sidePanel?.ReleaseGuideHotkey();
        _sidePanel?.ReleaseEnemyHotkey();
        _ocrScanner?.Dispose();
        _windowTracker?.Dispose();
        _connectionStatusTimer?.Stop();
        _memoryTimer?.Stop();
        _captureService?.Dispose();
        _sidePanel?.InstallPreparedUpdateOnExit();
        base.OnExit(e);
        // BanScreenAnalyzer and BanIndicatorDetector hold no unmanaged resources
        // of their own beyond what MaaTasker cleans up; no explicit Dispose needed.
    }
}
