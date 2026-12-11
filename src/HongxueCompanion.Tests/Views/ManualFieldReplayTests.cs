using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [Fact, Trait("Category", "UI")]
    public Task DeployOwnershipButtonReconcilesAfterLastManualReview() => ui.RunAsync(() =>
    {
        var tiers = new Dictionary<string, int> { ["杰克"] = 1, ["维伊"] = 2, ["卡达"] = 3 };
        var operators = tiers.ToDictionary(p => p.Key, p => new Operator { Name = p.Key, Tier = p.Value });
        var pool = new DeployPoolState { ManualMap = "city", Owned = ["杰克"], Elite = ["杰克"] };
        var tracking = new TrackingViewModel();
        tracking.AddTracking("杰克", TrackingType.Operator);
        var settings = new SettingsManager(Path.Combine(TestOutput.Directory, "reconcile-settings"));
        var maps = GarrisonBoardStore.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data")).GetAwaiter().GetResult()!;
        var view = new DeployView();
        view.Initialize(operators, [], maps, tracking, settings, pool, false);
        ((ListBox)view.FindName("ModeList")).SelectedIndex = 0;
        var engine = new Moq.Mock<IOcrEngine>().Object;
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(),
            new ShopReader(engine, []), engine, new(), []) { FieldTiers = tiers };
        view.ConnectLiveField(scanner);
        var state = new LiveFieldState(tiers);
        var sold = new FieldMark(new(1, 2), 1, default, [8, 16], "杰克") { StandaloneName = "杰克" };
        state.Observe("city", 1, [sold], 0);
        Assert.True(state.Confirm(state.Roster.Units.Single().Id, sold.Slot, "杰克", true));
        state.Observe("city", 2, [], 12000);
        var bench = new FieldMark(new(3, -1), 2, default, [20, 40], "维伊") { StandaloneName = "维伊" };
        var unknown = new FieldMark(new(4, 2), 3, default, [30, 60], null);
        state.Observe("city", 2, [bench, unknown], 20000);
        var observation = new FieldObservation(scanner.OwnershipContext.Game,
            new(DateTimeOffset.UtcNow, "测试棋盘", []), "city", 2, state.Roster.Units, []) { RunRevision = scanner.RunRevision };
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

        var pending = scanner.LiveRoster.Units.Single(u => u.Name == null);
        Assert.True(scanner.ConfirmMapUnit(scanner.LiveRoster, pending, "卡达"));
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(Visibility.Visible, sync.Visibility);
        Assert.True(sync.IsEnabled);
        var clock = Stopwatch.StartNew();
        ClickAndWaitForSave();
        clock.Stop();
        Assert.InRange(clock.ElapsedMilliseconds, 0, 999);
        File.WriteAllText(Path.Combine(TestOutput.Directory, "reconcile-timing.txt"), $"{clock.Elapsed.TotalMilliseconds:F1} ms");
        Assert.Contains("移除 1 份", message.Text);
        Assert.False(tracking.TrackedOperators.Single().IsAcquired);
        Assert.Empty(scanner.LiveRoster.Unlocated);
        Assert.Equal(Visibility.Collapsed, sync.Visibility);
        var saved = settings.LoadDeployPoolAsync().GetAwaiter().GetResult();
        Assert.True(saved.IsOwned("卡达"));
        Assert.False(saved.IsOwned("杰克"));

        void ClickAndWaitForSave()
        {
            view.Dispatcher.Invoke(() => sync.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), DispatcherPriority.Normal);
            Assert.True(SpinWait.SpinUntil(() =>
            {
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return sync.IsEnabled;
            }, 1000));
        }
    }, "DeployOwnershipButton");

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
        int reused = 0, pendingRecomputed = 0;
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
                            bool same = unit.Mark.ShapeCandidates.Length > 0 && ReferenceEquals(unit.Mark.ShapeCandidates, old.Mark.ShapeCandidates)
                                || unit.Mark.Scores != null && ReferenceEquals(unit.Mark.Scores, old.Mark.Scores);
                            if (old.Name == null)
                            {
                                Assert.False(same);
                                pendingRecomputed++;
                            }
                            if (same) reused++;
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
            Assert.True(reused > 0 && pendingRecomputed > 0, $"reused={reused}, pending={pendingRecomputed}");
            Assert.Equal("摆渡人", scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == "B7").Name);
            Assert.Equal("星极", scanner.LiveRoster.Units.Single(u => u.Mark.Slot.ToString() == "C6").Name);
        }
        finally { window.Close(); SynchronizationContext.SetSynchronizationContext(context); }
    }, nameof(ManualFieldButton_ReplaysFirstRepeatAndMovedBoard));
}
