using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

internal static class OperatorCatalogueViewTests
{
    public static void VerifyBadge()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var roster = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var custom = store.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        foreach (var op in custom) op.IsSelectedCustom = true;
        roster.AddRange(custom);
        var browse = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.All };
        browse.LoadOperators(roster);
        var directory = Directory.CreateTempSubdirectory("catalogue-badge-");
        var calculator = new CovenantCalculator(roster, [], new Dictionary<string, string>());
        var panel = new SidePanelWindow(browse, new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(directory.FullName, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(directory.FullName, "share")), roster, [], [],
            new SettingsManager(directory.FullName), GameShopTheme.Terminal, new());
        try
        {
            var segment = (ListBox)panel.FindName("CodexSegment");
            var badge = Assert.IsType<int>(((ListBoxItem)segment.Items[0]).Tag);
            Assert.Equal(220, badge);
            Assert.Equal(browse.FilteredOperators.Count, badge);
            Assert.DoesNotContain(browse.FilteredOperators, op => op.IsRotatedOut);
            Assert.Contains(browse.FilteredOperators, op => op.Name == "莫菲丝");
        }
        finally { panel.Close(); directory.Delete(true); }
    }

    public static void VerifyMissingCovenants(bool night)
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var vm = new OperatorBrowseViewModel();
        vm.LoadOperators(operators);
        var view = new OperatorBrowseView { DataContext = vm };
        var host = new Window { Content = view, Width = 350, Height = 840, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var picker = new HongxueCompanion.App.Windows.OperatorPickerWindow(operators, "", new HashSet<string>()) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            view.FilterToggle.IsChecked = true;
            void Check(FrameworkElement surface, OperatorBrowseViewModel filters, string name)
            {
                surface.UpdateLayout();
                var core = filters.CoreChips.Last();
                var additional = filters.OtherChips.Last();
                Assert.Equal(("无核心盟约", 51), (core.Label, core.Count));
                Assert.Equal(("无附加盟约", 21), (additional.Label, additional.Count));
                var button = Desc<System.Windows.Controls.Primitives.ToggleButton>(surface).Single(b => b.DataContext == core && b.IsVisible);
                button.BringIntoView();
                button.IsChecked = true;
                Assert.Equal(51, filters.MatchedCount);
                filters.SearchText = "空弦";
                filters.OtherChips.Single(c => c.Value == "精准").IsSelected = true;
                Assert.Equal("空弦", Assert.Single(filters.FilteredOperators).Name);
                Assert.Equal(1, core.Count);
                surface.UpdateLayout();
                Save(surface, GameShopTheme.Closure, night, name);
                filters.ResetFilters();
                additional.IsSelected = true;
                Assert.Equal(21, filters.MatchedCount);
                filters.CoreChips.Single(c => c.Value == "谢拉格").IsSelected = true;
                Assert.Contains(filters.FilteredOperators, o => o.Name == "哈洛德");
                core.IsSelected = true;
                if (filters.IndependentCovenantGroups) Assert.Empty(filters.FilteredOperators);
                else Assert.All(filters.FilteredOperators, op => Assert.True(op.CoreCovenants.Count == 0 || op.AdditionalCovenants.Count == 0));
                Assert.False(filters.CoreChips.Single(c => c.Value == "谢拉格").IsSelected);
                filters.OtherChips.Single(c => c.Value == "精准").IsSelected = true;
                Assert.False(additional.IsSelected);
                filters.ResetFilters();
                Assert.Equal(144, filters.MatchedCount);
            }
            Check(view, vm, "missing-catalogue");
            vm.SearchText = "镜匠";
            view.UpdateLayout();
            var avatar = Desc<Avatar>(view).Single(a => a.Text == "镜匠");
            Assert.Contains(avatar.Children.OfType<Border>(), border => border.Background is ImageBrush);
            avatar.SetCurrentValue(Avatar.SourceProperty, null);
            Assert.Equal("镜", avatar.Children.OfType<TextBlock>().Single().Text);
            Assert.DoesNotContain(avatar.Children.OfType<Border>(), border => border.Background is ImageBrush);
            vm.ResetFilters();
            vm.SetAvailableCovenants(["炎", "精准"]);
            vm.SetCovenantBanChecker(c => c == "乌萨斯");
            vm.OnlyCurrentRun = true;
            vm.CoreChips.Last().IsSelected = true;
            Assert.Contains(vm.FilteredOperators, o => o.Name == "空弦");
            Assert.DoesNotContain(vm.FilteredOperators, o => o.Name == "烈夏");
            vm.SetBanChecker(n => n == "灰喉");
            vm.SelectedAvailabilityFilter = AvailabilityFilter.Unavailable;
            Assert.Equal("灰喉", Assert.Single(vm.FilteredOperators).Name);
            Assert.Equal(1, vm.CoreChips.Last().Count);
            vm.ResetFilters();
            vm.ClearCovenantHighlights();
            vm.SetBanChecker(_ => false);
            picker.Show();
            Check((FrameworkElement)picker.Content, (OperatorBrowseViewModel)picker.DataContext, "missing-picker");
            var custom = store.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
            foreach (var op in custom) op.IsSelectedCustom = true;
            vm.LoadOperators(custom);
            Assert.Equal(43, vm.CoreChips.Last().Count);
            Assert.Equal(33, vm.OtherChips.Last().Count);
        }
        finally { picker.Close(); host.Close(); }
    }

    public static void VerifyMissingCovenantLists(bool night)
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var (covenants, _) = store.LoadCovenantsAsync().GetAwaiter().GetResult();
        var planner = new LineupPlannerViewModel(new(operators, covenants), operators, new BanViewModel(), EquipmentTestData.Rules);
        var planning = new LineupPlannerView { DataContext = planner };
        var host = new Window { Content = planning, Width = 340, Height = 840, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var custom = store.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        var manage = new HongxueCompanion.App.Windows.CustomOperatorSelectionWindow(custom) { ShowActivated = false, ShowInTaskbar = false };
        void Layout(FrameworkElement element)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            element.UpdateLayout();
        }
        void Toggle(FrameworkElement surface, string label)
        {
            Layout(surface);
            var button = Desc<System.Windows.Controls.Primitives.ToggleButton>(surface)
                .Single(b => b.IsVisible && b.DataContext is FilterChip chip && chip.Label == label);
            button.BringIntoView();
            button.IsChecked = button.IsChecked != true;
            Layout(surface);
        }
        try
        {
            host.Show();
            planner.ShowGoalPageCommand.Execute(null);
            Toggle(planning, "无核心盟约");
            Assert.Equal(49, planner.LockSuggestions.Count);
            planner.LockSearchText = "空弦";
            Assert.Equal("空弦", Assert.Single(planner.LockSuggestions).Name);
            Assert.Empty(planner.LockedOperators);
            Layout(planning);
            planning.LockSearchBox.BringIntoView();
            Layout(planning);
            Save(planning, GameShopTheme.Closure, night, "missing-manual");
            planner.ShowAutoPageCommand.Execute(null);
            Toggle(planning, "无附加盟约");
            Assert.Empty(planner.LockSuggestions);
            Toggle(planning, "无核心盟约");
            planner.LockSearchText = "烈夏";
            Assert.Equal("烈夏", Assert.Single(planner.LockSuggestions).Name);
            Layout(planning);
            Save(planning, GameShopTheme.Closure, night, "missing-auto");

            var deploy = new DeployView();
            host.Content = deploy;
            var pool = new DeployPoolState { Extra = ["烈夏", "空弦"] };
            pool.SetCount("空弦", 1);
            deploy.Initialize(operators.ToDictionary(o => o.Name), covenants, null, new TrackingViewModel(),
                new SettingsManager(TestOutput.Directory), pool, false);
            deploy.ShowPage(true);
            Toggle(deploy, "无附加盟约");
            var animation = System.Diagnostics.Stopwatch.StartNew();
            while (animation.ElapsedMilliseconds < 400) { Layout(deploy); Thread.Sleep(10); }
            Save(deploy, GameShopTheme.Closure, night, "missing-pool-result");
            Assert.Equal(1, deploy.PoolCovenantFilters.Items.Cast<FilterChip>().Last().Count);
            Assert.Contains(Desc<TextBlock>(deploy.PoolGroups), t => t.Text == "烈夏");
            Assert.DoesNotContain(Desc<TextBlock>(deploy.PoolGroups), t => t.Text == "空弦");
            deploy.PoolFilterList.SelectedIndex = 1;
            Layout(deploy);
            Assert.Equal(0, deploy.PoolCovenantFilters.Items.Cast<FilterChip>().Last().Count);
            Save(deploy, GameShopTheme.Closure, night, "missing-pool");

            manage.Show();
            manage.FilterToggle.IsChecked = true;
            Toggle(manage, "无附加盟约");
            Assert.Equal(33, manage.ChoicesPanel.Children.Cast<Border>().Count(c => c.IsVisible));
            var selected = manage.ChoicesPanel.Children.Cast<Border>().First(c => c.IsVisible);
            var selectedCheck = Desc<CheckBox>(selected).Single();
            selectedCheck.IsChecked = true;
            Toggle(manage, "无核心盟约");
            Assert.True(manage.EmptyHint.IsVisible);
            Toggle(manage, "无附加盟约");
            Assert.Equal(43, manage.ChoicesPanel.Children.Cast<Border>().Count(c => c.IsVisible));
            Assert.Equal(true, selectedCheck.IsChecked);
            Save((FrameworkElement)manage.Content, GameShopTheme.Closure, night, "missing-custom");
        }
        finally { manage.Close(); host.Close(); }
    }

    public static void Verify(GameShopTheme theme, bool night)
    {
        ThemeManager.Apply(theme, night);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var custom = store.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        operators.AddRange(custom);
        var pith = custom.Single(o => o.Name == "Pith(卫戍协议)");
        pith.IsSelectedCustom = true;
        var vm = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.Default, SearchText = PlannerStrategies.PithName };
        vm.LoadOperators(operators);
        var tracking = new TrackingViewModel();
        var view = new OperatorBrowseView { DataContext = vm, IsTrackedCheck = tracking.IsTracked };
        view.TrackingRequested += (name, type) => tracking.AddTracking(name, type);
        view.UntrackingRequested += tracking.RemoveTracking;
        var host = new Window { Content = view, Width = 360, Height = 850, Opacity = 0, ShowActivated = false,
            ShowInTaskbar = false, Left = -20000, Top = -20000, WindowStyle = WindowStyle.None };
        host.Show();
        try
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            var support = vm.FilteredOperators.Single();
            support.Name.Should().Be(PlannerStrategies.PithName);
            var card = Desc<OperatorCard>(view).Single(c => ((Operator)c.DataContext).Name == support.Name);
            ((Button)card.FindName("TrackButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            tracking.IsTracked(support.Name).Should().BeTrue();
            Save(view, theme, night, "support");
            var details = new ContentControl { Content = support,
                ContentTemplate = (DataTemplate)Application.Current.FindResource("OperatorDetailsTemplate") };
            var tooltip = new ToolTip { Content = details, DataContext = support };
            tooltip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            tooltip.Arrange(new Rect(tooltip.DesiredSize));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            details.UpdateLayout();
            details.ActualWidth.Should().BeApproximately(288, 1);
            Desc<TextBlock>(details).Select(t => t.Text).Should().Contain(support.Name);
            var hover = Desc<OperatorDetailCard>(details).Single();
            hover.SkillName.Text.Should().Be("战术咏唱·双型");
            hover.HintRow.Visibility.Should().Be(Visibility.Collapsed);
            Save(details, theme, night, "support-details");

            ((ListBox)view.FindName("OperatorSourceList")).SelectedValue = OperatorSourceFilter.Custom;
            ((TextBox)view.FindName("SearchBox")).Text = "Pith";
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            vm.FilteredOperators.Should().Equal(pith);
            Desc<OperatorCard>(view).Should().Contain(c => ((Operator)c.DataContext).Name == pith.Name);
            pith.AdditionalCovenants.Should().Equal("协防干员");
            pith.Normal.Skill.Should().BeNull();
            Save(view, theme, night, "custom-pith");
        }
        finally { host.Close(); }
    }

    public static void VerifyFilterSections(GameShopTheme theme, bool night)
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = data.LoadOperatorsAsync().GetAwaiter().GetResult();
        var equipment = data.LoadEquipmentAsync().GetAwaiter().GetResult();
        var covenants = data.LoadCovenantsAsync().GetAwaiter().GetResult();
        var directory = Directory.CreateTempSubdirectory("operator-filters-");
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var calculator = new CovenantCalculator(operators, covenants.Covenants, covenants.JobChangeEquipmentToCovenant);
        OperatorFilterSections ReadSections() => Task.Run(() => new SettingsManager(directory.FullName)
            .LoadOperatorFilterSectionsAsync()).GetAwaiter().GetResult();
        SidePanelWindow OpenPanel(OperatorBrowseViewModel vm)
        {
            vm.LoadOperators(operators);
            var equipmentVm = new EquipmentBrowseViewModel();
            equipmentVm.LoadEquipment(equipment.Equipment, covenants.Covenants.Select(c => c.Name), [], covenants.JobChangeEquipmentToCovenant);
            var panel = new SidePanelWindow(vm, equipmentVm, new(), new(), new(), new(),
                new(new LineupStore(Path.Combine(directory.FullName, "lineups"), calculator.EquipmentRules), calculator),
                new(calculator.EquipmentRules, Path.Combine(directory.FullName, "share")), operators, [], [],
                new SettingsManager(directory.FullName), theme, new(),
                appearance: new SidebarAppearance { Theme = theme, Night = { [theme] = night } })
            {
                Height = 820, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            panel.InitOperatorFilterSections(ReadSections());
            panel.Show();
            ThemeManager.Apply(theme, night);
            ((TabControl)panel.FindName("MainTabs")).SelectedItem = panel.FindName("CodexTab");
            var view = (OperatorBrowseView)panel.FindName("OperatorView");
            ((ToggleButton)view.FindName("FilterToggle")).IsChecked = true;
            Layout(panel);
            return panel;
        }

        void Layout(SidePanelWindow panel)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            panel.UpdateLayout();
        }

        ScrollViewer CheckFooter(FrameworkElement view, SidePanelWindow panel)
        {
            var scroll = Assert.Single(Desc<ScrollViewer>(view), s => s.Style == view.FindResource("FilterCardScroll"));
            var footer = Assert.Single(Desc<Border>(view), b => b.Style == view.FindResource("FilterCardFooter"));
            var card = (Border)((DockPanel)footer.Parent).Parent;
            var position = footer.TranslatePoint(new Point(), card);
            Assert.True(footer.IsVisible);
            Assert.Equal(new Thickness(0, 1, 0, 0), footer.BorderThickness);
            Assert.Equal(38, footer.ActualHeight, 0.1);
            Assert.Equal(scroll.TranslatePoint(new Point(), card).X, position.X, 0.1);
            Assert.Equal(scroll.ActualWidth, footer.ActualWidth, 0.1);
            Assert.Equal(card.ActualWidth - position.X, position.X + footer.ActualWidth, 0.1);
            var buttons = Desc<Button>(footer).ToArray();
            Assert.Equal(2, buttons.Length);
            Assert.All(buttons, b => Assert.Equal(30, b.ActualHeight, 0.1));
            Assert.Equal(6, buttons[0].TranslatePoint(new Point(), footer).X
                - buttons[1].TranslatePoint(new Point(buttons[1].ActualWidth, 0), footer).X, 0.1);
            scroll.ScrollToBottom();
            Layout(panel);
            var afterScroll = footer.TranslatePoint(new Point(), card);
            Assert.Equal(position.X, afterScroll.X, 0.1);
            Assert.Equal(position.Y, afterScroll.Y, 0.1);
            return scroll;
        }

        try
        {
            var vm = new OperatorBrowseViewModel();
            var panel = OpenPanel(vm);
            try
            {
                var root = (FrameworkElement)panel.Content;
                Assert.Equal(310, root.ActualWidth, 0.1);
                var view = (OperatorBrowseView)panel.FindName("OperatorView");
                var filterCard = (Border)view.FindName("FilterContentPanel");
                var filterScroll = CheckFooter(view, panel);
                Assert.Equal(194, filterScroll.ActualHeight, 0.1);
                Assert.True(filterScroll.VerticalOffset > 0);
                filterScroll.ScrollToTop();
                Layout(panel);
                var list = view.OperatorListControl;
                var fullyVisible = Desc<OperatorCard>(list).Count(card =>
                {
                    var top = card.TranslatePoint(new Point(), list).Y;
                    return card.IsVisible && top >= 0 && top + card.ActualHeight <= list.ActualHeight;
                });
                Assert.InRange(fullyVisible, 3, 5);
                Save(view, theme, night, "filter-height");
                var matchMode = (ToggleButton)view.FindName("CovenantMatchMode");
                var matchStyle = view.FindResource("MatchModeToggle");
                Assert.Same(matchMode, Assert.Single(Desc<ToggleButton>(filterCard), toggle => toggle.Style == matchStyle));
                matchMode.IsChecked = true;
                Assert.True(vm.CoreCovenantMatchAll);
                Assert.True(vm.OtherCovenantMatchAll);
                ((Button)view.FindName("ResetFiltersButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(matchMode.IsChecked);

                var trait = (Button)view.FindName("TraitFilterToggle");
                var timing = (Button)view.FindName("TimingFilterToggle");
                var traitChips = (ItemsControl)view.FindName("TraitFilterChips");
                var timingChips = (ItemsControl)view.FindName("TimingFilterChips");
                var tags = (ItemsControl)view.FindName("FilterTagsControl");
                var countLabel = (TextBlock)view.FindName("FilterMatchCount");
                var filterToggle = (ToggleButton)view.FindName("FilterToggle");

                Desc<ToggleButton>(traitChips).Single(button => button.DataContext is FilterChip { Value: "持续叠加" }).IsChecked = true;
                Desc<ToggleButton>(timingChips).Single(button => button.DataContext is FilterChip { Value: "休整期结束时" }).IsChecked = true;
                Layout(panel);
                var results = vm.FilteredOperators.ToArray();
                Assert.InRange(results.Length, 1, operators.Count - 1);

                void VerifySections(bool traitCollapsed, bool timingCollapsed)
                {
                    Assert.Equal(traitCollapsed ? Visibility.Collapsed : Visibility.Visible, traitChips.Visibility);
                    Assert.Equal(timingCollapsed ? Visibility.Collapsed : Visibility.Visible, timingChips.Visibility);
                    Assert.Equal(traitCollapsed ? "展开词条" : "收起词条", AutomationProperties.GetName(trait));
                    Assert.Equal(timingCollapsed ? "展开触发时机" : "收起触发时机", AutomationProperties.GetName(timing));
                    Assert.Equal(results, vm.FilteredOperators);
                    Assert.Equal($"符合条件 {results.Length} 名", countLabel.Text);
                    Assert.Equal(traitCollapsed || timingCollapsed, tags.IsVisible);
                    Assert.Equal(new[] { "持续叠加", "休整期结束时" }, tags.Items.Cast<FilterChip>().Select(chip => chip.Value));
                }

                void Click(Button button)
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var clock = Stopwatch.StartNew();
                    while (!button.IsEnabled && clock.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        Layout(panel);
                        Thread.Sleep(5);
                    }
                    Assert.True(button.IsEnabled);
                    Layout(panel);
                }

                VerifySections(false, false);
                Save(root, theme, night, "filters-310-covenant");
                filterScroll.ScrollToEnd();
                Layout(panel);
                Save(root, theme, night, "filters-310-expanded");
                Click(trait);
                VerifySections(true, false);
                Assert.Equal(new OperatorFilterSections { TraitCollapsed = true }, ReadSections());
                Save(root, theme, night, "filters-310-traits-collapsed");

                Click(trait);
                Click(timing);
                VerifySections(false, true);
                Assert.Equal(new OperatorFilterSections { TimingCollapsed = true }, ReadSections());
                Save(root, theme, night, "filters-310-timing-collapsed");

                var cardColor = ((SolidColorBrush)filterCard.Background).Color;
                Assert.Equal(255, cardColor.A);
                var contrast = new Dictionary<string, double>();
                foreach (var button in new[] { trait, timing })
                {
                    var bounds = button.TransformToAncestor(filterCard).TransformBounds(new Rect(button.RenderSize));
                    Assert.InRange(bounds.Right, bounds.Width, filterCard.ActualWidth);
                    Assert.InRange(bounds.Bottom, bounds.Height, filterCard.ActualHeight);
                    var ratio = Contrast(((SolidColorBrush)button.Foreground).Color, cardColor);
                    Assert.True(ratio >= 4.5, $"{button.Name}: contrast {ratio:F2}");
                    contrast.Add(button.Name, ratio);
                }
                File.WriteAllText(Path.Combine(TestOutput.Directory, "operator-catalogue", $"contrast-operator-filters-{theme}-{night}.json"),
                    JsonSerializer.Serialize(contrast));

                filterToggle.IsChecked = false;
                Layout(panel);
                Assert.True(tags.IsVisible);
                Assert.Equal(2, tags.Items.Count);

                var codex = (ListBox)panel.FindName("CodexSegment");
                codex.SelectedIndex = 1;
                var gear = (EquipmentBrowseView)panel.FindName("EquipmentView");
                gear.FilterToggle.IsChecked = true;
                Layout(panel);
                CheckFooter(gear, panel);
                Save(root, theme, night, "equipment-filter-footer");

                panel.ShowLineupsSegment(false);
                var lineups = (LineupListView)panel.FindName("LineupView");
                lineups.FilterToggle.IsChecked = true;
                Layout(panel);
                CheckFooter(lineups, panel);
                Save(root, theme, night, "lineup-filter-footer");
            }
            finally { panel.Close(); }

            var reopened = OpenPanel(new OperatorBrowseViewModel());
            try
            {
                var view = (OperatorBrowseView)reopened.FindName("OperatorView");
                Assert.Equal(Visibility.Visible, ((ItemsControl)view.FindName("TraitFilterChips")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((ItemsControl)view.FindName("TimingFilterChips")).Visibility);
            }
            finally { reopened.Close(); }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
            directory.Delete(true);
        }
    }

    private static double Contrast(Color foreground, Color background)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        var a = Luminance(foreground);
        var b = Luminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static void VerifyLayouts(bool night)
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        var vm = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.Default };
        var operators = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data")).LoadOperatorsAsync().GetAwaiter().GetResult();
        vm.LoadOperators(operators);
        var view = new OperatorBrowseView { DataContext = vm };
        string? tracked = null, banned = null;
        view.TrackingRequested += (name, _) => tracked = name;
        view.BanToggleRequested += (name, _) => banned = name;
        var host = new Window { Content = view, Width = 400, Height = 580, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var button = (Button)view.FindName("LayoutButton");
        void Layout() { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); view.UpdateLayout(); }
        void Cycle() { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout(); }
        try
        {
            host.Show();
            Layout();
            var tierRow = Desc<ItemsControl>(view).Single(c => ReferenceEquals(c.ItemsSource, vm.TierChips));
            var filters = (ToggleButton)view.FindName("FilterToggle");
            Assert.True(tierRow.IsVisible);
            Assert.False(filters.IsChecked);
            var source = (ListBox)view.FindName("OperatorSourceList");
            source.SelectedValue = OperatorSourceFilter.Custom;
            Layout();
            Assert.All(vm.TierChips, chip => Assert.Equal(0, chip.Count));
            source.SelectedValue = OperatorSourceFilter.Default;
            Layout();
            Assert.Equal(6, tierRow.Items.Count);
            foreach (var tier in new[] { 5, 6 })
            {
                var chip = vm.TierChips.Single(c => c.Value == tier.ToString());
                var tile = Desc<ToggleButton>(tierRow).Single(b => ReferenceEquals(b.DataContext, chip));
                tile.IsChecked = true;
                Layout();
                Assert.Equal(operators.Count(op => op.Tier == tier && op.IsAvailableForSelection), vm.MatchedCount);
                Assert.Equal(vm.MatchedCount, chip.Count);
                Assert.All(vm.FilteredOperators, op => Assert.Equal(tier, op.Tier));
                filters.IsChecked = true;
                Layout();
                Assert.True(tierRow.IsVisible);
                Assert.DoesNotContain(Desc<ItemsControl>((Border)view.FindName("FilterContentPanel")),
                    c => ReferenceEquals(c.ItemsSource, vm.TierChips));
                filters.IsChecked = false;
                tile.IsChecked = false;
                Layout();
            }
            for (int columns = 1; columns <= 3; columns++)
            {
                Layout();
                var cards = Desc<OperatorCard>(view).ToList();
                Assert.InRange(cards.Count, columns, vm.MatchedCount - 1);
                var first = cards[0];
                var location = first.TranslatePoint(new Point(), view);
                for (int i = 0; i < columns; i++)
                {
                    Assert.Equal(columns, cards[i].CatalogColumns);
                    Assert.Equal(location.Y, cards[i].TranslatePoint(new Point(), view).Y);
                    if (i > 0) Assert.True(cards[i].TranslatePoint(new Point(), view).X > location.X);
                }
                Assert.True(cards[columns].TranslatePoint(new Point(), view).Y > location.Y);
                Assert.Equal(columns == 3 ? Visibility.Collapsed : Visibility.Visible,
                    ((ItemsControl)first.FindName("CovenantChips")).Visibility);
                Save(view, GameShopTheme.Closure, night, $"layout-{columns}");
                if (columns < 3) Cycle();
            }
            var items = (ItemsControl)view.FindName("OperatorListControl");
            var scroll = Desc<ScrollViewer>(items).First();
            scroll.ScrollToVerticalOffset(650); Layout();
            for (int step = 0; step < 3; step++)
            {
                var anchor = Desc<OperatorCard>(items).First(c =>
                {
                    var y = c.TranslatePoint(new Point(), scroll).Y;
                    return y + c.ActualHeight > 0 && y < scroll.ViewportHeight;
                });
                var op = anchor.DataContext;
                var before = anchor.TranslatePoint(new Point(), scroll).Y;
                Cycle();
                var after = Desc<OperatorCard>(items).Single(c => ReferenceEquals(c.DataContext, op))
                    .TranslatePoint(new Point(), scroll).Y;
                Assert.InRange(Math.Abs(after - before), 0, 1);
            }
            vm.SearchText = "纯烬艾雅法拉"; Layout();
            var selected = Desc<OperatorCard>(view).Single();
            foreach (string name in new[] {"TrackButton", "BanButton"})
                ((Button)selected.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(vm.SearchText, tracked); Assert.Equal(vm.SearchText, banned);
            host.Width = 280; Layout();
            Save(view, GameShopTheme.Closure, night, "compact-narrow");
            Cycle();
            Assert.Equal("纯烬艾雅法拉", vm.SearchText);
            Assert.Equal(1, Desc<OperatorCard>(view).Single().CatalogColumns);
        }
        finally { host.Close(); }
    }

    private static IEnumerable<T> Desc<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T item) yield return item;
            foreach (var nested in Desc<T>(child)) yield return nested;
        }
    }

    private static void Save(FrameworkElement view, GameShopTheme theme, bool night, string suffix)
    {
        var directory = Path.Combine(TestOutput.Directory, "operator-catalogue");
        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, $"{theme}-{night}-{suffix}.png"));
        png.Save(file);
    }
}
