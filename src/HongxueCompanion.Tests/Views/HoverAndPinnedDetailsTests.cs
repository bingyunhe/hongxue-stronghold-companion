using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    private sealed class DetailsOwner : Window
    {
        public void LoseActivation() => OnDeactivated(EventArgs.Empty);
    }

    private static HoverDetails OpenRichTip(IInputElement target)
    {
        var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
            BindingFlags.NonPublic | BindingFlags.Instance, null, [true], null)!;
        target.RaiseEvent(opening);
        Assert.True(opening.Handled);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var tip = Assert.IsType<HoverDetails>(ToolTipService.GetToolTip((DependencyObject)target));
        Assert.True(tip.IsOpen);
        return tip;
    }

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task HoverAndPinnedDetailsTests_ReferenceCards(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var shots = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "reference-cards"));
        var host = new DetailsOwner { Width = 350, Height = 520, Left = -20000, Top = -20000,
            FontWeight = FontWeights.Bold, ShowInTaskbar = false, ShowActivated = false };
        void Pump() => host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var allStrategies = store.LoadStrategiesAsync().GetAwaiter().GetResult();
        host.Show();
        ReferenceCatalogueView StrategyView(Strategy item)
        {
            var view = new ReferenceCatalogueView();
            var ready = view.SetStrategiesAsync([item]);
            host.Content = view;
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (!ready.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(10)) Pump();
            Assert.True(ready.IsCompleted);
            ready.GetAwaiter().GetResult();
            return view;
        }

        Button Open(ReferenceCatalogueView view, int index = 0)
        {
            host.Content = view;
            Pump();
            var button = Descendants<Button>(view.Entries).First(b => b.DataContext == view.Entries.Items[index]);
            button.FontWeight = FontWeights.Bold;
            button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            Pump();
            Assert.Equal(FontWeights.Normal, HoverDetails.Current!.FontWeight);
            Assert.Equal(288, view.DetailsCard.ActualWidth, 1);
            Assert.True(view.PinnedLabel.IsVisible);
            Assert.Equal("单击固定", view.PinnedLabel.Text);
            return button;
        }

        var strategy = allStrategies.Single(s => s.Name == "自发制造");
        var strategies = StrategyView(strategy);
        var portrait = Open(strategies);
        portrait.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal(FontWeights.Normal, PinnedDetails.Current!.FontWeight);
        Assert.Equal("已固定", strategies.PinnedLabel.Text);
        Assert.Same(strategies.FindResource("AccentSoftBrush"), strategies.PinBadge.Background);
        var texts = Descendants<TextBlock>(strategies.StrategyMetadata).Where(t => t.IsVisible).ToArray();
        Assert.Contains(texts, t => t.Text == "被动效果");
        Assert.Contains(texts, t => t.Text == "进阶 · 在场6名不同【维多利亚】干员");
        Assert.Contains(texts, t => t.Text == "解锁条件");
        var blocks = TooltipTextFormatter.SplitStrategy(strategy.Description);
        Assert.Contains(texts, t => TooltipText.GetText(t) == blocks.Effects.Single().Text && t.FontWeight == FontWeights.Normal);
        Assert.Contains(texts, t => TooltipText.GetText(t) == blocks.UpgradeBody && t.FontWeight == FontWeights.Normal);
        Save(strategies.DetailsCard, Path.Combine(shots.FullName, $"{theme}-{night}-strategy.png"));
        strategies.CloseDetails();

        var bounties = new ReferenceCatalogueView();
        var variants = CodexBounty.Load().Where(b => b.Title == "法术大师A2").OrderByDescending(b => b.Tag == "普通悬赏").ToArray();
        bounties.SetBounties(variants);
        Open(bounties);
        Assert.Equal("共 3 条悬赏变体", bounties.BountyCount.Text);
        Assert.True(bounties.BountyCount.IsVisible);
        Assert.Equal(Visibility.Collapsed, bounties.StrategyMetadata.Visibility);
        Assert.Equal(Visibility.Collapsed, bounties.BossDetailsHost.Visibility);
        var variantsTop = bounties.BountyVariants.TranslatePoint(new Point(), bounties.EnemyDivider).Y;
        Assert.InRange(variantsTop - bounties.EnemyDivider.ActualHeight, 8, 10);
        var labels = Descendants<TextBlock>(bounties.BountyVariants).Where(t => t.IsVisible).ToArray();
        string[] order = ["普通悬赏", "悬赏·飞行I", "多轮战术特训"];
        Assert.Equal(order, bounties.BountyVariants.Items.Cast<CodexBounty>().Select(b => b.Tag));
        Assert.Same(variants[0], Assert.Single(labels, t => t.Text == "当前").DataContext);
        foreach (var variant in variants)
        {
            Assert.Contains(labels, t => t.Text == variant.RewardText);
            var body = Assert.Single(labels, t => TooltipText.GetBounty(t) == variant.Text);
            Assert.Equal(FontWeights.Normal, body.FontWeight);
            Assert.Contains(body.Inlines.OfType<Run>(), r => r.Text.Contains("法术大师A2") && r.FontWeight == FontWeights.Normal);
            Assert.Equal(variant.Text, string.Concat(body.Inlines.OfType<Run>().Select(r => r.Text)));
        }
        Save(bounties.DetailsCard, Path.Combine(shots.FullName, $"{theme}-{night}-bounty.png"));
        Open(bounties, 1);
        Assert.Equal(order, bounties.BountyVariants.Items.Cast<CodexBounty>().Select(b => b.Tag));
        var current = Assert.Single(Descendants<TextBlock>(bounties.BountyVariants), t => t.IsVisible && t.Text == "当前");
        Assert.Same(variants[1], current.DataContext);
        bool inspect = theme == GameShopTheme.Closure && !night || theme == GameShopTheme.Terminal && night;
        if (inspect) Save(bounties.DetailsCard, Path.Combine(shots.FullName, $"{theme}-{night}-bounty-switched.png"));
        bounties.CloseDetails();

        if (inspect)
        {
            foreach (var name in new[] { "元核孽生者", "“萨科塔之眼”" })
            {
                var view = new ReferenceCatalogueView();
                var target = CodexBounty.Load().Single(b => b.Title == name);
                view.SetBounties([target]);
                Open(view);
                string[] tags = name == "元核孽生者" ? ["近战物理攻击"] : ["飞行单位", "远程物理攻击"];
                Assert.Equal(tags, view.MechanismTags.Items.Cast<string>());
                var descriptions = Descendants<TextBlock>(view.MechanismDescriptions).Where(t => TooltipText.GetTerms(t) != null).ToArray();
                Assert.Equal(2, descriptions.Length);
                Assert.Equal(descriptions[0].ActualWidth, descriptions[1].ActualWidth);
                Assert.All(descriptions, t => Assert.True(t.ActualWidth > 230 && t.TextWrapping == TextWrapping.Wrap));
                if (name == "元核孽生者")
                {
                    var term = Assert.Single(descriptions[1].Inlines.OfType<InlineUIContainer>());
                    Assert.Equal("赘生甲壳", Assert.IsType<TextBlock>(Assert.IsType<Border>(term.Child).Child).Text);
                }
                Save(view.DetailsCard, Path.Combine(shots.FullName, $"{theme}-{night}-{name}.png"));
                view.CloseDetails();
            }

            foreach (var name in new[] { "幻画为真", "猎人战法" })
            {
                var view = StrategyView(allStrategies.Single(s => s.Name == name));
                Open(view);
                var visible = Descendants<TextBlock>(view.StrategyMetadata).Where(t => t.IsVisible).Select(t => t.Text).ToArray();
                Assert.Contains(name == "幻画为真" ? "拖拽使用" : "点击使用", visible);
                Assert.Contains(name == "幻画为真" ? "消耗 0" : "消耗 1", visible);
                Assert.Contains(name == "幻画为真" ? "每场模拟限1次" : "局内解锁 · 调度中心等级达到4级解锁", visible);
                Save(view.DetailsCard, Path.Combine(shots.FullName, $"{theme}-{night}-{name}.png"));
                view.CloseDetails();
            }
        }

        var noReward = new ReferenceCatalogueView();
        noReward.SetBounties([CodexBounty.Load().Single(b => b.Amount == 0)]);
        Open(noReward);
        Assert.DoesNotContain(Descendants<ContentControl>(noReward.BountyVariants), c => c.Name == "Reward" && c.IsVisible);
        noReward.CloseDetails();
        host.Close();
    }, $"ReferenceCards-{theme}-{night}");

    [Fact]
    public Task HoverAndPinnedDetailsTests_ReferenceScroll() => ui.RunAsync(() =>
    {
        var host = new DetailsOwner { Width = 350, Height = 520, Left = -20000, Top = -20000,
            ShowInTaskbar = false, ShowActivated = false };
        void Pump() => host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var strategies = new ReferenceCatalogueView();
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var sample = data.LoadStrategiesAsync().GetAwaiter().GetResult().First();
        sample.Description = string.Concat(Enumerable.Repeat("策略长文本滚动验证。", 100));
        var ready = strategies.SetStrategiesAsync([sample]);
        host.Content = strategies;
        host.Show();
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!ready.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(10)) Pump();
        Assert.True(ready.IsCompleted);
        ready.GetAwaiter().GetResult();
        var bounties = new ReferenceCatalogueView();
        var variants = CodexBounty.Load().GroupBy(b => b.Title).MaxBy(g => g.Count())!.ToArray();
        bounties.SetBounties(variants);
        foreach (var view in new[] { strategies, bounties })
        {
            host.Content = view;
            Pump();
            var button = Descendants<Button>(view.Entries).First(b => b.DataContext == view.Entries.Items[0]);
            button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            Pump();
            var tip = Assert.IsType<HoverDetails>(HoverDetails.Current);
            var scroll = view == strategies
                ? (ScrollViewer)view.StrategyMetadata.ContentTemplate.FindName("StrategyScroll", view.StrategyMetadata)
                : view.DetailsScroll;
            if (view == bounties)
            {
                Assert.Equal(variants.Length, view.BountyVariants.Items.Count);
                scroll.MaxHeight = 100;
                Pump();
            }
            scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
            Pump();
            Assert.True(scroll.VerticalOffset > 0);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.False(tip.IsOpen);
            Assert.Equal(0, scroll.VerticalOffset);
            Assert.Same(host, PinnedDetails.Current?.Owner);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(view.DetailsOpen);
            Assert.Null(PinnedDetails.Current);
        }
        var last = Descendants<Button>(bounties.Entries).First(b => b.DataContext == bounties.Entries.Items[0]);
        last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.NotNull(PinnedDetails.Current);
        host.Close();
        Assert.Null(PinnedDetails.Current);
    }, nameof(HoverAndPinnedDetailsTests_ReferenceScroll));

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task HoverAndPinnedDetailsTests_Lifecycle(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(data);
        var ops = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var op = ops.Single(o => o.Name == "折光");
        var bosses = new BossDataService();
        bosses.LoadAsync(data).GetAwaiter().GetResult();
        var shots = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "hover-pinned", theme.ToString()));
        var area = SystemParameters.WorkArea;
        var host = new DetailsOwner
        {
            Width = 320, Height = Math.Min(540, area.Height), ShowInTaskbar = false, ShowActivated = false,
            Left = area.Left + 20, Top = area.Top + 20, Opacity = 0, IsHitTestVisible = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize
        };
        void Pump() => host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        void Delay()
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        void Wheel(UIElement target)
        {
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            target.RaiseEvent(args);
            Pump();
            Assert.True(args.Handled);
        }
        void CheckSide(FrameworkElement details)
        {
            Pump();
            var left = details.PointToScreen(new Point()).X;
            var right = host.PointToScreen(new Point(host.ActualWidth, 0)).X;
            Assert.InRange(Math.Abs(left - right - 8 * VisualTreeHelper.GetDpi(host).DpiScaleX), 0, 2);
        }
        void Capture(FrameworkElement details, string name)
        {
            CheckSide(details);
            Save(details, Path.Combine(shots.FullName, name + ".png"));
        }
        static void MouseEvent(IInputElement target, RoutedEvent ev) =>
            target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = ev });
        void ClickCard(OperatorCard card)
        {
            foreach (var ev in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
                card.CardBorder.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = ev });
            Pump();
        }
        var planner = new LineupPlannerView();
        var route = (StackPanel)((DataTemplate)planner.FindResource("RouteOperatorTemplate")).LoadContent();
        route.DataContext = new RouteOperatorItem { Operator = op, Name = op.Name, ExtraInfo = "本阶段新加入" };
        var tile = (Border)((DataTemplate)planner.FindResource("CovenantTileTemplate")).LoadContent();
        var info = store.LoadCovenantsAsync().GetAwaiter().GetResult().Covenants.Single(c => c.Name == "乌萨斯");
        var item = new PlannerCovenantItem(info, (_, _) => { }, false)
        {
            Members = ops.Where(o => o.CoreCovenants.Contains(info.Name)).Select(o =>
                new PlannerCovenantMember(o.Name, o.IconPath, o.Tier, false, o)).ToList()
        };
        tile.DataContext = item;
        var inline = new TextBlock();
        PanelToolTip.AppendNames(inline, ["乌萨斯"], "");
        var run = Assert.IsType<Run>(inline.Inlines.FirstInline);
        var row = new OperatorCard { DataContext = op };
        var page = new StackPanel { Children = { inline, tile, route, row } };
        Assert.Null(PinnedDetails.Open(row, new Border()));
        host.Content = page;
        var enabled = PanelToolTip.Enabled;
        var right = PanelToolTip.PreferRight;
        try
        {
            PanelToolTip.SetPreferences(true, true);
            host.Show();
            Pump();
            var tip = OpenRichTip(run);
            Assert.Same(inline, tip.PlacementTarget);
            Assert.Equal("乌萨斯", tip.Content);
            // The host already ignores desktop hits. The popup has a separate visual tree.
            var hitTest = tip.IsHitTestVisible;
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timeout.Tick += (_, _) => frame.Continue = false;
            bool closed = false;
            void OnClosed(object? sender, EventArgs e)
            {
                closed = true;
                frame.Continue = false;
            }
            try
            {
                tip.IsHitTestVisible = false;
                MouseEvent(run, Mouse.MouseLeaveEvent);
                Assert.True(tip.IsOpen);
                MouseEvent(tip, Mouse.MouseEnterEvent);
                Delay();
                Assert.True(tip.IsOpen);
                tip.Closed += OnClosed;
                MouseEvent(tip, Mouse.MouseLeaveEvent);
                Assert.True(tip.IsOpen);
                timeout.Start();
                Dispatcher.PushFrame(frame);
                Assert.True(closed, $"Timed out waiting for Closed. IsMouseOver: run={run.IsMouseOver}, tip={tip.IsMouseOver}");
                Assert.False(tip.IsOpen);
            }
            finally
            {
                timeout.Stop();
                tip.Closed -= OnClosed;
                tip.IsHitTestVisible = hitTest;
            }
            tip = OpenRichTip(route);
            Assert.Contains(Descendants<TextBlock>(tip), t => t.IsVisible && t.Text == "本阶段新加入");
            Capture(tip, "planner-operator");
            host.LoseActivation();
            Assert.False(tip.IsOpen);
            tip = OpenRichTip(tile);
            Capture(tip, "planner-covenant");
            var scroll = Descendants<ScrollViewer>(tip).First();
            scroll.MaxHeight = 100;
            Pump();
            Wheel(tip);
            Assert.True(scroll.VerticalOffset > 0);
            page.Visibility = Visibility.Collapsed;
            Assert.False(tip.IsOpen);
            page.Visibility = Visibility.Visible;
            Pump();
            tip = OpenRichTip(run);
            PanelToolTip.SetPreferences(false, true);
            Assert.False(tip.IsOpen);
            PanelToolTip.SetPreferences(true, true);
            tip = OpenRichTip(row.CardBorder);
            ClickCard(row);
            Assert.False(tip.IsOpen);
            var pin = Assert.IsType<PinnedDetails>(PinnedDetails.Current);
            Assert.Same(host, pin.Owner);
            Assert.False(pin.Topmost || pin.ShowActivated || pin.ShowInTaskbar);
            Assert.True(pin.AllowsTransparency);
            Capture((FrameworkElement)pin.Content, "operator");
            host.LoseActivation();
            Assert.True(pin.IsVisible);
            var previousTop = pin.PointToScreen(new Point()).Y;
            host.Top += 15;
            Pump();
            Assert.InRange(Math.Abs(pin.PointToScreen(new Point()).Y - previousTop - 15 * VisualTreeHelper.GetDpi(host).DpiScaleY), 0, 2);
            host.Left += 28;
            CheckSide(pin);
            host.Width += 24;
            CheckSide(pin);
            var pinnedCard = Assert.Single(Descendants<OperatorDetailCard>(pin));
            pinnedCard.Tabs.SelectedIndex = 0;
            CheckSide(pin);
            host.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host),
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.False(pin.IsVisible);
            ClickCard(row);
            ClickCard(row);
            Assert.Null(PinnedDetails.Current);
            ClickCard(row);
            page.Visibility = Visibility.Collapsed;
            Assert.Null(PinnedDetails.Current);

            var view = new ReferenceCatalogueView();
            view.SetBosses([bosses.Lookup("假想敌：胄")!, bosses.Bosses.First(b => b.Name != "假想敌：胄")], new EnemyViewModel());
            host.Content = view;
            Pump();
            var buttons = Descendants<Button>(view.Entries).Where(b => view.Entries.Items.Contains(b.DataContext)).ToArray();
            var boss = buttons[0];
            MouseEvent(boss, Mouse.MouseEnterEvent);
            Pump();
            tip = Assert.IsType<HoverDetails>(HoverDetails.Current);
            var body = (ScrollViewer)view.BossDetailsHost.ContentTemplate.FindName("BossDetailsScroll", view.BossDetailsHost);
            Wheel(tip);
            Assert.True(body.VerticalOffset > 0);
            boss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.False(tip.IsOpen);
            pin = Assert.IsType<PinnedDetails>(Window.GetWindow(view.DetailsCard));
            Assert.Same(host, pin.Owner);
            Assert.Equal("已固定", view.PinnedLabel.Text);
            var pinnedBody = (ScrollViewer)view.BossDetailsHost.ContentTemplate.FindName("BossDetailsScroll", view.BossDetailsHost);
            Assert.Equal(0, pinnedBody.VerticalOffset);
            Assert.True(pinnedBody.ActualHeight > 200);
            Capture((FrameworkElement)pin.Content, "boss");
            Wheel(pin);
            Assert.True(pinnedBody.VerticalOffset > 0);
            pinnedBody.ScrollToBottom();
            Pump();
            Assert.True(Assert.Single(Descendants<BossHealthView>(pin)).IsVisible);
            buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.False(pin.IsVisible);
            Assert.Same(buttons[1], PinnedDetails.Current?.Target);
            Assert.Equal(0, ((ScrollViewer)view.BossDetailsHost.ContentTemplate.FindName("BossDetailsScroll", view.BossDetailsHost)).VerticalOffset);
            host.WindowState = WindowState.Minimized;
            Pump();
            Assert.Null(PinnedDetails.Current);
        }
        finally
        {
            host.Close();
            PanelToolTip.SetPreferences(enabled, right);
        }
    }, $"HoverAndPinnedDetails-{theme}");
}
