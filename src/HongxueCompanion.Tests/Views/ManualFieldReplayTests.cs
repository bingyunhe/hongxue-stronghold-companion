using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [Theory, Trait("Category", "UI")]
    [InlineData(false)]
    [InlineData(true)]
    public Task DeployViewRecommendationSyncReplansFromTheLatestCompleteRoster(bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var tiers = new Dictionary<string, int> { ["杰克"] = 1, ["维伊"] = 2 };
        var pool = new DeployPoolState { ManualMap = "city", Owned = ["杰克", "维伊"], Elite = ["杰克"] };
        var settings = new SettingsManager(Path.Combine(TestOutput.Directory, $"recommend-sync-{night}"));
        var view = new DeployView();
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(data);
        view.Initialize(store.LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(o => o.Name),
            store.LoadCovenantsAsync().GetAwaiter().GetResult().Item1, GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult(),
            new TrackingViewModel(), settings, pool, false);
        var engine = new Moq.Mock<IOcrEngine>().Object;
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(),
            new ShopReader(engine, []), engine, new(), []) { FieldTiers = tiers };
        view.ConnectLiveField(scanner);
        var state = new LiveFieldState(tiers);
        var mark = new FieldMark(new(1, 2), 1, default, [8, 16], "杰克") { StandaloneName = "杰克" };
        state.Observe("city", 5, [mark], 0);
        Assert.True(state.Confirm(state.Roster.Units.Single().Id, mark.Slot, "杰克", true));
        var observation = new FieldObservation(scanner.OwnershipContext.Game,
            new(DateTimeOffset.UtcNow, "测试棋盘", []), "city", 5, state.Roster.Units, [])
            { RunRevision = scanner.RunRevision, PersonalBoard = true };
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(OcrScannerService).GetField("_liveState", fields)!.SetValue(scanner, state);
        typeof(OcrScannerService).GetField("_fieldObservations", fields)!.SetValue(scanner, new[] { observation });
        var mode = (ListBox)view.FindName("ModeList");
        var sync = (Button)view.FindName("SyncOperatorStatusButton");
        mode.SelectedIndex = 0;
        view.ShowLiveRoster(scanner.LiveRoster with { Observations = [observation with { UncertainSlots = [new(2, 3)] }] });
        mode.SelectedIndex = 2;
        Assert.Equal(Visibility.Collapsed, sync.Visibility);
        WaitForPlan(2);
        view.ShowLiveRoster(scanner.LiveRoster);
        Assert.Equal(Visibility.Visible, sync.Visibility);
        var root = new Border { Child = view };
        root.SetResourceReference(Border.BackgroundProperty, "PanelBackgroundBrush");
        root.Measure(new Size(360, 600));
        root.Arrange(new Rect(0, 0, 360, 600));
        root.UpdateLayout();
        Assert.True(sync.ActualWidth > 0 && sync.ActualHeight > 0);
        Save(root, Path.Combine(TestOutput.Directory, $"recommend-sync-{night}.png"));
        view.Dispatcher.Invoke(() => sync.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), DispatcherPriority.Normal);
        Assert.Equal(Visibility.Collapsed, sync.Visibility);
        WaitForPlan(1);
        Assert.Equal(2, mode.SelectedIndex);
        Assert.NotNull(view.CurrentPlan!.Find("杰克"));
        Assert.False(settings.LoadDeployPoolAsync().GetAwaiter().GetResult().IsOwned("维伊"));
        Assert.True(pool.IsElite("杰克"));

        void WaitForPlan(int count) => Assert.True(SpinWait.SpinUntil(() =>
        {
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return sync.IsEnabled && view.CurrentPlan is { } plan && plan.Placed.Count + plan.Bench.Count == count;
        }, 5000));
    }, $"DeployViewRecommendationSync-{night}");

    [Theory, Trait("Category", "UI")]
    [InlineData(nameof(OcrScannerService.ConfirmMapUnit))]
    [InlineData(nameof(OcrScannerService.ConfirmLiveReviewName))]
    [InlineData(nameof(OcrScannerService.PlaceMissedUnit))]
    public Task DeployOwnershipButtonReconcilesAfterLastManualReview(string entry) => ui.RunAsync(() =>
    {
        var tiers = new Dictionary<string, int> { ["杰克"] = 1, ["维伊"] = 2, ["卡达"] = 3 };
        var operators = tiers.ToDictionary(p => p.Key, p => new Operator { Name = p.Key, Tier = p.Value });
        var pool = new DeployPoolState { ManualMap = "city", Owned = ["杰克"], Elite = ["杰克"] };
        var tracking = new TrackingViewModel();
        tracking.AddTracking("杰克", TrackingType.Operator);
        var settings = new SettingsManager(Path.Combine(TestOutput.Directory, $"reconcile-settings-{entry}"));
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var view = new DeployView();
        view.Initialize(operators, [], maps, tracking, settings, pool, false);
        ((ListBox)view.FindName("ModeList")).SelectedIndex = 0;
        var engine = new Moq.Mock<IOcrEngine>().Object;
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(),
            new ShopReader(engine, []), engine, new(), []) { FieldTiers = tiers, LiveReader = new(data, maps) };
        view.ConnectLiveField(scanner);
        var state = new LiveFieldState(tiers);
        var sold = new FieldMark(new(1, 2), 1, default, [8, 16], "杰克") { StandaloneName = "杰克" };
        state.Observe("city", 1, [sold], 0);
        Assert.True(state.Confirm(state.Roster.Units.Single().Id, sold.Slot, "杰克", true));
        state.Observe("city", 2, [], 12000);
        var bench = new FieldMark(new(3, -1), 2, default, [20, 40], "维伊") { StandaloneName = "维伊" };
        var unknown = new FieldMark(new(4, 2), 3, default, [30, 60], null);
        bool missed = entry == nameof(OcrScannerService.PlaceMissedUnit);
        state.Observe("city", 2, missed ? [bench] : [bench, unknown], 20000);
        var observation = new FieldObservation(scanner.OwnershipContext.Game,
            new(DateTimeOffset.UtcNow.AddSeconds(-10), "测试棋盘", []), "city", 2, state.Roster.Units, [])
        {
            RunRevision = scanner.RunRevision, UncertainSlots = missed ? [unknown.Slot] : [],
            Readings = new Dictionary<FieldSlot, SlotReading> { [unknown.Slot] = new(default, SlotReading.Uncertain) }
        };
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(OcrScannerService).GetField("_liveState", fields)!.SetValue(scanner, state);
        var observations = typeof(OcrScannerService).GetField("_fieldObservations", fields)!;
        observations.SetValue(scanner, new[] { observation with { PersonalBoard = false } });
        var sync = (Button)view.FindName("SyncOperatorStatusButton");
        var adopt = (Button)view.FindName("SyncReadFieldButton");
        var message = (TextBlock)view.FindName("LiveMessage");
        view.ShowLiveRoster(scanner.LiveRoster);
        Assert.Equal(Visibility.Visible, adopt.Visibility);
        Assert.Equal(Visibility.Collapsed, sync.Visibility);

        observations.SetValue(scanner, new[] { observation with { PersonalBoard = true } });
        view.ShowLiveRoster(scanner.LiveRoster);
        Assert.Equal(Visibility.Collapsed, adopt.Visibility);
        Assert.Equal(Visibility.Visible, sync.Visibility);
        ClickAndWaitForSave();
        Assert.Contains("还有 1 格待复核", message.Text);
        Assert.Equal(1, pool.CountOf("维伊"));
        Assert.True(pool.IsElite("杰克"));
        Assert.Single(scanner.LiveRoster.Unlocated);

        var latest = observation with { PersonalBoard = true, UncertainSlots = [unknown.Slot] };
        observations.SetValue(scanner, new[] { latest });
        if (missed)
        {
            using var bitmap = new System.Drawing.Bitmap(1280, 720);
            var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(ImageBytes.Encode(bitmap)))!;
            var board = new BoardMatch(maps.Find("city")!, BoardCamera.Expanded, 1, 1);
            typeof(OcrScannerService).GetField("_reviewBoard", fields)!.SetValue(scanner,
                (pixels, board, state.Roster, (IReadOnlyList<FieldMark>)new[] { bench }));
            Assert.True(scanner.PlaceMissedUnit(scanner.LiveRoster, unknown.Slot, "卡达"));
        }
        else
        {
            var pending = scanner.LiveRoster.Units.Single(u => u.Name == null);
            if (entry == nameof(OcrScannerService.ConfirmLiveReviewName))
            {
                typeof(OcrScannerService).GetField("_reviewNames", fields)!.SetValue(scanner,
                    (latest, state.Roster, pending.Id, new[] { "卡达" }));
                Assert.True(scanner.ConfirmLiveReviewName(pending, "卡达"));
            }
            else Assert.True(scanner.ConfirmMapUnit(scanner.LiveRoster, pending, "卡达"));
        }
        Assert.Empty(scanner.LiveRoster.Observations[^1].UncertainSlots);
        Assert.Single(latest.UncertainSlots);
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        typeof(DeployView).GetMethod("SetManualCount", fields)!.Invoke(view, ["维伊", 0]);
        Assert.Equal(0, pool.ManualLimits["维伊"].Count);
        Assert.Equal(Visibility.Visible, sync.Visibility);
        Assert.True(sync.IsEnabled);
        var clock = Stopwatch.StartNew();
        ClickAndWaitForSave();
        clock.Stop();
        Assert.InRange(clock.ElapsedMilliseconds, 0, 999);
        File.WriteAllText(Path.Combine(TestOutput.Directory, $"reconcile-timing-{entry}.txt"), $"{clock.Elapsed.TotalMilliseconds:F1} ms");
        Assert.Contains("移除 1 份", message.Text);
        Assert.False(tracking.TrackedOperators.Single().IsAcquired);
        Assert.Empty(scanner.LiveRoster.Unlocated);
        Assert.Equal(Visibility.Collapsed, sync.Visibility);
        var saved = settings.LoadDeployPoolAsync().GetAwaiter().GetResult();
        Assert.True(saved.IsOwned("卡达"));
        Assert.True(saved.IsOwned("维伊"));
        Assert.False(saved.ManualLimits.ContainsKey("维伊"));
        Assert.False(saved.IsOwned("杰克"));

        // A pending click can arrive after the displayed board has expired.
        pool.SetCount("杰克", 1);
        view.ShowLiveRoster(scanner.LiveRoster);
        Assert.Equal(Visibility.Visible, sync.Visibility);
        pool.SetCount("杰克", 0);
        observations.SetValue(scanner, Array.Empty<FieldObservation>());
        ClickAndWaitForSave();
        Assert.Contains("棋盘已更新", message.Text);
        Assert.Equal(Visibility.Collapsed, sync.Visibility);

        void ClickAndWaitForSave()
        {
            view.Dispatcher.Invoke(() => sync.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), DispatcherPriority.Normal);
            Assert.True(SpinWait.SpinUntil(() =>
            {
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return sync.IsEnabled;
            }, 1000));
        }
    }, $"DeployOwnershipButton-{entry}");

    [Theory, Trait("Category", "UI")]
    [InlineData(false, false, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 1)]
    public Task DeploySaleUpdatesTrackingForNamedBoardAndBenchUnits(bool manual, bool bench, int copies) => ui.RunAsync(() =>
    {
        const string name = "灰喉";
        var tiers = new Dictionary<string, int> { [name] = 5 };
        var operators = new Dictionary<string, Operator> { [name] = new() { Name = name, Tier = 5 } };
        var pool = new DeployPoolState();
        pool.SetCount(name, copies);
        var tracking = new TrackingViewModel();
        tracking.AddTracking(name, TrackingType.Operator);
        var view = new DeployView();
        view.Initialize(operators, [], null, tracking,
            new SettingsManager(Path.Combine(Path.GetTempPath(), $"deploy-sale-{Guid.NewGuid():N}")), pool, false);
        ((System.Windows.Controls.Primitives.Selector)view.FindName("ModeList")).SelectedIndex = 0;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var board = new BoardMatch(maps.Find("city")!, BoardCamera.Expanded, 1, 1);
        using var bitmap = new System.Drawing.Bitmap(1280, 720);
        var frame = ImageBytes.Encode(bitmap);
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(frame))!;
        var engine = new Moq.Mock<IOcrEngine>().Object;
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(),
            new ShopReader(engine, []), engine, new(), []) { FieldTiers = tiers, LiveReader = new(data, maps) };
        view.ConnectLiveField(scanner);
        var state = new LiveFieldState(tiers);
        var slot = new FieldSlot(4, bench ? -1 : 4);
        var mark = new FieldMark(slot, 5, default, [12, 16], name) { StandaloneName = name };
        List<FieldMark> marks = copies == 2 ? [mark, mark with { Slot = new FieldSlot(5, 3), Appearance = [32, 48] }] : [mark];
        state.Observe("city", 4, marks, 1000);
        var target = state.Roster.Units.Single(u => u.Mark.Slot == slot);
        if (manual) Assert.True(state.Confirm(target.Id, slot, name, true));
        target = state.Roster.Units.Single(u => u.Mark.Slot == slot);
        Assert.Equal(manual, target.MemberId.HasValue);
        var observation = new FieldObservation(scanner.OwnershipContext.Game,
            new SampleFrame(DateTimeOffset.UtcNow, "测试棋盘", frame), "city", 4, state.Roster.Units, [])
            { PersonalBoard = true, RunRevision = scanner.RunRevision };
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(OcrScannerService).GetField("_liveState", privateInstance)!.SetValue(scanner, state);
        typeof(OcrScannerService).GetField("_fieldObservations", privateInstance)!.SetValue(scanner, new[] { observation });
        typeof(OcrScannerService).GetField("_observedBoard", privateInstance)!
            .SetValue(scanner, (pixels, board, scanner.LiveRoster, (IReadOnlyList<FieldMark>)marks));
        view.ShowLiveRoster(scanner.LiveRoster);
        Assert.True(Assert.Single(tracking.TrackedOperators).IsAcquired);
        Assert.Contains(name, tracking.OwnedOperatorNames!);
        int notifications = 0;
        tracking.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TrackingViewModel.OperatorProgress)) notifications++; };
        var menu = (ContextMenu)typeof(DeployView).GetMethod("LiveMenu", privateInstance)!.Invoke(view, [target])!;
        var sale = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "出售干员"));
        sale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        int remaining = copies - 1;
        Assert.Equal(remaining, pool.CountOf(name));
        Assert.Equal(remaining > 0, Assert.Single(tracking.TrackedOperators).IsAcquired);
        Assert.Equal(remaining > 0, tracking.OwnedOperatorNames!.Contains(name));
        Assert.True(notifications > 0);
        Assert.DoesNotContain(scanner.LiveRoster.Units, u => u.Mark.Slot == slot);
        Assert.Empty(scanner.LiveRoster.Unlocated);
        Assert.True(state.IsMarkedEmpty(slot));
        Assert.Contains($"已出售 {name}（{copies} → {remaining}）", ((TextBlock)view.FindName("LiveMessage")).Text);
        sale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(remaining, pool.CountOf(name));
    }, $"DeploySale-{manual}-{bench}-{copies}");

    [Fact, Trait("Category", "UI")]
    public Task CustomRosterExclusionsRequireConfirmedCarry() => ui.RunAsync(() =>
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var custom = data.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        var saved = custom.First();
        var carried = custom.Skip(1).First();
        saved.SetRosterEntry(new(saved.Name, 5));
        saved.SetRunEntry(false);
        carried.SetRunEntry(true, new(carried.Name, 6));
        var view = new DeployView();
        view.Initialize(custom.ToDictionary(o => o.Name), [], null, new TrackingViewModel(),
            new SettingsManager(TestOutput.Directory), new DeployPoolState(), false);
        var exclusions = typeof(DeployView).GetMethod("PersonalScannerExclusions",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        view.RefreshCustomRoster(false);
        Assert.Null(exclusions.Invoke(view, null));
        view.RefreshCustomRoster(true);
        var excluded = Assert.IsAssignableFrom<IReadOnlySet<string>>(exclusions.Invoke(view, null));
        Assert.Contains(saved.Name, excluded);
        Assert.DoesNotContain(carried.Name, excluded);
    }, nameof(CustomRosterExclusionsRequireConfirmedCarry));

    [Theory, Trait("Category", "UI")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task LiveCorrectionOmitsRotatedOperators(bool personal, bool withBan) => ui.RunAsync(() =>
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var operators = new JsonDataStore(data).LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(op => op.Name);
        var view = new DeployView();
        view.Initialize(operators, [], null, new TrackingViewModel(), new SettingsManager(TestOutput.Directory), new DeployPoolState(), false);
        if (withBan) view.SetRunCovenants(new([], [], null, new HashSet<string>()), ["诗怀雅"]);
        view.ShowLiveRoster(new(null, 2, [])
        {
            Observations = [new(Guid.Empty, new(DateTimeOffset.UtcNow, "测试棋盘", []), "city", 2, [], []) { PersonalBoard = personal }]
        });

        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(DeployView).GetMethod("ShowCorrection", privateInstance)!
            .Invoke(view, new object[] { new[] { "矩", "乌有", "诗怀雅", "镜匠" } });
        var choices = ((Panel)view.FindName("CorrectionChoices")).Children.OfType<Button>().Select(button => (string)button.Content);
        Assert.Equal(withBan ? ["镜匠"] : new[] { "诗怀雅", "镜匠" }, choices);
    }, $"LiveCorrectionOmitsRotatedOperators-{personal}-{withBan}");

    [MapReplayFact("ASPASSISTANT_SYNC_ROUND13"), Trait("Category", "LocalScreenshot")]
    public Task RoundThirteenSyncAfterB6Correction() => ui.RunAsync(() =>
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(Environment.GetEnvironmentVariable("ASPASSISTANT_SYNC_ROUND13")!);
        using var input = archive.GetEntry("frame-0")!.Open();
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        var frame = bytes.ToArray();
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var operators = new JsonDataStore(data).LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(op => op.Name);
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), BoardRecognizer = new(maps), LiveReader = new(data, maps),
            SaveFieldReview = (_, _) => { }, FieldTiers = operators.ToDictionary(p => p.Key, p => p.Value.Tier)
        };
        var settings = new SettingsManager(Path.Combine(TestOutput.Directory, "round13-sync"));
        var pool = new DeployPoolState();
        var view = new DeployView();
        view.Initialize(operators, [], maps, new TrackingViewModel(), settings, pool, false);
        view.ConnectLiveField(scanner);
        view.SetRecognizedBoard(new BoardRecognizer(maps).Recognize(frame));
        ((ListBox)view.FindName("ModeList")).SelectedIndex = 0;
        var sync = (Button)view.FindName("SyncOperatorStatusButton");
        var summary = Task.Run(() => scanner.ReadLiveFieldAsync(ownBoard: true)).GetAwaiter().GetResult();
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var roster = scanner.LiveRoster;
        Assert.Equal(13, roster.Round);
        Assert.Equal("desert_steel", roster.Map);
        Assert.StartsWith("上场 8 人 · 整备区 9 人", summary);
        var target = roster.Units.Single(u => u.Mark.Slot.ToString() == "B6");
        Assert.Null(target.Name);
        Assert.True(scanner.ConfirmMapUnit(roster, target, "蛇屠箱"));
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var current = scanner.LiveRoster;
        Assert.All(current.Units, u => Assert.True(u.Name != null && !u.NeedsReview, u.Mark.Slot.ToString()));
        Assert.Empty(current.Observations[^1].UncertainSlots);
        var absent = operators.Keys.First(name => !current.Units.Any(u => u.Name == name));
        view.ApplyRecognizedPurchases([absent], round: 13);
        Assert.True(pool.IsOwned(absent));
        Assert.Equal(Visibility.Visible, sync.Visibility);
        view.Dispatcher.Invoke(() => sync.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), DispatcherPriority.Normal);
        Assert.True(SpinWait.SpinUntil(() =>
        {
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return sync.IsEnabled;
        }, 3000));
        Assert.Equal(Visibility.Collapsed, sync.Visibility);
        var saved = settings.LoadDeployPoolAsync().GetAwaiter().GetResult();
        Assert.True(saved.IsOwned("蛇屠箱"));
        Assert.False(saved.IsOwned(absent));
        Assert.False(new DeployOwnership(saved).HasFieldDifference(current.Units));
        File.WriteAllText(Path.Combine(TestOutput.Directory, "round13-sync.txt"),
            $"{summary} · B6={current.Units.Single(u => u.Id == target.Id).Name} · {((TextBlock)view.FindName("LiveMessage")).Text} · {sync.Visibility}");
    }, nameof(RoundThirteenSyncAfterB6Correction));

    [Fact, Trait("Category", "LocalScreenshot")]
    public Task DesktopRoundNineRightClickEmptySurvivesRosterChanges() => ui.RunAsync(() =>
    {
        var dir = Environment.GetEnvironmentVariable("ASPASSISTANT_DESKTOP_BOARD_REPLAY")
            ?? Path.Combine(AppContext.BaseDirectory, "TestData", "desktop-board-replay");
        var frame = File.ReadAllBytes(Path.Combine(dir, "field9.png"));
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var operators = new JsonDataStore(data).LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(op => op.Name);
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var saved = new System.Collections.Concurrent.ConcurrentQueue<RecognitionSample>();
        int captures = 0;
        using var scanner = new OcrScannerService(() => { captures++; return frame; }, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), BoardRecognizer = new(maps), LiveReader = new(data, maps),
            SaveFieldReview = (_, sample) => saved.Enqueue(sample),
            FieldTiers = operators.ToDictionary(p => p.Key, p => p.Value.Tier)
        };
        var view = new DeployView();
        var pool = new DeployPoolState();
        view.Initialize(operators, [], maps, new TrackingViewModel(), new SettingsManager(TestOutput.Directory), pool, false);
        view.ConnectLiveField(scanner);
        using var output = File.CreateText(Path.Combine(TestOutput.Directory, "round-nine-right-click.txt"));
        void Read(bool own)
        {
            var clock = Stopwatch.StartNew();
            var result = Task.Run(() => scanner.ReadLiveFieldAsync(ownBoard: own)).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            output.WriteLine($"{captures} own={own} {clock.Elapsed.TotalMilliseconds:F1} ms {result}");
            Assert.Equal(9, scanner.LiveRoster.Round);
        }
        LiveUnit A4() => scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == "A4");
        var excluded = new HashSet<string> { "陨星" };
        scanner.SetReviewExclusions(excluded);
        Read(false);
        Assert.Equal("陨星", A4().Name);
        Assert.Empty(pool.Owned);
        scanner.SetReviewExclusions(null);
        Read(true);
        Assert.Equal(11, scanner.LiveRoster.Units.Count);
        Assert.Equal("陨星", A4().Name);
        Assert.Equal(1, pool.CountOf("陨星"));
        scanner.SetReviewExclusions(excluded);
        Assert.Null(A4().Name);
        Assert.Equal(0, pool.CountOf("陨星"));
        Read(true);
        Assert.NotEqual("陨星", A4().Name);
        scanner.SetReviewExclusions(null);
        Read(true);
        Assert.True(scanner.SetLiveIdentity(A4(), "陨星"));
        scanner.SetReviewExclusions(excluded);
        Read(true);
        var target = A4();
        Assert.True(target.Manual);
        Assert.Equal("陨星", target.Name);
        var menu = (ContextMenu)typeof(DeployView).GetMethod("LiveMenu",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(view, [target])!;
        menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "识别错误，此格为空"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(5, captures);
        Assert.Equal(10, scanner.LiveRoster.Units.Count);
        Assert.True(SpinWait.SpinUntil(() => !saved.IsEmpty, 2000));
        var correction = Assert.Single(saved);
        Assert.Equal(("A4", "空格"), (correction.Correction!.Slot, correction.Correction.Chosen));
        Assert.Same(frame, Assert.Single(correction.Frames).Image);
        scanner.SetReviewExclusions(null);
        Read(true);
        scanner.SetReviewExclusions(excluded);
        Read(true);
        Assert.DoesNotContain(scanner.LiveRoster.Units, u => u.Mark.Slot == target.Mark.Slot);
        Assert.Equal(10, scanner.LiveRoster.Units.Count);
        Assert.Equal(0, pool.CountOf("陨星"));
        Assert.True(scanner.PlaceMissedUnit(scanner.LiveRoster, target.Mark.Slot, "陨星"));
        Assert.Equal(11, scanner.LiveRoster.Units.Count);
        Assert.Equal(7, captures);
        scanner.SetReviewExclusions(null);
        Read(false);
        Assert.Equal("陨星", A4().Name);
        scanner.SetReviewExclusions(new HashSet<string> { "折桠", "陨星" });
        Assert.Equal("陨星", A4().Name);
        Assert.Equal(1, pool.CountOf("陨星"));
        Assert.Equal(0, pool.CountOf("折桠"));
    }, nameof(DesktopRoundNineRightClickEmptySurvivesRosterChanges));

    private sealed class MapReplayFactAttribute : FactAttribute
    {
        public MapReplayFactAttribute(string variable = "ASPASSISTANT_MAP_MARKS")
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
                Skip = $"Requires local map feedback marks in {variable}.";
        }
    }

    [MapReplayFact("ASPASSISTANT_CALIBRATION_MARKS"), Trait("Category", "LocalScreenshot")]
    public async Task CalibratedDiscoveryAndManualRosterUseTheSameFrame()
    {
        var paths = Environment.GetEnvironmentVariable("ASPASSISTANT_CALIBRATION_MARKS")!.Split(';');
        Assert.Equal(6, paths.Length);
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var tiers = (await new JsonDataStore(data).LoadOperatorsAsync()).ToDictionary(op => op.Name, op => op.Tier);
        using var ocr = new MaaOcrEngine(data);
        foreach (var source in new[] { GameCaptureSource.Adb, GameCaptureSource.Pc })
        {
            bool adb = source == GameCaptureSource.Adb;
            var frames = new List<byte[]>();
            var panels = new List<byte[]>();
            if (adb) frames.Add(File.ReadAllBytes(Environment.GetEnvironmentVariable("ASPASSISTANT_MAP_MUMU")!));
            foreach (var path in adb ? paths[2..] : paths[..2])
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(path);
                byte[] Frame(int index)
                {
                    using var input = archive.GetEntry($"frame-{index}")!.Open();
                    using var bytes = new MemoryStream();
                    input.CopyTo(bytes);
                    return bytes.ToArray();
                }
                frames.Add(Frame(0));
                if (adb) frames.Add(Frame(1));
                if (adb) panels.Add(Frame(3));
            }
            if (!adb) panels.Add(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "palace-round8-enemy-panel.png")));
            var probe = new Services.OcrScannerServiceTests.BoardSearchProbe(maps);
            var reader = probe.Reader();
            var frame = frames[0];
            int captures = 0;
            byte[] Capture() { captures++; return frame; }
            using var connection = new GameConnectionService(new() { Source = source }, 0, _ => [],
                findPcWindow: HongxueCompanion.Core.Interop.User32.GetForegroundWindow);
            using var scanner = new OcrScannerService(Capture, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
                ocr, new(), [], getConnection: () => connection)
            {
                EconomyReader = new(ocr), BoardRecognizer = reader, LiveReader = new(data, maps), FieldTiers = tiers,
                CaptureRosterWindow = _ => Capture(), SaveFieldReview = (_, _) => { }
            };
            foreach (var image in frames)
            {
                var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
                var match = reader.Recognize(pixels);
                Assert.Equal("desert_steel", match?.Map.Id);
                Assert.Equal(BoardCamera.Expanded, match!.Camera);
                Assert.InRange(match.Score, 0, 11);
                if (adb) Assert.Null(reader.Recognize(pixels, out _, review: true));
                var lockedView = reader.ForMap(match.Map).Recognize(pixels);
                Assert.Equal(BoardCamera.Expanded, lockedView?.Camera);
                Assert.Same(match.Map, lockedView!.Map);
                // These MuMu frames require calibration. The desktop frames match directly.
                if (adb) Assert.True(lockedView.Score < match.Score);
                else Assert.Equal(match.Score, lockedView.Score);
                foreach (var wrong in maps.Maps.Where(m => m.Id != match.Map.Id))
                    Assert.Null(reader.ForMap(wrong).Recognize(pixels));
            }
            foreach (var panel in panels) Assert.Null(reader.Recognize(ImageBytes.ToBmp(panel)));
            int initial = probe.Searches;
            await scanner.ScanNowAsync();
            Assert.Null(scanner.ConfirmedMap);
            frame = frames[1];
            await scanner.ScanNowAsync();
            Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
            Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
            int locked = probe.Searches;
            Assert.True(locked > initial);
            foreach (var image in frames)
            {
                frame = image;
                int before = captures;
                var prior = scanner.LiveRoster.Observations.LastOrDefault();
                var result = await scanner.ReadLiveFieldAsync();
                Assert.StartsWith("上场", result);
                var fresh = scanner.LiveRoster.Observations.Last();
                Assert.NotSame(prior, fresh);
                Assert.Same(image, fresh.Frame.Image);
                Assert.Equal("desert_steel", fresh.Map);
                Assert.Equal(11, fresh.Round);
                Assert.Contains("Expanded", fresh.Frame.Step);
                Assert.NotEmpty(fresh.Units);
                Assert.Equal(before + 1, captures);
                Assert.Equal(locked, probe.Searches);
                Console.WriteLine($"{source} frame={frames.IndexOf(image)} new=true round={fresh.Round} units={fresh.Units.Count} searches={probe.Searches-locked}");
            }
            var last = scanner.LiveRoster.Observations.Last();
            foreach (var panel in panels)
            {
                frame = panel;
                Assert.DoesNotContain("上场", await scanner.ReadLiveFieldAsync());
                Assert.Same(last, scanner.LiveRoster.Observations.Last());
                Assert.Equal(locked, probe.Searches);
            }
        }
    }

    [MapReplayFact, Trait("Category", "LocalScreenshot")]
    public async Task AutomaticMapSearchAndManualSelectionOnMarkedFrames()
    {
        var paths = Environment.GetEnvironmentVariable("ASPASSISTANT_MAP_MARKS")!.Split(';');
        Assert.Equal(4, paths.Length);
        var frames = paths.Select(path =>
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(path);
            using var input = archive.GetEntry("frame-0")!.Open();
            using var bytes = new MemoryStream();
            input.CopyTo(bytes);
            return bytes.ToArray();
        }).ToArray();
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var steel = maps.Find("desert_steel")!;
        var reader = new BoardRecognizer(maps);
        Assert.Equal(11.5, reader.MaxScore);
        Assert.Equal(5, reader.MinMargin);
        Assert.Equal(11, reader.ForMap(steel).MaxScore);
        foreach (var image in frames)
        {
            var discovery = reader.Recognize(image);
            Assert.Equal(steel.Id, discovery?.Map.Id);
            Assert.Equal(BoardCamera.Expanded, discovery!.Camera);
            if (discovery.Score > 11)
                Assert.Null(reader.Recognize(BmpPixels.TryRead(image)!, out _, review: true));
            foreach (var map in maps.Maps.Where(m => m.Id != steel.Id))
                Assert.Null(reader.ForMap(map).Recognize(image));
        }

        using var ocr = new MaaOcrEngine(data);
        foreach (var source in new[] { GameCaptureSource.Adb, GameCaptureSource.Pc })
        {
            var probe = new Services.OcrScannerServiceTests.BoardSearchProbe(maps);
            using var connection = new GameConnectionService(new() { Source = source }, 0, _ => [], findPcWindow: () => 0);
            var frame = frames[0];
            using var scanner = new OcrScannerService(() => frame, new GarrisonOcrStrategy(),
                new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection) { BoardRecognizer = probe.Reader() };
            await scanner.ScanNowAsync();
            Assert.Null(scanner.ConfirmedMap);
            Assert.Null(scanner.CurrentBoard);
            frame = frames[1];
            await scanner.ScanNowAsync();
            Assert.Equal(steel.Id, scanner.ConfirmedMap?.Id);
            int searches = probe.Searches;
            Assert.True(searches > 0);
            foreach (bool manual in new[] { false, true })
            {
                if (manual)
                {
                    scanner.ResetEconomy();
                    scanner.SetManualMap(steel);
                }
                var panel = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "info-ingame-1920x1080.png"));
                foreach (var image in frames)
                {
                    // The stabilizer publishes a new match only when visibility or camera changes.
                    frame = panel;
                    await scanner.ScanNowAsync();
                    Assert.Null(scanner.CurrentBoard);
                    frame = image;
                    await scanner.ScanNowAsync();
                    Assert.Equal(steel.Id, scanner.CurrentBoard?.Map.Id);
                    Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
                    Assert.InRange(scanner.CurrentBoard!.Score, 0, 11);
                }
                frame = panel;
                await scanner.ScanNowAsync();
                Assert.Null(scanner.CurrentBoard);
                Assert.Equal(searches, probe.Searches);
                Console.WriteLine($"{source} manual={manual} frames=4/4 extra searches={probe.Searches - searches}");
            }
            scanner.SetManualMap(null);
            frame = frames[0];
            await scanner.ScanNowAsync();
            Assert.Null(scanner.ConfirmedMap);
            Assert.True(probe.Searches > searches);
            await scanner.ScanNowAsync();
            Assert.Equal(steel.Id, scanner.ConfirmedMap?.Id);
            scanner.SetManualMap(maps.Find("city"));
            Assert.Null(scanner.CurrentBoard);
            await scanner.ScanNowAsync();
            Assert.Null(scanner.CurrentBoard);
            scanner.ResetEconomy();
            Assert.Null(scanner.ManualMap);
            Assert.Null(scanner.ConfirmedMap);
        }
    }

    [MapReplayFact, Trait("Category", "LocalScreenshot")]
    public Task ManualFieldButtonUsesConfirmedMapOnMarkedFrames() =>
        ReplayMapButton("ASPASSISTANT_MAP_MARKS", 8, nameof(ManualFieldButtonUsesConfirmedMapOnMarkedFrames));

    [MapReplayFact("ASPASSISTANT_ROUND11_MAP_MARKS"), Trait("Category", "LocalScreenshot")]
    public Task ManualFieldButtonUsesConfirmedMapWithoutTerrainRecheck() =>
        ReplayMapButton("ASPASSISTANT_ROUND11_MAP_MARKS", 11, nameof(ManualFieldButtonUsesConfirmedMapWithoutTerrainRecheck));

    [MapReplayFact("ASPASSISTANT_ROUND13_MAP_MARKS"), Trait("Category", "LocalScreenshot")]
    public Task ManualFieldButtonRecognizesCrowdedExpandedBoard() =>
        ReplayMapButton("ASPASSISTANT_ROUND13_MAP_MARKS", 13, nameof(ManualFieldButtonRecognizesCrowdedExpandedBoard));

    [MapReplayFact("ASPASSISTANT_ROUND14_BOARD"), Trait("Category", "LocalScreenshot")]
    public Task ManualFieldButtonRecognizesRoundFourteenBeforeHealthBar() =>
        ReplayMapButton("ASPASSISTANT_ROUND14_BOARD", 14, nameof(ManualFieldButtonRecognizesRoundFourteenBeforeHealthBar));

    private Task ReplayMapButton(string variable, int round, string testName) => ui.RunAsync(() =>
    {
        var paths = Environment.GetEnvironmentVariable(variable)!.Split(';');
        Assert.Equal(round == 14 ? 1 : 4, paths.Length);
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var probe = new Services.OcrScannerServiceTests.BoardSearchProbe(maps);
        var operators = new JsonDataStore(data).LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(op => op.Name);
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var samples = Path.Combine(AppContext.BaseDirectory, "TestData");
        var frame = File.ReadAllBytes(Path.Combine(samples, "shop-round1-multiplayer-1449x815.png"));
        int captures = 0;
        using var scanner = new OcrScannerService(() => { captures++; return frame; }, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), BoardRecognizer = probe.Reader(), LiveReader = new(data, maps),
            FieldTiers = operators.ToDictionary(p => p.Key, p => p.Value.Tier),
            SaveFieldReview = (_, _) => { }
        };
        var view = new DeployView();
        view.Initialize(operators, [], maps, new TrackingViewModel(),
            new SettingsManager(TestOutput.Directory), new DeployPoolState(), false);
        view.ConnectLiveField(scanner);
        var window = new Window { Content = view, Width = 400, Height = 550, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
        var context = SynchronizationContext.Current;
        var button = (Button)view.FindName("ReadFieldButton");
        var message = (TextBlock)view.FindName("LiveMessage");
        var rosterField = typeof(DeployView).GetField("_roster", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Click()
        {
            int count = captures;
            var timer = Stopwatch.StartNew();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!button.IsEnabled && timer.ElapsedMilliseconds < 10000)
            {
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(1);
            }
            Assert.True(button.IsEnabled);
            view.UpdateLayout();
            Assert.Equal(count + 1, captures);
        }

        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            window.Show();
            scanner.ScanNowAsync().GetAwaiter().GetResult();
            scanner.ScanNowAsync().GetAwaiter().GetResult();
            Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
            Assert.True(probe.Searches > 0);
            view.SetRecognizedBoard(scanner.CurrentBoard);
            int searches = probe.Searches;
            foreach (var path in paths)
            {
                using var archive = System.IO.Compression.ZipFile.OpenRead(path);
                using var metadata = archive.GetEntry("mark.json")!.Open();
                var mark = JsonSerializer.Deserialize<RecognitionSample>(metadata)!;
                Assert.Equal(round, mark.Round);
                if (round == 11) Assert.Equal(1, mark.InputFrame);
                using var input = archive.GetEntry($"frame-{mark.InputFrame - 1}")!.Open();
                using var bytes = new MemoryStream();
                input.CopyTo(bytes);
                frame = bytes.ToArray();
                if (round == 14)
                {
                    var pixels = BmpPixels.TryRead(frame)!;
                    var reader = new BoardRecognizer(maps);
                    var locked = reader.ForMap(maps.Find("desert_steel")!);
                    Assert.Null(locked.Recognize(pixels, out var side, review: true));
                    Assert.Null(side);
                    foreach (var wrong in maps.Maps.Where(map => map.Id != "desert_steel"))
                        Assert.Null(reader.ForMap(wrong).RecognizeDesertPreparation(pixels));
                }
                if (round is 11 or 13)
                {
                    scanner.ScanNowAsync().GetAwaiter().GetResult();
                    Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
                    Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
                }
                var previous = scanner.LiveRoster.Observations.LastOrDefault();
                var clock = Stopwatch.StartNew();
                Click();
                var displayed = (LiveRoster)rosterField.GetValue(view)!;
                var fresh = displayed.Observations.LastOrDefault();
                Console.WriteLine($"{mark.Started.LocalDateTime:HH:mm:ss} search={probe.Searches-searches} new={!ReferenceEquals(fresh, previous)} map={fresh?.Map} round={fresh?.Round} units={displayed.Units.Count} bench={displayed.Units.Count(u => u.Mark.Slot.Bench)} elapsed={clock.ElapsedMilliseconds}ms");
                Assert.DoesNotContain("未能确定棋盘地图", message.Text);
                Assert.Equal(searches, probe.Searches);
                Assert.NotNull(fresh);
                Assert.NotSame(previous, fresh);
                Assert.Same(scanner.LiveRoster.Observations.Last(), fresh);
                Assert.Same(frame, fresh.Frame.Image);
                Assert.Equal("desert_steel", fresh.Map);
                Assert.Contains("Expanded", fresh.Frame.Step);
                Assert.Equal(round, fresh.Round);
                if (round is 11 or 13) Assert.Equal(BoardCamera.Expanded, scanner.CurrentBoard?.Camera);
                Assert.NotEmpty(displayed.Units);
                Assert.Contains($"第 {round} 回合", ((TextBlock)view.FindName("LastFieldRead")).Text);
                int bench = displayed.Units.Count(u => u.Mark.Slot.Bench);
                if (round is 13 or 14) Assert.Equal((8, 9), (displayed.Units.Count - bench, bench));
                Assert.StartsWith($"上场 {displayed.Units.Count - bench} 人 · 整备区 {bench} 人", message.Text);
            }

            void Select(string id) => ((Panel)view.FindName("MapChoices")).Children.OfType<Button>()
                .Single(b => (string)b.Tag == id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var automatic = scanner.LiveRoster.Observations.Last();
            Select("desert_cactus");
            Click();
            Assert.Contains("未能确定棋盘地图", message.Text);
            Assert.Same(automatic, scanner.LiveRoster.Observations.Last());
            Select("desert_steel");
            Click();
            Assert.StartsWith("上场", message.Text);
            var selected = ((LiveRoster)rosterField.GetValue(view)!).Observations.Last();
            Assert.NotSame(automatic, selected);
            Assert.Same(frame, selected.Frame.Image);
            Assert.Equal("desert_steel", selected.Map);
            Assert.Equal(searches, probe.Searches);
            ((Button)view.FindName("FollowRecognitionButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(scanner.ManualMap);
            Assert.Equal("desert_steel", scanner.ConfirmedMap?.Id);
            var last = scanner.LiveRoster.Observations.Last();
            // Retain the preparation HUD but cover the board on a copy of the last BMP.
            frame = ImageBytes.ToBmp(frame).ToArray();
            int offset = BitConverter.ToInt32(frame, 10);
            int length = (frame.Length - offset) * 4 / 5;
            Array.Clear(frame, BitConverter.ToInt32(frame, 22) > 0 ? offset : frame.Length - length, length);
            Click();
            Assert.Contains("未能确定棋盘地图", message.Text);
            Assert.Same(last, scanner.LiveRoster.Observations.Last());
            Assert.Equal(searches, probe.Searches);
            frame = File.ReadAllBytes(Path.Combine(samples, "info-ingame-1920x1080.png"));
            Click();
            Assert.Same(last, scanner.LiveRoster.Observations.Last());
            Assert.Equal(searches, probe.Searches);
            Assert.False(message.Text.StartsWith("上场", StringComparison.Ordinal));
            frame = File.ReadAllBytes(Path.Combine(samples, "Board", "manual-roster-round6.png"));
            Click();
            Assert.Contains("未能确定棋盘地图", message.Text);
            Assert.Same(last, scanner.LiveRoster.Observations.Last());
            Assert.Equal(searches, probe.Searches);
            scanner.ResetEconomy();
            Click();
            Assert.True(probe.Searches > searches);
            Assert.Equal("city", scanner.LiveRoster.Map);
            Assert.Equal(6, scanner.LiveRoster.Round);
        }
        finally { window.Close(); SynchronizationContext.SetSynchronizationContext(context); }
    }, testName);

    [Fact, Trait("Category", "LocalScreenshot")]
    public Task ManualFieldButton_ReplaysFirstRepeatAndMovedBoard() => ui.RunAsync(() =>
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = GarrisonBoardStore.LoadAsync(data).GetAwaiter().GetResult()!;
        var operators = new JsonDataStore(data).LoadOperatorsAsync().GetAwaiter().GetResult().ToDictionary(op => op.Name);
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        byte[] frame = [];
        int captures = 0;
        using var scanner = new OcrScannerService(() => { captures++; return frame; }, new GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), BoardRecognizer = new(maps), LiveReader = new(data, maps),
            FieldTiers = operators.ToDictionary(p => p.Key, p => p.Value.Tier)
        };
        var view = new DeployView();
        view.Initialize(operators, [], maps, new TrackingViewModel(),
            new SettingsManager(TestOutput.Directory), new DeployPoolState(), false);
        view.ConnectLiveField(scanner);
        var window = new Window { Content = view, Width = 400, Height = 550, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
        var context = SynchronizationContext.Current;
        var rows = new List<object>();
        int recomputed = 0;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            window.Show();
            var button = (Button)view.FindName("ReadFieldButton");
            foreach (int round in new[] { 1, 2, 4, 9 })
            {
                frame = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Board", $"redfloor-memory-r{round}.png"));
                for (int repeat = 0; repeat < 4; repeat++)
                {
                    var count = captures;
                    var previous = scanner.LiveRoster;
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    var clock = Stopwatch.StartNew();
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (!button.IsEnabled && clock.ElapsedMilliseconds < 10000)
                    {
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        Thread.Sleep(1);
                    }
                    Assert.True(button.IsEnabled);
                    view.UpdateLayout();
                    new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32).Render(view);
                    var elapsed = clock.Elapsed.TotalMilliseconds;
                    Assert.Equal(count + 1, captures);
                    Assert.Equal(round, scanner.LiveRoster.Round);
                    Assert.NotEmpty(scanner.LiveRoster.Units);
                    var units = scanner.LiveRoster.Units.Select(u => new { slot = u.Mark.Slot.ToString(), u.Name }).ToArray();
                    if (repeat > 0)
                    {
                        foreach (var unit in scanner.LiveRoster.Units)
                        {
                            var old = previous.Units.Single(u => u.Mark.Slot == unit.Mark.Slot);
                            Assert.NotSame(old.Mark.Portrait, unit.Mark.Portrait);
                            if (unit.Mark.Scores != null) Assert.NotSame(old.Mark.Scores, unit.Mark.Scores);
                            if (unit.Mark.ShapeCandidates.Length > 0) Assert.NotSame(old.Mark.ShapeCandidates, unit.Mark.ShapeCandidates);
                            recomputed++;
                        }
                    }
                    rows.Add(new { round, repeat, elapsed, units });
                }
                if (round is 1 or 4)
                {
                    foreach (var (slot, name) in round == 1 ? new[] { ("C7", "摆渡人") } : new[] { ("C5", "星极"), ("C3", "雪猎") })
                        Assert.True(scanner.SetLiveIdentity(scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == slot), name));
                }
            }
            File.WriteAllText(Path.Combine(TestOutput.Directory, "manual-field-replay.json"), JsonSerializer.Serialize(rows));
            Assert.True(recomputed > 0);
            Assert.Equal("摆渡人", scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == "B7").Name);
            Assert.Equal("星极", scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == "C6").Name);
        }
        finally { window.Close(); SynchronizationContext.SetSynchronizationContext(context); }
    }, nameof(ManualFieldButton_ReplaysFirstRepeatAndMovedBoard));
}
