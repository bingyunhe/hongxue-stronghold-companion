using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class EditorRedesignViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task PickerSourceFiltersAndReset(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = data.LoadOperatorsAsync().GetAwaiter().GetResult();
        var custom = data.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        var selected = custom.Single(o => o.Name == "伊内丝");
        selected.SetRosterEntry(new(selected.Name, 6));
        var picker = new OperatorPickerWindow(operators.Concat(custom), "", new HashSet<string>(), includeUnselectedCustom: true)
            { Width = 800, Height = 520 };
        Run(picker, !night, () =>
        {
            var filters = (OperatorBrowseViewModel)picker.DataContext;
            var sources = picker.SourceList;
            var list = picker.OperatorsList;
            Assert.True(sources.IsVisible);
            Assert.False(picker.ScopeList.IsVisible);
            Assert.Equal(["全部", "默认", "自选"], sources.Items.Cast<ListBoxItem>().Select(i => (string)i.Content));
            Assert.Equal(0, sources.SelectedIndex);
            Assert.Equal(OperatorSourceFilter.All, filters.SelectedOperatorSource);
            Assert.True(picker.SearchBox.ActualWidth > 180);
            Assert.True(picker.SearchBox.TranslatePoint(new Point(picker.SearchBox.ActualWidth, 0), sources).X <= -7);
            var count = list.Items.Count;
            Assert.Contains(selected, list.Items.Cast<Operator>());
            Assert.Contains(list.Items.Cast<Operator>(), o => !o.IsCustom);
            var scroll = picker.FilterScroll;
            var bar = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
            var rail = (Border)bar.Template.FindName("Rail", bar);
            Assert.True(rail.IsVisible);
            var sidebar = (Border)((DockPanel)scroll.Parent).Parent;
            var right = rail.TranslatePoint(new Point(rail.ActualWidth, 0), sidebar).X;
            Assert.InRange(sidebar.ActualWidth - right, 1, 6);
            var content = (FrameworkElement)scroll.Content;
            Assert.True(content.TranslatePoint(new Point(content.ActualWidth, 0), rail).X <= -8);
            var tiers = Descendants<TextBlock>(scroll).Where(t => t.Name == "label" &&
                t.DataContext is FilterChip { Kind: FilterChipKind.Tier }).ToArray();
            Assert.Equal(6, tiers.Length);
            foreach (var label in tiers)
                Assert.Same(picker.FindResource($"Tier{((FilterChip)label.DataContext).Value}Brush"), label.Foreground);
            Save(picker, $"{theme}-{night}-source-all");

            sources.SelectedIndex = 1;
            Pump();
            Assert.Equal(OperatorSourceFilter.Default, filters.SelectedOperatorSource);
            var defaults = list.Items.Cast<Operator>().ToArray();
            Assert.NotEmpty(defaults);
            Assert.All(defaults, o => Assert.False(o.IsCustom));
            list.ScrollIntoView(defaults[^1]);
            Pump();
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(0));
            sources.SelectedIndex = 2;
            Pump();
            Assert.Equal(OperatorSourceFilter.Custom, filters.SelectedOperatorSource);
            Assert.Equal(count - defaults.Length, list.Items.Count);
            Assert.All(list.Items.Cast<Operator>(), o => Assert.True(o.IsCustom));
            Assert.Same(selected, list.Items[0]);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Contains(Descendants<TextBlock>(list), t => t.IsVisible && t.Text == "自选 · 未加入");
            var bars = Descendants<Border>(list).Where(b => b.Name == "bar").ToArray();
            Assert.Contains(bars, b => b.DataContext == selected && b.Background == picker.FindResource("Tier6Brush"));
            Assert.Contains(bars, b => b.DataContext is Operator { IsUnselectedCustom: true } &&
                b.Background == picker.FindResource("WarningTextBrush"));
            Save(picker, $"{theme}-{night}-source-custom");
            picker.SearchBox.Text = selected.Name;
            Pump();
            Assert.Same(selected, Assert.Single(list.Items.Cast<Operator>()));
            sources.SelectedIndex = 1;
            Pump();
            Assert.Empty(list.Items);
            Assert.Equal(selected.Name, picker.SearchBox.Text);
            sources.SelectedIndex = 2;
            picker.ResetFiltersButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Equal(0, sources.SelectedIndex);
            Assert.Equal(OperatorSourceFilter.All, filters.SelectedOperatorSource);
            Assert.Empty(picker.SearchBox.Text);
            Assert.Equal(count, list.Items.Count);
        });
    }, $"{nameof(PickerSourceFiltersAndReset)}-{theme}-{night}");

    [Fact]
    public Task PickerTierLabelsFollowThemeAndCustomSelection() => ui.RunAsync(() =>
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = data.LoadOperatorsAsync().GetAwaiter().GetResult();
        var custom = data.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        var chosen = custom[0];
        chosen.SetRosterEntry(new(chosen.Name, 6));
        var rows = Enumerable.Range(1, 6).Select(tier => operators.First(o => o.Tier == tier)).ToList();
        rows.AddRange([chosen, custom[1]]);
        var picker = new OperatorPickerWindow(rows, rows[4].Name, new HashSet<string>(), includeUnselectedCustom: true)
            { Width = 800, Height = 560 };
        Run(picker, true, () =>
        {
            var content = (FrameworkElement)picker.Content;
            var output = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "picker-tier"));
            string[] names = ["Ⅰ 阶", "Ⅱ 阶", "Ⅲ 阶", "Ⅳ 阶", "Ⅴ 阶", "Ⅵ 阶", "自选"];
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(theme, night);
                Pump();
                var contrast = new Dictionary<string, double>();
                var labels = Descendants<TextBlock>(picker.OperatorsList).Where(t => t.Name == "tierLabel").ToArray();
                Assert.Equal(8, labels.Length);
                var missing = Assert.Single(labels, t => t.DataContext == custom[1]);
                Assert.Equal(Visibility.Collapsed, missing.Visibility);
                Assert.Single(Descendants<Border>(picker.OperatorsList), b => b.Name == "unselectedBadge" && b.IsVisible && b.DataContext == custom[1]);
                var cards = Descendants<Border>(picker.OperatorsList).Where(b => b.Name == "row").ToArray();
                Assert.Equal(8, cards.Length);
                Assert.Same(picker.FindResource("AccentSoftBrush"), cards.Single(b => b.DataContext == rows[4]).Background);
                Save(picker, $"picker-tier-{theme}-{night}");
                foreach (var background in new[] { "CardBackgroundBrush", "CardHoverBrush", "AccentSoftBrush" })
                {
                    // 离屏窗口无指针，统一铺设各行状态的底色以检查全部等阶。
                    foreach (var card in cards) card.SetResourceReference(Border.BackgroundProperty, background);
                    Pump();
                    var image = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
                        96, 96, PixelFormats.Pbgra32);
                    image.Render(content);
                    UiVisualAssertions.SaveOptional(image, Path.Combine(output.FullName, $"{theme}-{night}-{background}.png"));
                    for (int i = 0; i < names.Length; i++)
                    {
                        var label = Assert.Single(labels, t => t.DataContext == rows[i]);
                        Assert.True(label.IsVisible);
                        Assert.Equal(names[i], label.Text);
                        var brush = i switch { 4 => "EliteTextBrush", 6 => "AccentBrush", _ => $"Tier{i + 1}Brush" };
                        Assert.Same(picker.FindResource(brush), label.Foreground);
                        UiVisualAssertions.VerifyContrast(contrast, $"{background}-{names[i]}", image, label, content, label.Foreground, new Point(1, 1));
                    }
                }
                foreach (var card in cards) card.ClearValue(Border.BackgroundProperty);
                File.WriteAllText(Path.Combine(output.FullName, $"contrast-{theme}-{night}.json"), System.Text.Json.JsonSerializer.Serialize(contrast));
            }
        });
    }, nameof(PickerTierLabelsFollowThemeAndCustomSelection));

    [Fact]
    public Task PickerSourcesRespectRunCandidatesAndCovenants() => ui.RunAsync(() =>
    {
        var regular = new Operator { Name = "默认", CoreCovenants = ["炎"] };
        var missing = new Operator { Name = "未加入", IsCustom = true };
        var hidden = new OperatorPickerWindow([regular, missing], "", new HashSet<string>());
        Assert.Equal(Visibility.Collapsed, hidden.SourceList.Visibility);
        hidden.Close();
        var selected = new Operator { Name = "已加入", IsCustom = true };
        selected.SetRosterEntry(new(selected.Name, 5));
        var run = new BanScreenResult([new("炎", false, 0), new("谢拉格", false, 0)], [new("迅捷", true, 0)], null, new HashSet<string>());
        var picker = new OperatorPickerWindow([regular, selected, missing], "", new HashSet<string>(), pickerRun: run)
            { Width = 800, Height = 600 };
        Run(picker, true, () =>
        {
            Assert.True(picker.SourceList.IsVisible);
            picker.SourceList.SelectedIndex = 2;
            Pump();
            Assert.Same(selected, Assert.Single(picker.OperatorsList.Items.Cast<Operator>()));
            var filters = (OperatorBrowseViewModel)picker.DataContext;
            Assert.Contains("谢拉格", filters.AvailableCoreCovenants);
            Assert.Contains("迅捷", filters.AvailableOtherCovenants);
            picker.ResetFiltersButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Contains(regular, picker.OperatorsList.Items.Cast<Operator>());
            Assert.DoesNotContain(missing, picker.OperatorsList.Items.Cast<Operator>());
        });
    }, nameof(PickerSourcesRespectRunCandidatesAndCovenants));

    [Fact]
    public Task CustomWarningSummarizesThreeNamesAndYieldsToValidationErrors() => ui.RunAsync(() =>
    {
        var ops = new[] { "甲", "乙", "丙", "丁" }.Select(name => new Operator { Name = name, IsCustom = true }).ToList();
        var source = new Lineup { Name = "测试", Slots = ops.Select(o => new LineupSlot { OperatorName = o.Name }).ToList() };
        var vm = new LineupEditorViewModel(source, ops, [], new CovenantCalculator(ops, [], new Dictionary<string, string>()));
        var editor = new LineupEditorWindow(vm, []);
        Assert.StartsWith("含 4 名未加入自选干员（甲、乙、丙等）", editor.EditorHint.Text);
        vm.Slots[0].TransformedCovenant = "旧转职";
        editor.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.NotEmpty(vm.ValidationError);
        Assert.Equal(vm.ValidationError, editor.EditorHint.Text);
        Assert.Null(editor.Result);
        editor.Close();
    }, nameof(CustomWarningSummarizesThreeNamesAndYieldsToValidationErrors));

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task CustomCandidateCanBePickedAndSaved(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = data.LoadOperatorsAsync().GetAwaiter().GetResult();
        var custom = data.LoadCustomOperatorsAsync().GetAwaiter().GetResult();
        var (covenants, map) = data.LoadCovenantsAsync().GetAwaiter().GetResult();
        var candidate = custom.Single(o => o.Name == "丰川祥子");
        candidate.SetRunEntry(false);
        if (night) candidate.Tier = 0;
        var selected = custom.Single(o => o.Name == "伊内丝");
        selected.SetRosterEntry(new(selected.Name, 5));
        var carried = custom.Single(o => o.Name == "令");
        carried.SetRunEntry(true, new(carried.Name, 6));
        var retired = new Operator { Name = "轮换下架", IsCustom = true, IsRotatedOut = true };
        operators.AddRange(custom);
        operators.Add(retired);
        var holdings = new OperatorPickerWindow(operators, "", new HashSet<string>());
        var available = ((OperatorBrowseViewModel)holdings.DataContext).FilteredOperators;
        Assert.DoesNotContain(candidate, available);
        Assert.Contains(carried, available);
        holdings.Close();

        var source = new Lineup { Name = "自选干员阵容", Slots = [new() { OperatorName = selected.Name }, new() { OperatorName = carried.Name }] };
        var vm = new LineupEditorViewModel(source, operators, [], new CovenantCalculator(operators, covenants, map));
        var editor = new LineupEditorWindow(vm, []);
        Run(editor, !night, () =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            Assert.False(editor.WarningIcon.IsVisible);
            editor.EditorContent.IsEnabledChanged += (_, e) =>
            {
                if ((bool)e.NewValue) return;
                var dialog = editor.OwnedWindows.OfType<OperatorPickerWindow>().Single();
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.Left = dialog.Top = -20000;
                dialog.Opacity = 0;
                dialog.ShowActivated = dialog.ShowInTaskbar = false;
                SetTestSize(dialog, !night);
            };
            OperatorPickerTests.RaiseMouse((UIElement)editor.SlotsHost.Items[2], Mouse.MouseUpEvent);
            Pump();
            var picker = Assert.Single(editor.OwnedWindows.OfType<OperatorPickerWindow>());
            var list = picker.OperatorsList;
            Assert.Contains(candidate, list.Items.Cast<Operator>());
            Assert.DoesNotContain(retired, list.Items.Cast<Operator>());
            picker.SearchBox.Text = candidate.Name;
            Pump();
            Assert.Same(candidate, Assert.Single(list.Items.Cast<Operator>()));
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.True(row.IsEnabled);
            var labels = Descendants<TextBlock>(row).Where(t => t.IsVisible).Select(t => t.Text).ToArray();
            Assert.Contains("自选 · 未加入", labels);
            Assert.DoesNotContain("自选", labels);
            var name = Descendants<TextBlock>(row).Single(t => t.Text == candidate.Name);
            Assert.True(name.ActualWidth >= name.FontSize * candidate.Name.Length);
            var badge = Descendants<TextBlock>(row).Single(t => t.Text == "自选 · 未加入");
            Assert.True(badge.TranslatePoint(new Point(badge.ActualWidth, 0), row).X <= row.ActualWidth);
            Save(picker, $"{theme}-{night}-custom-picker");
            OperatorPickerTests.RaiseMouse(row, Mouse.PreviewMouseDownEvent);
            OperatorPickerTests.RaiseMouse(row, Mouse.MouseUpEvent);
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (vm.Slots[2].OperatorName.Length == 0 && timeout.ElapsedMilliseconds < 3000) Pump();
            Assert.Equal(candidate.Name, picker.Result);
            Assert.Equal(candidate.Name, vm.Slots[2].OperatorName);
            editor.UpdateLayout();
            Save(editor, $"{theme}-{night}-custom-editor");
            Assert.Single(Descendants<TextBlock>(editor.SlotsHost), t => t.IsVisible && t.Text == "未加入自选");
            Assert.True(editor.WarningIcon.IsVisible);
            Assert.Equal("含 1 名未加入自选干员（丰川祥子），不影响保存；开局前请在「管理自选」中添加", editor.EditorHint.Text);
            void SelectPhase(LineupPhase phase) => editor.PhaseTabs.Children.OfType<Button>().Single(b => Equals(b.DataContext, phase))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SelectPhase(LineupPhase.前期);
            Assert.False(editor.WarningIcon.IsVisible);
            SelectPhase(LineupPhase.后期);
            Assert.True(editor.WarningIcon.IsVisible);
            Assert.True(editor.SaveButton.IsEnabled);
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        Assert.Equal(candidate.Name, editor.Result!.Slots[2].OperatorName);
        Assert.False(candidate.IsSelectedCustom);
    }, $"{nameof(CustomCandidateCanBePickedAndSaved)}-{theme}-{night}");

    internal static void Verify(GameShopTheme theme, bool night)
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"));
        var operators = data.LoadOperatorsAsync().GetAwaiter().GetResult();
        var (equipment, _) = data.LoadEquipmentAsync().GetAwaiter().GetResult();
        var (covenants, map) = data.LoadCovenantsAsync().GetAwaiter().GetResult();
        var strategies = data.LoadStrategiesAsync().GetAwaiter().GetResult();
        var calculator = new CovenantCalculator(operators, covenants, map);
        SearchMatch.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "search_keys.json"));
        var gear = equipment.Where(e => e.Type != EquipmentType.JobChange && e.Name != CovenantCalculator.ShapeshifterEquipment)
            .OrderBy(e => e.Tier).Take(4).ToList();
        var people = operators.Where(o => !o.IsCustom && o.RequiredStrategyId.Length == 0).Take(4).ToList();
        foreach (var wide in new[] { false, true })
        {
            ThemeManager.Apply(theme, night);
            var prefix = $"{theme}-{night}-{(wide ? "wide" : "narrow")}";
            var savedStrategies = new List<LineupStrategySlot>
            {
                new() { StrategyId = strategies[0].Id, Tags = [StrategyTag.阵容核心, StrategyTag.优选] },
                new() { StrategyId = "shared-unknown", Tags = [StrategyTag.优选, StrategyTag.次选] },
                new() { StrategyId = strategies[1].Id, Tags = [StrategyTag.次选] },
            };
            var source = new Lineup
            {
                Name = "编辑器回归", SourceUrl = "https://www.skland.com/article?id=example",
                Slots = [new() { OperatorName = people[0].Name, IsElite = true, Equipments = [gear[0].Name],
                    CandidateEquipments = [new() { Name = gear[1].Name, IsPriority = true }], Tags = [LineupTag.阵容核心] },
                    new() { OperatorName = people[1].Name, IsElite = true }],
                EarlySlots = [new() { OperatorName = people[2].Name }], MidSlots = [new() { OperatorName = people[3].Name }],
                SupportSlots = [new() { OperatorName = people[2].Name, Tags = [LineupTag.输出] }],
                Strategies = savedStrategies, TargetCovenants = [new() { Name = "乌萨斯", Tier = 2 }]
            };
            var vm = new LineupEditorViewModel(source, operators, equipment, calculator);
            var editor = new LineupEditorWindow(vm, strategies);
            Run(editor, wide, () =>
            {
                ((Button)editor.FindName("SourcePageButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.UpdateLayout(); Pump();
                ((FrameworkElement)editor.FindName("SourcePanel")).IsVisible.Should().BeTrue();
                ((Button)editor.FindName("LineupPageButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.UpdateLayout(); Pump();
                ((TextBox)editor.FindName("LineupNameBox")).ActualWidth.Should().BeGreaterThan(100);
                ((FrameworkElement)((ItemsControl)editor.FindName("SlotsHost")).Items[0]).ActualWidth.Should().BeGreaterThanOrEqualTo(200);
                var first = (FrameworkElement)editor.SlotsHost.Items[0];
                var second = (FrameworkElement)editor.SlotsHost.Items[1];
                Assert.True(first.TranslatePoint(new Point(first.ActualWidth, 0), second).X <= 0.5);
                Assert.Equal(0, first.TranslatePoint(default, second).Y, 1);
                Assert.True(editor.EditorStageScroll.ViewportHeight > 0);
                Assert.Equal(wide, editor.CovenantPanel.ActualWidth == 236);
                Descendants<CheckBox>(editor).Should().Contain(c => Equals(c.Content, "精锐") && c.IsChecked == true);
                var stuntRow = Descendants<DockPanel>((StackPanel)editor.FindName("CovenantList"))
                    .Single(row => PanelToolTip.GetCovenant(row) == "绝技");
                Descendants<TextBlock>(stuntRow).Where(t => t.IsVisible && t.Text.Length > 0)
                    .Select(t => t.Text).Should().BeEquivalentTo("绝技", "I");
                Save(editor, prefix + "-editor");
                if (!wide)
                {
                    editor.Width = 1024 / 1.5;
                    second.BringIntoView();
                    Pump();
                    Assert.Equal(0, first.TranslatePoint(default, second).Y, 1);
                    Assert.True(second.TranslatePoint(new Point(second.ActualWidth, 0), editor.EditorStageScroll).X <= editor.EditorStageScroll.ActualWidth);
                    Save(editor, prefix + "-editor-150", 1.5);
                }
                ((Button)editor.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            editor.Result.Should().NotBeNull();
            editor.Result!.SourceUrl.Should().Be(source.SourceUrl);
            editor.Result.Slots[0].CandidateEquipments.Single().IsPriority.Should().BeTrue();
            editor.Result.Strategies[0].Tags.Should().Equal(source.Strategies[0].Tags);
            editor.Result.EarlySlots.Should().BeEquivalentTo(source.EarlySlots);
            editor.Result.MidSlots.Should().BeEquivalentTo(source.MidSlots);
            editor.Result.SupportSlots.Should().BeEquivalentTo(source.SupportSlots);

            var picker = new OperatorPickerWindow(operators, "", new HashSet<string>());
            Run(picker, wide, () =>
            {
                var candidates = picker.OperatorsList;
                Assert.True(VirtualizingPanel.GetIsVirtualizing(candidates));
                Assert.Equal(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(candidates));
                var left = Assert.IsType<ListBoxItem>(candidates.ItemContainerGenerator.ContainerFromIndex(0));
                var right = Assert.IsType<ListBoxItem>(candidates.ItemContainerGenerator.ContainerFromIndex(1));
                Assert.Equal(0, left.TranslatePoint(default, right).Y, 1);
                Assert.True(left.TranslatePoint(new Point(left.ActualWidth, 0), right).X <= 0.5);
                Assert.True(right.TranslatePoint(new Point(right.ActualWidth, 0), candidates).X <= candidates.ActualWidth);
                Assert.True(right.ActualWidth >= 180);
                Assert.Null(candidates.ItemContainerGenerator.ContainerFromIndex(candidates.Items.Count - 1));
                Save(picker, prefix + "-roster");
                if (!wide)
                {
                    picker.Width = 1024 / 1.5;
                    Pump();
                    Assert.True(right.TranslatePoint(new Point(right.ActualWidth, 0), candidates).X <= candidates.ActualWidth);
                    Save(picker, prefix + "-roster-150", 1.5);
                    picker.Width = picker.MinWidth;
                }
                var search = (TextBox)picker.FindName("SearchBox");
                var chosen = operators.First(o => !o.IsCustom && o.RequiredStrategyId.Length == 0 && SearchMatch.InitialsOf(o.Name).Length > 0);
                search.Text = SearchMatch.InitialsOf(chosen.Name).ToUpperInvariant();
                Pump();
                var list = (ListBox)picker.FindName("OperatorsList");
                list.Items.Cast<Operator>().Should().Contain(o => o.Name == chosen.Name);
                Save(picker, prefix + "-operators");
                picker.Close();
            });
            picker.Result.Should().BeNull("closing a picker is cancellation");

            var single = new EquipmentPickerWindow(equipment, calculator.EquipmentRules, people[0].Name + " · 装备格 2", gear[0].Name, false);
            Run(single, wide, () =>
            {
                var list = (ListBox)single.FindName("ItemsList");
                var row = list.Items.Cast<EquipmentPickRow>().Single(r => r.Name == gear[2].Name);
                list.ScrollIntoView(row);
                Pump();
                MouseClick((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row));
                ((ListBox)single.FindName("CoreMode")).SelectedIndex = 1;
                Save(single, prefix + "-equipment");
                ((Button)single.FindName("ConfirmButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            single.Result.Should().Be(gear[2].Name);
            single.IsCoreEquipment.Should().BeTrue();

            var candidates = new EquipmentPickerWindow(equipment, calculator.EquipmentRules, people[0].Name,
                [new() { Name = gear[1].Name }], [gear[0].Name]);
            Run(candidates, wide, () =>
            {
                var list = (ListBox)candidates.FindName("ItemsList");
                list.Items.Cast<EquipmentPickRow>().Should().NotContain(r => r.Name == gear[0].Name);
                var row = list.Items.Cast<EquipmentPickRow>().Single(r => r.Name == gear[2].Name);
                list.ScrollIntoView(row);
                Pump();
                var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
                MouseClick(container);
                Pump();
                Descendants<Button>(container).Single(b => Equals(b.ToolTip, "设为优先")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                row.IsPriority.Should().BeTrue();
                ((TextBox)candidates.FindName("SearchBox")).Text = gear[1].Name;
                Pump();
                ((TextBox)candidates.FindName("SearchBox")).Clear();
                Pump();
                Save(candidates, prefix + "-candidates");
                ((Button)candidates.FindName("ConfirmButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            candidates.Candidates.Should().HaveCount(2);
            candidates.Candidates!.Single(c => c.Name == gear[2].Name).IsPriority.Should().BeTrue();
            candidates.Candidates.Single(c => c.Name == gear[1].Name).IsPriority.Should().BeFalse();

            var strategy = new StrategyPickerWindow(strategies, savedStrategies);
            Run(strategy, wide, () =>
            {
                ((ItemsControl)strategy.FindName("ChosenList")).Items.Count.Should().Be(2, "multiple known strategies remain selected");
                Save(strategy, prefix + "-strategies");
                Descendants<Button>(strategy).Single(b => Equals(b.Content, "完成")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            strategy.Picked.Should().HaveCount(3);
            strategy.Picked.Select(s => s.StrategyId).Should().Equal(savedStrategies.Select(s => s.StrategyId));
            strategy.Picked[0].Tags.Should().Equal(StrategyTag.阵容核心, StrategyTag.优选);
            strategy.Picked.Single(s => s.StrategyId == "shared-unknown").Tags.Should().Equal(StrategyTag.优选, StrategyTag.次选);
            vm.SetStrategies(strategy.Picked);
            vm.ToLineup().Strategies.Should().BeEquivalentTo(savedStrategies);

            var crowded = new StrategyPickerWindow(strategies, []);
            Run(crowded, wide, () =>
            {
                var list = (ListBox)crowded.FindName("ItemsList");
                var rows = list.Items.Cast<StrategyPickRow>().Take(10).ToList();
                foreach (var row in rows)
                {
                    list.ScrollIntoView(row);
                    Pump();
                    MouseClick((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row));
                    Pump();
                }
                ((ItemsControl)crowded.FindName("ChosenList")).Items.Count.Should().Be(9);
                rows[9].IsChosen.Should().BeFalse("a tenth choice must not be silently discarded when saved");
                ((TextBlock)crowded.FindName("HintText")).Text.Should().Contain("9");
                Save(crowded, prefix + "-strategy-capacity");
                Descendants<Button>(crowded).Single(b => Equals(b.Content, "完成")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            crowded.Picked.Should().HaveCount(9);

            var target = new TargetPickerWindow(covenants, vm.ComputeLate(), vm.TargetCovenants.ToList(), vm.HasSecondTier);
            Run(target, wide, () =>
            {
                var icons = Descendants<CovenantIcon>(target).ToList();
                icons.Should().HaveCount(24);
                icons.Should().NotContain(icon => icon.Covenant == "绝技" || icon.Covenant == "乌萨斯");
                foreach (var icon in icons)
                {
                    var glyph = Descendants<Border>(icon).Single();
                    glyph.OpacityMask.Should().BeOfType<ImageBrush>();
                    glyph.Visibility.Should().Be(Visibility.Visible);
                    var bitmap = new RenderTargetBitmap((int)icon.ActualWidth, (int)icon.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(icon);
                    var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                    bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                    var sample = Enumerable.Range(0, pixels.Length / 4).MaxBy(i => pixels[i * 4 + 3]) * 4;
                    var alpha = pixels[sample + 3];
                    alpha.Should().BeGreaterThan((byte)20, $"{icon.Covenant} must visibly render");
                    var color = ((SolidColorBrush)icon.Brush!).Color;
                    Math.Abs(pixels[sample] - color.B * alpha / 255).Should().BeLessThanOrEqualTo(3);
                    Math.Abs(pixels[sample + 1] - color.G * alpha / 255).Should().BeLessThanOrEqualTo(3);
                    Math.Abs(pixels[sample + 2] - color.R * alpha / 255).Should().BeLessThanOrEqualTo(3);
                }
                var cells = Descendants<Button>(target).Where(b => b.Tag is string).ToList();
                cells.Should().NotContain(b => Equals(b.Tag, "乌萨斯"));
                var arcane = cells.Single(b => Equals(b.Tag, "奥术"));
                arcane.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                target.Picked.Should().Equal(("奥术", 1));
                arcane.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                target.Picked.Should().Equal(("奥术", 2));
                arcane.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                target.Picked.Should().BeEmpty();
                arcane.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Save(target, prefix + "-targets");
                ((Button)target.FindName("ConfirmButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            target.Picked.Should().Equal(("奥术", 1));
            source.Slots[0].CandidateEquipments.Single().IsPriority.Should().BeTrue();
            source.Strategies[0].Tags.Should().Equal(StrategyTag.阵容核心, StrategyTag.优选);
        }
        var clear = new StrategyPickerWindow(strategies, [new() { StrategyId = "shared-unknown", Tags = [StrategyTag.优选] }]);
        Run(clear, false, () =>
        {
            Descendants<Button>(clear).Single(b => Equals(b.Content, "全部取消")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Descendants<Button>(clear).Single(b => Equals(b.Content, "完成")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        clear.Picked.Should().BeEmpty("explicitly clearing strategies also clears unrecognised saved strategies");
    }

    internal static void VerifyStrategyOrder()
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var strategies = data.LoadStrategiesAsync().GetAwaiter().GetResult().Take(9).ToList();
        List<LineupStrategySlot> saved =
        [
            new() { StrategyId = strategies[6].Id },
            new() { StrategyId = strategies[3].Id, Tags = [StrategyTag.次选] },
            new() { StrategyId = strategies[5].Id, Tags = [StrategyTag.次选, StrategyTag.阵容核心] },
            new() { StrategyId = strategies[4].Id, Tags = [StrategyTag.优选] },
            new() { StrategyId = strategies[1].Id, Tags = [StrategyTag.阵容核心] },
            new() { StrategyId = strategies[2].Id }
        ];
        var dialog = new StrategyPickerWindow(strategies, saved);
        var expected = new[] { 1, 5, 4, 3, 2, 6, 0, 7, 8 }.Select(i => strategies[i].Id).ToArray();
        Run(dialog, true, () =>
        {
            var rows = dialog.ItemsList.Items.Cast<StrategyPickRow>().ToList();
            rows.Select(r => r.Id).Should().Equal(expected);
            dialog.ChosenList.Items.Cast<StrategyPickRow>().Select(r => r.Id).Should().Equal(expected.Take(6));
            rows[1].IsCore.Should().BeTrue();
            dialog.KindList.SelectedIndex = 2;
            dialog.ItemsList.Items.Cast<StrategyPickRow>().Should().Equal(rows.Where(r => r.IsActive));
            dialog.KindList.SelectedIndex = 0;
            dialog.SearchBox.Text = rows[0].Name;
            dialog.ItemsList.Items.Cast<StrategyPickRow>().First().Should().BeSameAs(rows[0]);
            dialog.SearchBox.Clear(); Pump();
            var item = (ListBoxItem)dialog.ItemsList.ItemContainerGenerator.ContainerFromItem(rows[0]);
            var second = Descendants<ToggleButton>(item).Single(b => Equals(b.Content, "次选"));
            ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(second)).Toggle();
            rows[0].TagText.Should().Be("次选");
            Pump();
            Descendants<TextBlock>(dialog.ChosenList).Should().Contain(b => b.DataContext == rows[0] && b.Text == "次选");
            dialog.ItemsList.Items.Cast<StrategyPickRow>().Select(r => r.Id).Should().Equal(expected);
            Descendants<Button>(dialog).Single(b => Equals(b.Content, "完成")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        dialog.Picked.Select(s => s.StrategyId).Should().Equal(saved.Select(s => s.StrategyId));
        var reopened = new StrategyPickerWindow(strategies, dialog.Picked);
        Run(reopened, true, () =>
        {
            var rows = reopened.ItemsList.Items.Cast<StrategyPickRow>().ToList();
            rows.Take(4).Select(r => r.Id).Should().Equal(new[] { 5, 4, 1, 3 }.Select(i => strategies[i].Id));
            rows[2].IsSecond.Should().BeTrue();
            rows[0].Tag = StrategyTag.次选;
            MouseClick((ListBoxItem)reopened.ItemsList.ItemContainerGenerator.ContainerFromItem(rows[2]));
            reopened.Close();
        });
        dialog.Picked.Single(s => s.StrategyId == strategies[5].Id).Tags.Should().Equal(StrategyTag.次选, StrategyTag.阵容核心);
        dialog.Picked.Single(s => s.StrategyId == strategies[1].Id).Tags.Should().Equal(StrategyTag.次选);
        var plain = new StrategyPickerWindow(strategies, saved.Where(s => s.Tags.Count == 0));
        plain.ItemsList.Items.Cast<StrategyPickRow>().Take(2).Select(r => r.Id).Should().Equal(strategies[2].Id, strategies[6].Id);
        plain.Close();
    }

    internal static void VerifyStrategyViewport(bool night)
    {
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var strategies = data.LoadStrategiesAsync().GetAwaiter().GetResult();
        ThemeManager.Apply(GameShopTheme.Closure, night);
        const double scale = 1.2;
        WindowUiScale.Initialize(new SidebarAppearance { UiScale = scale });
        foreach (var wide in new[] { true, false })
        {
            var dialog = new StrategyPickerWindow(strategies, [])
            {
                Width = Math.Floor(800 / scale), Height = Math.Floor(600 / scale)
            };
            Run(dialog, wide, () =>
            {
                var list = dialog.ItemsList;
                var row = list.Items.Cast<StrategyPickRow>().Single(r => r.Name == "众志合一");
                var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
                var viewport = Descendants<ScrollContentPresenter>(list).Single();
                MouseClick(Descendants<TextBlock>(item).Single(t => t.Text == row.Name));
                Pump();
                row.IsChosen.Should().BeTrue();
                double CheckButtons()
                {
                    var current = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
                    var buttons = Descendants<ToggleButton>(current).ToArray();
                    buttons.Select(b => b.Content).Should().Equal("核心", "优选", "次选");
                    foreach (var button in buttons)
                    {
                        button.IsVisible.Should().BeTrue();
                        var left = button.TranslatePoint(new Point(), viewport).X;
                        left.Should().BeGreaterThanOrEqualTo(0);
                        (left + button.ActualWidth).Should().BeLessThanOrEqualTo(viewport.ActualWidth + 0.5,
                            $"{button.Content} must fit before the scrollbar at width {dialog.ActualWidth}");
                        var middle = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), viewport);
                        var hit = viewport.InputHitTest(middle) as DependencyObject;
                        (hit == button || hit != null && button.IsAncestorOf(hit)).Should().BeTrue();
                    }
                    return buttons[2].TranslatePoint(new Point(), viewport).X;
                }
                Save(dialog, $"strategy-first-{night}-{dialog.Width}");
                var first = CheckButtons();
                var second = Descendants<ToggleButton>(item).Single(b => Equals(b.Content, "次选"));
                MouseClick(second);
                ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(second)).Toggle();
                row.IsChosen.Should().BeTrue();
                row.Tag.Should().Be(StrategyTag.次选);
                list.ScrollIntoView(list.Items[list.Items.Count - 1]); Pump();
                list.ScrollIntoView(row); Pump();
                CheckButtons().Should().BeApproximately(first, 1);
                dialog.KindList.SelectedIndex = 1; Pump();
                CheckButtons().Should().BeApproximately(first, 1);
                dialog.Close();
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DuplicatePickerAndAlwaysTrackAtMinimumWidth(bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(GameShopTheme.Closure, night);
        Operator[] operators = [new() { Name = "角峰", Tier = 2 }, new() { Name = "Pith", RequiredStrategyId = PlannerStrategies.PithId }];
        var calculator = new CovenantCalculator(operators, [], new Dictionary<string, string>());
        var vm = new LineupEditorViewModel(new Lineup { Name = "同名", Slots = [new() { OperatorName = "角峰" }] }, operators, [], calculator);
        var editor = new LineupEditorWindow(vm, []) { Width = 760, Height = 600 };
        Run(editor, false, () =>
        {
            var toggle = editor.AllowDuplicateOperatorsToggle;
            Assert.False(toggle.IsChecked);
            Assert.False(editor.PickerContext(1).AllowDuplicate);
            Assert.True(toggle.IsVisible && toggle.ActualWidth > 0);
            Assert.True(toggle.TranslatePoint(new Point(toggle.ActualWidth, 0), editor.TargetCovenantPanel).X <= editor.TargetCovenantPanel.ActualWidth);
            Assert.True(editor.FillTargetsButton.TranslatePoint(new Point(editor.FillTargetsButton.ActualWidth, 0), toggle).X <= 0);
            toggle.IsChecked = true;
            var context = editor.PickerContext(1);
            Assert.True(context.AllowDuplicate);
            Assert.Contains("角峰", context.InLineup);
            var picker = new OperatorPickerWindow(operators, "", new HashSet<string>(), context) { Width = 800, Height = 600 };
            Run(picker, true, () =>
            {
                ListBoxItem Row(Operator op) => Assert.IsType<ListBoxItem>(picker.OperatorsList.ItemContainerGenerator.ContainerFromItem(op));
                Assert.False(Row(operators[1]).IsEnabled);
                var row = Row(operators[0]);
                Assert.True(row.IsEnabled);
                Assert.Contains(Descendants<TextBlock>(row), t => t.IsVisible && t.Text == "已在阵容");
                OperatorPickerTests.RaiseMouse(row, Mouse.PreviewMouseDownEvent);
                OperatorPickerTests.RaiseMouse(row, Mouse.MouseUpEvent);
            });
            Assert.Equal("角峰", picker.Result);
            vm.SetSlotOperator(1, picker.Result!);
            var check = Assert.Single(Descendants<CheckBox>(editor.SlotsHost), c => Equals(c.Content, "持续追踪"));
            check.IsChecked = true;
            Pump();
            Assert.True(vm.Slots[0].AlwaysTrack);
            var card = (Border)editor.SlotsHost.Items[0];
            var menu = Assert.Single(card.ContextMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, "持续追踪"));
            Assert.True(menu.IsChecked);
            Save(editor, $"duplicate-Closure-{night}-{editor.ActualWidth}");
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        var reopened = new LineupEditorViewModel(editor.Result!, operators, [], calculator);
        Assert.Equal([true, false], reopened.ToLineup().Slots.Select(s => s.AlwaysTrack));
        Assert.True(reopened.CopySlotToPhase(0, LineupPhase.前期));
        Assert.True(Assert.Single(reopened.ToLineup().EarlySlots).AlwaysTrack);
        reopened.SetSlotOperator(0, "蓝毒");
        Assert.False(reopened.Slots[0].AlwaysTrack);
    }, $"{nameof(DuplicatePickerAndAlwaysTrackAtMinimumWidth)}-{night}");

    private static void SetTestSize(Window dialog, bool wide)
    {
        dialog.Width = wide ? Math.Min(dialog.Width, 800) : dialog.MinWidth;
        dialog.Height = Math.Min(dialog.Height, !wide && dialog is LineupEditorWindow or OperatorPickerWindow ? 460 : 600);
    }

    internal static void Run(Window dialog, bool wide, Action action)
    {
        dialog.ShowActivated = false; dialog.ShowInTaskbar = false; dialog.Opacity = 0;
        dialog.WindowStartupLocation = WindowStartupLocation.Manual; dialog.Left = -20000; dialog.Top = -20000;
        SetTestSize(dialog, wide);
        var operation = dialog.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                Pump();
                Assert.InRange(dialog.ActualWidth, 1, 800);
                Assert.InRange(dialog.ActualHeight, 1, 600);
                action();
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        dialog.ShowDialog();
        operation.Task.GetAwaiter().GetResult();
    }

    private static void Save(Window dialog, string name, double scale = 1)
    {
        Pump();
        var content = (FrameworkElement)dialog.Content;
        var output = Path.Combine(TestOutput.Directory, "editor-redesign");
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * scale),
            (int)Math.Ceiling(content.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(content);
        UiVisualAssertions.SaveOptional(bitmap, Path.Combine(output, name + ".png"));
        foreach (var button in Descendants<Button>(content).Where(b => b.IsVisible &&
            (b.Name is "SaveButton" or "ConfirmButton" or "ClearSlotButton" || b.Content is "完成" or "清空本阶段")))
        {
            var bounds = button.TransformToAncestor(content).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            bounds.Left.Should().BeGreaterThanOrEqualTo(0);
            bounds.Right.Should().BeLessThanOrEqualTo(content.ActualWidth + 0.5);
            bounds.Top.Should().BeGreaterThanOrEqualTo(0);
            bounds.Bottom.Should().BeLessThanOrEqualTo(content.ActualHeight + 0.5);
        }
    }

    private static void MouseClick(UIElement element) => element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent });
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T value) yield return value;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
