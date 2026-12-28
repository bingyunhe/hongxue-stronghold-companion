using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Converters;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class OperatorDetailCardTests(WpfTestHost ui)
{
    [Theory]
    [InlineData("uniequip_001_chen3", null, "初始模组")]
    [InlineData("uniequip_001_chen3", "uniequip_001_chen3", "初始模组")]
    [InlineData("uniequip_002_chen3", "专属模组", "专属模组")]
    [InlineData("unknown_gear", null, "unknown_gear")]
    public void ModuleLabelsPreserveKnownNamesAndUnknownIds(string id, string? name, string expected) =>
        Assert.Equal(expected, OperatorHoverContext.ModuleDisplayName(id, name) ?? id);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HarukaSkillSwitchesWithoutDuplicatingDescriptions(bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(data);
        var op = Task.Run(store.LoadOperatorsAsync).GetAwaiter().GetResult().Single(o => o.Name == "遥");
        var skill = op.Details!.Skills![1];
        var card = new OperatorDetailCard(op, true, Task.Run(() => LoadoutIconIndex.LoadAsync(data)).GetAwaiter().GetResult(), skill.Id, null);
        var shots = Path.Combine(TestOutput.Directory, "haruka");
        var trigger = new Button();
        var owner = new Window { Width = 350, Height = 450, Top = -20000, Left = -20000, ShowActivated = false,
            ShowInTaskbar = false, Content = trigger };
        owner.Show();
        var pin = PinnedDetails.Open(trigger, card)!;
        string SkillBody() => string.Concat(card.SkillText.Inlines.OfType<Run>().Select(r => r.Text));
        foreach (int mode in new[] { 0, 1, 2, 0 })
        {
            card.Mode.SelectedIndex = mode;
            owner.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            card.UpdateLayout();
            Assert.Equal("幽隙栖萤", card.SkillName.Text);
            if (mode != 0)
            {
                Assert.Single(card.SkillDescription.Children);
                Assert.Equal((mode == 1 ? skill.Normal : skill.Elite).Description, card.SkillText.Text);
                continue;
            }
            Assert.Equal(2, card.SkillDescription.Children.Count);
            var labels = UpdateHistoryViewTests.Descendants<TextBlock>(card.SkillDescription).Select(t => t.Text);
            Assert.Contains("精锐新增", labels);
            Assert.Contains("治疗目标数+1，浮光泡影的目标数+1", labels);
            Assert.Equal("友方单位受到遥的治疗效果时，对周围2(3)名敌人造成相当于治疗量140%(200%)的法术伤害\n第二次及以后使用时攻击力+20%(+25%)，且持续时间无限", SkillBody());
            Assert.Equal(["(3)", "(200%)", "(+25%)"], card.SkillText.Inlines.OfType<Run>()
                .Where(r => r.Foreground == card.FindResource("EliteBrush")).Select(r => r.Text));
        }
        var image = new RenderTargetBitmap((int)card.ActualWidth, (int)Math.Ceiling(card.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(card);
        UiVisualAssertions.SaveOptional(image, Path.Combine(shots, $"skill-{night}.png"));

        skill.Elite.Description = "改为治疗附近所有干员";
        card.SkillPicker.SelectedIndex = 2;
        Assert.Contains("一定程度缩短(缩短)", SkillBody());
        card.SkillPicker.SelectedIndex = 1;
        var rows = card.SkillDescription.Children.OfType<DockPanel>();
        Assert.Equal(["普通", "精锐"], rows.Select(row => ((TextBlock)((Border)row.Children[0]).Child).Text));
        pin.Close();
        owner.Close();
    }, $"HarukaSkill-{night}");
}

public partial class ThemeAndHighlightTests
{
    [Fact]
    public void SklandGuideSite_UsesStrongholdGuideHome() =>
        Assert.Equal("https://game.skland.com/arknights/stronghold-guide", SklandGuideImporter.GuideHomeUrl);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task OperatorCardDetailsExcludeTheActionArea(int columns) => ui.RunAsync(() =>
    {
        var vm = new OperatorBrowseViewModel();
        vm.LoadOperators([new() { Name = "折光", Tier = 4, CoreCovenants = ["炎"] }]);
        var view = new OperatorBrowseView { DataContext = vm };
        var host = new Window { Content = view, Width = 350, Height = 520, Left = -20000, Top = -20000,
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
        void Pump() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        static void Click(IInputElement target)
        {
            foreach (var ev in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
                target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = ev });
        }
        try
        {
            host.Show();
            Pump();
            for (int i = 1; i < columns; i++) view.LayoutButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var row = Assert.Single(Descendants<OperatorCard>(view));
            Assert.Equal(columns, row.CatalogColumns);
            var grid = Assert.IsType<Grid>(row.CardBorder.Child);
            Assert.Equal(4, grid.ColumnDefinitions.Count);
            Assert.Equal(2, grid.RowDefinitions.Count);
            Assert.Same(grid, row.ActionButtons.Parent);
            Assert.Same(grid, row.TrackingPortrait.Parent);
            Assert.Equal(columns switch { 1 => 34, 2 => 26, _ => 30 }, row.TrackingPortrait.ActualHeight);
            Assert.Equal(columns == 2 ? 1 : 2, Grid.GetRowSpan(row.TrackingPortrait));
            Assert.Equal(columns == 2 ? 4 : 1, Grid.GetColumnSpan(row.ChipRow));
            Assert.Equal(columns == 3 ? 2 : 3, Grid.GetColumn(row.ActionButtons));
            Assert.Equal(columns == 3 ? 1 : 0, Grid.GetRow(row.ActionButtons));
            if (columns == 3)
            {
                var middle = row.TrackingPortrait.TranslatePoint(new Point(0, 15), grid);
                Assert.InRange(Math.Abs(middle.Y - grid.ActualHeight / 2), 0, 1);
            }
            Assert.IsType<HoverDetails>(row.CardBorder.ToolTip);
            Assert.Null(row.ActionButtons.ToolTip);
            Assert.Equal(250, ToolTipService.GetInitialShowDelay(row.CardBorder));
            foreach (var info in new FrameworkElement[] { row.CatalogTierBadge, row.TrackingPortrait, row.NameText, row.ChipRow })
                Assert.True(row.CardBorder.IsAncestorOf(info));

            void CheckAction(Point point)
            {
                var hit = Assert.IsAssignableFrom<UIElement>(row.CardBorder.InputHitTest(point));
                Assert.True(hit == row.ActionButtons || row.ActionButtons.IsAncestorOf(hit));
                var args = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [true], null)!;
                args.Source = hit;
                row.CardBorder.RaiseEvent(args);
                Assert.True(args.Handled);
                Assert.Null(HoverDetails.Current);
                Click(hit);
                Assert.Null(PinnedDetails.Current);
                Assert.Null(HoverDetails.Current);
            }
            foreach (var button in new[] { row.TrackButton, row.BanButton })
            {
                Assert.IsType<string>(button.ToolTip);
                var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), row.CardBorder);
                CheckAction(center);
            }
            CheckAction(row.ActionButtons.TranslatePoint(new Point(1, 1), row.CardBorder));
            var tip = OpenRichTip(row.CardBorder);
            Assert.Same(row.CardBorder, tip.PlacementTarget);
            void EnterActions() => row.ActionButtons.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                { RoutedEvent = Mouse.MouseEnterEvent });
            EnterActions();
            Assert.False(tip.IsOpen);
            tip = OpenRichTip(row.CardBorder);
            Click(row.TrackingPortrait);
            Assert.False(tip.IsOpen);
            EnterActions();
            Assert.Same(row.CardBorder, PinnedDetails.Current!.Target);
        }
        finally
        {
            HoverDetails.Current?.Close();
            PinnedDetails.Current?.Close();
            host.Close();
        }
    }, $"OperatorCardDetails-{columns}");

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task OperatorDetailCardTests_TriggerDpi(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var shots = Path.Combine(TestOutput.Directory, "trigger-dpi");
        foreach (var op in ops.Where(o => o.Name is "奥尔佳" or "凯瑟琳"))
        foreach (int dpi in new[] { 96, 120 })
        {
            double scale = dpi / 96d;
            var card = new OperatorDetailCard(op, true, null, null, null);
            card.Tabs.SelectedIndex = 0;
            VisualTreeHelper.SetRootDpi(card, new DpiScale(scale, scale));
            card.Measure(new Size(card.Width, card.MaxHeight));
            card.Arrange(new Rect(card.DesiredSize));
            card.UpdateLayout();
            Assert.Equal(dpi, VisualTreeHelper.GetDpi(card).PixelsPerInchY, 2);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth * scale),
                (int)Math.Ceiling(card.ActualHeight * scale), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(card);
            UiVisualAssertions.SaveOptional(bitmap, Path.Combine(shots, $"{theme}-{dpi}-{op.Name}.png"));
        }
    }, $"TriggerDpi-{theme}");

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task OperatorDetailCardTests_TraitsAndTalents(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var shots = Path.Combine(TestOutput.Directory, "operator-traits");
        var owner = new Window { Width = 350, Height = 450, Top = -20000, Left = -20000, ShowActivated = false, ShowInTaskbar = false };
        var trigger = new Button { FontWeight = FontWeights.Bold };
        owner.Content = trigger;
        owner.Show();
        void Pump() => owner.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        static IEnumerable<Run> Runs(TextBlock block) => block.Inlines.OfType<Run>();
        static void VerifyTiming(TextBlock body)
        {
            var badge = Assert.IsType<Border>(Assert.Single(body.Inlines.OfType<InlineUIContainer>()).Child);
            var label = Assert.IsType<TextBlock>(badge.Child);
            Assert.Equal("获得时", label.Text);
            Assert.Equal(FontWeights.Bold, label.FontWeight);
            Assert.Same(body.FindResource("AccentSoftBrush"), badge.Background);
            Assert.Same(body.FindResource("AccentBrush"), label.Foreground);
            Assert.Equal(FontWeights.Normal, body.FontWeight);
        }

        foreach (var name in new[] { "奥尔佳", "凯瑟琳" })
        {
            var op = ops.Single(o => o.Name == name);
            var card = new OperatorDetailCard(op, true, null, null, null);
            card.Tabs.SelectedIndex = 0;
            var pin = PinnedDetails.Open(trigger, card)!;
            Pump();
            // WPF can leave a rounding residue when subtracting the viewport from the extent.
            Assert.Equal(0, card.BodyScroll.ScrollableHeight, precision: 12);
            Assert.Equal(Visibility.Collapsed, card.BodyScroll.ComputedVerticalScrollBarVisibility);
            if (name == "奥尔佳")
            {
                var body = Assert.IsType<TextBlock>(card.TraitSections.Children[1]);
                VerifyTiming(body);
                Assert.Equal("获得一(两)件乌萨斯呼吸器", string.Concat(Runs(body).Select(r => r.Text)));
                var elite = Assert.Single(Runs(body), r => r.FontWeight == FontWeights.Bold);
                Assert.Equal("(两)", elite.Text);
                Assert.Same(card.FindResource("EliteBrush"), elite.Foreground);
                Assert.Equal("先声夺人", Assert.IsType<TextBlock>(card.TextSections.Children[0]).Text);
                var talent = Assert.IsType<TextBlock>(card.TextSections.Children[1]);
                Assert.Equal(2, Runs(talent).Count(r => r.Text == "+5%" && r.FontWeight == FontWeights.Bold &&
                    r.Foreground == card.FindResource("AccentBrush")));
            }
            else
            {
                var rows = card.TraitSections.Children.OfType<DockPanel>().ToArray();
                Assert.Equal(2, rows.Length);
                for (int i = 0; i < rows.Length; i++)
                {
                    var label = Assert.IsType<Border>(rows[i].Children[0]);
                    Assert.Equal(i == 0 ? "普通" : "精锐", Assert.IsType<TextBlock>(label.Child).Text);
                    Assert.Same(card.FindResource(i == 0 ? "NeutralTintBrush" : "EliteTintBrush"), label.Background);
                    var body = Assert.IsType<TextBlock>(rows[i].Children[1]);
                    VerifyTiming(body);
                    Assert.Equal((i == 0 ? op.Normal : op.Elite).Traits[0].TraitDescription,
                        "<获得时>" + string.Concat(Runs(body).Select(r => r.Text)));
                }
            }
            Save(card, Path.Combine(shots, $"{theme}-{night}-{name}.png"));
            for (int i = 1; i <= 2; i++)
            {
                card.Mode.SelectedIndex = i;
                Pump();
                var body = Assert.IsType<TextBlock>(card.TraitSections.Children[1]);
                VerifyTiming(body);
                Assert.Equal((i == 1 ? op.Normal : op.Elite).Traits[0].TraitDescription,
                    "<获得时>" + string.Concat(Runs(body).Select(r => r.Text)));
            }
            pin.Close();
        }
        owner.Close();
    }, $"OperatorTraits-{theme}-{night}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OperatorDetailCardTests_HoverPinCompareAndPersist(bool night) => ui.RunAsync(() =>
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(directory);
        var defaults = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var custom = store.LoadCustomOperatorsAsync().GetAwaiter().GetResult().Single(o => o.Name == "假日威龙陈");
        custom.SetRosterEntry(new(custom.Name, 6, custom.SkillOptions[1].Id));
        var ops = defaults.Where(o => o.Name is "折光" or "风絮" or "盟约·辅助干员").Append(custom).ToList();
        var browse = new OperatorBrowseViewModel { IncludeUnselectedCustom = true };
        browse.LoadOperators(ops);
        var root = Directory.CreateTempSubdirectory("operator-detail-");
        var settings = new SettingsManager(root.FullName);
        var calculator = new CovenantCalculator(ops, [], new Dictionary<string, string>());
        var appearance = new SidebarAppearance { MergeCustomOperatorsInCatalogue = true };
        appearance.DefaultOperatorSkills[custom.Name] = "obsolete";
        var panel = new SidePanelWindow(browse, new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(root.FullName, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(root.FullName, "share")), ops, [], [], settings,
            GameShopTheme.Closure, new() { FreeMovement = true }, appearance: appearance)
        {
            Width = 350, Height = Math.Min(600, SystemParameters.WorkArea.Height), Left = -20000, Top = -20000,
            ShowActivated = false, ShowInTaskbar = false, LoadoutIcons = LoadoutIconIndex.LoadAsync(directory).GetAwaiter().GetResult()
        };
        var shots = Path.Combine(TestOutput.Directory, "operator-details", night ? "night" : "day");
        var context = SynchronizationContext.Current;
        double scale = 1;
        void Pump() => panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        void CheckWidth(OperatorDetailCard detail)
        {
            double width = detail.IsPinned ? 312 : 288;
            Assert.Equal(width, detail.MaxWidth);
            Assert.Equal(width, detail.ActualWidth, 1);
            var pixels = detail.PointToScreen(new Point(detail.ActualWidth, 0)).X - detail.PointToScreen(new Point()).X;
            Assert.InRange(Math.Abs(pixels / VisualTreeHelper.GetDpi(detail).DpiScaleX - width * scale), 0, 1);
        }
        void CheckNarrowWorkArea(OperatorDetailCard detail)
        {
            var dpi = new DpiScale(1.25, 1.25);
            var work = new Size(280 * dpi.DpiScaleX * scale, 1000);
            detail.FitToWorkArea(work, dpi, scale);
            Pump();
            Assert.Equal(238, detail.MaxWidth, 2);
            Assert.InRange(detail.ActualWidth, 237, 239);
        }
        void SaveChoice(OperatorDetailCard detail, Operator op, string id)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(panel.Dispatcher));
            detail.SetDefault.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SynchronizationContext.SetSynchronizationContext(context);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!Equals(detail.SetDefault.Content, "✓ 已默认") && timer.Elapsed.TotalSeconds < 5) Pump();
            Assert.Equal("✓ 已默认", detail.SetDefault.Content);
            Assert.False(detail.SetDefault.IsEnabled);
            var saved = settings.LoadSidebarAppearanceAsync().GetAwaiter().GetResult();
            Assert.Equal(id, saved.DefaultOperatorSkills[op.Name]);
        }
        void Capture(OperatorDetailCard detail, string name)
        {
            Pump();
            detail.UpdateLayout();
            Assert.True(detail.ActualWidth > 0 && detail.ActualHeight > 0);
            var popupRoot = (FrameworkElement)PresentationSource.FromVisual(detail).RootVisual;
            Assert.InRange(popupRoot.ActualWidth, detail.ActualWidth * scale - 1, detail.ActualWidth * scale + 2);
            Save(popupRoot, Path.Combine(shots, name + ".png"));
        }
        OperatorCard Row(string name)
        {
            browse.SearchText = name;
            Pump();
            return Descendants<OperatorCard>(panel.OperatorView).Single(c => c.IsVisible && ((Operator)c.DataContext).Name == name);
        }
        void Hover(OperatorCard row, string name, string expected)
        {
            var tip = OpenRichTip(row.CardBorder);
            try
            {
                Pump();
                var card = Assert.IsType<OperatorDetailCard>(tip.Content);
                Assert.False(card.IsPinned);
                Assert.True(card.ShowPinHint);
                Assert.True(card.PinnedLabel.IsVisible);
                Assert.Equal("单击固定", card.PinnedLabel.Text);
                Assert.Same(card.FindResource("SectionBackgroundBrush"), card.PinBadge.Background);
                Assert.Same(card.FindResource("TextSecondaryBrush"), card.PinnedLabel.Foreground);
                Assert.False(card.CloseButton.IsVisible);
                CheckWidth(card);
                Assert.Equal(!((Operator)row.DataContext).IsCustom, card.TraitBand.IsVisible);
                Assert.Equal(expected, card.SkillName.Text);
                Assert.NotNull(card.SkillIcon.Source);
                Assert.True(card.Hint.IsVisible && !card.Tabs.IsVisible && card.PricePill.IsVisible);
                Capture(card, name);
                CheckNarrowWorkArea(card);
            }
            finally { tip.Close(); Pump(); }
            Assert.Null(tip.Content);
        }
        static void MouseClick(UIElement element, int clickCount = 1)
        {
            foreach (var routed in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
            {
                var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = routed };
                if (clickCount != 1)
                    typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, clickCount);
                element.RaiseEvent(args);
            }
        }
        OperatorDetailCard Pin(OperatorCard row)
        {
            MouseClick(row.NameText);
            Pump();
            var card = Assert.Single(PresentationSource.CurrentSources.Cast<PresentationSource>()
                .Where(s => s.RootVisual != null).SelectMany(s => Descendants<OperatorDetailCard>(s.RootVisual)),
                c => c.IsPinned && c.IsVisible);
            var pinned = Assert.IsType<PinnedDetails>(Window.GetWindow(card));
            Assert.Same(row.CardBorder, pinned.Target);
            Assert.Same(panel, pinned.Owner);
            Assert.False(pinned.Topmost);
            Assert.True(card.IsPinned && card.Mode.IsVisible && card.Tabs.IsVisible);
            Assert.True(card.PinnedLabel.IsVisible && card.CloseButton.IsVisible);
            Assert.Equal("已固定", card.PinnedLabel.Text);
            Assert.Same(card.FindResource("AccentSoftBrush"), card.PinBadge.Background);
            Assert.Same(card.FindResource("AccentBrush"), card.PinnedLabel.Foreground);
            CheckWidth(card);
            Assert.Equal(3, card.Tabs.Items.Count);
            Assert.Equal(1, card.Tabs.SelectedIndex);
            Assert.Same(card.FindResource("EliteBrush"), card.Frame.BorderBrush);
            Assert.Equal(!((Operator)row.DataContext).IsCustom, card.TraitBand.IsVisible);
            return card;
        }
        void Close(OperatorDetailCard card)
        {
            card.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.False(card.IsVisible);
        }

        void CheckSharedTips(Operator op)
        {
            var tracked = (Border)((DataTemplate)panel.TrackingView.FindResource("TrackedCellTemplate")).LoadContent();
            tracked.DataContext = new TrackedCell(op.Name, TrackedCellKind.Final, "", op, [], "");
            var route = (StackPanel)((DataTemplate)panel.PlannerView.FindResource("RouteOperatorTemplate")).LoadContent();
            route.DataContext = new RouteOperatorItem { Operator = op, Name = op.Name, ExtraInfo = "本阶段新加入" };
            panel.OperatorView.Content = new StackPanel { Children = { tracked, route } };
            Pump();

            void Check(HoverDetails tip, FrameworkElement target, string sample, OperatorSkillOption expected,
                Action<OperatorDetailCard>? checkLoadout = null)
            {
                if (!tip.IsOpen) Assert.Same(tip, OpenRichTip(target));
                try
                {
                    Pump();
                    var card = Assert.Single(Descendants<OperatorDetailCard>(tip));
                    Assert.Same(op, card.Frame.DataContext);
                    Assert.False(card.IsPinned || card.ShowPinHint || card.Tabs.IsVisible || card.PinActions.IsVisible);
                    Assert.Equal(Visibility.Collapsed, card.HintRow.Visibility);
                    Assert.True(card.TraitBand.IsVisible && card.PricePill.IsVisible && card.SkillIcon.IsVisible);
                    Assert.Equal(expected.Normal.Name, card.SkillName.Text);
                    Assert.Same(LocalPathToImageConverter.LoadCached(panel.LoadoutIcons!.Skills[expected.Id].IconPath), card.SkillIcon.Source);
                    CheckWidth(card);
                    if (checkLoadout == null)
                        Assert.False(card.SkillBadge.IsVisible || card.ModuleSection.IsVisible || card.EquipmentSection.IsVisible);
                    else checkLoadout(card);
                    tip.BeginAnimation(UIElement.OpacityProperty, null);
                    Capture(card, sample);
                }
                finally
                {
                    tip.Close();
                    Pump();
                }
            }

            var choices = op.Details!.Skills!;
            Check((HoverDetails)tracked.ToolTip, tracked, "tracking", choices[0]);
            Check((HoverDetails)route.ToolTip, route, "planner", choices[0]);
            var guide = (HoverDetails)panel.SklandView.FindResource("GuideDetailsTip");
            var module = Assert.Single(op.Details.Modules);
            guide.Open(tracked, new OperatorHoverContext(op, choices[1].Id, module.Id, null, [], true),
                (DataTemplate)panel.SklandView.FindResource("GuideOperatorDetails"));
            Check(guide, tracked, "guide", choices[1], card =>
            {
                Assert.True(card.SkillBadge.IsVisible && card.ModuleIcon.IsVisible);
                Assert.Equal("攻略携带", card.SkillBadgeText.Text);
                Assert.Equal("攻略模组", card.ModuleBadgeText.Text);
                Assert.Equal(module.TypeName, card.ModuleCode.Text);
                Assert.Equal(module.Name, card.ModuleName.Text);
                Assert.False(card.EquipmentSection.IsVisible);
            });
            var history = (HoverDetails)panel.HistoryView.FindResource("HistoryDetailTip");
            var template = (DataTemplate)panel.HistoryView.FindResource("HistoryOperatorDetails");
            foreach (double factor in new[] { 0.75, 1, 1.25, 1.5 })
            {
                panel.Appearance.ScaleOverrides[UiScaleTarget.Codex] = scale = factor;
                history.Open(tracked, new OperatorHoverContext(op, "unknown", "unknown", null, [], false), template);
                Check(history, tracked, $"history-{factor * 100}", choices[0]);
            }
            panel.Appearance.ScaleOverrides[UiScaleTarget.Codex] = scale = 1;
            history.Open(tracked, new OperatorHoverContext(op, null, "uniequip_001_chen3", null, [], false), template);
            Check(history, tracked, "history-initial", choices[0], card =>
            {
                Assert.True(card.ModuleSection.IsVisible);
                Assert.Equal("初始模组", card.ModuleName.Text);
            });
            history.Open(tracked, new OperatorHoverContext(op, null, "unknown", "旧模组", [], false), template);
            Check(history, tracked, "history-name-only", choices[0], card =>
            {
                Assert.True(card.ModuleSection.IsVisible);
                Assert.Equal("旧模组", card.ModuleName.Text);
                Assert.False(card.SkillBadge.IsVisible || card.ModuleIcon.IsVisible || card.ModuleText.IsVisible);
            });
            panel.Appearance.DefaultOperatorSkills[op.Name] = choices[1].Id;
            Check((HoverDetails)tracked.ToolTip, tracked, "tracking-updated", choices[1]);
        }

        try
        {
            panel.Show();
            panel.MainTabs.SelectedItem = panel.CodexTab;
            Pump();
            ThemeManager.Apply(GameShopTheme.Closure, night);
            var row = Row("折光");
            var op = (Operator)row.DataContext;
            Hover(row, "hover", "热处理变色");
            appearance.DefaultOperatorSkills[op.Name] = "obsolete";
            MouseClick(row.TrackButton);
            Assert.DoesNotContain(PresentationSource.CurrentSources.Cast<PresentationSource>(), s =>
                s.RootVisual != null && Descendants<OperatorDetailCard>(s.RootVisual).Any(c => c.IsPinned && c.IsVisible));
            var detail = Pin(row);
            Capture(detail, "trait");
            Assert.Equal(1, detail.SkillPicker.SelectedIndex);
            Assert.Equal("热处理变色", detail.SkillName.Text);
            Assert.False(detail.SetDefault.IsEnabled);
            Assert.True(Assert.Single(Descendants<Ellipse>((ListBoxItem)detail.SkillPicker.Items[1])).IsVisible);
            Assert.Equal("持续叠加", ((TextBlock)detail.TraitSections.Children[0]).Text);
            Assert.Contains(Descendants<TextBlock>(detail.TraitSections).SelectMany(t => t.Inlines.OfType<Run>()),
                r => r.Text == "(+6)");
            var traitRuns = ((TextBlock)detail.TraitSections.Children[1]).Inlines.OfType<Run>().ToArray();
            Assert.Equal(FontWeights.Normal, traitRuns.Single(r => r.Text == "+3").FontWeight);
            Assert.Same(detail.FindResource("AccentBrush"), traitRuns.Single(r => r.Text == "【精准】").Foreground);
            detail.Mode.SelectedIndex = 1;
            Assert.Equal("+3", Assert.IsType<Run>(((TextBlock)detail.TraitSections.Children[1]).Inlines.LastInline).Text);
            detail.Mode.SelectedIndex = 2;
            Assert.Equal("+6", Assert.IsType<Run>(((TextBlock)detail.TraitSections.Children[1]).Inlines.LastInline).Text);
            detail.Mode.SelectedIndex = 0;
            detail.Tabs.SelectedIndex = 0;
            Capture(detail, "talent");
            Assert.True(detail.TraitBand.IsVisible);
            Assert.Equal(2, detail.TextSections.Children.Count);
            Assert.Equal("预先告知", ((TextBlock)detail.TextSections.Children[0]).Text);
            Assert.Empty(Descendants<Image>(detail.Tabs));
            Assert.Empty(Descendants<Image>(detail.TraitBand));
            Assert.Empty(Descendants<Image>(detail.TextSections));
            detail.Tabs.SelectedIndex = 2;
            Capture(detail, "single-module");
            Assert.False(detail.ModulePicker.IsVisible);
            Assert.True(detail.ModuleIcon.IsVisible);
            Assert.Equal(26, detail.ModuleIcon.ActualWidth);
            Assert.Same(LocalPathToImageConverter.LoadCached(panel.LoadoutIcons!.Modules[op.Details!.Modules.Single().Id].IconPath),
                detail.ModuleIcon.Source);
            detail.Tabs.SelectedIndex = 1;
            detail.SkillPicker.SelectedIndex = 0;
            SaveChoice(detail, op, op.Details!.Skills![0].Id);
            Assert.Equal("热处理变色", op.Normal.Skill!.Name);
            Close(detail);
            Hover(row, "override", "镭射穿凿");

            detail = Pin(Row("盟约·辅助干员"));
            Capture(detail, "single-skill");
            Assert.True(detail.SkillIcon.IsVisible && !detail.SkillPicker.IsVisible && !detail.SetDefault.IsVisible);
            Assert.NotNull(detail.SkillIcon.Source);
            detail.Tabs.SelectedIndex = 2;
            Capture(detail, "missing-module-icon");
            Assert.Equal(Visibility.Collapsed, detail.ModuleIcon.Visibility);
            Assert.Contains("盟约·辅助干员证章", detail.ModuleName.Text);
            detail.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(detail),
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Pump();
            Assert.False(detail.IsVisible);

            detail = Pin(Row("风絮"));
            detail.Tabs.SelectedIndex = 2;
            Capture(detail, "empty-module");
            Assert.True(detail.TraitBand.IsVisible);
            Assert.Equal("暂无模组", ((TextBlock)detail.TextSections.Children[0]).Text);
            Close(detail);

            row = Row(custom.Name);
            Hover(row, "custom-hover", custom.SkillOptions[0].Normal.Name);
            detail = Pin(row);
            Capture(detail, "multi-skill");
            Assert.True(detail.SkillPicker.IsVisible && !detail.SkillIcon.IsVisible);
            Assert.False(detail.SetDefault.IsEnabled);
            Assert.Equal(custom.SkillOptions.Count, Descendants<Image>(detail.SkillPicker).Count(image => image.Source != null));
            foreach (ListBoxItem item in detail.SkillPicker.Items)
            {
                var label = Assert.Single(Descendants<TextBlock>(item));
                Assert.Equal("一二三"[detail.SkillPicker.Items.IndexOf(item)] + "技能", label.Text);
                Assert.Same(item.FindResource(item.IsSelected ? "TextPrimaryBrush" : "TextSecondaryBrush"), label.Foreground);
            }
            detail.SkillPicker.SelectedIndex = 2;
            Assert.True(detail.SetDefault.IsEnabled);
            Assert.Equal(custom.SkillOptions[2].Normal.Name, detail.SkillName.Text);
            Capture(detail, "skill-choice");
            SaveChoice(detail, custom, custom.SkillOptions[2].Id);
            Assert.Equal(custom.SkillOptions[1].Id, custom.RosterEntry!.SkillId);
            Capture(detail, "skill-saved");
            detail.Tabs.SelectedIndex = 2;
            detail.ModulePicker.SelectedIndex = 1;
            detail.ModulePicker.UnselectAll();
            Assert.Equal(1, detail.ModulePicker.SelectedIndex);
            Capture(detail, "modules");
            Assert.Contains("Lv.3", detail.ModuleText.Text);
            Assert.False(detail.ModuleIcon.IsVisible);
            Assert.Null(detail.ModuleIcon.Source);
            var images = Descendants<Image>(detail.ModulePicker).ToArray();
            Assert.Equal(custom.Details!.Modules.Count, images.Length);
            for (int i = 0; i < images.Length; i++)
            {
                var item = (ListBoxItem)detail.ModulePicker.Items[i];
                var label = Assert.Single(Descendants<TextBlock>(item));
                Assert.Equal(custom.Details.Modules[i].TypeName, label.Text);
                Assert.Same(item.FindResource(item.IsSelected ? "TextPrimaryBrush" : "TextSecondaryBrush"), label.Foreground);
                Assert.Equal(22, images[i].ActualWidth);
                Assert.Same(LocalPathToImageConverter.LoadCached(panel.LoadoutIcons.Modules[custom.Details.Modules[i].Id].IconPath), images[i].Source);
            }
            Close(detail);
            Hover(row, "updated-hover", custom.SkillOptions[2].Normal.Name);
            var wasTracked = row.IsTracked;
            int toggles = 0;
            row.TrackingToggled += (_, _) => toggles++;
            detail = Pin(row);
            MouseClick(row.CardBorder, 2);
            Pump();
            Assert.Equal(0, toggles);
            Assert.Equal(wasTracked, row.IsTracked);
            Assert.True(detail.IsVisible);
            MouseClick(row.CardBorder);
            Pump();
            Assert.False(detail.IsVisible);
            Assert.Equal(0, toggles);
            row.TrackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, toggles);
            Assert.NotEqual(wasTracked, row.IsTracked);
            row.TrackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, toggles);
            Assert.Equal(wasTracked, row.IsTracked);

            detail = Pin(row);
            detail.MaxHeight = 230;
            Capture(detail, "short-viewport");
            Assert.True(detail.BodyScroll.ScrollableHeight > 0);
            detail.BodyScroll.ScrollToEnd();
            Capture(detail, "short-viewport-end");
            Assert.True(detail.BodyScroll.VerticalOffset > 0);
            browse.SearchText = "折光";
            Pump();
            Assert.False(detail.IsVisible);
            foreach (double factor in new[] { 0.75, 1, 1.25, 1.5 })
            {
                scale = factor;
                panel.Appearance.ScaleOverrides[UiScaleTarget.Codex] = scale;
                row = Row("折光");
                Hover(row, $"hover-{factor * 100}", "镭射穿凿");
                detail = Pin(row);
                Capture(detail, $"pinned-{factor * 100}");
                CheckNarrowWorkArea(detail);
                Capture(detail, $"narrow-{factor * 100}");
                Close(detail);
            }
            panel.Appearance.ScaleOverrides[UiScaleTarget.Codex] = scale = 1;
            CheckSharedTips(op);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
            panel.Close();
            root.Delete(true);
        }
    }, $"OperatorDetailCardTests-{night}");
}
