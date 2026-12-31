using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class LineupFeatureTests(WpfTestHost ui)
{
    [Fact]
    public Task LineupCardsPreferFinalOperatorsAndPreviewOtherStagesWhenEmpty() => ui.RunAsync(() =>
    {
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var vm = new LineupViewModel(new LineupStore(Path.Combine(TestOutput.Directory, "preview"), calculator.EquipmentRules), calculator);
        var lineup = new Lineup { Name = "仅有前期", EarlySlots = [new() { OperatorName = "角峰" }] };
        vm.LoadLineups([lineup]);
        var view = new LineupListView { DataContext = vm };
        var host = new Window { Content = view, Width = 376, Height = 520, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
        try
        {
            host.Show();
            Pump();
            Assert.Contains(Descendants<TextBlock>(view.LineupItems), t => t.IsVisible && t.Text == "1 人");
            Assert.Equal("角峰", Assert.Single(Descendants<Avatar>(view.LineupItems), a => a.IsVisible).Text);
            Assert.Empty(lineup.Slots);
        }
        finally { host.Close(); }

        lineup.Slots = [new() { OperatorName = " " }];
        lineup.EditorStages = [new() { Slots = [new() { OperatorName = "蓝毒" }, new() { OperatorName = "角峰" }] }];
        lineup.MidSlots = [new() { OperatorName = "阿米娅" }];
        lineup.SupportSlots = [new() { OperatorName = "蓝毒" }, new() { OperatorName = "鸿雪" }];
        lineup.SklandGuide = new() { Stages = [new() { Slots = [new() { OperatorName = "铃兰" }] }] };
        var card = LineupCardItem.From(lineup, null, vm, false, false);
        Assert.Equal("5 人", card.SizeText);
        Assert.Equal(["蓝毒", "角峰", "阿米娅", "鸿雪", "铃兰"], card.Avatars.Select(a => a.Name));
        lineup.Slots.Add(new() { OperatorName = "杰克" });
        card = LineupCardItem.From(lineup, null, vm, false, false);
        Assert.Equal("1 人", card.SizeText);
        Assert.Equal("杰克", Assert.Single(card.Avatars).Name);
    }, nameof(LineupCardsPreferFinalOperatorsAndPreviewOtherStagesWhenEmpty));

    [Fact]
    public Task StrategyLimitsCombineWithSearchAndKind() => ui.RunAsync(() =>
    {
        var dialog = new StrategyPickerWindow([
            new() { Id = "A", Name = "先锋甲", Description = "被动效果，第3回合解锁" },
            new() { Id = "B", Name = "先锋乙", Description = "每回合限1次" },
            new() { Id = "C", Name = "术师", Description = "每场模拟限2次" },
            new() { Id = "D", Name = "先锋丙", Description = "每回合限1次，每场模拟限3次" },
            new() { Id = "E", Name = "先锋丁", Description = "每回合获得1点" }
        ], []);
        string Results() => string.Concat(dialog.ItemsList.Items.Cast<StrategyPickRow>().Select(r => r.Id));
        Assert.Equal("ABCDE", Results());
        dialog.RoundUnlock.IsChecked = true;
        Assert.Equal("A", Results());
        dialog.RoundLimit.IsChecked = true;
        Assert.Equal("ABD", Results());
        dialog.RoundUnlock.IsChecked = false;
        Assert.Equal("BD", Results());
        dialog.MatchLimit.IsChecked = true;
        Assert.Equal("BCD", Results());
        dialog.RoundLimit.IsChecked = false;
        Assert.Equal("CD", Results());
        dialog.RoundUnlock.IsChecked = true;
        Assert.Equal("ACD", Results());
        dialog.RoundLimit.IsChecked = true;
        Assert.Equal("ABCD", Results());
        dialog.SearchBox.Text = "先锋";
        dialog.KindList.SelectedIndex = 2;
        Assert.Equal("BD", Results());
        dialog.KindList.SelectedIndex = 1;
        Assert.Equal("A", Results());
        dialog.RoundUnlock.IsChecked = false;
        Assert.Empty(dialog.ItemsList.Items);
        Assert.Equal(Visibility.Visible, dialog.EmptyHint.Visibility);
        dialog.Close();
    }, nameof(StrategyLimitsCombineWithSearchAndKind));

    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    public Task LineupPickers(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = data.LoadOperatorsAsync().GetAwaiter().GetResult();
        var (covenants, map) = data.LoadCovenantsAsync().GetAwaiter().GetResult();
        var calculator = new CovenantCalculator(operators, covenants, map);
        var vm = new LineupEditorViewModel(new Lineup
        {
            Slots = [new() { OperatorName = "角峰" }],
            TargetCovenants = [new() { Name = "谢拉格", Tier = 2 }]
        }, operators, [], calculator);
        var scrollStyle = Application.Current.FindResource("SidePanelScrollViewer");
        void Show(Window window)
        {
            window.Width = Math.Min(window.Width, 800);
            window.Height = Math.Min(window.Height, 600);
            window.ShowActivated = window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = -20000;
            window.Show();
            Pump();
        }
        void Capture(Window window) => Save((FrameworkElement)window.Content, $"{theme}-{night}-{window.GetType().Name}");
        static void AssertFits(TextBlock text)
        {
            var probe = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily, FontWeight = text.FontWeight };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(text.ActualWidth >= probe.DesiredSize.Width - 0.5, $"{text.Text}: {text.ActualWidth} < {probe.DesiredSize.Width}");
        }
        ScrollViewer ListScroll(ListBox list)
        {
            var scroll = Assert.IsType<ScrollViewer>(list.Template.FindName("PART_ScrollViewer", list));
            Assert.Same(scrollStyle, scroll.Style);
            Assert.True(scroll.ScrollableHeight > 0);
            return scroll;
        }

        var context = new OperatorPickerContext("后期 · 第 2 位", "", new HashSet<string> { "角峰" },
            vm.CountsWith(1, ""), name => vm.CountsWith(1, name), vm.TargetStates, vm.AllCovenants);
        var picker = new OperatorPickerWindow(operators, "", new HashSet<string>(), context);
        Show(picker);
        Assert.Same(scrollStyle, picker.FilterScroll.Style);
        var list = picker.OperatorsList;
        var scroll = ListScroll(list);
        Assert.True(scroll.CanContentScroll && VirtualizingPanel.GetIsVirtualizing(list));
        var op = operators.Single(o => o.Name == "角峰");
        list.ScrollIntoView(op);
        Pump();
        var disabled = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(op));
        Assert.False(disabled.IsEnabled);
        var texts = Descendants<TextBlock>(disabled).ToArray();
        Assert.Equal(Visibility.Collapsed, texts.Single(t => t.Name == "effect").Visibility);
        Assert.Equal("已在阵容", texts.Single(t => t.Name == "unavailableReason" && t.IsVisible).Text);
        Assert.Contains(Descendants<TextBlock>(list), t => t.Name == "effect" && t.IsVisible && t.Text.Length > 0);
        Assert.Empty(Descendants<CovenantIcon>(list));
        Assert.Empty(Descendants<CovenantIcon>(picker.GoalPills));
        Capture(picker);
        scroll.ScrollToEnd();
        Pump();
        Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(0));
        Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1));
        picker.Close();

        var candidates = data.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        const string longName = "Mechanist(卫戍协议)";
        var custom = new CustomOperatorSelectionWindow(candidates, [new(longName, 5), new(candidates.First(o => o.Name != longName).Name, 6)]);
        Show(custom);
        Assert.Same(custom.FindResource("PickerSearchBox"), custom.SearchBox.Style);
        Assert.Equal("搜索候选干员名称", custom.SearchBox.Tag);
        Assert.Same(custom.FindResource("SectionBackgroundBrush"), Assert.IsType<Border>(custom.TierCount.Parent).Background);
        var cards = custom.ChoicesPanel.Children;
        var clear = Descendants<Button>(custom).Single(b => Equals(b.Content, "清空选择"));
        void AssertColumns()
        {
            var left = (Border)cards[0];
            var right = (Border)cards[1];
            Assert.Equal(left.TranslatePoint(new Point(), custom).Y, right.TranslatePoint(new Point(), custom).Y);
            Assert.Equal(custom.SearchBox.TranslatePoint(new Point(), custom).X, left.TranslatePoint(new Point(), custom).X, 2);
            Assert.Equal(clear.TranslatePoint(new Point(clear.ActualWidth, 0), custom).X, right.TranslatePoint(new Point(right.ActualWidth, 0), custom).X, 2);
            Assert.True(cards[2].TranslatePoint(new Point(), custom).Y > left.TranslatePoint(new Point(), custom).Y);
        }
        AssertColumns();
        Assert.True(Descendants<CheckBox>(cards[0]).Single().IsChecked);
        var name = Descendants<TextBlock>(cards[0]).Single(t => t.Text == longName);
        Assert.Equal(TextTrimming.CharacterEllipsis, name.TextTrimming);
        AssertFits(name);
        var skills = Assert.Single(Descendants<ComboBox>(cards[0]));
        Assert.True(skills.IsVisible);
        Assert.InRange(skills.ActualHeight, 20, 24);
        Assert.InRange(skills.ActualWidth, 72, 118);
        var slider = Assert.Single(Descendants<ListBox>(cards[0]));
        Assert.Equal(24, slider.ActualHeight);
        var selected = Assert.IsType<ListBoxItem>(slider.SelectedItem);
        void AssertThemeRadii()
        {
            var radius = Assert.IsType<CornerRadius>(Application.Current.FindResource("RowCornerRadius"));
            Assert.Equal(radius, Descendants<Border>(skills).Single(b => b.Name == "frame").CornerRadius);
            Assert.Equal(radius, Assert.IsType<Border>(VisualTreeHelper.GetChild(slider, 0)).CornerRadius);
            Assert.Equal(radius, Descendants<Border>(selected).Single(b => b.Name == "seg").CornerRadius);
        }
        AssertThemeRadii();
        ThemeManager.Apply(theme == GameShopTheme.Ursus ? GameShopTheme.Terminal : GameShopTheme.Ursus, !night);
        Pump();
        AssertThemeRadii();
        ThemeManager.Apply(theme, night);
        Pump();
        AssertThemeRadii();
        Capture(custom);
        custom.Width = custom.MinWidth;
        custom.FilterToggle.IsChecked = true;
        Pump();
        var sections = Descendants<ScrollViewer>(custom).Where(s => s.TemplatedParent == null).ToArray();
        Assert.Equal(3, sections.Length);
        Assert.All(sections, s => Assert.Same(scrollStyle, s.Style));
        Assert.Equal(Visibility.Collapsed, Assert.IsType<ScrollViewer>(custom.ActiveFilters.Parent).Visibility);
        AssertColumns();
        Save((FrameworkElement)custom.Content, $"{theme}-{night}-custom-filters");
        custom.FilterToggle.IsChecked = false;
        custom.SearchBox.Text = candidates[0].Name;
        Pump();
        Assert.True(custom.ActiveFilters.IsVisible);
        Assert.Same(candidates[0], Assert.Single(cards.OfType<Border>(), card => card.IsVisible).Tag);
        custom.Close();

        var target = new TargetPickerWindow(covenants, vm.ComputeLate(), vm.TargetCovenants, vm.HasSecondTier);
        Show(target);
        Assert.Same(scrollStyle, Assert.Single(Descendants<ScrollViewer>(target)).Style);
        var cardStyle = target.FindResource("SettingsCard");
        var groups = Descendants<Border>(target).Where(b => b.Style == cardStyle).ToArray();
        Assert.Equal(2, groups.Length);
        Assert.True(groups[0].IsAncestorOf(target.CoreGrid) && groups[1].IsAncestorOf(target.ExtraGrid));
        Assert.DoesNotContain(target.CoreGrid.Children.OfType<Button>(), b => Equals(b.Tag, "谢拉格"));
        var arcane = target.ExtraGrid.Children.OfType<Button>().Single(b => Equals(b.Tag, "奥术"));
        arcane.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(("奥术", 1), Assert.Single(target.Picked));
        Capture(target);
        target.Close();

        var core = covenants.Where(c => c.BondType == "SEASON").Select(c => new TargetCovenant { Name = c.Name, Tier = 1 }).ToList();
        var extraOnly = new TargetPickerWindow(covenants, vm.ComputeLate(), core, vm.HasSecondTier);
        Assert.Empty(extraOnly.CoreGrid.Children);
        Assert.Equal(Visibility.Collapsed, extraOnly.CoreCard.Visibility);
        Assert.NotEmpty(extraOnly.ExtraGrid.Children);
        extraOnly.Close();
        core.AddRange(covenants.Where(c => c.BondType != "SEASON" && c.Name != "绝技").Select(c => new TargetCovenant { Name = c.Name, Tier = 2 }));
        var full = new TargetPickerWindow(covenants, vm.ComputeLate(), core, vm.HasSecondTier);
        Show(full);
        Assert.Empty(full.ExtraGrid.Children);
        Assert.False(full.CoreCard.IsVisible || full.ExtraCard.IsVisible);
        Assert.True(full.EmptyHint.IsVisible);
        Assert.False(full.ConfirmButton.IsEnabled);
        Save((FrameworkElement)full.Content, $"{theme}-{night}-targets-full");
        full.Close();

        void SelectFirst(ListBox items)
        {
            var viewer = ListScroll(items);
            viewer.ScrollToEnd();
            Pump();
            Assert.True(viewer.VerticalOffset > 0);
            viewer.ScrollToTop();
            Pump();
            var first = Assert.IsType<ListBoxItem>(items.ItemContainerGenerator.ContainerFromIndex(0));
            first.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseUpEvent });
            Pump();
        }
        var (equipment, _) = data.LoadEquipmentAsync().GetAwaiter().GetResult();
        var gear = new EquipmentPickerWindow(equipment, calculator.EquipmentRules, "角峰 · 装备格 1", null, false) { Height = 600 };
        EditorRedesignViewTests.Run(gear, true, () =>
        {
            var items = gear.ItemsList;
            SelectFirst(items);
            Assert.True(((EquipmentPickRow)items.Items[0]).IsSelected);
            Capture(gear);
            items.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent, Source = items.ItemContainerGenerator.ContainerFromIndex(1) });
        });
        Assert.Equal(((EquipmentPickRow)gear.ItemsList.Items[1]).Name, gear.Result);

        var strategy = new StrategyPickerWindow(data.LoadStrategiesAsync().GetAwaiter().GetResult(), []);
        Show(strategy);
        SelectFirst(strategy.ItemsList);
        Assert.True(((StrategyPickRow)strategy.ItemsList.Items[0]).IsChosen);
        void AssertStrategyRow()
        {
            FrameworkElement[] controls = [strategy.SearchBox, strategy.KindList, strategy.RoundUnlock, strategy.RoundLimit, strategy.MatchLimit];
            var center = strategy.SearchBox.TranslatePoint(new Point(0, strategy.SearchBox.ActualHeight / 2), strategy).Y;
            double end = 0;
            foreach (var control in controls)
            {
                var point = control.TranslatePoint(new Point(0, control.ActualHeight / 2), strategy);
                Assert.InRange(Math.Abs(point.Y - center), 0, 1);
                Assert.True(point.X >= end);
                end = point.X + control.ActualWidth;
                Assert.All(Descendants<TextBlock>(control).Where(t => t.IsVisible), AssertFits);
            }
            Assert.True(end <= strategy.ActualWidth);
        }
        AssertStrategyRow();
        Capture(strategy);
        strategy.Width = strategy.MinWidth;
        strategy.RoundLimit.IsChecked = true;
        strategy.MatchLimit.IsChecked = true;
        Pump();
        AssertStrategyRow();
        Save((FrameworkElement)strategy.Content, $"{theme}-{night}-strategy-narrow");
        strategy.Close();
    }, $"LineupPickers-{theme}-{night}");

    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task NarrowLineupCards(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = data.LoadOperatorsAsync().GetAwaiter().GetResult();
        var (covenants, equipment) = data.LoadCovenantsAsync().GetAwaiter().GetResult();
        var calc = new CovenantCalculator(ops, covenants, equipment);
        var folder = Directory.CreateTempSubdirectory("lineup-cards-");
        var store = new LineupStore(Path.Combine(folder.FullName, "lineups"), calc.EquipmentRules);
        var vm = new LineupViewModel(store, calc);
        string[] names = ["莱塔尼亚", "谢拉格", "伊比利亚", "维多利亚"];
        var rows = names.Select((name, i) => new Lineup
        {
            Name = $"自动 {name} 先小后大 路线", VersionId = i == 1 ? "V3_1" : "V3_1_1", SeasonId = "act3autochess",
            Slots = [.. ops.Skip(i * 9).Take(9).Select(o => new LineupSlot { OperatorName = o.Name })],
            TargetCovenants = [new() { Name = name, Tier = 2 }, new() { Name = "奥术", Tier = 2 },
                new() { Name = "坚守" }, new() { Name = "迅捷" }]
        }).ToArray();
        foreach (var row in rows) store.SaveAsync(row).GetAwaiter().GetResult();
        vm.LoadLineups(rows);
        var browse = new OperatorBrowseViewModel();
        browse.LoadOperators(ops);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var panel = new SidePanelWindow(browse, new(), new(), new(), new(), new(), vm,
            new(calc.EquipmentRules, Path.Combine(folder.FullName, "share")), ops, [], [], new(folder.FullName),
            theme, new() { FreeMovement = true }, covenants: covenants)
        {
            Width = 376, Height = Math.Min(600, SystemParameters.WorkArea.Height), Opacity = 0,
            Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false
        };
        var view = panel.LineupView;
        var list = view.LineupItems;
        var surface = (FrameworkElement)panel.Content;
        void Capture(string state)
        {
            Pump();
            Save(surface, $"{theme}-{night}-376-{state}");
        }
        static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
        T Part<T>(int i, string key) where T : FrameworkElement =>
            (T)list.ItemTemplate.FindName(key, (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(i));
        void WaitUntil(Func<bool> ready)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do { Pump(); } while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(5));
            Assert.True(ready());
        }
        try
        {
            panel.Show();
            ThemeManager.Apply(theme, night);
            panel.ShowLineupsSegment(false);
            panel.TrackingVm.TrackLineup(rows[0]);
            WaitUntil(() => ((FrameworkElement)panel.LineupsTab.Content).Opacity >= .999 && view.Opacity >= .999);
            Capture("normal");
            Assert.InRange(surface.ActualWidth, 375, 377);
            Assert.True(Part<Border>(0, "rail").IsVisible);
            Assert.True(Part<Border>(0, "TrackingPill").IsVisible);
            Assert.Empty(Descendants<CovenantIcon>(list));
            var pills = Descendants<TextBlock>(list).Where(t => t.Name == "PillText").ToArray();
            Assert.NotEmpty(pills);
            Assert.All(pills, pill => Assert.StartsWith(PanelToolTip.GetCovenant((Border)pill.Parent), pill.Text));
            Grid[] Portraits() => Descendants<Avatar>(Part<Border>(0, "card")).Select(a => (Grid)a.Parent).ToArray();
            Assert.Equal(9, Portraits().Length);
            AvatarStripAssertions.Check(Portraits(), 9);
            Assert.Same(view.FindResource("WarningTextBrush"), Part<TextBlock>(1, "VersionLabel").Foreground);
            Assert.NotNull(Part<TextBlock>(1, "VersionLabel").ToolTip);
            var title = Part<TextBlock>(0, "Title");
            var start = title.TranslatePoint(new Point(4, 4), view.ListScroll);
            var target = Part<Border>(1, "card");
            var above = target.TranslatePoint(new Point(8, 8), view.ListScroll);
            var below = target.TranslatePoint(new Point(8, target.ActualHeight - 8), view.ListScroll);
            Assert.False(view.BeginDrag(Part<Button>(0, "track"), start));
            Assert.True(view.BeginDrag(title, start));
            Assert.Equal(-1, view.UpdateDrag(start + new Vector(0, 3)));
            var line = Part<Border>(1, "InsertionLine");
            Assert.Equal(-1, view.UpdateDrag(above));
            Assert.False(line.IsVisible);
            Assert.Equal(1, view.UpdateDrag(below));
            Assert.Equal(VerticalAlignment.Bottom, line.VerticalAlignment);
            // Render synchronously before WPF processes the physical mouse's released state.
            Save(surface, $"{theme}-{night}-376-drag");
            Assert.True(line.IsVisible);
            Assert.Equal(2, line.ActualHeight);
            Assert.Equal(0.55, ((ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0)).Opacity);
            list.ReleaseMouseCapture();
            Assert.False(line.IsVisible);

            var middleTitle = Part<TextBlock>(1, "Title");
            var previous = Part<Border>(0, "card");
            var next = Part<Border>(2, "card");
            var previousTop = previous.TranslatePoint(new Point(8, 8), view.ListScroll);
            var previousBottom = previous.TranslatePoint(new Point(8, previous.ActualHeight - 8), view.ListScroll);
            var nextTop = next.TranslatePoint(new Point(8, 8), view.ListScroll);
            Assert.True(view.BeginDrag(middleTitle, middleTitle.TranslatePoint(new Point(4, 4), view.ListScroll)));
            foreach (var unchanged in new[] { previousBottom, above, below, nextTop })
            {
                Assert.Equal(0, view.UpdateDrag(previousTop));
                var previousLine = Part<Border>(0, "InsertionLine");
                Assert.True(previousLine.IsVisible);
                Assert.Equal(VerticalAlignment.Top, previousLine.VerticalAlignment);
                Assert.Equal(-1, view.UpdateDrag(unchanged));
                Assert.All(Enumerable.Range(0, rows.Length), i => Assert.False(Part<Border>(i, "InsertionLine").IsVisible));
            }
            view.FinishDrag(nextTop);
            Assert.Equal(rows, vm.Lineups);

            Click(view.BulkMode);
            Assert.False(view.NormalBar.IsVisible);
            Assert.True(view.BulkBar.IsVisible);
            Assert.False(view.BulkDelete.IsEnabled);
            Assert.False(Part<Border>(0, "rail").IsVisible);
            Assert.DoesNotContain(Descendants<Button>(list), b => b.IsVisible);
            title = Part<TextBlock>(0, "Title");
            Assert.False(view.BeginDrag(title, start));
            var avatar = Descendants<Avatar>(list).First();
            Capture("unchecked");
            var card = Part<Border>(0, "card");
            Rect Bounds(FrameworkElement element) => element.TransformToAncestor(card).TransformBounds(new Rect(element.RenderSize));
            static Point Pixel(FrameworkElement element)
            {
                var p = element.PointToScreen(new Point());
                return new Point(Math.Round(p.X), Math.Round(p.Y));
            }
            var original = (Bounds(title), Bounds(avatar), Pixel(title), Pixel(avatar));
            var box = Part<CheckBox>(0, "BulkCheck");
            foreach (var element in new FrameworkElement[] { title, avatar, Part<Border>(0, "card") })
            {
                var hit = (DependencyObject)view.InputHitTest(element.TranslatePoint(new Point(5, 5), view));
                Assert.True(box.IsAncestorOf(hit) || hit == box);
            }
            box.IsChecked = true;
            box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Capture("checked");
            Assert.Equal(original, (Bounds(title), Bounds(avatar), Pixel(title), Pixel(avatar)));
            Assert.True(Part<Border>(0, "rail").IsVisible);
            Assert.Equal(rows[0], Assert.Single(view.SelectedVisible()));
            Assert.Equal("删除 (1)", view.BulkDelete.Content);
            Click(view.BulkAll);
            Assert.Equal(rows, view.SelectedVisible());
            Assert.Equal("取消全选", view.BulkAll.Content);
            Capture("all");
            Click(view.BulkAll);
            Assert.Empty(view.SelectedVisible());
            Assert.Equal("全选", view.BulkAll.Content);
            Assert.False(view.BulkDelete.IsEnabled);
            Click(view.BulkCancel);
            Assert.True(view.NormalBar.IsVisible);
            Assert.False(view.BulkBar.IsVisible);
            Assert.True(Part<Border>(0, "rail").IsVisible);
            Assert.True(view.BeginDrag(Descendants<Avatar>(list).First(), start));
            view.UpdateDrag(below);
            view.FinishDrag(below);
            WaitUntil(() => view.IsEnabled);
            Assert.Same(rows[1], vm.Lineups[0]);
            Assert.Equal(vm.Lineups.Select(l => l.Id), Task.Run(store.LoadAllAsync).GetAwaiter().GetResult().Select(l => l.Id));
            foreach (var (width, columns) in new[] { (280, 6), (300, 7), (310, 7), (400, 9) })
            {
                panel.Width = width;
                Pump();
                Assert.Equal(width, surface.ActualWidth, 1);
                AvatarStripAssertions.Check(Portraits(), columns);
                Assert.Equal(0, view.ListScroll.ScrollableWidth);
                Save(surface, $"{theme}-{night}-{width}-lineup");
            }
            panel.Width = 420;
            Pump();
            AvatarStripAssertions.Check(Portraits(), 9);
            panel.Width = 376;
            vm.SetRunInfo(_ => false, new HashSet<string> { "莱塔尼亚" });
            view.ShowRecommendations(LineupAvailabilityFilter.Pending);
            Capture("missing");
            Assert.Empty(Descendants<CovenantIcon>(view.BannedCovenantsList));
            var missing = Assert.Single(Descendants<TextBlock>(view.BannedCovenantsList));
            Assert.Equal("莱塔尼亚 不完整", missing.Text);
            Assert.Equal("莱塔尼亚", PanelToolTip.GetCovenant((Border)missing.Parent));
            panel.ShowLineupsSegment(true);
            panel.PlannerVm.ShowGoalPageCommand.Execute(null);
            WaitUntil(() => panel.PlannerView.Opacity >= .999);
            Assert.Equal("规划阵容", ((ListBoxItem)panel.LineupsSegment.Items[1]).Content);
            Assert.Equal("设置目标", panel.PlannerView.GoalTabButton.Content);
            Assert.Equal("设置目标", ((ComboBoxItem)panel.GameStartWithoutLineups.Items[1]).Content);
            Capture("planner");
        }
        finally { panel.Close(); folder.Delete(true); }
    }, $"LineupCards-{theme}-{night}");


    internal static void Verify()
    {
        Operator[] operators = [new() { Name = "荒芜拉普兰德", Tier = 6, CoreCovenants = ["叙拉古"] },
            new() { Name = "角峰", Tier = 1, CoreCovenants = ["谢拉格"] }];
        var calculator = new CovenantCalculator(operators, [], new Dictionary<string, string>());
        var store = new LineupStore(Path.Combine(Path.GetTempPath(), "unused-lineup-ui"), calculator.EquipmentRules);
        foreach (var theme in Enum.GetValues<GameShopTheme>())
        foreach (var night in new[] { false, true })
        {
            ThemeManager.Apply(theme, night);
            var source = new Lineup { Name = "后期可用阵容", VersionId = "V3_1_1", SeasonId = "act3autochess",
                CreatedAt = new DateTimeOffset(2026, 12, 2, 12, 39, 0, TimeSpan.Zero), UpdatedAt = new DateTimeOffset(2026, 12, 4, 1, 23, 0, TimeSpan.Zero), Slots = [new() { OperatorName = "荒芜拉普兰德" }],
                EarlySlots = [new() { OperatorName = "角峰" }] };
            var banned = new Lineup { Name = "后期不可用阵容", VersionId = "V3_1", SeasonId = "act3autochess", Slots = [new() { OperatorName = "角峰" }] };
            var vm = new LineupViewModel(store, calculator);
            vm.LoadLineups([source, banned]);
            vm.SetRunInfo(name => name == "角峰", new HashSet<string>());
            var view = new LineupListView { DataContext = vm };
            var host = new Window { Content = view, ShowActivated = false, ShowInTaskbar = false, Opacity = 0,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 360, Height = 760 };
            try
            {
                host.Show();
                Pump();
                var filter = (ListBox)view.FindName("AvailabilityFilterList");
                filter.SelectedIndex.Should().Be(0);
                filter.SelectedIndex = 1;
                Pump();
                vm.VisibleLineups.Should().Equal(source);
                filter.SelectedIndex = 2;
                Pump();
                vm.VisibleLineups.Should().Equal(banned);
                filter.SelectedIndex = 0;
                Pump();
                foreach (var width in new[] { 280, 360 })
                {
                    host.Width = width;
                    Pump();
                    var items = (ItemsControl)view.FindName("LineupItems");
                    items.Items.Count.Should().Be(2);
                    var moveUp = Descendants<Button>(items).Where(b => Equals(b.ToolTip, "上移阵容")).ToList();
                    moveUp[0].IsEnabled.Should().BeFalse();
                    moveUp[1].IsEnabled.Should().BeTrue();
                    var moveDown = Descendants<Button>(items).Where(b => Equals(b.ToolTip, "下移阵容")).ToList();
                    moveDown[0].IsEnabled.Should().BeTrue();
                    moveDown[1].IsEnabled.Should().BeFalse();
                    foreach (var button in Descendants<Button>(items))
                    {
                        var bounds = button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize));
                        bounds.Right.Should().BeLessThanOrEqualTo(view.ActualWidth + 1, "card actions must fit the sidebar");
                    }
                    Descendants<TextBlock>(items).Where(t => t.Name == "VersionLabel").Select(t => t.Text)
                        .Should().Equal("1.0.1", "旧版 · 协议开放");
                    Save(view, $"{theme}-{night}-lineups-{width}");
                }
                (Lineup? Lineup, int Direction) requested = (null, 9);
                view.MoveLineupRequested += (lineup, direction) => requested = (lineup, direction);
                Descendants<Button>(view).Last(b => Equals(b.ToolTip, "置顶阵容"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                requested.Should().Be((banned, 0));
                vm.SetRunInfo(_ => false, new HashSet<string>());
                filter.SelectedIndex = 3;
                Pump();
                ((TextBlock)view.FindName("NoMatchHint")).Text.Should().Be("没有符合条件的阵容");
                ((TextBlock)view.FindName("NoMatchHint")).Visibility.Should().Be(Visibility.Visible);
            }
            finally { host.Close(); }

            var editorVm = new LineupEditorViewModel(source, operators, [], calculator);
            var editor = new LineupEditorWindow(editorVm, []);
            try
            {
                var content = (FrameworkElement)editor.Content;
                content.Measure(new Size(1000, 740));
                content.Arrange(new Rect(0, 0, 1000, 740));
                content.UpdateLayout();
                var elite = Descendants<CheckBox>(content).Single(check => Equals(check.Content, "精锐"));
                elite.IsChecked = true;
                editorVm.Slots[0].IsElite.Should().BeTrue();
                source.Slots[0].IsElite.Should().BeFalse("the editor modifies a draft");
                editorVm.ToLineup().Slots[0].IsElite.Should().BeTrue();
                content.UpdateLayout();
                editor.LineupMetadata.Text.Should().Contain("创建 ").And.Contain(" · 修改 ").And.EndWith("版本 1.0.1");
                Save(content, $"{theme}-{night}-editor");
                Descendants<CheckBox>(content).Single(check => Equals(check.Content, "精锐")).IsChecked = false;
                editorVm.Slots[0].IsElite.Should().BeFalse();
            }
            finally { editor.Close(); }

            var candidates = Enumerable.Range(1, 14).Select(i => new Operator { Name = $"自选候选{i:D2}", IsCustom = true,
                Tier = 5, CoreCovenants = ["谢拉格"], IsSelectedCustom = i <= 12 }).ToList();
            var browseVm = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.Default };
            browseVm.LoadOperators([.. operators, .. candidates]);
            var browse = new OperatorBrowseView { DataContext = browseVm };
            var browseHost = new Window { Content = browse, ShowActivated = false, ShowInTaskbar = false, Opacity = 0,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 280, Height = 900 };
            try
            {
                browseHost.Show();
                Pump();
                browseVm.FilteredOperators.Should().HaveCount(2);
                var sourceTabs = (ListBox)browse.FindName("OperatorSourceList");
                sourceTabs.SelectedIndex.Should().Be(0);
                Save(browse, $"{theme}-{night}-default-operators-280");
                sourceTabs.SelectedIndex = 1;
                Pump();
                browseVm.FilteredOperators.Should().HaveCount(12).And.OnlyContain(op => op.IsCustom);
                ((Button)browse.FindName("ManageCustomOperatorsButton")).Visibility.Should().Be(Visibility.Visible);
                ((TextBlock)((Button)browse.FindName("ManageCustomOperatorsButton")).Content).Text.Should().Be("管理自选 · 12/12");
                Save(browse, $"{theme}-{night}-custom-operators-280");
                var picker = new OperatorPickerWindow([.. operators, .. candidates], "", new HashSet<string>());
                try
                {
                    var pickerContent = (FrameworkElement)picker.Content;
                    pickerContent.Measure(new Size(778, 698));
                    pickerContent.Arrange(new Rect(0, 0, 778, 698));
                    pickerContent.UpdateLayout();
                    ((ListBox)picker.FindName("OperatorsList")).Items.Count.Should().Be(14);
                }
                finally { picker.Close(); }
            }
            finally { browseHost.Close(); }
            var selection = new CustomOperatorSelectionWindow(candidates);
            try
            {
                var content = (FrameworkElement)selection.Content;
                content.Measure(new Size(618, 658));
                content.Arrange(new Rect(0, 0, 618, 658));
                content.UpdateLayout();
                var checks = Descendants<CheckBox>(content).ToList();
                checks.Count(check => check.IsChecked == true).Should().Be(12);
                checks.Where(check => check.IsChecked != true).Should().OnlyContain(check => !check.IsEnabled);
                checks[0].IsChecked = false;
                checks.Should().OnlyContain(check => check.IsEnabled);
                checks[12].IsChecked = true;
                ((TextBox)selection.FindName("SearchBox")).Text = "候选13";
                Save(content, $"{theme}-{night}-custom-selection");
                Descendants<Button>(content).Single(button => Equals(button.Content, "保存")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                selection.Result.Should().HaveCount(12).And.Contain("自选候选13").And.NotContain("自选候选01");
                candidates[0].IsSelectedCustom.Should().BeTrue("dialog edits do not mutate the saved selection");
            }
            finally { selection.Close(); }
        }
        ThemeManager.Apply(GameShopTheme.Terminal, true);
    }

    internal static void VerifyTierMouse()
    {
        var ops = Enumerable.Range(0,12).Select(i => new Operator { Name = $"候选{i:D2}", IsCustom = true }).ToList();
        var initial = ops.Take(10).Select((op,i) => new CustomRosterEntry(op.Name, i < 5 ? 5 : 6, Slot: i % 5)).ToList();
        var dialog = new CustomOperatorSelectionWindow(ops, initial)
            { ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            dialog.Show();
            Pump();
            var row = dialog.ChoicesPanel.Children[0];
            var slider = Descendants<ListBox>(row).Single();
            void ClickTier(ListBox control, int index, bool nearEdge = false)
            {
                var item = (ListBoxItem)control.Items[index];
                item.BringIntoView();
                Pump();
                var point = item.TranslatePoint(new Point(nearEdge ? 2 : item.ActualWidth / 2, item.ActualHeight / 2), dialog);
                var hit = (UIElement)dialog.InputHitTest(point);
                item.IsAncestorOf(hit).Should().BeTrue();
                hit.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                Pump();
            }
            ClickTier(slider, 1, true);
            dialog.TierCount.Text.Should().Contain("V 阶 4/6").And.Contain("VI 阶 6/6");
            dialog.ChoicesPanel.Children[0].Should().BeSameAs(row);
            var nextSlider = Descendants<ListBox>(dialog.ChoicesPanel.Children[1]).Single();
            ClickTier(nextSlider, 1);
            nextSlider.SelectedIndex.Should().Be(0, "the destination tier is full");
            ClickTier(slider, 0);
            dialog.TierCount.Text.Should().Contain("V 阶 5/6").And.Contain("VI 阶 5/6");
            dialog.ResetDraftButton.IsEnabled.Should().BeFalse();
            var sixthRow = dialog.ChoicesPanel.Children[5];
            ClickTier(Descendants<ListBox>(sixthRow).Single(), 0);
            dialog.TierCount.Text.Should().Contain("V 阶 6/6").And.Contain("VI 阶 4/6");
            dialog.ChoicesPanel.Children[5].Should().BeSameAs(sixthRow);
            ClickTier(slider, 1);
            Descendants<Button>(dialog).Single(t => Equals(t.Content, "保存")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.Entries!.Single(e => e.Name == ops[0].Name).Slot.Should().BeNull();
            dialog.Entries!.Single(e => e.Name == ops[1].Name).Slot.Should().Be(1);
            var reopened = new CustomOperatorSelectionWindow(ops, dialog.Entries);
            try
            {
                reopened.ChoicesPanel.Children.Cast<Border>().Select(c => ((Operator)c.Tag).Name)
                    .Should().Equal(ops.Skip(1).Take(5).Concat(ops.Take(1)).Concat(ops.Skip(6)).Select(o => o.Name));
                reopened.ResetDraftButton.IsEnabled.Should().BeFalse();
            }
            finally { reopened.Close(); }
        }
        finally { dialog.Close(); }
    }

    internal static void VerifyCustomFilterOrder()
    {
        var skill = new CustomSkillOption("selected", new() { Name = "技能甲" }, new(), []);
        var ops = "FEDCBA".Select(c => new Operator { Name = c.ToString(), IsCustom = true, SkillOptions = [skill],
            CoreCovenants = "ABD".Contains(c) ? ["炎"] : [],
            AdditionalCovenants = "AD".Contains(c) ? ["精准"] : [] }).ToList();
        var dialog = new CustomOperatorSelectionWindow(ops, [new("B",6),new("C",5),new("F"),new("E",5)])
            { ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        IEnumerable<Border> Cards() => dialog.ChoicesPanel.Children.Cast<Border>();
        Border Card(string name) => Cards().Single(c => ((Operator)c.Tag).Name == name);
        void Order(string expected)
        {
            Pump();
            string.Concat(Cards().Where(c => c.IsVisible).Select(c => ((Operator)c.Tag).Name)).Should().Be(expected);
        }
        try
        {
            dialog.Show();
            Order("CEBFAD");
            var b = Card("B");
            Descendants<ComboBox>(b).Single().SelectedIndex = 1;
            Descendants<ListBox>(Card("A")).Single().SelectedIndex = 1;
            Order("CEABFD");
            Descendants<ListBox>(b).Single().SelectedIndex = 0;
            Order("CEABFD");
            Descendants<ComboBox>(b).Single().SelectedIndex.Should().Be(1);
            dialog.FilterToggle.IsChecked = true;
            Pump();
            var toggles = Descendants<System.Windows.Controls.Primitives.ToggleButton>(dialog)
                .Where(t => t.DataContext is FilterChip).ToList();
            toggles.Single(t => ((FilterChip)t.DataContext).Value == "炎").IsChecked = true;
            Order("ABD");
            toggles.Single(t => ((FilterChip)t.DataContext).Value == "精准").IsChecked = true;
            Order("AD");
            dialog.SearchBox.Text = "D";
            Order("D");
            dialog.SearchBox.Text = "";
            dialog.FilterToggle.IsChecked = false;
            Pump();
            var remove = Descendants<Button>(dialog.ActiveFilters).Single(t => ((FilterChip)t.DataContext).Value == "精准");
            remove.IsVisible.Should().BeTrue();
            remove.Command.Execute(remove.CommandParameter);
            Order("ABD");
            var last = Descendants<Button>(dialog.ActiveFilters).Single();
            last.Command.Execute(last.CommandParameter);
            Descendants<CheckBox>(b).Single().IsChecked = false;
            Order("CEABFD");
            dialog.FilterToggle.IsChecked = true;
            Pump();
            toggles.Single(t => ((FilterChip)t.DataContext).Value == "炎").IsChecked = true;
            dialog.SearchBox.Text = "B";
            Order("B");
            dialog.ResetDraftButton.IsEnabled.Should().BeTrue();
            dialog.ResetDraftButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Order("B");
            dialog.ResetDraftButton.IsEnabled.Should().BeFalse();
            dialog.SearchBox.Text.Should().Be("B");
            Descendants<CheckBox>(b).Single().IsChecked.Should().BeTrue();
            Descendants<ListBox>(b).Single().SelectedIndex.Should().Be(1);
            Descendants<ComboBox>(b).Single().SelectedIndex.Should().Be(0);
            dialog.SearchBox.Text = "";
            Order("BAD");
            toggles.Single(t => ((FilterChip)t.DataContext).Value == "炎").IsChecked = false;
            Order("CEBFAD");
            var a = Descendants<CheckBox>(Card("A")).Single();
            a.IsChecked = true;
            Order("ACEBFD");
            a.IsChecked = false;
            Order("ACEBFD");
            dialog.ResetDraftButton.IsEnabled.Should().BeTrue();
            dialog.ResetDraftButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Order("CEBFAD");
            var clear = Descendants<Button>(dialog).Single(t => Equals(t.Content,"清空选择"));
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Order("CEBFAD");
            dialog.SelectionCount.Text.Should().Contain("0 / 12");
            dialog.ResetDraftButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.SelectionCount.Text.Should().Contain("4 / 12");
            dialog.ResetDraftButton.IsEnabled.Should().BeFalse();
            ops.Should().OnlyContain(o => o.RosterEntry == null);
            Descendants<Button>(dialog).Single(t => Equals(t.Content,"取消")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.Entries.Should().BeNull();
        }
        finally { dialog.Close(); }
    }

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task CarryAdviceButtonTogglesBanner(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        var folder = Directory.CreateTempSubdirectory("carry-advice-");
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = data.LoadCustomOperatorsAsync().GetAwaiter().GetResult().Take(5).ToList();
        foreach (var op in ops)
            op.SetRosterEntry(new(op.Name, 5, op.SkillOptions.First().Id));
        var calc = new CovenantCalculator(ops, [], new Dictionary<string,string>());
        var browse = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.Custom };
        browse.LoadOperators(ops);
        var panel = new SidePanelWindow(browse, new(), new(), new(), new(), new(),
            new(new LineupStore(folder.FullName, calc.EquipmentRules), calc), new(calc.EquipmentRules, folder.FullName),
            ops, [], [], new(folder.FullName), theme, new() { FreeMovement = true })
            { Width = 376, Height = 600, Opacity = 0, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            panel.Show();
            ThemeManager.Apply(theme, night);
            panel.MainTabs.SelectedItem = panel.CodexTab;
            WaitForPage((FrameworkElement)panel.CodexTab.Content);
            var button = Descendants<Button>(panel.OperatorView).Single(b => Equals(b.Content, "开局建议"));
            Assert.True(button.IsVisible);
            Assert.Equal("accent", button.Tag);
            Assert.Equal(376, panel.SidebarRoot.ActualWidth);
            Assert.False(panel.CarryAdviceBanner.IsVisible);
            Save(panel.SidebarRoot, $"carry-button-{theme}-{night}-376");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.True(panel.CarryAdviceBanner.IsVisible);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.False(panel.CarryAdviceBanner.IsVisible);
        }
        finally { panel.Close(); folder.Delete(true); }
    }, $"CarryAdviceButton-{theme}-{night}");

    internal static void VerifyCustomCarry()
    {
        var folder = Directory.CreateTempSubdirectory("custom-carry-ui-").FullName;
        var directory = Path.Combine(AppContext.BaseDirectory, "data");
        var data = new JsonDataStore(directory);
        var icons = LoadoutIconIndex.LoadAsync(directory).GetAwaiter().GetResult();
        var customs = data.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        string[] names = ["予愿安洁莉娜","假日威龙陈","电弧","阿","丰川祥子"];
        var ops = names.Select(n => customs.Single(op => op.Name == n)).ToList();
        foreach (var (op,index) in ops.Select((o,i) => (o,i)))
            op.SetRosterEntry(new(op.Name, index < 3 ? 5 : 6, op.SkillOptions.Last().Id));
        var calc = new CovenantCalculator(ops, [], new Dictionary<string,string>());
        var vm = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.Custom };
        var panel = new SidePanelWindow(vm, new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(folder,"lineups"),calc.EquipmentRules),calc), new(calc.EquipmentRules,Path.Combine(folder,"share")),
            ops, [], [], new(folder), GameShopTheme.Terminal, new() { FreeMovement = true })
            { Width = 376, Height = 600, Top = -20000, Left = -20000, ShowActivated = false, ShowInTaskbar = false };
        var state = new DeployPoolState();
        try
        {
            panel.Show();
            var tabs = (TabControl)panel.FindName("MainTabs");
            tabs.SelectedItem = panel.FindName("CodexTab");
            panel.InitCustomRun(state);
            panel.StartCustomRun();
            var browse = (OperatorBrowseView)panel.FindName("OperatorView");
            Button Carry(string name)
            {
                Pump();
                var card = Descendants<OperatorCard>(browse).First(c => c.IsVisible && ((Operator)c.DataContext).Name == name);
                var button = (Button)card.FindName("CarryButton");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return button;
            }
            panel.TrackingVm.TrackLineup(new Lineup { Id = "自选验证", Name = "自选验证", Slots = [new() { OperatorName = names[0] }, new() { OperatorName = names[4] }] });
            vm.CarryStatus.Should().Contain("未识别，按 0 人");
            panel.ApplyCustomOpening(new(CustomRosterPage.Prepared, [], []) { ConfirmedEmpty = true });
            vm.CarryStatus.Should().Contain("已确认未携带");
            panel.ApplyCustomOpening(new(CustomRosterPage.Choosing, [], []));
            panel.CarryAdviceText.Text.Should().Contain(names[0]).And.Contain(names[4]);
            state.CarriedCustom.Should().BeEmpty();
            var read = new CustomRosterReading(CustomRosterPage.Prepared, [ops[0].RosterEntry!, ops[4].RosterEntry!], []);
            panel.ApplyCustomOpening(read);
            Carry(names[1]);
            var menu = Carry(names[2]).ContextMenu;
            menu.IsOpen.Should().BeTrue();
            var choices = menu.Items.OfType<MenuItem>().Where(item => item.IsEnabled).ToList();
            choices.Select(item => (string)item.Tag).Should().BeEquivalentTo(new[] { names[0], names[1] });
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(GameShopTheme.Closure, night);
                Pump();
                Save(menu, $"carry-replacement-Closure-{night}");
            }
            choices.Single(item => Equals(item.Tag, names[0])).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.IsOpen = false;
            state.CarriedCustom!.Select(e => e.Name).Should().BeEquivalentTo(names[2], names[1], names[4]);
            tabs.SelectedIndex = 1;
            Pump();
            var shopping = ((ItemsControl)panel.TrackingView.FindName("FinalCells")).Items.Cast<TrackedCell>();
            shopping.Select(c => c.Name).Should().Contain(names[4]).And.NotContain(names[0]);
            tabs.SelectedItem = panel.FindName("CodexTab");
            Pump();
            panel.TrackingVm.TrackedOperators.Select(entry => entry.Name).Should().Contain(names[0], "the saved target survives a run correction");
            ops[0].IsAvailableForPlanning.Should().BeFalse();
            ops[2].IsAvailableForPlanning.Should().BeTrue();
            vm.CarryStatus.Should().Contain("手动确认");
            panel.ApplyCustomOpening(read);
            state.CarriedCustom.Should().HaveCount(3);
            panel.ApplyCustomOpening(new(CustomRosterPage.Prepared, [ops[0].RosterEntry!], [(6,1)]));
            state.CarriedCustom.Should().HaveCount(3, "a delayed partial read must preserve a manual correction");
            Carry(names[1]);
            panel.ApplyCustomOpening(new(CustomRosterPage.Choosing, [], []));
            state.CarriedCustom.Should().BeEmpty();
            panel.ApplyCustomOpening(read);
            var root = (FrameworkElement)panel.Content;
            var drawer = panel.CarryAdviceBanner;
            var adviceButton = Descendants<Button>(browse).Single(b => Equals(b.Content, "开局建议"));
            var catalogue = (FrameworkElement)((TabItem)tabs.SelectedItem).Content;
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var night in new[]{false,true})
            {
                ThemeManager.Apply(theme,night);
                WaitForPage(catalogue);
                root.ActualWidth.Should().Be(376);
                drawer.IsVisible.Should().BeFalse();
                var tabsTop = tabs.TranslatePoint(new Point(), root).Y;
                Save(root, $"carry-collapsed-{theme}-{night}-376");
                adviceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                drawer.IsVisible.Should().BeTrue();
                tabs.TranslatePoint(new Point(), root).Y.Should().Be(tabsTop);
                drawer.TranslatePoint(new Point(), root).Y.Should().BeGreaterThanOrEqualTo(tabsTop + tabs.ActualHeight);
                panel.StatusTerminalText.Text.Should().Be("终端 ? · 回合 ?");
                Save(root, $"carry-advice-{theme}-{night}-376");
                Descendants<Button>(drawer).Single(b => Equals(b.Content, "收起")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                drawer.IsVisible.Should().BeFalse();
                tabs.TranslatePoint(new Point(), root).Y.Should().Be(tabsTop);
                Save(browse, $"roster-{theme}-{night}-catalogue");
                if (theme == GameShopTheme.Closure)
                {
                    panel.Width = 280;
                    var layout = (Button)browse.FindName("LayoutButton");
                    foreach (var columns in new[]{2,3,1})
                    {
                        layout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Pump();
                        var card = Descendants<OperatorCard>(browse).First(c => c.IsVisible);
                        var carry = (Button)card.FindName("CarryButton");
                        var end = carry.TranslatePoint(new Point(carry.ActualWidth,0),card);
                        end.X.Should().BeLessThanOrEqualTo(card.ActualWidth);
                        if (columns != 1) Save(browse,$"roster-{theme}-{night}-280-{columns}");
                    }
                    panel.Width = 376;
                    Pump();
                }
                var dialog = new CustomOperatorSelectionWindow(ops) {Owner=panel, ShowActivated=false, ShowInTaskbar=false};
                try
                {
                    dialog.Show(); Pump();
                    var draft = Descendants<ListBox>(dialog).First(lb => lb.Items.Count == 2 && lb.Items[0] is ListBoxItem { Content: "V" });
                    var before = draft.SelectedIndex;
                    draft.SelectedIndex = 1-before;
                    Pump();
                    draft.SelectedItems.Count.Should().Be(1);
                    Save((FrameworkElement)dialog.Content, $"roster-{theme}-{night}-editor");
                    dialog.FilterToggle.IsChecked = true;
                    Pump();
                    Save((FrameworkElement)dialog.Content, $"roster-{theme}-{night}-filters");
                }
                finally { dialog.Close(); }
                var first = Descendants<OperatorCard>(browse).First(c => c.IsVisible);
                var op = (Operator)first.DataContext;
                // The active loadout is independent of the hover default. Inspect its normal skill on the pinned tab.
                var detail = new OperatorDetailCard(op, true, icons, null, null);
                detail.Tabs.SelectedIndex.Should().Be(1);
                detail.SkillPicker.SelectedIndex = op.SkillOptions.ToList().FindIndex(s => s.Id == (op.RunEntry ?? op.RosterEntry)!.SkillId);
                detail.Mode.SelectedIndex = 1;
                var pinned = PinnedDetails.Open(first.CardBorder, detail)!;
                Pump();
                var contents = (FrameworkElement)pinned.Content;
                detail.SkillName.Text.Should().Be(op.Normal.Skill!.Name);
                Descendants<TextBlock>(contents).Should().Contain(t => t.Text == op.Normal.Skill!.Description);
                Save(contents, $"roster-{theme}-{night}-skill");
                pinned.Close();
                tabs.SelectedIndex = 1;
                WaitForPage(panel.TrackingView);
                var purchase = (ItemsControl)panel.TrackingView.FindName("FinalCells");
                var tiers = Descendants<TextBlock>(purchase).Where(t => t.Text is "Ⅴ" or "Ⅵ").Select(t => t.Text).ToList();
                tiers.Should().BeEquivalentTo("Ⅴ","Ⅵ");
                Save(panel.TrackingView, $"roster-{theme}-{night}-purchase");
                tabs.SelectedItem = panel.FindName("CodexTab");
                Pump();
            }
            adviceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForPage(panel.SettingsPanel);
            panel.SettingsPanel.IsVisible.Should().BeTrue();
            panel.SettingsPanel.TranslatePoint(new Point(0, panel.SettingsPanel.ActualHeight), root).Y.Should()
                .BeGreaterThanOrEqualTo(drawer.TranslatePoint(new Point(0, drawer.ActualHeight), root).Y);
        }
        finally { panel.Close(); ThemeManager.Apply(GameShopTheme.Terminal,true); }
    }

    private static void WaitForPage(FrameworkElement page)
    {
        Pump();
        var transition = System.Diagnostics.Stopwatch.StartNew();
        while ((page.Opacity < 1 || !page.RenderTransform.Value.IsIdentity) && transition.ElapsedMilliseconds < 1500)
        {
            Thread.Sleep(12);
            Pump();
        }
        page.Opacity.Should().Be(1);
        page.RenderTransform.Value.IsIdentity.Should().BeTrue();
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result) yield return result;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Save(FrameworkElement content, string name)
    {
        content.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var directory = Path.Combine(TestOutput.Directory, "lineup-feature-previews");
        UiVisualAssertions.SaveOptional(bitmap, Path.Combine(directory, name + ".png"));
    }
}
