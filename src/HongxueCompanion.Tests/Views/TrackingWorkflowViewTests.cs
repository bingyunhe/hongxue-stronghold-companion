// Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class TrackingWorkflowViewTests(WpfTestHost ui)
{
    [Fact, Trait("Layer", "ThemeMatrix")]
    public Task PlaceholderProgressAndSatisfaction() => ui.RunAsync(() =>
    {
        var pool = new DeployPoolState { Owned = ["折光"] };
        var vm = new TrackingViewModel();
        vm.SetDeployPool(pool);
        string[] names = ["折光", "车尔尼", "黑键"];
        var lineup = new Lineup { Slots = [new() { OperatorName = names[0] }, new() { OperatorName = names[1] }] };
        lineup.TrackingPlaceholders["final"] = [new(names[0], "莱塔尼亚", names), new(names[1], "莱塔尼亚", names)];
        vm.TrackLineup(lineup);
        var view = new TrackingView { DataContext = vm };
        view.SetOperators(names.Select(n => new Operator { Name = n, Tier = 4 }).ToArray());
        view.CompletionFilterList.SelectedIndex = 2;
        var host = new Window { Content = view, Width = 280, Height = 600, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var ratios = new Dictionary<string, double>();
        try
        {
            host.Show();
            foreach (var width in new[] { 280, 310, 400 })
            foreach (var theme in new[] { GameShopTheme.Closure, GameShopTheme.Terminal, GameShopTheme.Ursus })
            foreach (var night in new[] { false, true })
            foreach (var complete in new[] { false, true })
            {
                host.Width = width;
                ThemeManager.Apply(theme, night);
                pool.SetOwned(names[1], complete);
                vm.SyncDeployPool();
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();
                Assert.InRange(view.ActualWidth, width - 1, width + 1);
                var cell = Descendants<Border>(view.FinalCells).Single(b => b.Name == "cell" && b.DataContext is TrackedCell { Name: "黑键" });
                UiVisualAssertions.EnsureVisibleForContrast(cell);
                var label = Descendants<TextBlock>(cell).Single(t => t.Name == "PlaceholderLabel");
                Assert.Equal(complete ? "任意·莱塔尼亚 2/2" : "任意·莱塔尼亚 1/2", label.Text);
                Assert.Equal(1, cell.Opacity);
                Assert.Same(view.FindResource(complete ? "SectionBackgroundBrush" : "CardBackgroundBrush"), cell.Background);
                var status = Assert.Single(Descendants<Button>(cell), b => Equals(b.Content, complete ? "已满足" : "待获取"));
                var probe = new TextBlock { Text = label.Text, FontFamily = label.FontFamily, FontSize = label.FontSize, TextWrapping = TextWrapping.Wrap };
                probe.Measure(new Size(label.ActualWidth, double.PositiveInfinity));
                Assert.True(label.ActualHeight >= probe.DesiredSize.Height - 0.5);
                Assert.True(label.TranslatePoint(new Point(label.ActualWidth, 0), cell).X <= status.TranslatePoint(default, cell).X);
                foreach (var b in Descendants<Button>(cell).Where(b => b.IsVisible))
                    Assert.InRange(b.TranslatePoint(new Point(b.ActualWidth, 0), view).X, 0, view.ActualWidth);
                var key = $"tracking-{theme}-{(night ? "dark" : "light")}-{width}-{(complete ? "done" : "open")}";
                var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                UiVisualAssertions.SaveOptional(image, Path.Combine(TestOutput.Directory, "placeholder-tracking", key + ".png"));
                UiVisualAssertions.VerifyContrast(ratios, key + "-label", image, label, view, label.Foreground, new(-2, label.ActualHeight / 2));
                UiVisualAssertions.VerifyContrast(ratios, key + "-status", image, status, view, status.Foreground, new(3, 12));
            }
            File.WriteAllText(Path.Combine(TestOutput.Directory, "contrast-tracking-placeholders.json"), System.Text.Json.JsonSerializer.Serialize(ratios));
        }
        finally { host.Close(); ThemeManager.Apply(GameShopTheme.Terminal, true); }
    }, nameof(PlaceholderProgressAndSatisfaction), timeoutSeconds: 90);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ShoppingPoolBadgesFollowMatchAndTheme(bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = Task.Run(data.LoadOperatorsAsync).GetAwaiter().GetResult();
        var vm = new TrackingViewModel { DetectedTerminalLevel = 6 };
        foreach (string name in new[] { "引星棘刺", "缪尔赛思", "折光" }) vm.AddTracking(name, TrackingType.Operator);
        var view = new TrackingView { DataContext = vm };
        view.SetOperators(operators);
        var host = new Window { Content = view, Width = 376, Height = 600, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var state = new PassiveMatchSnapshot().Apply(new(1, 1, 1, new(EventKind.Opening, Seat: 1, View: ViewOwnership.Own,
            Round: new(8, 3), Pieces: [], TeammatePresets: [new(18, 9), new(137, 8)])));
        var bans = new BanViewModel();
        TextBlock[] Render(string label)
        {
            vm.UpdateShopPool(operators, bans, state, 0, 0, false, 0);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            Save(view, $"shop-pool-Closure-{night}-{label}");
            return Descendants<TextBlock>(view).Where(t => t.IsVisible && t.Name == "PoolBadge").ToArray();
        }
        try
        {
            host.Show();
            vm.Economy = new(8, 17, null, true, "险境模拟", true);
            var badges = Render("active");
            Assert.True(view.PoolSummary.IsVisible);
            Assert.Equal(3, badges.Length);
            var last = Assert.Single(badges, b => b.Text.StartsWith("剩 1/10"));
            Assert.Contains("至少出 1 张", Assert.IsType<string>(last.ToolTip));
            Assert.Contains("队友占用随场景同步", (string)last.ToolTip);
            var empty = Assert.Single(badges, b => b.Text == "已空 · 0%");
            foreach (var badge in badges)
            {
                Assert.Same(view.FindResource(badge == last || badge == empty ? "WarningTextBrush" : "AccentBrush"), badge.Foreground);
                var end = badge.TranslatePoint(new Point(badge.ActualWidth, badge.ActualHeight), view);
                Assert.True(end.X <= view.ActualWidth && end.Y <= view.ActualHeight);
                var text = new TextBlock { Text = badge.Text, FontSize = badge.FontSize, FontWeight = badge.FontWeight,
                    FontFamily = badge.FontFamily, Padding = badge.Padding };
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(badge.ActualWidth >= text.DesiredSize.Width - 1);
            }
            var tip = new ToolTip { Content = last.ToolTip, Style = (Style)view.FindResource(typeof(ToolTip)) };
            tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            tip.Arrange(new Rect(tip.DesiredSize));
            Save(tip, $"shop-pool-Closure-{night}-tooltip");
            host.Width = 280;
            bans.ToggleBan("缪尔赛思");
            var narrow = Render("narrow");
            Assert.Single(narrow, b => b.Text == "本局未入池");
            foreach (var badge in narrow)
            {
                var end = badge.TranslatePoint(new Point(badge.ActualWidth, badge.ActualHeight), view);
                Assert.True(end.X <= view.ActualWidth && end.Y <= view.ActualHeight);
            }
            host.Width = 376;
            bans.ClearBans();
            vm.ManualTerminalLevel = 5;
            Assert.Equal(2, Render("locked").Count(b => b.Text == "6级解锁"));
            vm.Economy = null;
            Assert.Empty(Render("inactive"));
            Assert.False(view.PoolSummary.IsVisible);
        }
        finally { host.Close(); ThemeManager.Apply(GameShopTheme.Terminal, true); }
    }, $"{nameof(ShoppingPoolBadgesFollowMatchAndTheme)}-{night}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AlwaysTrackAt376(bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        const string name = "纯烬艾雅法拉";
        var vm = new TrackingViewModel();
        vm.SetDeployPool(new DeployPoolState { Owned = [name], Elite = [name] });
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = name, TransformedCovenant = "不屈" }] });
        var view = new TrackingView { DataContext = vm };
        view.SetOperators([new() { Name = name, Tier = 6 }]);
        view.CompletionFilterList.SelectedIndex = 2;
        var host = new Window { Content = view, Width = 376, Height = 600, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        Button Toggle()
        {
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            var cell = view.FinalCells;
            var label = Assert.Single(Descendants<TextBlock>(cell), t => t.Name == "OperatorName");
            var probe = new TextBlock { Text = name, FontFamily = label.FontFamily, FontSize = label.FontSize, FontWeight = label.FontWeight };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(label.ActualWidth >= probe.DesiredSize.Width - .5);
            var buttons = Descendants<Button>(cell).Where(b => b.IsVisible).ToList();
            Assert.All(buttons, b => Assert.InRange(b.TranslatePoint(new Point(b.ActualWidth, 0), view).X, 0, view.ActualWidth));
            var toggle = Assert.Single(buttons, b => Equals(b.Content, "持续"));
            Assert.True(toggle.IsEnabled && toggle.ActualWidth > 0);
            Assert.True(label.TranslatePoint(new Point(label.ActualWidth, 0), view).X <= toggle.TranslatePoint(new Point(), view).X);
            return toggle;
        }
        try
        {
            host.Show();
            Toggle().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("accent", Toggle().Tag);
            Assert.Equal("持续追踪", Assert.Single(view.FinalCells.Items.Cast<TrackedCell>()).Progress);
            Save(view, $"always-track-Closure-{night}-376");
            Toggle().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(Toggle().Tag);
            Assert.True(Assert.Single(vm.TrackedOperators).IsAcquired);
        }
        finally { host.Close(); ThemeManager.Apply(GameShopTheme.Terminal, true); }
    }, $"{nameof(AlwaysTrackAt376)}-{night}");

    [Fact]
    public Task ShoppingNameLeavesRoomForPendingTierAndHidesUnknownTier() => ui.RunAsync(() =>
    {
        var view = new TrackingView();
        var template = (DataTemplate)view.FindResource("TrackedCellTemplate");
        var cell = (Border)template.LoadContent();
        const string name = "测试用超长干员名称（卫戍协议）";
        foreach (var op in new Operator?[] { new() { Name = name, Tier = 5, IsCustom = true }, new(), null })
        {
            cell.DataContext = new TrackedCell(name, TrackedCellKind.Final, "目标精锐", op, [], "") { Progress = "待获取" };
            Layout(cell, 280);
            var tier = Descendants<TextBlock>(cell).Single(t => t.Style == view.FindResource("OperatorNameTier"));
            if (op?.IsTierPending == true)
            {
                Assert.Equal("待定", tier.Text);
                Assert.Equal(Visibility.Visible, tier.Visibility);
                Assert.True(tier.ActualWidth >= 20);
                Assert.True(tier.TranslatePoint(new Point(tier.ActualWidth, 0), cell).X <= cell.ActualWidth);
            }
            else Assert.Equal(Visibility.Collapsed, tier.Visibility);
        }
    }, nameof(ShoppingNameLeavesRoomForPendingTierAndHidesUnknownTier));

    [Fact]
    public Task EveryPaletteDefinesAllSixTierBrushes() => ui.RunAsync(() =>
    {
        foreach (var theme in Enum.GetValues<GameShopTheme>())
        foreach (var mode in new[] { "Light", "Dark" })
        {
            var palette = new ResourceDictionary
            {
                Source = new Uri($"/HongxueCompanion;component/Resources/Themes/{theme}.{mode}.xaml", UriKind.Relative)
            };
            Assert.Equal(new CornerRadius(0), Assert.IsType<CornerRadius>(palette["AvatarCornerRadius"]));
            Assert.Equal(new CornerRadius(0), Assert.IsType<CornerRadius>(palette["AvatarSmallCornerRadius"]));
            foreach (var key in new[] { "Tier{0}Brush", "Tier{0}TintBrush", "TierAvatar{0}Brush" })
            {
                var colors = Enumerable.Range(1, 6).Select(i =>
                    Assert.IsType<SolidColorBrush>(palette[string.Format(key, i)]).Color);
                Assert.Equal(6, colors.Distinct().Count());
            }
        }
    }, nameof(EveryPaletteDefinesAllSixTierBrushes));

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task CatalogueHeadersAndBadgesMatchTiers(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = data.LoadOperatorsAsync().GetAwaiter().GetResult();
        var vm = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.Default };
        vm.LoadOperators(operators.Where(o => o.IsAvailableForSelection).DistinctBy(o => o.Tier).ToList());
        var view = new OperatorBrowseView { DataContext = vm };
        view.SetResourceReference(Control.BackgroundProperty, "PanelBackgroundBrush");
        var host = new Window { Content = view, Width = 376, Height = 740, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            host.Show();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            var labels = Descendants<TextBlock>(view).Where(t => t.IsVisible && t.Name is "numeral" or "tierText").ToArray();
            Assert.Equal(12, labels.Length);
            foreach (var label in labels)
            {
                int tier = label.DataContext is CatalogTier group ? group.Name : ((Operator)label.DataContext).Tier;
                Assert.Same(view.FindResource($"Tier{tier}Brush"), label.Foreground);
                Assert.Same(view.FindResource($"Tier{tier}TintBrush"), ((Border)label.Parent).Background);
            }
            Save(view, $"{theme}-{night}-catalogue-tiers");
            var tierSix = vm.TierChips.Single(c => c.Value == "6");
            tierSix.IsSelected = true;
            view.UpdateLayout();
            var active = Descendants<TextBlock>(view).Single(t => t.Name == "label" && t.DataContext == tierSix);
            Assert.Same(view.FindResource("OnAccentBrush"), active.Foreground);
        }
        finally { host.Close(); }
    }, $"{nameof(CatalogueHeadersAndBadgesMatchTiers)}-{theme}-{night}");

    [Fact]
    public Task OwnedCardsKeepBothControlsInside() => ui.RunAsync(Verify, nameof(OwnedCardsKeepBothControlsInside));

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task TrackingPagesAt376(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        var folder = Directory.CreateTempSubdirectory("tracking-panel-").FullName;
        var dataPath = Path.Combine(AppContext.BaseDirectory, "data");
        var data = new JsonDataStore(dataPath);
        var operators = Task.Run(data.LoadOperatorsAsync).GetAwaiter().GetResult();
        var (covenants, mappings) = Task.Run(data.LoadCovenantsAsync).GetAwaiter().GetResult();
        var maps = GarrisonBoardStore.LoadAsync(dataPath).GetAwaiter().GetResult()!;
        var calculator = new CovenantCalculator(operators, covenants, mappings);
        var vm = new TrackingViewModel();
        var bans = new BanViewModel();
        var library = new LineupViewModel(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator);
        var team = new Lineup { Name = "莱塔尼亚", Slots = new[] { "折光", "车尔尼", "黑键", "卡涅利安", "艾雅法拉", "纯烬艾雅法拉" }
            .Select(n => new LineupSlot { OperatorName = n, IsElite = n is "折光" or "黑键" or "纯烬艾雅法拉" }).ToList() };
        library.LoadLineups([team]);
        vm.TrackLineup(team);
        const string longStage = "成型阵容、第 10–15 回合";
        vm.TrackedOperators.Single(e => e.Name == "折光").Stages = longStage;
        var state = new DeployPoolState { Owned = ["纯烬艾雅法拉", "艾雅法拉", "车尔尼", "锏"], Elite = ["车尔尼"], ManualMap = "snow" };
        var settings = new SettingsManager(folder);
        var panel = new SidePanelWindow(new(), new(), vm, new(), bans, new(), library,
            new(calculator.EquipmentRules, Path.Combine(folder, "share")), operators, [], [], settings,
            theme, new SidePanelPositionSettings { FreeMovement = true }, covenants: covenants)
        { Width = 376, Height = 600, Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var view = (TrackingView)panel.FindName("TrackingView");
        var deploy = view.DeployPage;
        deploy.Initialize(operators.ToDictionary(o => o.Name), covenants, maps, vm, settings, state, true);
        panel.Show();
        ThemeManager.Apply(theme, night);
        ((TabControl)panel.FindName("MainTabs")).SelectedIndex = 1;
        var pages = (ListBox)view.FindName("TrackingPageList");
        var root = (Border)panel.FindName("SidebarRoot");
        var status = (TextBlock)panel.FindName("StatusTerminalText");
        var pin = (FrameworkElement)panel.FindName("PinTopmostButton");
        void Capture(string page)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var settleAt = 400L;
            while (elapsed.ElapsedMilliseconds < settleAt && elapsed.ElapsedMilliseconds < 10000)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                if (page == "map" && !deploy.RecomputeButton.IsEnabled) settleAt = elapsed.ElapsedMilliseconds + 500;
                Thread.Sleep(10);
            }
            root.UpdateLayout();
            root.ActualWidth.Should().BeApproximately(376, .1);
            Save(root, $"{theme}-{night}-376-{page}");
        }
        status.Text.Should().Be("终端 ? · 回合 ?");
        vm.DetectedTerminalLevel = 1;
        vm.IsTerminalLevelRestored = true;
        status.Text.Should().Be("终端 ? · 回合 ?");
        status.ToolTip.Should().Be(vm.TerminalLevelText);
        vm.Economy = new(0, 4, 5, false, "规程等级10", true);
        status.Text.Should().Be("终端 ? · 回合 ?");
        vm.ManualTerminalLevel = 3;
        status.Text.Should().Be("终端 3 · 回合 ?");
        vm.ManualTerminalLevel = null;
        vm.Economy = vm.Economy with { Round = 1 };
        status.Text.Should().Be("终端 ? · 回合 1");
        vm.IsTerminalLevelRestored = false;
        status.Text.Should().Be("终端 1 · 回合 1");
        ((ListBox)view.FindName("CompletionFilterList")).SelectedIndex = 2;
        Capture("shopping");
        var stage = Descendants<TextBlock>(view).Single(t => t.Name == "stageName" && t.Text == longStage);
        Assert.True(double.IsPositiveInfinity(((Border)stage.Parent).MaxWidth));
        var probe = new TextBlock { Text = stage.Text, FontFamily = stage.FontFamily, FontSize = stage.FontSize, FontWeight = stage.FontWeight };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.True(stage.ActualWidth >= probe.DesiredSize.Width - .5, $"{stage.ActualWidth} < {probe.DesiredSize.Width}");
        var goals = Descendants<TextBlock>(view).Where(t => t.IsVisible && t.Name == "sub" && t.Text == "目标精锐").ToArray();
        Assert.Equal(3, goals.Length);
        Assert.Single(goals.Select(t => t.TranslatePoint(new Point(), root).X).Distinct());
        void CheckTiers(FrameworkElement scope, bool ringed)
        {
            var avatars = Descendants<Avatar>(scope).Where(a => a.IsVisible && a.Width == (ringed ? 34 : 28)).ToArray();
            Assert.NotEmpty(avatars);
            foreach (var avatar in avatars)
            {
                AvatarStripAssertions.CheckNameTier(avatar, Descendants<TextBlock>(avatar.Parent), ringed ? 10.5 : 9.5);
                Assert.Equal(ringed, avatar.Children.OfType<System.Windows.Shapes.Rectangle>().Single().IsVisible);
            }
        }
        CheckTiers(view, true);
        var dashed = Descendants<Avatar>(view).First(a => a.IsVisible && a.Width == 34);
        dashed.RingDashed = true;
        Capture("dashed");
        CheckTiers(view, true);
        Assert.NotEmpty(dashed.Children.OfType<System.Windows.Shapes.Rectangle>().Single().StrokeDashArray);
        dashed.RingDashed = false;
        Descendants<CovenantIcon>(view.TrackedCovenantChips).Should().BeEmpty();
        var names = Descendants<TextBlock>(view.TrackedCovenantChips).Where(t => t.Name == "chipName").ToArray();
        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.Equal(name.Text, PanelToolTip.GetCovenant((Border)((StackPanel)name.Parent).Parent)));
        vm.Economy = vm.Economy with { Round = 13 };
        status.Text.Should().Be("终端 1 · 回合 13");
        root.UpdateLayout();
        status.ActualWidth.Should().BeGreaterThanOrEqualTo(status.DesiredSize.Width - .1);
        var chip = (Border)panel.FindName("StatusChip");
        (chip.TranslatePoint(new Point(), root).X + chip.ActualWidth).Should().BeLessThanOrEqualTo(pin.TranslatePoint(new Point(), root).X);
        vm.Economy = vm.Economy with { Round = 1 };
        pages.SelectedIndex = 1;
        Capture("status");
        var tracked = deploy.PoolTrackedBody;
        CheckTiers(tracked, false);
        foreach (var card in Descendants<Grid>(tracked).Where(g => g.ToolTip is string))
            card.ActualHeight.Should().BeInRange(38, 42);
        bans.ToggleBan("纯烬艾雅法拉");
        root.UpdateLayout();
        var bannedCard = Descendants<Grid>(tracked).Single(g => Equals(g.ToolTip, "本局不可选 · 可减少或清除原有记录"));
        Descendants<TextBlock>(bannedCard).Select(t => t.Text).Should().Contain(["纯烬艾雅法拉", "精", "−", "1"]).And.NotContain("+");
        bans.ToggleBan("纯烬艾雅法拉");
        root.UpdateLayout();
        foreach (var (label, count) in new[] { ("+", 2), ("−", 1) })
        {
            var card = Descendants<Grid>(deploy.PoolTrackedBody).Single(g => g.ToolTip is string tip && tip.StartsWith("纯烬艾雅法拉 ·"));
            var part = Descendants<TextBlock>(card).Single(t => t.Text == label);
            part.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            root.UpdateLayout();
            state.CountOf("纯烬艾雅法拉").Should().Be(count);
        }
        var pool = deploy.PoolGroups;
        int TierCount(int tier) => Descendants<System.Windows.Controls.Primitives.ToggleButton>(pool)
            .Select(button => button.DataContext).OfType<FilterChip>().ElementAt(tier - 1).Count!.Value;
        int Total() => Enumerable.Range(1, 6).Sum(TierCount);
        int total = Total();
        Descendants<TextBlock>(pool).Should().Contain(text => text.Text == $"1/{total}");
        int before = TierCount(5);
        before.Should().BePositive();
        bans.ToggleBan("薇薇安娜");
        root.UpdateLayout();
        TierCount(5).Should().Be(before - 1);
        Descendants<TextBlock>(pool).Should().Contain(text => text.Text == $"1/{total - 1}");
        bans.ToggleBan("薇薇安娜");
        root.UpdateLayout();
        TierCount(5).Should().Be(before);
        deploy.Scroller.ScrollToBottom();
        Capture("extension");
        Descendants<System.Windows.Controls.Primitives.ToggleButton>(pool).ElementAt(4)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        root.UpdateLayout();
        var viviana = Descendants<Avatar>(pool).Single(a => a.Text == "薇薇安娜");
        viviana.BringIntoView();
        Capture("tier5");
        CheckTiers(pool, false);
        pages.SelectedIndex = 2;
        deploy.Scroller.ScrollToTop();
        Capture("map");
        deploy.MapThumb.Source.Should().NotBeNull();
        deploy.MapThumb.IsVisible.Should().BeTrue();
        deploy.RecomputeButton.IsEnabled.Should().BeTrue();
        deploy.MapActionNotice.Visibility.Should().Be(Visibility.Collapsed);
        deploy.MapFooter.ActualHeight.Should().BeLessThan(80);
        deploy.ReadFieldOptions.TranslatePoint(new Point(), root).X.Should().BeApproximately(
            deploy.ReadFieldButton.TranslatePoint(new Point(), root).X + deploy.ReadFieldButton.ActualWidth, .1);
        deploy.RecomputeButton.TranslatePoint(new Point(), root).Y.Should().BeApproximately(
            deploy.ReadFieldButton.TranslatePoint(new Point(), root).Y, .1);
        deploy.FindName("AutomaticFieldToggle").Should().BeNull();
        var options = new[] { deploy.InGameToggle, deploy.EnemyRouteToggle };
        foreach (var option in options)
        {
            option.IsVisible.Should().BeTrue();
            option.TranslatePoint(new Point(), root).Y.Should().BeApproximately(options[0].TranslatePoint(new Point(), root).Y, .1);
            (option.TranslatePoint(new Point(), root).X + option.ActualWidth).Should().BeLessThanOrEqualTo(root.ActualWidth);
        }
        options[0].ActualWidth.Should().BeApproximately(options[1].ActualWidth, 1);
        options[1].TranslatePoint(new Point(), root).X.Should().BeGreaterThan(
            options[0].TranslatePoint(new Point(), root).X + options[0].ActualWidth);
        deploy.InGameToggle.IsChecked = false;
        deploy.InGameHint.Text.Should().Be("格子 · 名字 · 朝向");
        deploy.InGameToggle.ToolTip.Should().BeSameAs(deploy.InGameHint);
        vm.Economy = null;
        view.ModePill.Visibility.Should().Be(Visibility.Collapsed);
        status.Text.Should().Be("终端 1 · 回合 ?");
        panel.Close();
    }, $"TrackingPagesAt376-{theme}-{night}");


    internal static void VerifyEquipmentAndGroups()
    {
        const string gear = "名称很长的测试装备甲";
        Operator[] operators = [new() { Name = "成型阵容目标" }, new() { Name = "过渡目标" }];
        Equipment[] equipment = [new() { Name = gear }, new() { Name = "变形同构体" }];
        var vm = new TrackingViewModel();
        vm.TrackLineup(new Lineup { Slots = [new() { OperatorName = "成型阵容目标", Equipments = [gear, "变形同构体", "旧版已移除装备"] }],
            EarlySlots = [new() { OperatorName = "过渡目标" }] });
        var view = new TrackingView { DataContext = vm };
        view.SetOperators(operators);
        view.SetEquipment(equipment);
        view.SetCovenantCalculator(new CovenantCalculator(operators, [], new Dictionary<string, string>()));
        var acquiredEvents = 0;
        view.ToggleAcquiredRequested += name => { acquiredEvents++; vm.ToggleAcquired(name); };
        view.RemoveTrackingRequested += vm.RemoveTracking;
        var host = new Window { Content = view, Width = 280, Height = 1000, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        host.Show();
        try
        {
            var finals = (ItemsControl)view.FindName("FinalCells");
            var transitions = (ItemsControl)view.FindName("TransitionCells");
            var gears = (ItemsControl)view.FindName("EquipmentCells");
            var finalToggle = (Button)view.FindName("FinalToggle");
            var transitionToggle = (Button)view.FindName("TransitionToggle");
            var filters = (ListBox)view.FindName("CompletionFilterList");
            Layout(view, 280);
            finalToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            finals.Visibility.Should().Be(Visibility.Collapsed);
            transitions.Visibility.Should().Be(Visibility.Visible);
            ((TextBlock)view.FindName("FinalCount")).Text.Should().Be("1 名");
            vm.IsTracked("成型阵容目标").Should().BeTrue();
            transitionToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            transitions.Visibility.Should().Be(Visibility.Collapsed);
            var gearCell = Descendants<EquipmentCell>(gears).Single(c => ((Equipment)c.DataContext).Name == gear);
            ((Button)gearCell.FindName("AcquireButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout(view, 280);
            acquiredEvents.Should().Be(1);
            vm.IsTracked(gear).Should().BeFalse();
            vm.TrackedOperators.Single(e => e.Name == "成型阵容目标").Equipments.Should().Contain(gear);
            finals.Visibility.Should().Be(Visibility.Collapsed, "state refresh must retain the user's collapse choice");
            filters.SelectedIndex = 2;
            Layout(view, 280);
            gearCell = Descendants<EquipmentCell>(gears).Single(c => ((Equipment)c.DataContext).Name == gear);
            var completed = (Button)gearCell.FindName("AcquireButton");
            completed.Content.Should().Be("已获取");
            completed.IsEnabled.Should().BeFalse();
            ((Button)gearCell.FindName("TrackButton")).IsEnabled.Should().BeTrue("acquired equipment can still be removed");

            var browseVm = new EquipmentBrowseViewModel();
            browseVm.LoadEquipment(equipment.ToList(), [], [], new Dictionary<string, string>());
            var browse = new EquipmentBrowseView { DataContext = browseVm, IsTrackedCheck = vm.IsTracked };
            browse.TrackingRequested += vm.AddTracking;
            browse.UntrackingRequested += vm.RemoveTracking;
            host.Content = browse;
            Layout(browse, 280);
            var browseCell = Descendants<EquipmentCell>(browse).Single(c => ((Equipment)c.DataContext).Name == gear);
            ((Button)browseCell.FindName("AcquireButton")).Visibility.Should().Be(Visibility.Collapsed);
            ((Button)browseCell.FindName("TrackButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            vm.IsTracked(gear).Should().BeTrue("the equipment tab can add the acquired target again");
            host.Content = view;
            Layout(view, 280);
            gearCell = Descendants<EquipmentCell>(gears).Single(c => ((Equipment)c.DataContext).Name == gear);
            ((Button)gearCell.FindName("AcquireButton")).IsEnabled.Should().BeTrue();
            var legacy = Descendants<ContentControl>(gears).Single(c => c.Tag is TrackingEntry e && e.Name == "旧版已移除装备");
            Descendants<Button>(legacy).Single(b => Equals(b.ToolTip, "取消追踪")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            vm.IsTracked("旧版已移除装备").Should().BeFalse();
            acquiredEvents.Should().Be(1, "deleting a target must not mark it acquired");
            vm.AddTracking("旧版已移除装备", TrackingType.Equipment);
            finalToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            finals.Visibility.Should().Be(Visibility.Visible);
            transitions.Visibility.Should().Be(Visibility.Collapsed);
            transitionToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var night in new[] { false, true })
            foreach (var width in new[] { 280, 400 })
            {
                ThemeManager.Apply(theme, night);
                Layout(view, width);
                var rows = Descendants<ContentControl>(gears).Where(c => c.Tag is TrackingEntry).ToList();
                rows.Should().HaveCount(3);
                var bounds = rows.Select(c => c.TransformToAncestor(gears).TransformBounds(new Rect(c.RenderSize))).ToList();
                for (var i = 0; i < bounds.Count; i++)
                {
                    bounds[i].Width.Should().BeGreaterThan(width - 60, "each row uses the full width");
                    if (i > 0) bounds[i].Top.Should().BeGreaterThanOrEqualTo(bounds[i - 1].Bottom, "only one equipment appears per row");
                }
                Descendants<FrameworkElement>(gears).Should().OnlyContain(e => e.ContextMenu == null);
                Descendants<Button>(gears).Should().NotContain(b => Equals(b.Content, "继续追踪"));
                foreach (var button in Descendants<Button>(view).Where(b => b.IsVisible))
                    button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize)).Right.Should().BeLessThanOrEqualTo(width + .1);
                Save(view, $"equipment-groups-{theme}-{night}-{width}");
            }
        }
        finally { host.Close(); ThemeManager.Apply(GameShopTheme.Terminal, true); }
    }

    internal static void Verify()
    {
        var operators = new[] { "荒芜拉普兰德", "纯烬艾雅法拉", "折光", "车尔尼", "魔王", "冻河", "棘刺", "流明", "温蒂", "锏", "赫拉格", "乌啼" }
            .Select(n => new Operator { Name = n, Tier = 6, CoreCovenants = ["乌萨斯"], AdditionalCovenants = ["术士"] }).ToList();
        var calculator = new CovenantCalculator(operators, [], new Dictionary<string, string>());
        var vm = new TrackingViewModel();
        vm.TrackLineup(new Lineup { Slots = operators.Select(o => new LineupSlot { OperatorName = o.Name }).ToList() });
        var state = new DeployPoolState();
        foreach (var op in operators.Skip(1)) state.SetOwned(op.Name, true);
        var view = new TrackingView { DataContext = vm };
        view.SetOperators(operators);
        view.SetCovenantCalculator(calculator);
        view.DeployPage.Initialize(operators.ToDictionary(o => o.Name), [], null, vm,
            new SettingsManager(Path.Combine(Path.GetTempPath(), "unused-tracking-layout")), state, false);
        ((ListBox)view.FindName("TrackingPageList")).SelectedIndex = 1;
        Layout(view, 400);
        var partial = view.DeployPage.ActualWidth;
        state.SetOwned(operators[0].Name, true);
        vm.SyncDeployPool();
        Layout(view, 400);
        var all = view.DeployPage.ActualWidth;
        var folder = Path.Combine(TestOutput.Directory, "tracking-workflow");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "width-probe.json"), System.Text.Json.JsonSerializer.Serialize(new { partial, all, viewport = view.ActualWidth }));
        partial.Should().BeApproximately(400, 0.1, "the status page must fill the available width even before every operator is owned");
        all.Should().BeApproximately(partial, 0.1);
        foreach (var width in new[] { 280, 376, 400 })
        {
            Layout(view, width);
            var cards = Descendants<Grid>(view.DeployPage.PoolTrackedBody).Where(g => g.ToolTip is string).ToList();
            cards.Should().HaveCount(operators.Count);
            if (width == 376)
                cards.Select(g => g.TranslatePoint(new Point(), view).X).Distinct().Should().HaveCount(2);
            cards.Should().Contain(card => ((string)card.ToolTip).StartsWith("纯烬艾雅法拉"));
            foreach (var card in cards)
            {
                var texts = Descendants<TextBlock>(card).ToList();
                var name = texts.Single(t => t.Name == "OperatorName");
                name.TextTrimming.Should().Be(TextTrimming.CharacterEllipsis);
                var tier = texts.Single(t => t.Style == card.FindResource("OperatorNameTier"));
                var body = (StackPanel)((DockPanel)name.Parent).Parent;
                (body.ActualWidth - tier.DesiredSize.Width).Should().BeGreaterThan(30);
                if (name.Text.Length >= 3) name.ActualWidth.Should().BeGreaterThan(30);
                else name.ActualWidth.Should().BeGreaterThanOrEqualTo(name.DesiredSize.Width - .5);
                tier.ActualWidth.Should().BeGreaterThan(0);
                card.ActualHeight.Should().BeInRange(38, 42);
                double right = tier.TranslatePoint(new Point(tier.ActualWidth, 0), card).X;
                foreach (string label in new[] { "精", "−", "1", "+" })
                {
                    var part = texts.Single(t => t.Text == label);
                    var bounds = part.TransformToAncestor(card).TransformBounds(new Rect(part.RenderSize));
                    (bounds.Top + bounds.Height / 2).Should().BeApproximately(card.ActualHeight / 2, 1);
                    bounds.Left.Should().BeGreaterThanOrEqualTo(right);
                    bounds.Width.Should().BeGreaterThanOrEqualTo(part.DesiredSize.Width - .1).And.BePositive();
                    if (label != "精") bounds.Width.Should().BeApproximately(label == "1" ? 15 : 17, .1);
                    bounds.Right.Should().BeLessThanOrEqualTo(card.ActualWidth - 1);
                    bounds.Bottom.Should().BeLessThanOrEqualTo(card.ActualHeight - 1);
                    right = bounds.Right;
                }
            }
        }
    }

    internal static void VerifyWorkflow()
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"));
        var operators = Task.Run(data.LoadOperatorsAsync).GetAwaiter().GetResult();
        var (covenants, mappings) = Task.Run(data.LoadCovenantsAsync).GetAwaiter().GetResult();
        var db = operators.GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First());
        var calculator = new CovenantCalculator(operators, covenants, mappings);
        var vm = new TrackingViewModel();
        var state = new DeployPoolState { Owned = ["塔露拉"] };
        vm.SetDeployPool(state);
        vm.TrackLineup(new Lineup
        {
            Slots = [new() { OperatorName = "塔露拉", IsElite = true }, new() { OperatorName = "魔王" }],
            EarlySlots = [new() { OperatorName = "冻河" }]
        });
        vm.TrackedOperators.Add(new TrackingEntry { Name = "角峰", Role = TrackingRole.Transition, Stages = "开局", ExpiresAt = 3 });
        vm.AddTracking("测试装备", TrackingType.Equipment);
        vm.DetectedTerminalLevel = 4;
        var view = new TrackingView { DataContext = vm };
        view.SetOperators(operators);
        view.SetEquipment([]);
        view.SetCovenantCalculator(calculator);
        view.ToggleAcquiredRequested += vm.ToggleAcquired;
        view.DeployPage.Initialize(db, covenants, null, vm,
            new SettingsManager(Path.Combine(Path.GetTempPath(), "unused-tracking-workflow")), state, false);
        var host = new Window { Content = view, Width = 280, Height = 1000, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        host.Show();
        try
        {
        var pages = (ListBox)view.FindName("TrackingPageList");
        var filters = (ListBox)view.FindName("CompletionFilterList");
        var finals = (ItemsControl)view.FindName("FinalCells");
        var transition = (ItemsControl)view.FindName("TransitionCells");
        var equipments = (ItemsControl)view.FindName("EquipmentCells");
        Layout(view, 280);
        finals.Items.Cast<TrackedCell>().Single(c => c.Name == "塔露拉").Progress.Should().Be("待精锐");
        finals.Items.Count.Should().Be(2);
        transition.Items.Count.Should().Be(0, "the unselected early phase is retained but hidden");
        ((StackPanel)view.FindName("PastBody")).Visibility.Should().Be(Visibility.Collapsed);
        Descendants<Button>(finals).Where(b => b.Name == "remove").Should().HaveCount(2).And.OnlyContain(b => b.IsVisible);
        Descendants<Border>(finals).Should().OnlyContain(b => b.ContextMenu == null);
        var before = ((ItemsControl)view.FindName("TrackedCovenantChips")).Items.Cast<TrackedCovenantChip>().ToArray();
        state.SetElite("塔露拉", true);
        vm.SyncDeployPool();
        Layout(view, 280);
        finals.Items.Cast<object>().Should().ContainSingle().Which.Should().BeOfType<TrackedCell>().Which.Name.Should().Be("魔王");
        ((ItemsControl)view.FindName("TrackedCovenantChips")).Items.Cast<TrackedCovenantChip>().Should().Equal(before);
        filters.SelectedIndex = 1;
        Layout(view, 280);
        finals.Items.Cast<object>().Should().ContainSingle().Which.Should().BeOfType<TrackedCell>().Which.Progress.Should().Be("已完成");
        var openStatus = Descendants<Button>(finals).Single(b => Equals(b.Content, "已完成"));
        openStatus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(view, 280);
        pages.SelectedIndex.Should().Be(1);
        ((TextBox)view.DeployPage.FindName("PoolSearch")).Text.Should().Be("塔露拉");
        ((Border)view.DeployPage.FindName("MapFooter")).Visibility.Should().Be(Visibility.Collapsed);
        ((TextBox)view.DeployPage.FindName("PoolSearch")).Clear();
        pages.SelectedIndex = 0;
        filters.SelectedIndex = 0;
        Layout(view, 280);
        var acquire = Descendants<Button>(equipments).Single(b => Equals(b.Content, "获取"));
        acquire.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(view, 280);
        vm.TrackedEquipment.Single().IsAcquired.Should().BeTrue();
        equipments.Items.Cast<object>().Should().BeEmpty();
        filters.SelectedIndex = 2;
        Layout(view, 280);
        equipments.Items.Cast<object>().Should().ContainSingle();
        pages.SelectedIndex = 1;
        Layout(view, 280);
        var initialPool = (StackPanel)view.DeployPage.FindName("PoolGroups");
        Grid Card() => Descendants<Grid>(view.DeployPage).First(g => g.ToolTip is string t && t.StartsWith("魔王 ·"));
        void Tap(UIElement element)
        {
            element.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Layout(view, 280);
        }
        Tap(Card());
        state.CountOf("魔王").Should().Be(1);
        foreach (var (key, count) in new[] { ("+", 2), ("−", 1), ("−", 0) })
        {
            Card().ContextMenu.Should().BeNull();
            Tap(Descendants<TextBlock>(Card()).Single(t => t.Text == key));
            state.CountOf("魔王").Should().Be(count);
        }
        var initialExtension = Descendants<Button>(initialPool).Single(b => b.Content is string text && text.Contains("扩展池"));
        initialExtension.Content!.ToString().Should().StartWith("▾");
        initialExtension.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var exportPreviews = Environment.GetEnvironmentVariable("ASPASSISTANT_EXPORT_TRACKING_PREVIEWS") == "1";
        void Preview(string name, int width)
        {
            if (!exportPreviews) return;
            var settle = Task.Delay(240);
            while (!settle.IsCompleted) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Layout(view, width);
            Save(view, name);
        }
        foreach (var theme in Enum.GetValues<GameShopTheme>())
        foreach (var night in new[] { false, true })
        foreach (var width in new[] { 280, 310, 400 })
        {
            ThemeManager.Apply(theme, night);
            pages.SelectedIndex = 0;
            filters.SelectedIndex = 2;
            Layout(view, width);
            foreach (var button in Descendants<Button>(finals))
            {
                var bounds = button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize));
                bounds.Right.Should().BeLessThanOrEqualTo(width + 0.1);
            }
            Preview($"{theme}-{night}-{width}-shopping", width);
            pages.SelectedIndex = 1;
            Layout(view, width);
            view.DeployPage.ActualWidth.Should().BeApproximately(width, 0.1);
            var pool = (StackPanel)view.DeployPage.FindName("PoolGroups");
            var extension = Descendants<Button>(pool).Single(b => b.Content is string text && text.Contains("扩展池"));
            extension.Content!.ToString().Should().StartWith("▸");
            extension.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout(view, width);
            extension = Descendants<Button>(pool).Single(b => b.Content is string text && text.Contains("扩展池"));
            extension.Content!.ToString().Should().StartWith("▾");
            Preview($"{theme}-{night}-{width}-status-partial", width);
            state.SetOwned("魔王", true);
            state.SetOwned("冻河", true);
            vm.SyncDeployPool();
            Layout(view, width);
            view.DeployPage.ActualWidth.Should().BeApproximately(width, 0.1);
            Preview($"{theme}-{night}-{width}-status-owned", width);
            extension = Descendants<Button>(pool).Single(b => b.Content is string text && text.Contains("扩展池"));
            extension.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            state.SetOwned("魔王", false);
            state.SetOwned("冻河", false);
            vm.SyncDeployPool();
            pages.SelectedIndex = 2;
            Layout(view, width);
            ((Border)view.DeployPage.FindName("MapFooter")).Visibility.Should().Be(Visibility.Visible);
            Preview($"{theme}-{night}-{width}-no-map", width);
        }
        vm.ClearAllTracking();
        state.IsOwned("塔露拉").Should().BeTrue();
        state.IsElite("塔露拉").Should().BeTrue();
        pages.SelectedIndex = 0;
        Layout(view, 280);
        ((HongxueCompanion.App.Controls.EmptyState)view.FindName("EmptyState")).Title.Should().Be("还没有追踪目标");
        ThemeManager.Apply(GameShopTheme.Terminal, true);
        }
        finally { host.Close(); }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Descendants<T>(child)) yield return item;
        }
    }

    private static void Save(FrameworkElement view, string name)
    {
        var output = Path.Combine(TestOutput.Directory, "tracking-workflow");
        var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(view);
        UiVisualAssertions.SaveOptional(image, Path.Combine(output, name + ".png"));
    }

    private static void Layout(FrameworkElement view, double width)
    {
        if (Window.GetWindow(view) is { } host) host.Width = width;
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        view.Measure(new Size(width, 1000));
        view.Arrange(new Rect(0, 0, width, 1000));
        view.UpdateLayout();
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        view.UpdateLayout();
    }
}
