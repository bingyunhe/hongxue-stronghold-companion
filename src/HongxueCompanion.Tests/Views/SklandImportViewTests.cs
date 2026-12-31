using System.Diagnostics;
using System.Reflection;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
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
using HongxueCompanion.Tests.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class SklandImportViewTests(WpfTestHost ui)
{
    [Trait("Layer", "ThemeMatrix")]
    [Theory]
    [InlineData(GameShopTheme.Terminal, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Ursus, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task NarrowGuideCards(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = store.LoadOperatorsAsync();
        var custom = store.LoadCustomOperatorsAsync();
        var covenants = store.LoadCovenantsAsync();
        var strategies = store.LoadStrategiesAsync();
        Complete(Task.WhenAll(ops, custom, covenants, strategies));
        var operators = ops.Result.Concat(custom.Result).ToList();
        var calc = new CovenantCalculator(operators, covenants.Result.Covenants, covenants.Result.JobChangeEquipmentToCovenant);
        var page = SklandGuideQueryTests.BrowsePage();
        var second = page["data"]!["list"]![1]!;
        second["poster"]!["nickname"] = "这是一位名字很长很长的攻略作者";
        second["guide"]!["auditStatus"] = 1;
        second["rts"] = JsonNode.Parse("""{"collected":"9","liked":"123"}""");
        second["rel"] = JsonNode.Parse("""{"collected":false,"liked":true}""");
        using var handler = new CatalogueHandler(page.ToJsonString(),
            """{"code":0,"data":{"versionInfo":{"seasonId":"act3autochess"},"bonds":[],"strategies":[]}}""");
        using var http = new System.Net.Http.HttpClient(handler);
        var dir = Directory.CreateTempSubdirectory("guide-view-");
        var browse = new OperatorBrowseViewModel();
        browse.LoadOperators(operators);
        var panel = new SidePanelWindow(browse, new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(dir.FullName, "lineups"), calc.EquipmentRules), calc),
            new(calc.EquipmentRules, dir.FullName, http), operators, [], strategies.Result.ToList(),
            new SettingsManager(dir.FullName), theme, new() { FreeMovement = true }, covenants: calc.AllCovenants)
        {
            Width = 376, Height = Math.Min(600, SystemParameters.WorkArea.Height), Opacity = 0,
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000
        };
        var view = panel.SklandView;
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Capture(string name)
        {
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Save(panel, $"browse-{theme}-{night}-{name}");
        }
        try
        {
            panel.Show();
            ThemeManager.Apply(theme, night);
            panel.ShowLineupsSegment(false);
            ((ListBox)panel.FindName("LineupsSegment")).SelectedIndex = 2;
            Complete(view.ShowAsync());
            var content = (FrameworkElement)panel.LineupsTab.Content;
            var watch = Stopwatch.StartNew();
            while ((content.Opacity < .999 || view.Opacity < .999) && watch.Elapsed < TimeSpan.FromSeconds(5))
                panel.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.True(content.Opacity >= .999 && view.Opacity >= .999);
            Capture("square");
            VerifyToolbar(view);
            Assert.InRange(((FrameworkElement)panel.Content).ActualWidth, 374, 378);
            Assert.Equal(27, view.Search.ActualHeight);
            Assert.Equal(2, view.Cards.Items.Count);
            var cards = Descendants<Button>(view.Cards).Where(b => b.Tag == null).ToArray();
            Assert.Equal(2, cards.Length);
            var authors = cards.Select(c => Descendants<TextBlock>(c).Single(t => t.Text == ((SklandBrowseGuide)c.DataContext).Author)).ToArray();
            var dates = cards.Select(c => Descendants<TextBlock>(c).Single(t => t.Text == ((SklandBrowseGuide)c.DataContext).ShortPublished)).ToArray();
            var collect = cards.Select(c => Descendants<Button>(c).Single(b => Equals(b.Tag, "collected"))).ToArray();
            var like = cards.Select(c => Descendants<Button>(c).Single(b => Equals(b.Tag, "liked"))).ToArray();
            Assert.Equal(("★ 45", "已收藏 45"), (collect[0].Content, collect[0].ToolTip));
            Assert.Equal(("☆ 9", "收藏 9"), (collect[1].Content, collect[1].ToolTip));
            Assert.Equal(("♡ 12", "赞 12"), (like[0].Content, like[0].ToolTip));
            Assert.Equal(("♥ 123", "已赞 123"), (like[1].Content, like[1].ToolTip));
            Assert.Equal(authors[1].Text, authors[1].ToolTip);
            Assert.Equal(TextTrimming.CharacterEllipsis, authors[1].TextTrimming);
            Assert.Equal(TextWrapping.NoWrap, authors[1].TextWrapping);
            Assert.Contains(Descendants<TextBlock>(cards[1]), t => t.Text == "审核中" && t.IsVisible);
            foreach (FrameworkElement[] column in new FrameworkElement[][] { authors, dates, collect, like })
                Assert.Equal(column[0].TranslatePoint(new(), view.Cards).X, column[1].TranslatePoint(new(), view.Cards).X, 1);
            Assert.Empty(Descendants<CovenantIcon>(view.Cards));
            var portraits = Descendants<Grid>(cards[0]).Where(g => Equals(g.Tag, "Operator")).ToArray();
            Assert.Equal(9, portraits.Length);
            AvatarStripAssertions.Check(portraits, 9);
            foreach (var (width, columns) in new[] { (280, 6), (310, 7) })
            {
                panel.Width = width;
                Capture($"square-{width}");
                Assert.Equal(width, ((FrameworkElement)panel.Content).ActualWidth, 1);
                AvatarStripAssertions.Check(portraits, columns);
                Assert.Equal(0, view.ListScroll.ScrollableWidth);
            }
            panel.Width = 376;
            panel.UpdateLayout();
            Assert.All(portraits, p => Assert.All(Descendants<Border>(p), b => Assert.Equal(new CornerRadius(0), b.CornerRadius)));
            Assert.DoesNotContain(Descendants<Border>(view.Cards), b => b.Name == "TierBadge");
            Assert.DoesNotContain(Descendants<TextBlock>(view.Cards), t => t.Name == "TierText");
            var portrait = portraits.Single(p => ((SklandBrowsePortrait)p.DataContext).Name == "空弦");
            var hover = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { true }, null)!;
            portrait.RaiseEvent(hover);
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var portraitTip = Assert.IsType<HoverDetails>(portrait.ToolTip);
            Assert.True(portraitTip.IsOpen);
            Assert.Equal("空弦", Assert.IsType<OperatorHoverContext>(portraitTip.DataContext).Operator.Name);
            Assert.Contains(Descendants<TextBlock>(portraitTip), t => t.Name == "numeral" && t.IsVisible && t.Text.Length > 0);
            portraitTip.Close();
            Assert.DoesNotContain(Descendants<TextBlock>(cards[0]), t => t.Text == "0" && t.IsVisible);
            var chip = Descendants<Grid>(cards[1]).Single(g => g.Name == "Chip");
            Assert.Contains(Descendants<TextBlock>(chip), t => t.Text == "5");
            Assert.Contains(Descendants<TextBlock>(cards[1]), t => t.Text == "（按干员推算）" && t.IsVisible);
            var badge = Descendants<Border>(chip).Single(b => Equals(b.Tag, "Covenant"));
            var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { true }, null)!;
            badge.RaiseEvent(opening);
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var tip = Assert.IsType<HoverDetails>(badge.ToolTip);
            Assert.True(tip.IsOpen);
            Assert.Equal("独行", Assert.IsType<PlannerCovenantItem>(tip.DataContext).Name);
            Assert.Contains(Descendants<TextBlock>(tip), t => t.IsVisible && t.Text.Contains("不含转职装备加成"));
            Assert.Contains(Descendants<TextBlock>(tip), t => t.IsVisible && t.Text.Contains("按本阶段干员推算"));
            tip.BeginAnimation(UIElement.OpacityProperty, null);
            SaveVisual((FrameworkElement)PresentationSource.FromVisual(tip).RootVisual, $"browse-{theme}-{night}-hover");
            tip.Close();
            var account = view.Account.Content;
            view.Account.Content = "账号";
            Capture("toolbar");
            VerifyToolbar(view);
            view.Account.Content = account;
            Click(cards[0]);
            Capture("detail");
            Assert.DoesNotContain(view.FitSummary.Children.Cast<Border>(), b => b.IsVisible);
            Assert.True(view.OpenOriginalButton.IsVisible && view.CopyLinkButton.IsVisible);
            Assert.True(view.ScopeToggle.IsVisible);
            Click(view.ScopeToggle);
            Assert.True(double.IsPositiveInfinity(view.ScopeText.MaxHeight));
            Click(view.ScopeToggle);
            var name = Descendants<TextBlock>(view.StagePanel).Single(t => t.Text == "Miss.Christine");
            Assert.Equal(TextWrapping.NoWrap, name.TextWrapping);
            Assert.Equal(TextTrimming.CharacterEllipsis, name.TextTrimming);
            Assert.Equal(name.Text, name.ToolTip);
            Assert.Contains(Descendants<System.Windows.Controls.Primitives.UniformGrid>(view.StagePanel), g => g.Columns == 5);
            Assert.Contains(view.StageBonds.Items.Cast<SklandGuideBond>(), b => b.Name == "维多利亚" && b.Count == 4);
            Assert.Empty(Descendants<CovenantIcon>(view.StageBonds));
            view.StageBonds.BringIntoView();
            Capture("stage");
            var tiers = Descendants<Border>(view.StagePanel).Where(b => b.Name == "TierBadge" && b.IsVisible).ToArray();
            Assert.Equal(9, tiers.Length);
            Assert.Contains(tiers, b => ((TextBlock)b.Child).Text == "自选");
            Assert.All(tiers, b =>
            {
                Assert.Equal(new CornerRadius(0), b.CornerRadius);
                Assert.Equal(new Point(), b.TranslatePoint(new Point(), (Grid)b.Parent));
            });
            view.StageScroll.ScrollToBottom();
            Capture("notes");
            Assert.True(view.Import.IsVisible);
            panel.InitCustomRun(new() { CarriedCustom = [], Owned = ["空弦"] });
            view.FitSummary.BringIntoView();
            Capture("fit");
            Assert.Contains("已持有　空弦", view.Fit.Text);
            Assert.Contains(Descendants<TextBlock>(view.FitSummary), t => t.IsVisible && t.Text.Contains("人可用"));
            Assert.Contains(Descendants<TextBlock>(view.FitSummary), t => t.IsVisible && t.Text.Contains("人待确认"));
            Assert.Contains(Descendants<TextBlock>(view.FitSummary), t => t.IsVisible && t.Text.Contains("自选未携带"));
            view.StageScroll.ScrollToVerticalOffset(40);
            panel.UpdateLayout();
            var offset = view.StageScroll.VerticalOffset;
            Assert.True(offset > 0);
            view.Stages.SelectedIndex = 0;
            Capture("changed-stage");
            Assert.Equal(offset, view.StageScroll.VerticalOffset);
            Assert.NotSame(((SklandBrowseGuide)view.Detail.DataContext).Formation, view.Stages.SelectedItem);
            Assert.DoesNotContain(view.StageBonds.Items.Cast<SklandGuideBond>(), b => b.Name == "维多利亚");
            Click(view.Back);
            Click(cards[1]);
            view.StageBonds.BringIntoView();
            Capture("inferred");
            Assert.Equal(new SklandGuideBond("独行", 5, false, true), Assert.Single(view.StageBonds.Items.Cast<SklandGuideBond>()));
            Assert.False(view.BondStatus.IsVisible);
            Click(view.Back);
            view.SavedTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Capture("collected");
            VerifyToolbar(view);
        }
        finally
        {
            panel.Close();
            dir.Delete(true);
        }
    }, $"GuideCards-{theme}-{night}");

    private static DockPanel VerifyToolbar(HongxueCompanion.App.Views.SklandBrowseView view)
    {
        var toolbar = (DockPanel)view.Account.Parent;
        Control[] actions = [view.PublicTab, view.SavedTab, view.OwnTab, view.GuideSite, view.Account, view.Refresh];
        var bounds = actions.Select(a => a.TransformToAncestor(toolbar).TransformBounds(new Rect(a.RenderSize))).ToArray();
        for (int i = 0; i < actions.Length; i++)
        {
            if (i < 3)
                bounds[i].Height.Should().BeApproximately(bounds[0].Height, 0.1);
            else
            {
                bounds[i].Height.Should().BeApproximately(22, 0.1);
                bounds[i].Bottom.Should().BeLessThanOrEqualTo(toolbar.ActualHeight - 4 + 0.1);
            }
            bounds[i].Top.Should().BeApproximately(bounds[0].Top, 0.1);
            bounds[i].Right.Should().BeLessThanOrEqualTo(toolbar.ActualWidth + 0.1);
            actions[i].DesiredSize.Width.Should().BeLessThanOrEqualTo(bounds[i].Width + actions[i].Margin.Left + actions[i].Margin.Right + 0.1);
            if (i > 0) bounds[i].Left.Should().BeGreaterThanOrEqualTo(bounds[i - 1].Right - 0.1);
        }
        bounds[0].Height.Should().BeGreaterThanOrEqualTo(24);
        return toolbar;
    }

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task PublishPreview(GameShopTheme theme, bool night) =>
        ui.RunAsync(() => VerifyPublishPreview(night, theme), $"SklandPublish-{theme}-{night}");

    internal static void VerifyPublishPreview(bool night, GameShopTheme theme = GameShopTheme.Closure)
    {
        ThemeManager.Apply(theme, night);
        var owner = new Window { Width = 400, Height = 600, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        owner.Show();
        var directory = Path.Combine(Path.GetTempPath(), "skland-preview");
        var session = new SklandAccountSession(new(directory), directory);
        var lineup = new Lineup { Name = "精准开局转叙拉古", Strategies = [new() { StrategyId = "primary" }, new() { StrategyId = "alternate" }],
            Slots = [new() { OperatorName = "迷迭香", IsElite = true }], EarlySlots = [new() { OperatorName = "角峰" }],
            EditorStages = [new() { Id = "early", Name = "前期", StartRound = 1, EndRound = 4, OperationIdea = "先保血量，预留转职装备。" },
                new() { Id = "final", Name = "成型阵容", IsFinal = true, RecommendedEquipments = ["人事部文档"] }] };
        var window = new SklandPublishWindow(lineup,
            [new() { Id = "primary", Name = "众志合一" }, new() { Id = "alternate", Name = "变形者集群" }], session, new CovenantCalculator([], [], new Dictionary<string, string>()))
            { Owner = owner, Height = 600, Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            Assert.Equal(WindowStyle.None, window.WindowStyle);
            var scroll = Assert.Single(Descendants<ScrollViewer>(window), s => s.IsAncestorOf(window.StageList));
            Assert.Same(window.FindResource("SidePanelScrollViewer"), scroll.Style);
            window.Submit.IsEnabled.Should().BeFalse();
            window.Status.Text.Should().Contain("登录");
            window.RenderStages([["谢拉格"], ["精准", "叙拉古"]]);
            window.UpdateLayout();
            window.StageList.Items.Count.Should().Be(2);
            Descendants<TextBlock>(window.StageList).Should().Contain(t => t.Text.Contains("精准、叙拉古"));
            window.StrategyText.Text.Should().Contain("备选策略 · 变形者集群");
            Save(window, $"publish-preview-{theme}-{night}");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            Assert.True(scroll.ScrollableHeight > 0);
            scroll.ScrollToBottom();
            window.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);
            Assert.True(window.Original.TranslatePoint(new Point(0, window.Original.ActualHeight), scroll).Y <= scroll.ActualHeight + 1);
            Assert.False(window.Submit.IsEnabled);
            Save(window, $"publish-narrow-{theme}-{night}");
        }
        finally { window.Close(); owner.Close(); }
    }

    internal static void Verify()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var directory = Path.Combine(Path.GetTempPath(), "skland-import-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        Operator[] operators = [new() { Name = "甲", Tier = 2 }, new() { Name = "乙", Tier = 3 },
            .. Enumerable.Range(1, 20).Select(i => new Operator { Name = "候选" + i, Tier = (i - 1) % 6 + 1 })];
        var calculator = new CovenantCalculator(operators, [], new Dictionary<string, string>());
        var lineups = new LineupViewModel(new LineupStore(Path.Combine(directory, "lineups"), calculator.EquipmentRules), calculator);
        var tracking = new TrackingViewModel();
        var operatorVm = new OperatorBrowseViewModel();
        operatorVm.LoadOperators(operators.ToList());
        var panel = new SidePanelWindow(operatorVm, new EquipmentBrowseViewModel(), tracking, new GameStateViewModel(),
            new BanViewModel(), new EnemyViewModel(), lineups,
            new LineupShareService(calculator.EquipmentRules, Path.Combine(directory, "share")), operators, [], [],
            new SettingsManager(directory), GameShopTheme.Terminal, new SidePanelPositionSettings { FreeMovement = true })
        { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            panel.Show();
            var draft = new Lineup
            {
                Name = "官方攻略草稿", SourceUrl = Services.SklandGuideImporterTests.Url,
                Slots = [new() { OperatorName = "甲", IsElite = true }, new() { OperatorName = "乙" }]
            };
            const string notice = "已读取成型阵容 2 人、策略 0 项。推荐装备 20 件未绑定到干员，回合讲解 2 段未导入；请查看来源攻略。技能与模组沿用本地模式数据。检查并保存后才加入我的阵容，不自动追踪。";
            ThemeManager.Apply(GameShopTheme.Terminal, false);
            var cancel = panel.OpenEditorAsync(draft, notice);
            var editor = panel.OwnedWindows.OfType<LineupEditorWindow>().Single();
            editor.Width = 760;
            editor.Height = 680;
            editor.UpdateLayout();
            ((Button)editor.FindName("SourcePageButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(theme, night);
                editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                editor.UpdateLayout();
                var url = (TextBox)editor.FindName("SourceUrlBox");
                ((FrameworkElement)editor.FindName("SourcePanel")).Visibility.Should().Be(Visibility.Visible);
                url.Text.Should().Be(draft.SourceUrl);
                url.IsReadOnly.Should().BeTrue();
                ((TextBlock)editor.FindName("ImportNoticeText")).Text.Should().Be(notice);
                url.ActualWidth.Should().BeGreaterThan(100);
                var bounds = url.TransformToAncestor((Visual)editor.Content).TransformBounds(new Rect(url.RenderSize));
                bounds.Right.Should().BeLessThanOrEqualTo(editor.ActualWidth);
                lineups.Lineups.Should().BeEmpty("preview must not write the draft");
                Save(editor, $"{theme}-{night}");
            }
            editor.Close();
            Complete(cancel);
            lineups.Lineups.Should().BeEmpty("cancel must not save the imported lineup");

            var save = panel.OpenEditorAsync(draft, notice);
            editor = panel.OwnedWindows.OfType<LineupEditorWindow>().Single();
            ((Button)editor.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Complete(save);
            lineups.Lineups.Should().HaveCount(1);
            var saved = lineups.Lineups.Single(x => x.Id == draft.Id);
            saved.SourceUrl.Should().Be(draft.SourceUrl);
            saved.SourceContentHash.Should().Be(LineupShareService.ContentFingerprint(saved));
            saved.Slots[0].IsElite.Should().BeTrue();
            tracking.TrackedOperators.Should().BeEmpty();
            tracking.TrackedEquipment.Should().BeEmpty();
            Directory.GetFiles(Path.Combine(directory, "lineups"), "*.json")
                .Count(path => !Path.GetFileName(path).StartsWith('.')).Should().Be(1);
            var candidates = new Lineup
            {
                Name = "21 人候选", SourceUrl = Services.SklandGuideImporterTests.Url,
                Slots = operators.Skip(1).Select(op => new LineupSlot { OperatorName = op.Name }).ToList()
            };
            var select = panel.OpenEditorAsync(candidates, null);
            var chooser = panel.OwnedWindows.OfType<LineupEditorWindow>().Single();
            var host = (ItemsControl)chooser.FindName("SlotsHost");
            host.Items.Count.Should().Be(21);
            ((Button)chooser.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            select.IsCompleted.Should().BeFalse();
            lineups.Lineups.Should().HaveCount(1, "too many candidates must not be saved");
            ((TextBlock)chooser.FindName("EditorHint")).Text.Should().Contain("超过 20 人");
            ((FrameworkElement)chooser.FindName("WarningIcon")).Visibility.Should().Be(Visibility.Visible);
            ((TextBlock)chooser.FindName("SaveErrorText")).Visibility.Should().Be(Visibility.Collapsed);
            Save(chooser, "lineup-21-warning");
            var card = (FrameworkElement)host.Items[0];
            card.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "移出阵容"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            host.Items.Count.Should().Be(20);
            ((Button)chooser.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Complete(select);
            lineups.Lineups.Should().HaveCount(2);
            lineups.Lineups.Single(x => x.Id == candidates.Id).Slots.Should().HaveCount(20);
            candidates.Slots.Should().HaveCount(21);
            tracking.TrackedOperators.Should().BeEmpty();

            var grouped = new Lineup
            {
                Name = "20 人分阶段攻略", SourceUrl = Services.SklandGuideImporterTests.Url,
                EarlySlots = operators.Skip(2).Where(op => op.Tier <= 2).Select(op => new LineupSlot { OperatorName = op.Name }).ToList(),
                MidSlots = operators.Skip(2).Where(op => op.Tier is 3 or 4).Select(op => new LineupSlot { OperatorName = op.Name }).ToList(),
                Slots = operators.Skip(2).Where(op => op.Tier >= 5).Select(op => new LineupSlot { OperatorName = op.Name, IsElite = true }).ToList()
            };
            const string phaseNotice = "官方列出 20 名候选，已按本数分组并全部保留：1–2本前期 8 人、3–4本中期 6 人、5–6本后期 6 人。检查并保存后才加入我的阵容，不自动追踪。";
            ThemeManager.Apply(GameShopTheme.Terminal, false);
            var saveGrouped = panel.OpenEditorAsync(grouped, phaseNotice);
            var phaseEditor = panel.OwnedWindows.OfType<LineupEditorWindow>().Single();
            phaseEditor.Width = 760;
            phaseEditor.Height = 680;
            var tabs = (Panel)phaseEditor.FindName("PhaseTabs");
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(theme, night);
                phaseEditor.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                foreach (var (phase, people) in new[] { (LineupPhase.前期, 8), (LineupPhase.中期, 6), (LineupPhase.后期, 6) })
                {
                    var tab = tabs.Children.OfType<Button>().Single(button => Equals(button.DataContext, phase));
                    string.Concat(((TextBlock)tab.Content).Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text))
                        .Should().Be($"{(phase == LineupPhase.后期 ? "成型阵容" : phase.ToString())} {people}");
                    tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    ((TextBlock)phaseEditor.FindName("EditorHint")).Text.Should().Contain(phase == LineupPhase.后期 ? "成型阵容" : phase.ToString());
                    Save(phaseEditor, $"phases-{theme}-{night}-{phase}");
                }
                lineups.Lineups.Should().HaveCount(2);
            }
            ((Button)phaseEditor.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Complete(saveGrouped);
            var savedGrouped = lineups.Lineups.Single(lineup => lineup.Id == grouped.Id);
            savedGrouped.EarlySlots.Should().HaveCount(8);
            savedGrouped.MidSlots.Should().HaveCount(6);
            savedGrouped.Slots.Should().HaveCount(6).And.OnlyContain(slot => slot.IsElite);
            tracking.TrackedOperators.Should().BeEmpty();
            tracking.TrackLineup(savedGrouped);
            tracking.TrackedOperators.Should().HaveCount(20);
            tracking.TrackedOperators.Count(entry => entry.Role == TrackingRole.Final).Should().Be(6);
        }
        finally
        {
            foreach (Window child in panel.OwnedWindows.Cast<Window>().ToArray()) child.Close();
            panel.Close();
            Directory.Delete(directory, true);
        }
    }

    private sealed class CatalogueHandler(string index, string resource) : System.Net.Http.HttpMessageHandler
    {
        public int Calls;
        public bool Offline;
        public Uri? LastIndex;
        public TaskCompletionSource? HoldSearch;
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (Offline) throw new System.Net.Http.HttpRequestException("离线测试");
            var uri = request.RequestUri!;
            uri.Host.Should().Be("zonai.skland.com");
            var json = resource;
            if (!uri.AbsolutePath.EndsWith("/resource"))
            {
                uri.AbsolutePath.Should().EndWith("/index");
                uri.Query.Should().Contain("source=COMMUNITY").And.Contain("seasonId=act3autochess");
                LastIndex = uri;
                var title = System.Web.HttpUtility.ParseQueryString(uri.Query)["titleKeyword"];
                if (title == "旧查询" && HoldSearch != null) await HoldSearch.Task;
                if (title == null) json = index;
                else
                {
                    var reply = System.Text.Json.Nodes.JsonNode.Parse(index)!;
                    reply["data"]!["list"]![0]!["guide"]!["title"] = title;
                    json = reply.ToJsonString();
                }
            }
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new System.Net.Http.StringContent(json) };
        }
    }

    private static void WaitForGuide(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(10))
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Assert.True(condition());
    }

    [Theory]
    [InlineData("default")]
    [InlineData("search")]
    [InlineData("filter")]
    [InlineData("tab")]
    [InlineData("detail")]
    [InlineData("restore-failure")]
    [InlineData("prefetch-failure")]
    [InlineData("public-pending")]
    public Task FirstGuideRequestUsesAvailableAccount(string action) =>
        ui.RunAsync(() => VerifyFirstSquare(action), $"Direct-first-{action}");

    internal static void VerifyFirstSquare(string action)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var page = SklandGuideQueryTests.BrowsePage();
        var dir = Directory.CreateTempSubdirectory("guide-direct-");
        var account = new SklandCredential("fixture", new("game", "博士", "官服", true), "");
        var store = new SklandCredentialStore(dir.FullName);
        bool signed = action is not ("restore-failure" or "prefetch-failure" or "public-pending");
        if (signed) Complete(store.SaveAsync(account));
        if (action == "restore-failure") File.WriteAllBytes(Path.Combine(dir.FullName, SklandCredentialStore.FileName), [1, 2]);
        int calls = 0;
        var reads = new List<Uri>();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new SklandDirectClientTests.Handler(async request =>
        {
            if (++calls == 1 && action == "prefetch-failure") throw new HttpRequestException();
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/refresh")) return SklandDirectClientTests.Json("""{"code":0,"data":{"token":"test"}}""");
            Assert.Equal(signed, request.Headers.Contains("sk-game-role"));
            if (uri.AbsolutePath.EndsWith("/resource"))
                return SklandDirectClientTests.Json("""
                    {"code":0,"data":{"versionInfo":{"seasonId":"act3autochess"},"bonds":[
                        {"bondType":1,"bondId":"iberiaShip","name":"伊比利亚"}],"strategies":[]}}
                    """);
            reads.Add(uri);
            if (action == "public-pending") await hold.Task;
            var copy = page.DeepClone();
            copy["data"]!["hasMore"] = !uri.Query.Contains("pageToken=next");
            copy["data"]!["pageToken"] = "next";
            var item = copy["data"]!["list"]![0]!;
            item["rel"]!["liked"] = signed;
            item["rel"]!["collected"] = signed;
            if (System.Web.HttpUtility.ParseQueryString(uri.Query)["titleKeyword"] is { } title)
                item["guide"]!["title"] = title;
            return SklandDirectClientTests.Json(copy.ToJsonString());
        }));
        var session = new SklandAccountSession(store, dir.FullName) { Client = new SklandDirectClient(http) };
        var view = new App.Views.SklandBrowseView();
        view.Configure(session, new SklandGuideCatalogue(http), () => 1, (_, _) => new(""), _ => Task.CompletedTask, (_, _) => null);
        var owner = new Window { Content = view, Width = 450, Height = 600, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            owner.Show();
            var prefetch = view.PrefetchAsync();
            if (action != "public-pending") Complete(prefetch);
            Assert.Equal(signed ? 0 : action == "prefetch-failure" ? 1 : 2, calls);
            var first = view.ShowAsync();
            if (action == "public-pending")
            {
                Assert.False(first.IsCompleted);
                hold.SetResult();
            }
            Complete(first);
            Assert.Single(reads);
            Assert.Equal(signed ? "账号" : "登录", view.Account.Content);
            Assert.Equal(signed ? Visibility.Visible : Visibility.Collapsed, view.More.Visibility);
            var guide = (SklandBrowseGuide)view.Cards.Items[0];
            Assert.Equal(signed, guide.IsLiked);
            Assert.Equal(signed, guide.IsCollected);
            switch (action)
            {
                case "restore-failure":
                    Assert.Contains("重新登录", view.Status.Text);
                    break;
                case "search":
                    view.Search.Text = "正在查找的攻略";
                    WaitForGuide(() => view.Cards.Items.OfType<SklandBrowseGuide>().Any(g => g.Title == view.Search.Text));
                    break;
                case "filter":
                    var chip = (System.Windows.Controls.Primitives.ToggleButton)view.Core.Children[1];
                    chip.IsChecked = true;
                    chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WaitForGuide(() => reads.Last().Query.Contains("seasonBondId=iberiaShip") && view.Refresh.IsEnabled);
                    break;
                case "tab":
                    view.OwnTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WaitForGuide(() => reads.Last().AbsolutePath.EndsWith("/my-guides"));
                    Assert.Equal(Visibility.Collapsed, view.SortOrder.Visibility);
                    Assert.True(view.OwnTab.IsChecked);
                    break;
                case "detail":
                    view.Open(guide);
                    Assert.Same(guide, view.Detail.DataContext);
                    break;
                case "default":
                    view.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WaitForGuide(() => view.More.Visibility == Visibility.Collapsed);
                    Assert.Contains("pageToken=next", reads.Last().Query);
                    view.SortOrder.SelectedIndex = 1;
                    WaitForGuide(() => reads.Last().Query.Contains("sortType=2") && view.More.IsVisible);
                    Assert.Equal(5, calls);
                    break;
            }
        }
        finally { owner.Close(); dir.Delete(true); }
    }

    [Theory]
    [InlineData(29, 0)]
    [InlineData(31, 1)]
    public Task FavoritesRespectAgeManualRefreshRoleAndInvalidLogin(int age, int expected) => ui.RunAsync(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var dir = Directory.CreateTempSubdirectory("guide-favorites-");
        var page = SklandGuideQueryTests.BrowsePage();
        var account = new SklandCredential("fixture", new("one", "博士", "官服", true), "");
        var session = new SklandAccountSession(new(dir.FullName), dir.FullName);
        Complete(session.SaveAsync(account, null));
        var cache = new SklandFavoritesCache(account.FavoritesPath(dir.FullName));
        var guides = SklandGuideCatalogue.ReadPage(JsonSerializer.SerializeToElement(page["data"]), null).Guides;
        cache.Save(new(account.ArchiveKey, "act3autochess", DateTimeOffset.Now.AddMinutes(-age), guides));
        int pulls = 0;
        bool reject = false;
        using var http = new HttpClient(new SklandDirectClientTests.Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/collected")) pulls++;
            var body = path.Split('/').Last() switch
            {
                "refresh" => """{"code":0,"data":{"token":"test"}}""",
                "resource" => """{"code":0,"data":{"versionInfo":{"seasonId":"act3autochess"},"bonds":[],"strategies":[]}}""",
                "collected" when reject => """{"code":10000}""",
                "like" or "cancel-collect" => """{"code":0,"data":{}}""",
                _ => page.ToJsonString()
            };
            return Task.FromResult(SklandDirectClientTests.Json(body));
        }));
        session.Client = new SklandDirectClient(http);
        var view = new App.Views.SklandBrowseView();
        view.Configure(session, new SklandGuideCatalogue(http), () => 1, (_, _) => new(""), _ => Task.CompletedTask, (_, _) => null);
        var owner = new Window { Content = view, Width = 450, Height = 600, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            owner.Show();
            Complete(view.ShowAsync());
            view.SavedTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Complete(view.ShowAsync());
            Assert.Equal(2, view.Cards.Items.Count);
            Assert.Equal(expected, pulls);
            view.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForGuide(() => pulls == expected + 1 && Equals(view.Refresh.Content, "同步收藏"));
            owner.UpdateLayout();
            Descendants<Button>(view.Cards).First(b => b.Name == "Like").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForGuide(() => cache.Read()!.Guides[0].IsLiked);
            owner.UpdateLayout();
            Descendants<Button>(view.Cards).First(b => b.Name == "Collect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForGuide(() => cache.Read()!.Guides.Count == 1);
            Complete(view.ShowAsync());
            Assert.Equal(expected + 1, pulls);
            reject = true;
            view.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForGuide(() => view.Status.Text.Contains("重新登录"));
            Assert.Single(view.Cards.Items);
            Assert.Single(cache.Read()!.Guides);
            Complete(session.SaveAsync(account with { Role = account.Role with { Uid = "two" } }, null));
            Assert.Empty(view.Cards.Items);
            Complete(view.ShowAsync());
            Assert.Empty(view.Cards.Items);
            Assert.Single(cache.Read()!.Guides);
        }
        finally { owner.Close(); dir.Delete(true); }
    }, $"Favorites-{age}");

    internal static void VerifyBrowse()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var data = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var getOps = data.LoadOperatorsAsync();
        var getStrategies = data.LoadStrategiesAsync();
        var getCovenants = data.LoadCovenantsAsync();
        var getEquipment = data.LoadEquipmentAsync();
        var icons = LoadoutIconIndex.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data"));
        Complete(Task.WhenAll(getOps, getStrategies, getCovenants, getEquipment, icons));
        var operators = getOps.Result.ToList();
        var strategies = getStrategies.Result.ToList();
        var calculator = new CovenantCalculator(operators, getCovenants.Result.Covenants, getCovenants.Result.JobChangeEquipmentToCovenant);
        var dir = Path.Combine(Path.GetTempPath(), "skland-browse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var vm = new LineupViewModel(new LineupStore(Path.Combine(dir, "lineups"), calculator.EquipmentRules), calculator);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "skland-guide-import.json")))!;
        var payload = json["data"]!;
        var post = payload["guide"]!;
        post["rts"] = new System.Text.Json.Nodes.JsonObject { ["collected"] = "0", ["liked"] = "215" };
        post["guide"]!["applicableScope"] = string.Join("\n", Enumerable.Repeat("奥术与精准可用时，按当前回合选择备选干员。", 12));
        var recommended = post["guide"]!["strategyIds"]!.AsArray();
        recommended.Add("band_amiya");
        var resource = payload["seasonResourceMap"]!["act3autochess"]!["versionResourceMap"]!["V3_1"]!;
        resource["strategies"]!["band_amiya"] = new System.Text.Json.Nodes.JsonObject { ["name"] = "众志合一" };
        payload["list"] = new System.Text.Json.Nodes.JsonArray(post.DeepClone());
        payload["hasMore"] = false;
        var filterResource = System.Text.Json.JsonSerializer.Serialize(new { code = 0, data = new {
            versionInfo = new { seasonId = "act3autochess" },
            strategies = strategies.Select(s => new { strategyId = s.Id, name = s.Name, initiatorName = s.Initiator }),
            bonds = new[] { ("iberiaShip", "伊比利亚", 1), ("docShip", "聚合", 2), ("indomShip", "不屈", 2),
                ("preciShip", "精准", 2), ("suntShip", "绝技", 2) }.Select(v => new {bondId = v.Item1, name = v.Item2, bondType = v.Item3})
        }});
        using var handler = new CatalogueHandler(json.ToJsonString(), filterResource);
        using var http = new System.Net.Http.HttpClient(handler);
        var ops = new OperatorBrowseViewModel();
        ops.LoadOperators(operators);
        var panel = new SidePanelWindow(ops, new EquipmentBrowseViewModel(), new TrackingViewModel(), new GameStateViewModel { CurrentRound = 9 },
            new BanViewModel(), new EnemyViewModel(), vm, new LineupShareService(calculator.EquipmentRules, dir, http), operators, getEquipment.Result.Equipment, strategies,
            new SettingsManager(dir), GameShopTheme.Closure, new SidePanelPositionSettings { FreeMovement = true }, covenants: getCovenants.Result.Covenants)
        { Width = 450, Height = 900, Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000,
            LoadoutIcons = icons.Result };
        try
        {
            panel.Show();
            panel.ShowLineupsSegment(false);
            handler.Calls.Should().Be(0);
            var view = (App.Views.SklandBrowseView)panel.FindName("SklandView");
            var segment = (ListBox)panel.FindName("LineupsSegment");
            segment.SelectedIndex = 2;
            var cards = (ItemsControl)view.FindName("Cards");
            var watch = Stopwatch.StartNew();
            while (cards.Items.Count == 0 && watch.Elapsed < TimeSpan.FromSeconds(5))
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            cards.Items.Count.Should().Be(1, ((TextBlock)view.FindName("Status")).Text);
            var accountText = view.Account.Content;
            view.Account.Content = "账号";
            foreach (var (theme, night) in new[] { (GameShopTheme.Terminal, false), (GameShopTheme.Closure, false), (GameShopTheme.Closure, true) })
            foreach (var width in new[] { 380, 420 })
            {
                ThemeManager.Apply(theme, night);
                panel.Width = width;
                panel.UpdateLayout();
                var toolbar = VerifyToolbar(view);
                SaveVisual(toolbar, $"guide-toolbar-{theme}-{night}-{width}");
            }
            view.Account.Content = accountText;
            panel.Width = 450;
            var publicCalls = handler.Calls;
            view.SavedTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.Status.Text.Should().Contain("请点击「登录」查看我的收藏");
            view.OwnTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.Status.Text.Should().Contain("请点击「登录」查看我发布的攻略");
            handler.Calls.Should().Be(publicCalls);
            view.PublicTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Complete(view.ShowAsync());
            void WaitFor(Func<bool> condition)
            {
                var deadline = Stopwatch.StartNew();
                while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(6))
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                condition().Should().BeTrue(view.Status.Text);
            }
            view.Search.Text = "旧查询";
            handler.HoldSearch = new();
            WaitFor(() => System.Web.HttpUtility.ParseQueryString(handler.LastIndex!.Query)["titleKeyword"] == "旧查询");
            view.Search.Text = "首页之外的标题";
            handler.HoldSearch.SetResult();
            WaitFor(() => cards.Items.OfType<SklandBrowseGuide>().Any(g => g.Title == "首页之外的标题"));
            view.Search.Clear();
            WaitFor(() => cards.Items.OfType<SklandBrowseGuide>().Any(g => g.Title != "首页之外的标题"));
            var search = view.LocalSearch;
            search.Text = "不存在的名字";
            cards.Items.Count.Should().Be(0);
            search.Text = "折桠";
            cards.Items.Count.Should().Be(1);
            var guide = (SklandBrowseGuide)cards.Items[0];
            guide.Matches("", "伊比利亚", ["聚合", "不屈"], "众志合一").Should().BeTrue();
            guide.Matches("", "伊比利亚", ["不屈", "协防干员"], null).Should().BeFalse();
            guide.Primary!.Id.Should().Be("band_bonus");
            guide.Alternatives.Single().Name.Should().Be("众志合一");
            guide.Collected.Should().Be("0");
            guide.Published.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1794375752).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss"));
            view.FilterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void SelectChip(WrapPanel group, string text)
            {
                var chip = group.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()
                    .Single(c => Equals(c.Content, text) || (c.DataContext as SklandFilterOption)?.Name == text);
                chip.IsChecked = chip.IsChecked != true;
                chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            SelectChip(view.Core, "伊比利亚");
            SelectChip(view.Extra, "聚合");
            SelectChip(view.Extra, "不屈");
            view.StrategyBody.Visibility.Should().Be(Visibility.Collapsed);
            view.StrategyToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int calls = handler.Calls;
            view.Strategy.Children.Count.Should().Be(strategies.Count + 1);
            view.StrategySearch.Text = "阿米娅";
            view.Strategy.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible).Should().ContainSingle();
            SelectChip(view.Strategy, "众志合一");
            view.StrategySearch.Text = "不存在的发起人";
            view.NoStrategy.Visibility.Should().Be(Visibility.Visible);
            view.ChosenStrategy.Content.Should().Be("已选：众志合一 ×");
            view.CollapseStrategies.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.StrategyBody.Visibility.Should().Be(Visibility.Collapsed);
            handler.Calls.Should().Be(calls);
            var combined = new SklandGuideQuery("", "iberiaShip", ["docShip","indomShip"], "band_amiya");
            WaitFor(() => combined.MatchesRequest(handler.LastIndex!) && view.Refresh.IsEnabled);
            view.StrategySearch.Clear();
            cards.Items.Count.Should().Be(1);
            view.Open(guide);
            ((SklandBrowseStage)view.Stages.SelectedItem).Start.Should().Be(1, "round nine does not match 不屈");
            view.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            SelectChip(view.Extra, "全部");
            view.FilterButton.Content.Should().Be("筛选 · 2");
            search.Text.Should().Be("折桠");
            view.ClearFilters.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.FilterButton.Content.Should().Be("筛选");
            search.Text.Should().Be("折桠");
            view.FilterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            handler.Offline = true;
            ((Button)view.FindName("Refresh")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((TextBlock)view.FindName("Status")).Text.Should().Contain("加载失败");
            cards.Items.Count.Should().Be(1);
            handler.Offline = false;
            view.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            watch.Restart();
            while (!view.Refresh.IsEnabled && watch.Elapsed < TimeSpan.FromSeconds(5))
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            view.Status.Text.Should().MatchRegex(@"已刷新 \d{2}:\d{2} · .+");
            handler.LastIndex!.Query.Should().Contain("sortType=1");
            view.SortOrder.SelectedIndex = 1;
            WaitFor(() => handler.LastIndex.Query.Contains("sortType=2") && view.Refresh.IsEnabled);
            guide = (SklandBrowseGuide)cards.Items[0];
            panel.Height = Math.Min(690, SystemParameters.WorkArea.Height);
            panel.IsHitTestVisible = false;
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(GameShopTheme.Closure, night);
                var sidebarScale = (ScaleTransform)panel.FindName("SidebarScaleTransform");
                panel.Appearance.UiScale = sidebarScale.ScaleX = sidebarScale.ScaleY = night ? 1.25 : 1;
                panel.Left = night ? SystemParameters.WorkArea.Left : SystemParameters.WorkArea.Right - panel.ActualWidth;
                panel.Top = SystemParameters.WorkArea.Top;
                panel.UpdateLayout();
                HoverDetails Hover(FrameworkElement owner, string sample)
                {
                    var tip = Assert.IsType<HoverDetails>(owner.ToolTip);
                    var hitTest = tip.IsHitTestVisible;
                    var events = new List<string>();
                    void Record(string stage) => events.Add($"{stage}: active={panel.IsActive}, " +
                        $"scroll(list/stage/filters)={view.ListScroll.VerticalOffset}/{view.StageScroll.VerticalOffset}/{view.Filters.VerticalOffset}, " +
                        $"IsMouseOver(owner/tip)={owner.IsMouseOver}/{tip.IsMouseOver}, open={tip.IsOpen}");
                    bool replacing = false, closed = false;
                    void OnClosed(object? sender, EventArgs e)
                    {
                        Record(replacing ? "Closed previous" : "Closed");
                        if (!replacing) closed = true;
                        replacing = false;
                    }
                    void CheckOpen(string stage)
                    {
                        Record(stage);
                        Assert.True(!closed && tip.IsOpen, $"Unexpected hover closure ({owner.Tag}): {string.Join(" -> ", events)}");
                        Assert.Same(tip, owner.ToolTip);
                        tip.PlacementTarget.Should().BeSameAs(owner);
                        tip.Content.Should().NotBeNull();
                    }
                    try
                    {
                        tip.IsHitTestVisible = false;
                        owner.BringIntoView();
                        panel.UpdateLayout();
                        panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new object[] { true }, null)!;
                        Record("ToolTipOpening");
                        // Open synchronously closes the previous contents when reusing the shared popup.
                        replacing = tip.IsOpen;
                        tip.Closed += OnClosed;
                        owner.RaiseEvent(opening);
                        replacing = false;
                        CheckOpen("opened");
                        opening.Handled.Should().BeTrue();
                        panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                        CheckOpen("idle");
                        tip.UpdateLayout();
                        CheckOpen("layout");
                        tip.Placement.Should().Be(System.Windows.Controls.Primitives.PlacementMode.Custom);
                        var left = tip.PointToScreen(new Point()).X;
                        var right = tip.PointToScreen(new Point(tip.ActualWidth, 0)).X;
                        var gap = night ? left - panel.PointToScreen(new Point(panel.ActualWidth, 0)).X
                            : panel.PointToScreen(new Point()).X - right;
                        gap.Should().BeApproximately(8 * VisualTreeHelper.GetDpi(panel).DpiScaleX, 2,
                            $"the {owner.Tag} tooltip should sit next to the sidebar at scale {sidebarScale.ScaleX}");
                        if (sample.Length > 0)
                        {
                            // Keep the screenshot independent of the tooltip's opening fade.
                            tip.BeginAnimation(UIElement.OpacityProperty, null);
                            SaveVisual((FrameworkElement)PresentationSource.FromVisual(tip).RootVisual, $"hover-{sample}-{night}");
                        }
                        CheckOpen("verified");
                        return tip;
                    }
                    catch (Exception error)
                    {
                        WpfTestHost.RecordFailure(error, panel, owner, $"skland-hover-{night}");
                        throw;
                    }
                    finally
                    {
                        tip.Closed -= OnClosed;
                        tip.IsHitTestVisible = hitTest;
                    }
                }
                var primary = Descendants<Image>(cards).First(i => Equals(i.Tag, "Strategy"));
                panel.Appearance.UiScale = sidebarScale.ScaleX = sidebarScale.ScaleY = night ? 1 : 1.25;
                panel.UpdateLayout();
                Hover(primary, "").Close();
                panel.Appearance.UiScale = sidebarScale.ScaleX = sidebarScale.ScaleY = night ? 1.25 : 1;
                panel.UpdateLayout();
                var hovering = Hover(primary, "strategy");
                hovering.DataContext.Should().BeSameAs(strategies.Single(s => s.Id == guide.Primary!.Id));
                hovering.Close();
                var portrait = Descendants<Grid>(cards).First(g => Equals(g.Tag, "Operator"));
                hovering = Hover(portrait, "operator");
                var context = Assert.IsType<OperatorHoverContext>(hovering.DataContext);
                context.Operator.Should().BeSameAs(operators.Single(o => o.Name == ((SklandBrowsePortrait)portrait.DataContext).Name));
                var detail = Descendants<OperatorDetailCard>(hovering).Single();
                detail.SkillBadgeText.Text.Should().Be("攻略携带");
                detail.SkillName.Text.Should().Be("二重射击·自动");
                detail.ModuleBadgeText.Text.Should().Be("攻略模组");
                detail.ModuleName.Text.Should().Be("标准比色卡");
                detail.ModuleIcon.IsVisible.Should().BeTrue();
                detail.EquipmentSection.IsVisible.Should().BeFalse();
                SavePlacement(panel, hovering, $"operator-docked-{night}");
                hovering.Close();
                Save(panel, "catalogue-" + night);
                view.FilterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var precision = view.Extra.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Single(b => Equals(b.Content, "精准"));
                ToolTipService.GetInitialShowDelay(precision).Should().Be(250);
                ToolTipService.GetBetweenShowDelay(precision).Should().Be(800);
                ToolTipService.GetBetweenShowDelay(view.Strategy.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Skip(1).First()).Should().Be(0);
                view.Extra.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().First().ToolTip.Should().BeNull();
                view.Extra.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Should().NotContain(b => Equals(b.Content, "绝技"));
                var special = Descendants<Border>(cards).First(b => Equals(b.Tag, "Covenant") && Equals(b.DataContext, "绝技"));
                Assert.Empty(Descendants<CovenantIcon>(special));
                Assert.Contains(Descendants<TextBlock>(special), t => t.Name == "BondName" && t.Text == "绝技");
                Descendants<TextBlock>(cards).Should().Contain(t => t.Text == "规程 · 协议开放");
                Hover(special, "elite-count").DataContext.Should().BeSameAs(panel.PlannerVm.CovenantDetails.Single(c => c.Name == "绝技"));
                Descendants<TextBlock>(hovering).Should().Contain(t => t.IsVisible && t.Text.Contains("在场5名精锐"));
                panel.PlannerVm.AllCovenants.Should().NotContain(c => c.Name == "绝技");
                hovering.Close();
                Hover(precision, "").DataContext.Should().BeSameAs(panel.PlannerVm.CovenantDetails.Single(c => c.Name == "精准"));
                var covenant = (PlannerCovenantItem)hovering.DataContext;
                if (!night)
                {
                    covenant.IsRunStatusUnknown.Should().BeTrue();
                    panel.BanVm.SetCovenantBans([], new HashSet<string> { "精准" });
                    covenant.BanNote.Should().Be("本局未出现");
                    covenant.ShowBannedBadge.Should().BeFalse();
                    panel.BanVm.SetCovenantBans(["精准"]);
                    covenant.ShowBannedBadge.Should().BeTrue();
                    panel.BanVm.SetCovenantBans([]);
                }
                hovering.Close();
                SelectChip(view.Extra, "精准");
                SelectChip(view.Extra, "聚合");
                view.StrategyToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                view.StrategySearch.Text = "众志合一";
                var strategyFilter = view.Strategy.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Single(b => (b.DataContext as SklandFilterOption)?.Name == "众志合一");
                strategyFilter.BringIntoView();
                if (!night)
                {
                    WaitFor(() => new SklandGuideQuery("", null, ["preciShip","docShip"], null).MatchesRequest(handler.LastIndex!) && view.Refresh.IsEnabled);
                    panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    var filterModel = strategies.Single(s => s.Id == "band_amiya");
                    string description = filterModel.Description;
                    filterModel.Description = string.Join("\n", Enumerable.Repeat(description, 20));
                    Hover(strategyFilter, "").DataContext.Should().BeSameAs(filterModel);
                    var longScroll = Descendants<ScrollViewer>(hovering).Single();
                    var wheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
                        { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent };
                    longScroll.RaiseEvent(wheel);
                    wheel.Handled.Should().BeTrue();
                    hovering.UpdateLayout();
                    longScroll.VerticalOffset.Should().BeGreaterThan(0);
                    filterModel.Description = description;
                    Hover(strategyFilter, "");
                    Descendants<ScrollViewer>(hovering).Single().VerticalOffset.Should().Be(0);
                    hovering.Close();
                }
                if (night) view.ListScroll.ScrollToTop();
                SelectChip(view.Strategy, "众志合一");
                view.CollapseStrategies.BringIntoView();
                panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                SaveVisual((FrameworkElement)VisualTreeHelper.GetParent((DependencyObject)panel.Content), "catalogue-filters-" + night);
                view.CollapseStrategies.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                view.StrategySearch.Clear();
                view.ClearFilters.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                view.FilterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (night) view.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else WaitFor(() => SklandGuideQuery.Empty.MatchesRequest(handler.LastIndex!) && view.Refresh.IsEnabled);
                panel.UpdateLayout();
                guide = (SklandBrowseGuide)cards.Items[0];
                var cardButtons = Descendants<Button>(cards).Where(b => ReferenceEquals(b.DataContext, guide)).ToList();
                cardButtons.Should().Contain(b => Equals(b.Tag, "collected"));
                cardButtons.Should().Contain(b => Equals(b.Tag, "liked"));
                cardButtons.Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == guide.Title)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                panel.UpdateLayout();
                view.AlternatePanel.Visibility.Should().Be(Visibility.Visible);
                view.ScopeToggle.Visibility.Should().Be(Visibility.Visible);
                view.ScopeToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                double.IsPositiveInfinity(view.ScopeText.MaxHeight).Should().BeTrue();
                view.ScopeToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var stages = (ListBox)view.FindName("Stages");
                ((SklandBrowseStage)stages.SelectedItem).Start.Should().Be(8);
                stages.SelectedIndex = 0;
                ((SklandBrowseStage)stages.SelectedItem).Equipment.Should().Contain("盟约之币");
                panel.UpdateLayout();
                var member = Descendants<StackPanel>(view.StagePanel).First(p => Equals(p.Tag, "Operator"));
                var stageTip = Hover(member, "stage-operator");
                var stageCard = Descendants<OperatorDetailCard>(stageTip).Single();
                stageCard.SkillName.Text.Should().Be("积微成著");
                stageCard.ModuleName.Text.Should().Be("地上巡旅纪念灯");
                stageCard.EquipmentSection.IsVisible.Should().BeFalse();
                stages.SelectedIndex = 2;
                stageTip.IsOpen.Should().BeFalse();
                ((SklandBrowseStage)stages.SelectedItem).Equipment.Length.Should().Be(20);
                ((SklandBrowseStage)stages.SelectedItem).Bonds.Should().Contain("精准");
                panel.UpdateLayout();
                var alternate = Descendants<StackPanel>(view.AlternatePanel).First(p => Equals(p.Tag, "Strategy"));
                Hover(alternate, "").DataContext.Should().BeSameAs(strategies.Single(s => s.Id == "band_amiya"));
                hovering.Close();
                var bond = Descendants<Border>(view.StagePanel).First(b => Equals(b.Tag, "Covenant") && Equals(b.DataContext, "精准"));
                Hover(bond, "covenant").DataContext.Should().BeSameAs(covenant);
                Descendants<TextBlock>(hovering).Should().Contain(t => t.IsVisible && t.Text == "本阶段攻略标注的盟约");
                hovering.Close();
                var gear = Descendants<StackPanel>(view.StagePanel).First(p => Equals(p.Tag, "Equipment") && Equals(p.DataContext, "盟约之币"));
                view.StageScroll.ScrollableHeight.Should().BeGreaterThan(0);
                Hover(gear, "equipment").Tag.Should().Be("此装备会销毁，导入时跳过。");
                hovering.DataContext.Should().BeOfType<Equipment>();
                Descendants<TextBlock>(hovering).Should().Contain(t => t.IsVisible && t.Text == "此装备会销毁，导入时跳过。");
                hovering.Close();
                if (!night)
                {
                    gear.DataContext = "新赛季装备";
                    Hover(gear, "").DataContext.Should().Be("新赛季装备");
                    Descendants<TextBlock>(hovering).Where(t => t.IsVisible).Should().ContainSingle(t => t.Text == "新赛季装备");
                    gear.ClearValue(FrameworkElement.DataContextProperty);
                    stages.SelectedIndex = 0;
                    hovering.IsOpen.Should().BeFalse();
                    stages.SelectedIndex = 2;
                }
                view.StageScroll.ScrollToTop();
                var stageNames = ((SklandBrowseStage)stages.SelectedItem).Operators.Distinct().Take(2).ToArray();
                panel.BanVm.SetBans([stageNames[0]]);
                view.Fit.Text.Should().Contain("干员被禁　" + stageNames[0]);
                var activeRun = new DeployPoolState { CarriedCustom = [], Owned = [stageNames[1]] };
                panel.InitCustomRun(activeRun);
                view.Fit.Text.Should().Contain("已持有　" + stageNames[1]);
                view.Fit.BringIntoView();
                panel.UpdateLayout();
                var sidebarSurface = (FrameworkElement)VisualTreeHelper.GetParent((DependencyObject)panel.Content);
                foreach (var theme in Enum.GetValues<GameShopTheme>())
                {
                    ThemeManager.Apply(theme, night);
                    sidebarSurface.UpdateLayout();
                    SaveVisual(sidebarSurface, $"catalogue-fit-{theme}-{night}");
                }
                ThemeManager.Apply(GameShopTheme.Closure, night);
                panel.BanVm.SetBans([]);
                view.Fit.Text.Should().NotContain("干员被禁");
                Save(panel, "catalogue-stage-" + night);
                view.Back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            view.Open(guide);
            ((Button)view.FindName("Import")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var editor = panel.OwnedWindows.OfType<LineupEditorWindow>().Single();
            ((Button)editor.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            watch.Restart();
            while (vm.Lineups.Count == 0 && watch.Elapsed < TimeSpan.FromSeconds(5))
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            vm.Lineups.Single().SklandGuide!.Stages.Should().HaveCount(3);
            var savedStrategies = vm.Lineups.Single().Strategies;
            savedStrategies.Select(s => s.StrategyId).Should().Equal("band_bonus", "band_amiya");
            savedStrategies[0].Tags.Should().Equal(StrategyTag.阵容核心);
            savedStrategies[1].Tags.Should().BeEmpty();
            guide.Id.Should().Be(vm.Lineups.Single().SklandGuide!.GuideId);
        }
        finally
        {
            foreach (Window child in panel.OwnedWindows.Cast<Window>().ToArray()) child.Close();
            panel.Close();
            Directory.Delete(dir, true);
        }
    }

    internal static void VerifyLocalNameSearch()
    {
        SearchMatch.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "search_keys.json"));
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "skland-guide-import.json")))!;
        var payload = json["data"]!;
        payload["guide"]!["rts"] = new System.Text.Json.Nodes.JsonObject { ["collected"] = "0", ["liked"] = "0" };
        payload["list"] = new System.Text.Json.Nodes.JsonArray(payload["guide"]!.DeepClone());
        payload["hasMore"] = false;
        const string options = """{"code":0,"data":{"versionInfo":{"seasonId":"act3autochess"},"bonds":[],"strategies":[{"strategyId":"band_amiya","name":"众志合一","initiatorName":"阿米娅"},{"strategyId":"band_bonus","name":"量体裁衣","initiatorName":"但书"}]}}""";
        using var handler = new CatalogueHandler(json.ToJsonString(), options);
        using var client = new System.Net.Http.HttpClient(handler);
        var view = new App.Views.SklandBrowseView();
        var directory = Path.Combine(Path.GetTempPath(), "skland-local-" + Guid.NewGuid().ToString("N"));
        view.Configure(new SklandAccountSession(new(directory), directory), new SklandGuideCatalogue(client), () => 1, (_, _) => new(""), _ => Task.CompletedTask, (_, _) => null);
        var surface = new Border { Child = view };
        surface.SetResourceReference(Border.BackgroundProperty, "PanelBackgroundBrush");
        var host = new Window { Content = surface, Width = 430, Height = 760, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            Complete(view.ShowAsync());
            view.FilterButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.StrategyToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.StrategySearch.Text = "AMY";
            view.LocalSearch.Text = "ZY";
            view.Cards.Items.Count.Should().Be(1);
            view.Strategy.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()
                .Where(b => b.Visibility == Visibility.Visible).Should().ContainSingle().Which.Content.Should().Be("众志合一 · 阿米娅");
            handler.Calls.Should().Be(2);
            foreach (var (scale, night) in new[] { (1.0, false), (1.25, true) })
            {
                ThemeManager.Apply(GameShopTheme.Closure, night);
                view.LayoutTransform = new ScaleTransform(scale, scale);
                host.UpdateLayout();
                foreach (var box in new[] {view.Search, view.LocalSearch, view.StrategySearch})
                {
                    box.ActualHeight.Should().Be(box == view.Search ? 27 : 32);
                    box.FontSize.Should().Be(12);
                    box.Padding.Should().Be(new Thickness(9, 0, 9, 0));
                }
                view.Filters.ScrollToTop();
                host.UpdateLayout();
                SaveVisual(surface, "local-search-author-operator-" + night);
                view.Filters.ScrollToBottom();
                host.UpdateLayout();
                SaveVisual(surface, "local-search-inputs-" + night);
            }
            var clear = (Button)view.StrategySearch.Template.FindName("ClearTextButton", view.StrategySearch);
            clear.IsVisible.Should().BeTrue();
            ((System.Windows.Input.RoutedCommand)clear.Command).Execute(clear.CommandParameter, clear.CommandTarget);
            view.StrategySearch.Text.Should().BeEmpty();
        }
        finally { host.Close(); }

        Operator[] names = [new() { Name = "铃兰", Tier = 1 }, new() { Name = "老鲤", Tier = 1 }];
        var picker = new OperatorPickerWindow(names, "铃兰", new HashSet<string>(), reviewCandidates: ["铃兰", "老鲤"])
            { Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            picker.Show();
            picker.SearchBox.Text = "ll";
            picker.UpdateLayout();
            picker.OperatorsList.Items.Count.Should().Be(2);
            picker.SearchBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(picker), 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            picker.Result.Should().BeNull();
            picker.IsVisible.Should().BeTrue();
            picker.SearchBox.Text = "老鲤";
            picker.SearchBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(picker), 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            picker.Result.Should().Be("老鲤");
        }
        finally { picker.Close(); }
    }

    private static void Complete(Task task)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
        }
        task.IsCompleted.Should().BeTrue("the pending operation should finish within 30 seconds");
        task.GetAwaiter().GetResult();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Save(Window window, string name)
        => SaveVisual((FrameworkElement)window.Content, name);

    private static void SaveVisual(FrameworkElement content, string name)
    {
        content.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(content);
        SaveImage(image, name);
    }

    private static void SavePlacement(Window window, HoverDetails tip, string name)
    {
        static Rect Bounds(FrameworkElement element) => new(element.PointToScreen(new Point()),
            element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));
        var sidebar = Bounds(window);
        var popup = Bounds(tip);
        var bounds = Rect.Union(sidebar, popup);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-bounds.Left, -bounds.Top));
            var surface = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
            dc.DrawRectangle(new VisualBrush(surface)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(surface.RenderSize),
                Stretch = Stretch.Fill
            }, null, sidebar);
            dc.DrawRectangle(new VisualBrush(tip), null, popup);
        }
        var image = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        SaveImage(image, name);
    }

    private static void SaveImage(BitmapSource image, string name)
    {
        var folder = Path.Combine(TestOutput.Directory, "skland-import-previews");
        UiVisualAssertions.SaveOptional(image, Path.Combine(folder, name + ".png"));
    }
}
