using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;
using HongxueCompanion.Tests.Data;
using HongxueCompanion.Tests.Services;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class VersionChangesViewTests(WpfTestHost ui)
{
    private static readonly string Output = Path.Combine(TestOutput.Directory, "version-changes");

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    private static Button First(VersionChangesView view) =>
        Descendants<Button>(view.Rows).First(b => b.DataContext == view.Rows.Items[0]);

    private static void Choose(ItemsControl group, string label)
    {
        var chip = Descendants<RadioButton>(group).Single(b => b.DataContext is FilterChip c && c.Label == label);
        chip.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        Pump();
        Assert.True(chip.IsChecked);
    }

    private Task WithPanel(Action<SidePanelWindow, GameDataSnapshot> run, string name) => ui.RunAsync(() =>
    {
        var data = GameDataSnapshot.LoadAsync(DataAssetResolver.Builtin).GetAwaiter().GetResult();
        var root = Directory.CreateTempSubdirectory("version-ui-");
        var panel = UpdateAndTrayTests.CreatePanel(new SettingsManager(root.FullName));
        try
        {
            panel.Height = 600;
            panel.Width = 310;
            panel.ReloadGameData(data);
            panel.Show();
            panel.MainTabs.SelectedItem = panel.CodexTab;
            panel.CodexSegment.SelectedIndex = 5;
            var deadline = DateTime.UtcNow.AddSeconds(3);
            do
            {
                Pump();
                if (panel.VersionView.Opacity == 1 && panel.VersionView.RenderTransform.Value.IsIdentity) break;
                Thread.Sleep(12);
            } while (DateTime.UtcNow < deadline);
            Assert.True(panel.VersionView.IsVisible);
            Assert.Equal(6, panel.CodexSegment.Items.Count);
            Assert.Equal(data.VersionChanges.Count, ((ListBoxItem)panel.CodexSegment.Items[5]).Tag);
            run(panel, data);
        }
        finally
        {
            panel.Close();
            root.Delete(true);
        }
    }, name);

    [Fact]
    public Task TimelineUsesSeasonNamesAndDottedFallback() => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        var patch = data.VersionChanges[1];
        view.SetTimeline([data.VersionChanges[0], patch, data.VersionChanges[2],
            patch with { Id = "V3_1_2" }, patch with { Id = "V3_2" }, patch with { Id = "V3_2_1" }]);
        Pump();
        var cards = Descendants<Button>(view.Versions).ToArray();
        string[] names = ["V3.2.1", "V3.2", "1.0.2", "1.0.1（12-23 热修）", "1.0.1", "协议开放"];
        Assert.Equal(names.Length, cards.Length);
        for (int i = 0; i < cards.Length; i++)
        {
            var labels = Descendants<TextBlock>(cards[i]).Select(t => t.Text).ToArray();
            Assert.Contains(names[i], labels);
            Assert.DoesNotContain(labels, text => text.Contains('_'));
            if (i + 1 < names.Length) Assert.Contains($"对比基线  {names[i + 1]}", labels);
        }
        view.SetTimeline([data.VersionChanges[0], patch]);
        Pump();
        Click(Descendants<Button>(view.Versions).First());
        Assert.Equal("协议开放 → 1.0.1", view.Chain.Text);
        Choose(view.Types, "调整");
        var titles = Descendants<TextBlock>(First(view)).Select(t => t.Text).ToArray();
        Assert.DoesNotContain(titles, t => t.Contains("上一版本") || t.Contains("当前版本"));
        Assert.Equal(["附加盟约", "无", " → ", "精准"], titles.Where(t => t is "附加盟约" or "无" or " → " or "精准"));
        Assert.Contains(Descendants<TextBlock>(First(view)), t => InlineText(t).Contains("+4(+8) → +3(+6)"));
    }, nameof(TimelineUsesSeasonNamesAndDottedFallback));

    [Fact]
    public Task NavigationFiltersAndReload() => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        var cards = Descendants<Button>(view.Versions).ToArray();
        Assert.Equal(data.VersionChanges.Count, cards.Length);
        Click(cards[^1]);
        Assert.Equal("协议开放  ·  初始基线", view.Chain.Text);
        Assert.True(view.Overview.IsVisible);
        Assert.Contains("143", view.Summary.Text);
        Click(view.Back);
        Click(cards[0]);
        Assert.Equal("1.0.1 → 1.0.1（12-23 热修）", view.Chain.Text);
        Assert.True(view.NotesCard.IsVisible);
        Assert.Equal(string.Join("\n", data.VersionChanges[2].Notes), view.Notes.Text);
        Assert.Contains("敌方强化 · 后台按回合生效", Descendants<TextBlock>(First(view)).Select(t => t.Text));
        Assert.Equal(12, view.Rows.Items.Count);
        Click(view.Back);
        Click(cards[1]);
        Assert.Equal("协议开放 → 1.0.1 → 1.0.1（12-23 热修）", view.Chain.Text);
        Assert.False(view.NotesCard.IsVisible);
        Assert.Contains("沿用至今", Descendants<TextBlock>(First(view)).Select(t => t.Text));
        Assert.Equal(data.VersionChanges[1].Changes.Length, view.Rows.Items.Count);
        Choose(view.Categories, "干员");
        Choose(view.Types, "移除");
        Assert.Equal(2, view.Rows.Items.Count);
        view.Search.Text = "乌有";
        Pump();
        Assert.Single(view.Rows.Items);
        var target = First(view);
        var icon = Assert.Single(Descendants<Image>(target));
        Assert.NotNull(icon.Source);
        Assert.Equal(34, icon.ActualWidth);
        Click(target);
        Assert.True(Assert.IsType<Operator>(Descendants<OperatorDetailCard>(PinnedDetails.Current!).Single().DataContext).IsRotatedOut);
        var patch = data.VersionChanges[1];
        var stage = Directory.CreateTempSubdirectory("version-delta-");
        try
        {
            const string name = "version_changes.json";
            GameVersion[] versions = [data.VersionChanges[0], patch, VersionChangesTests.Third(patch)];
            File.WriteAllBytes(Path.Combine(stage.FullName, name),
                JsonSerializer.SerializeToUtf8Bytes(new { season = "act3autochess", versions }, DataManifest.Json));
            var manifest = new DataManifest(1, "2099.1.1.1", "1.13.3", [HotDataAndSnapshotTests.Asset(stage.FullName, name)], []);
            var resolver = new DataAssetResolver(DataAssetResolver.Builtin.BuiltinDirectory, null, stage.FullName, manifest);
            var hot = GameDataSnapshot.LoadAsync(resolver).GetAwaiter().GetResult();
            panel.ReloadGameData(hot);
        }
        finally { stage.Delete(true); }
        Pump();
        Assert.Equal(3, ((ListBoxItem)panel.CodexSegment.Items[5]).Tag);
        Assert.Equal("协议开放 → 1.0.1 → V3.2", view.Chain.Text);
        Assert.Null(PinnedDetails.Current);
        Assert.Single(view.Rows.Items);
        ClearSearch(view);
        Choose(view.Categories, "装备");
        Assert.Empty(view.Rows.Items);
        Assert.True(view.Empty.IsVisible);
        Choose(view.Types, "调整");
        Assert.Single(view.Rows.Items);
        Click(First(view));
        Assert.Single(Descendants<EquipmentCard>(PinnedDetails.Current!));
        Click(view.Back);
        Assert.Null(PinnedDetails.Current);
        Assert.True(view.Timeline.IsVisible);
        Click(Descendants<Button>(view.Versions).ElementAt(1));
        Assert.Equal("协议开放 → 1.0.1 → V3.2", view.Chain.Text);
        Assert.Contains(view.Rows.Items.Cast<VersionComparison>(), v => v.Status == "沿用至今");
        Assert.Contains(view.Rows.Items.Cast<VersionComparison>(), v => v.Status == "后续再改");
        var lines = Descendants<TextBlock>(First(view)).Select(t => string.Concat(t.Inlines.OfType<Run>().Select(r => r.Text))).ToArray();
        Assert.Single(lines, t => t == "当前（V3.2）");
        Assert.Contains("阶位  5", lines);
        Choose(view.Categories, "策略");
        var states = Descendants<TextBlock>(First(view)).Select(t => string.Concat(t.Inlines.OfType<Run>().Select(r => r.Text))).ToArray();
        Assert.Contains("协议开放 → 1.0.1 → V3.2", view.Chain.Text);
        Assert.Equal(["初始生命", "24", " → ", "18", "当前（V3.2）", "初始生命  21"],
            states.SkipWhile(t => t != "初始生命").Take(6));
        Save(panel, Path.Combine(Output, "three-states.png"));
        Click(First(view));
        Assert.NotNull(PinnedDetails.Current);
        panel.CodexSegment.SelectedIndex = 0;
        Pump();
        Assert.Null(PinnedDetails.Current);
    }, nameof(NavigationFiltersAndReload));

    [Fact]
    public Task CatalogueCardsAndNoEmptyPopups() => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        Click(Descendants<Button>(view.Versions).ElementAt(1));
        foreach (string category in GameVersion.Categories)
        {
            Choose(view.Categories, category);
            if (category == "机变")
            {
                Assert.Empty(view.Rows.Items);
                Assert.True(view.Empty.IsVisible);
                continue;
            }
            var target = First(view);
            view.ShowDetails(target, false);
            Pump();
            if (category == "其他")
            {
                Assert.Null(HoverDetails.Current);
                Click(target);
                Assert.Null(PinnedDetails.Current);
                continue;
            }
            var popup = Assert.IsType<HoverDetails>(HoverDetails.Current);
            var card = Assert.IsAssignableFrom<FrameworkElement>(popup.Content);
            Assert.True(card.ActualHeight > 50, category);
            if (category == "干员")
            {
                Assert.IsType<OperatorDetailCard>(card);
                Capture(card, "operator-hover");
            }
            if (category == "装备") Assert.IsType<EquipmentCard>(card);
            if (category is "首领" or "敌人") Assert.IsType<EnemyDetails>(card);
            if (category == "盟约") Assert.Contains(Descendants<ItemsControl>(card), c => c.Name == "EffectBlocks" && c.Items.Count > 0);
            if (category == "策略") Assert.Contains(Descendants<ScrollViewer>(card), c => c.Name == "StrategyScroll");
            Click(target);
            Assert.Null(HoverDetails.Current);
            var pinned = Assert.IsType<PinnedDetails>(PinnedDetails.Current);
            Assert.Same(target, pinned.Target);
            if (category is "干员" or "首领") Save(pinned, Path.Combine(Output, category + "-pinned.png"));
            Click(target);
            Assert.Null(PinnedDetails.Current);
        }
        var patch = data.VersionChanges[1];
        Choose(view.Categories, "敌人");
        Choose(view.Types, "移除");
        foreach (string name in new[] { "神勇的帕拉杜利斯", "无畏掷弹兵" })
        {
            view.Search.Text = name;
            Pump();
            Click(First(view));
            var details = Assert.Single(Descendants<EnemyDetails>(PinnedDetails.Current!));
            Assert.Equal(name, Assert.IsType<EnemyProfile>(details.Content).Name);
        }
        var tactic = data.Tactics.First(t => t.AidCovenant.Length > 0);
        var bounty = data.Bounties[0];
        var basis = patch.Changes[0];
        Click(view.Back);
        view.SetTimeline([data.VersionChanges[0], patch with { Changes = [
            basis with { Category = "机变", Kind = "战术", Key = tactic.Id, Name = tactic.Name },
            basis with { Category = "机变", Kind = "悬赏", Key = bounty.Id, Name = bounty.Title }] }]);
        Pump();
        Click(Descendants<Button>(view.Versions).First());
        Click(First(view));
        Assert.Contains(Descendants<TextBlock>(PinnedDetails.Current!), t => t.Text == tactic.Name);
        view.Search.Text = bounty.Title;
        Pump();
        Click(First(view));
        Assert.IsType<EnemyBounties>(Assert.Single(Descendants<EnemyDetails>(PinnedDetails.Current!)).Content);
    }, nameof(CatalogueCardsAndNoEmptyPopups));

    private static string InlineText(TextBlock block) => string.Concat(block.Inlines.OfType<Run>().Select(VisibleText));

    private static string VisibleText(Run run) => run.Text.Replace('\u00A0', ' ').Replace("\u2060", "");

    private static Border CheckComparison(TextBlock title, string rail)
    {
        var stack = Assert.IsType<StackPanel>(title.Parent);
        var box = Assert.IsType<Border>(stack.Parent);
        Assert.Equal(new Thickness(3, 0, 0, 0), box.BorderThickness);
        Assert.Same(title.FindResource(rail), box.BorderBrush);
        Assert.Null(box.Background);
        Assert.Equal(default, box.CornerRadius);
        return box;
    }

    private static void CheckRankAlignment(Button card)
    {
        var badges = Descendants<Border>(card).Where(b => b.Child is TextBlock { Text: "普通" or "精锐" }).ToArray();
        Assert.Equal(2, badges.Length);
        Assert.Equal(badges[0].ActualWidth, badges[1].ActualWidth);
        Assert.Equal(badges[0].ActualHeight, badges[1].ActualHeight);
        double Left(Border badge)
        {
            var grid = Assert.IsType<Grid>(badge.Parent);
            var body = Assert.IsType<TextBlock>(grid.Children[1]);
            Assert.True(body.ActualWidth > 0);
            return body.TranslatePoint(default, card).X;
        }
        Assert.True(Math.Abs(Left(badges[0]) - Left(badges[1])) < .5);
    }

    private static IEnumerable<GlyphRun> Glyphs(Drawing drawing)
    {
        if (drawing is GlyphRunDrawing glyph) yield return glyph.GlyphRun;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
                foreach (var run in Glyphs(child)) yield return run;
    }

    private static void ClearSearch(VersionChangesView view)
    {
        var clear = Assert.Single(Descendants<Button>(view.Search), b => b.IsVisible);
        Assert.Same(TextBoxClear.ClearCommand, clear.Command);
        TextBoxClear.ClearCommand.Execute(clear.CommandParameter, clear.CommandTarget);
        Pump();
        Assert.Empty(view.Search.Text);
    }

    private static RenderTargetBitmap Capture(FrameworkElement root, string? name)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root is Window window ? (FrameworkElement)window.Content : root);
        if (name != null) UiVisualAssertions.SaveOptional(bitmap, Path.Combine(Output, name + ".png"));
        return bitmap;
    }

    [Theory]
    [Trait("Layer", "ThemeMatrix")]
    [InlineData(GameShopTheme.Terminal)]
    [InlineData(GameShopTheme.Ursus)]
    [InlineData(GameShopTheme.Closure)]
    public Task SemanticCardsAndInlineContrast(GameShopTheme theme) => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        var ratios = new Dictionary<string, double>();
        Click(Descendants<Button>(view.Versions).ElementAt(1));
        foreach (bool night in new[] { false, true })
        {
            string mode = $"{theme}-{(night ? "dark" : "light")}";
            ThemeManager.Apply(theme, night);
            panel.Width = 400;
            Pump();
            string[] names = theme == GameShopTheme.Closure
                ? ["镜匠", "承曦格雷伊", "截云", "乌有", "诗怀雅", "矩", "棘刺", "复奏", "凛御银灰", "褐果", "维伊", "折光", "黑键", "艾丝黛尔",
                   "老鲤", "杰克", "拜松", "引星棘刺", "陨星", "艾丽妮", "极光", "萨尔贡", "炎", "谢拉格", "叙拉古",
                   "卡西米尔", "不融信念", "出航时刻", "二重奏", "量体裁衣", "定期存折", "隐秘核心", "雪原"]
                : ["镜匠", "承曦格雷伊", "棘刺", "复奏", "凛御银灰", "褐果", "折光", "黑键", "老鲤", "极光", "萨尔贡", "不融信念"];
            foreach (string name in names)
            {
                var match = data.VersionChanges[1].Changes.First(c => c.Name == name || c.Kind == name || c.Name.StartsWith(name));
                Choose(view.Categories, match.Category);
                view.Search.Text = name;
                Pump();
                var card = First(view);
                var row = Assert.IsType<VersionComparison>(card.DataContext);
                Assert.True(row.Entry.Name.Contains(name) || row.Entry.Kind == name);
                var blocks = Descendants<TextBlock>(card).Where(t => t.IsVisible).ToArray();
                var text = blocks.Select(InlineText).ToArray();
                Assert.DoesNotContain(text, t => t.Contains("上一版本") || t.Contains("选中版本"));
                var frame = Descendants<Border>(card).First(b => b.Name == "Frame");
                Capture(frame, $"{mode}-{name}");
                var inlines = blocks.SelectMany(t => t.Inlines).ToArray();
                Assert.All(inlines.OfType<InlineUIContainer>(), container => Assert.IsType<Border>(container.Child));
                var bodyRuns = inlines.OfType<Run>().ToArray();
                if (name is "折光" or "黑键" or "艾丝黛尔" or "老鲤" or "拜松" or "杰克" or "乌有" or "诗怀雅" or "陨星" or "引星棘刺"
                    or "褐果" or "截云" or "矩" or "棘刺" or "复奏" or "凛御银灰" or "镜匠")
                {
                    Assert.Single(text, t => t.EndsWith("普通 (精锐)"));
                    Assert.DoesNotContain("普通", text);
                    Assert.DoesNotContain("精锐", text);
                    var legend = Assert.Single(bodyRuns, r => r.Text == "(精锐)");
                    CheckElite(legend);
                    if (name is "黑键" or "拜松" or "乌有" or "诗怀雅" or "老鲤" or "陨星")
                    {
                        string value = name switch
                        {
                            "拜松" => "(+4)", "乌有" or "诗怀雅" => "(两)", "老鲤" => "(+2%)", _ => "(+2)"
                        };
                        CheckElite(Assert.Single(bodyRuns, r => r.Text == value));
                    }
                    if (name is "截云" or "矩") CheckElite(Assert.Single(bodyRuns, r => r.Text == "(两倍)"));
                    if (name == "镜匠")
                    {
                        var body = Assert.Single(blocks, t => InlineText(t) == "使已激活的附加盟约层数+1(此干员在整备区也生效)");
                        var trigger = Assert.Single(body.Inlines.OfType<InlineUIContainer>());
                        Assert.Equal("休整期结束时", Assert.IsType<TextBlock>(Assert.IsType<Border>(trigger.Child).Child).Text);
                        CheckElite(Assert.Single(body.Inlines.OfType<Run>(), r => r.Text == "(此干员在整备区也生效)"));
                    }
                    if (name == "凛御银灰")
                    {
                        var added = Assert.Single(bodyRuns, r => r.Background == frame.FindResource("SuccessTintBrush"));
                        Assert.Equal("自身及", added.Text);
                        CheckChange("自身及", false);
                    }
                    if (name == "棘刺")
                    {
                        Assert.Contains(text, t => t.Contains("价格(2倍)的层数（每回合至多叠加") && t.Contains("12(24) → 16(32)"));
                        CheckElite(Assert.Single(bodyRuns, r => r.Text == "(2倍)"));
                        Assert.DoesNotContain(bodyRuns, r => r.Text.Contains('（') && r.Foreground == frame.FindResource("EliteTextBrush"));
                        CheckChange("【奥术】", false);
                        CheckChange("12(24)", true);
                        CheckChange("16(32)", false);
                    }
                    if (name == "复奏")
                    {
                        Assert.Contains(text, t => t.Contains("【莱塔尼亚】【叙拉古】层数") && t.Contains("+2(+4) → +3(+6)"));
                        CheckChange("+2(+4)", true);
                        CheckChange("+3(+6)", false);
                    }
                    if (name == "黑键") Assert.Contains(text, t => t.Contains("8(16) → 14(28)"));
                    if (name == "引星棘刺") Assert.Contains(text, t => t.Contains("+12(+24) → +16(+32)"));
                    if (name == "老鲤")
                    {
                        Assert.Contains(text, t => t.Contains("+1%(+2%)"));
                        Assert.Contains(text, t => t.Contains("1(2)资金"));
                        panel.Width = 280;
                        Pump();
                        Capture(frame, $"{mode}-老鲤-280");
                        var header = Assert.IsType<DockPanel>(((TextBlock)legend.Parent).Parent);
                        var title = (TextBlock)header.Children[1];
                        var tag = (TextBlock)header.Children[0];
                        Assert.InRange(title.ActualWidth, 1, tag.TranslatePoint(default, header).X);
                        Assert.InRange(tag.TranslatePoint(default, header).X + tag.ActualWidth, 1, header.ActualWidth + .5);
                        panel.Width = 400;
                        Pump();
                    }
                    if (name == "艾丝黛尔")
                    {
                        Assert.Contains(text, t => t.Contains("+1(+2) → +3(+6)") && t.Contains("2(4) → 3(6)"));
                        Assert.Equal(TextDecorations.Strikethrough, Assert.Single(bodyRuns, r => VisibleText(r) == "+1(+2)").TextDecorations);
                    }
                    if (name is "杰克" or "艾丝黛尔")
                    {
                        var insertion = Assert.Single(bodyRuns, r => VisibleText(r) == (name == "杰克" ? "攻击力和生命上限+25%(+50%)，" : "+3(+6)"));
                        Assert.Equal(FontWeights.Bold, insertion.FontWeight);
                        Assert.Same(frame.FindResource("SuccessTextBrush"), insertion.Foreground);
                        Assert.Same(frame.FindResource("SuccessTintBrush"), insertion.Background);
                    }
                }

                void CheckChange(string value, bool deleted)
                {
                    var run = Assert.Single(bodyRuns, r => VisibleText(r) == value);
                    Assert.Same(frame.FindResource(deleted ? "DangerBrush" : "SuccessTextBrush"), run.Foreground);
                    Assert.Same(frame.FindResource(deleted ? "DangerSoftBrush" : "SuccessTintBrush"), run.Background);
                    if (deleted) Assert.Equal(TextDecorations.Strikethrough, run.TextDecorations);
                    CheckContrast(value, run.Foreground, run.Background);
                }
                void CheckElite(Run run)
                {
                    Assert.Same(frame.FindResource("EliteTextBrush"), run.Foreground);
                    Assert.Equal(FontWeights.Bold, run.FontWeight);
                    CheckContrast(run.Text, run.Foreground);
                }
                void CheckContrast(string value, Brush foreground, Brush? tint = null)
                {
                    var ink = Assert.IsType<SolidColorBrush>(foreground).Color;
                    var background = Assert.IsType<SolidColorBrush>(frame.FindResource("SectionBackgroundBrush")).Color;
                    if (tint != null) background = Composite(Assert.IsType<SolidColorBrush>(tint).Color, background);
                    double ratio = Ratio(Composite(ink, background), background);
                    ratios[$"{mode}-{name}-{value}"] = ratio;
                    Assert.True(ratio >= 4.5, $"{mode} {value} {ratio}");
                }
                foreach (var arrow in blocks.Where(t => t.Text == " → " && t.Parent is WrapPanel))
                {
                    var rowPanel = (WrapPanel)arrow.Parent;
                    var oldValue = Assert.IsType<TextBlock>(Assert.IsType<Border>(rowPanel.Children[1]).Child);
                    var newValue = Assert.IsType<TextBlock>(Assert.IsType<Border>(rowPanel.Children[3]).Child);
                    var strike = Assert.Single(oldValue.TextDecorations);
                    Assert.Equal(TextDecorationLocation.Strikethrough, strike.Location);
                    Assert.Same(oldValue.Foreground, strike.Pen.Brush);
                    Assert.Empty(newValue.TextDecorations);
                }
                if (name is "炎" or "萨尔贡" or "谢拉格" or "量体裁衣")
                {
                    var header = Descendants<Border>(frame).Single(b => b.Child is DockPanel &&
                        (b.Background == frame.FindResource("EliteTintBrush") || b.Background == frame.FindResource("AccentSoftBrush")));
                    double radius = ((CornerRadius)frame.FindResource("RowCornerRadius")).TopLeft - .5;
                    Assert.Equal(new CornerRadius(radius, radius, 0, 0), header.CornerRadius);
                }
                if (name is "折光" or "定期存折" or "黑键" or "炎")
                    Assert.Contains(text, t => t.Contains('\u2009'));
                if (name == "折光")
                {
                    var pair = Assert.Single(blocks, t => InlineText(t).Contains("+4(+8) → +3(+6)"));
                    Assert.Contains("休整期结束时", text);
                    UiVisualAssertions.EnsureVisibleForContrast(pair);
                    var runs = pair.Inlines.OfType<Run>().SkipWhile(r => VisibleText(r) != "+4(+8)").Take(3).ToArray();
                    Assert.Equal("\u00A0→\u00A0", runs[1].Text);
                    Assert.Equal("+3(+6)", VisibleText(runs[2]));
                    Assert.All(runs, r =>
                    {
                        Assert.Equal(BaselineAlignment.Baseline, r.BaselineAlignment);
                        Assert.Equal(pair.FontSize, r.FontSize);
                    });
                    Assert.Equal(TextDecorations.Strikethrough, runs[0].TextDecorations);
                    Assert.Equal(FontWeights.Bold, runs[2].FontWeight);
                    var background = Assert.IsType<SolidColorBrush>(frame.FindResource("SectionBackgroundBrush")).Color;
                    foreach (var run in new[] { runs[0], runs[2] })
                    {
                        var ink = Assert.IsType<SolidColorBrush>(run.Foreground).Color;
                        var tint = Assert.IsType<SolidColorBrush>(run.Background).Color;
                        var tintOnSurface = Composite(tint, background);
                        double ratio = Ratio(Composite(ink, tintOnSurface), tintOnSurface);
                        ratios[$"{mode}-{run.Text}"] = ratio;
                        Assert.True(ratio >= 4.5, $"{mode} {run.Text} {ratio}");
                    }
                    foreach (int width in new[] { 400, 280, 310 })
                    {
                        panel.Width = width;
                        Pump();
                        Assert.True(pair.ActualWidth > 0);
                        var left = runs[0].ContentStart.GetCharacterRect(LogicalDirection.Forward);
                        var right = runs[2].ContentEnd.GetCharacterRect(LogicalDirection.Backward);
                        Assert.Equal(left.Top, right.Top, 1);
                        Assert.Equal(left.Top, runs[1].ContentStart.GetCharacterRect(LogicalDirection.Forward).Top, 1);
                        // The break before the pair depends on font fallback. Compare glyph baselines per rendered line.
                        var glyphs = Glyphs(VisualTreeHelper.GetDrawing(pair)).ToArray();
                        Assert.NotEmpty(glyphs);
                        int lines = (int)Math.Round(pair.ActualHeight / pair.LineHeight);
                        Assert.Equal(lines, glyphs.Select(g => Math.Round(g.BaselineOrigin.Y, 1)).Distinct().Count());
                        Assert.InRange(right.Right, left.Left, pair.ActualWidth + 1);
                        if (width == 400) continue;
                        Capture(frame, $"{mode}-折光-card-{width}");
                        Save(panel, Path.Combine(Output, $"{mode}-折光-{width}.png"));
                    }
                    panel.Width = 400;
                    Pump();
                }
                if (name is "镜匠" or "截云" or "乌有")
                {
                    Assert.Contains(text, t => t.StartsWith("技能 "));
                    Assert.DoesNotContain(text, t => t is "核心盟约" or "阶位" or "默认技能" or "默认模组");
                }
                if (name == "承曦格雷伊")
                {
                    Assert.DoesNotContain(text, t => t.Contains("(精锐)"));
                    Assert.Single(text, t => t == "普通");
                    Assert.Single(text, t => t == "精锐");
                    CheckRankAlignment(card);
                }
                if (name == "定期存折")
                {
                    Assert.Contains("普通", text);
                    Assert.DoesNotContain("精锐", text);
                    Assert.Contains(text, t => t.Contains("0 → 1"));
                }
                if (name == "维伊") Assert.DoesNotContain("普通", text);
                if (name == "出航时刻")
                {
                    Assert.Contains("直接解锁", text);
                    Assert.Contains(text, t => t.Contains("拖拽主动技能未变动"));
                    Assert.DoesNotContain(text, t => t.Contains("选择一名调度中心"));
                }
                if (name == "萨尔贡")
                {
                    Assert.Single(text, t => t.Contains("制造一个流沙地面"));
                    Assert.Contains(text, t => t.Contains("(800+4×层数) → (1200+8×层数)"));
                    Assert.Equal(2, bodyRuns.Count(r => r.Text.Contains('\u2060') && r.Text.Contains('×')));
                    Assert.Single(Descendants<System.Windows.Shapes.Line>(frame));
                }
                if (name is "极光" or "艾丽妮" or "谢拉格" or "叙拉古" or "不融信念" or "量体裁衣" or "老鲤" or "褐果")
                {
                    foreach (var (label, rail) in new[] { ("原效果", "DangerBrush"), ("现效果", "SuccessBrush") })
                    {
                        var title = Assert.Single(blocks, t => t.Text == label);
                        var box = CheckComparison(title, rail);
                        CheckContrast(label, title.Foreground);
                        foreach (var body in Descendants<TextBlock>(box).Where(t => t.LineHeight == 19))
                            CheckContrast(label + "-正文", body.Foreground);
                    }
                }
                if (name == "不融信念")
                {
                    var note = blocks.SelectMany(t => t.Inlines.OfType<Run>()).Single(r => r.Text.StartsWith("<谢拉格不融冰>："));
                    Assert.Equal(TextDecorations.Strikethrough, note.TextDecorations);
                }
            }
        }
        Directory.CreateDirectory(Output);
        File.WriteAllText(Path.Combine(Output, $"inline-{theme}.json"), JsonSerializer.Serialize(ratios));
    }, nameof(SemanticCardsAndInlineContrast) + theme);

    [Fact]
    public Task EliteNoteStaysGoldAfterValueChanges() => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        var patch = data.VersionChanges[1];
        var source = patch.Changes.Single(c => c.Name == "镜匠");
        Dictionary<string, string> Traits(int value) => new(source.After)
        {
            ["普通特质"] = $"持续叠加 · 使已激活的附加盟约层数+{value}(每回合)",
            ["精锐特质"] = $"持续叠加 · 使已激活的附加盟约层数+{value}(每回合)（此干员在整备区也生效）"
        };
        var adjusted = source with { Change = "调整", Before = Traits(1), After = Traits(12) };
        view.SetTimeline([data.VersionChanges[0], patch with { Changes = [adjusted] }]);
        Pump();
        Click(Descendants<Button>(view.Versions).First());
        var card = First(view);
        var body = Assert.Single(Descendants<TextBlock>(card), t => InlineText(t).Contains("+1 → +12(每回合)(此干员在整备区也生效)"));
        var runs = body.Inlines.OfType<Run>().ToArray();
        Assert.Same(card.FindResource("DangerSoftBrush"), Assert.Single(runs, r => r.Text == "+1").Background);
        Assert.Same(card.FindResource("SuccessTintBrush"), Assert.Single(runs, r => r.Text == "+12").Background);
        var note = Assert.Single(runs, r => r.Foreground == card.FindResource("EliteTextBrush"));
        Assert.Equal("(此干员在整备区也生效)", note.Text);
        Assert.Equal(FontWeights.Bold, note.FontWeight);
    }, nameof(EliteNoteStaysGoldAfterValueChanges));

    [Fact]
    public Task RewrittenRanksAndLaterChangesMergeIndependently() => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        var patch = data.VersionChanges[1];
        var source = patch.Changes.Single(c => c.Name == "老鲤");
        var mixed = source with
        {
            Before = new Dictionary<string, string>(source.Before)
            {
                ["精锐特质"] = source.Before["精锐特质"] + "，并额外获得资金"
            }
        };
        var later = source with
        {
            Before = source.After,
            After = new Dictionary<string, string>(source.After)
            {
                ["精锐特质"] = source.After["精锐特质"].Replace("2资金", "3资金")
            }
        };
        view.SetTimeline([data.VersionChanges[0], patch with { Changes = [mixed] },
            VersionChangesTests.Third(patch) with { Changes = [later] }]);
        Pump();
        Click(Descendants<Button>(view.Versions).ElementAt(1));
        var card = First(view);
        var text = Descendants<TextBlock>(card).Select(InlineText).ToArray();
        Assert.Single(text, t => t == "普通");
        Assert.Single(text, t => t == "精锐");
        Assert.Contains(text, t => t.Contains("并额外获得资金"));
        Assert.Contains(text, t => t.Contains("1(2)资金"));
        Assert.Contains("当前（V3.2）", text);
        CheckComparison(Descendants<TextBlock>(card).Single(t => t.Text == "当前（V3.2）"), "AccentBrush");
        CheckRankAlignment(card);
        Assert.Contains(text, t => t.Contains("1(3)资金"));
        var gold = Descendants<TextBlock>(card).SelectMany(t => t.Inlines.OfType<Run>())
            .Where(r => r.Text is "(精锐)" or "(2)" or "(3)").ToArray();
        Assert.Equal(3, gold.Length);
        foreach (bool night in new[] { false, true })
        {
            ThemeManager.Apply(GameShopTheme.Closure, night);
            Pump();
            Assert.All(gold, r => Assert.Same(card.FindResource("EliteTextBrush"), r.Foreground));
        }
    }, nameof(RewrittenRanksAndLaterChangesMergeIndependently));

    [Fact]
    public Task ScaledCardsAndPinnedThemeSwitch() => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        Click(Descendants<Button>(view.Versions).First());
        foreach (int percent in new[] { 100, 125, 150 })
        {
            panel.UiScaleSlider.Value = percent;
            Pump();
            Capture(panel, $"hotfix-scale-{percent}");
            var target = First(view);
            var title = Descendants<TextBlock>(target).First(t => t.Text == "攻坚装备LXI");
            var modifier = Descendants<TextBlock>(target).First(t => t.Name == "Modifier");
            Assert.InRange(Math.Abs(title.TranslatePoint(default, target).Y - modifier.TranslatePoint(default, target).Y), 0, 5);
            var notes = Assert.Single(Descendants<ScrollViewer>(view.NotesCard));
            notes.ScrollToEnd();
            Pump();
            Assert.Equal(notes.ScrollableHeight, notes.VerticalOffset, 1);
            notes.ScrollToHome();
            Assert.True(view.Rows.ActualHeight >= 48, $"{percent}% leaves {view.Rows.ActualHeight} DIP for cards");
        }
        panel.UiScaleSlider.Value = 100;
        Click(view.Back);
        Click(Descendants<Button>(view.Versions).ElementAt(1));
        view.Search.Text = "承曦格雷伊";
        foreach (int percent in new[] { 125, 150, 100 })
        {
            panel.UiScaleSlider.Value = percent;
            Pump();
            Assert.Equal(percent / 100d, WindowUiScale.SourceScale(First(view)), 3);
            CheckRankAlignment(First(view));
            Assert.True(view.Rows.ActualHeight > 0);
            view.ShowDetails(First(view), false);
            Pump();
            var hover = Assert.IsType<HoverDetails>(HoverDetails.Current);
            Assert.Equal(percent / 100d, hover.LayoutTransform.Value.M11, 3);
            Assert.IsType<OperatorDetailCard>(hover.Content);
            view.CloseDetails();
        }
        ClearSearch(view);
        Click(First(view));
        var pinned = Assert.IsType<PinnedDetails>(PinnedDetails.Current);
        var card = Assert.Single(Descendants<OperatorDetailCard>(pinned));
        var ratios = new Dictionary<string, double>();
        foreach (bool night in new[] { false, true })
        {
            ThemeManager.Apply(GameShopTheme.Closure, night);
            Pump();
            UiVisualAssertions.EnsureVisibleForContrast(card.Hint);
            var image = Capture(card, $"closure-pinned-{night}");
            var title = Descendants<TextBlock>(card).First(t => t.Text == data.VersionChanges[1].Changes[0].Name);
            var track = Descendants<Button>(card).Single(b => b.Content is string text && text.Contains("追踪"));
            foreach (var (key, ink) in new[] { ("title", title.Foreground), ("hint", card.Hint.Foreground), ("track", track.Foreground) })
                UiVisualAssertions.VerifyContrast(ratios, $"{night}-{key}", image, card, card, ink, new Point(6, 25));
        }
        Directory.CreateDirectory(Output);
        File.WriteAllText(Path.Combine(Output, "contrast-pinned.json"), JsonSerializer.Serialize(ratios));
        panel.MainTabs.SelectedItem = panel.TrackingTab;
        Pump();
        Assert.Null(PinnedDetails.Current);
    }, nameof(ScaledCardsAndPinnedThemeSwitch));

    [Theory]
    [Trait("Layer", "ThemeMatrix")]
    [InlineData(GameShopTheme.Terminal)]
    [InlineData(GameShopTheme.Ursus)]
    [InlineData(GameShopTheme.Closure)]
    public Task SixTabsAndContrast(GameShopTheme theme) => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        var ratios = new Dictionary<string, double>();
        foreach (bool night in new[] { false, true })
        {
            ThemeManager.Apply(theme, night);
            foreach (int width in new[] { 280, 310, 350, 400 })
            {
                panel.Width = width;
                Pump();
                var items = panel.CodexSegment.Items.Cast<ListBoxItem>().ToArray();
                Assert.Single(items.Select(i => i.TranslatePoint(default, panel).Y).Distinct());
                foreach (var item in items)
                {
                    var labels = Descendants<TextBlock>(item).ToArray();
                    Assert.Equal(2, labels.Length);
                    foreach (var label in labels)
                    {
                        var origin = label.TranslatePoint(default, item);
                        Assert.InRange(origin.X, -.5, item.ActualWidth - label.ActualWidth + .5);
                        Assert.InRange(origin.Y, -.5, item.ActualHeight - label.ActualHeight + .5);
                        var natural = new TextBlock { Text = label.Text, FontSize = label.FontSize,
                            FontFamily = label.FontFamily, FontWeight = label.FontWeight };
                        natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(label.ActualWidth >= natural.DesiredSize.Width - .5,
                            $"{theme} {width} {label.Text} needs {natural.DesiredSize.Width} but has {label.ActualWidth}");
                    }
                }
                if (width is 280 or 400)
                    Save(panel, Path.Combine(Output, $"{theme}-{night}-timeline-{width}.png"));
            }

            void Check(Button card, Border block, string key, Brush brush, double x = 3)
            {
                UiVisualAssertions.EnsureVisibleForContrast(block);
                var frame = Descendants<Border>(card).First(b => b.Name == "Frame");
                UiVisualAssertions.VerifyContrast(ratios, $"{theme}-{night}-{key}", Capture(frame, null),
                    block, frame, brush, new Point(x, block.ActualHeight / 2));
            }

            void CheckBadge(Button card, string text)
            {
                var badge = Descendants<Border>(card).Single(b => b.Child is TextBlock t && t.Text == text && b.IsVisible);
                Check(card, badge, text, ((TextBlock)badge.Child).Foreground);
            }

            var timeline = Descendants<Button>(view.Versions).ToArray();
            CheckBadge(timeline[0], "当前");
            foreach (string count in new[] { "+3", "-2", "~49" })
            {
                var pill = Descendants<Border>(timeline[1]).First(b => b.Child is StackPanel stack &&
                    stack.Children.OfType<TextBlock>().Any(t => t.Text == count));
                var label = ((StackPanel)pill.Child).Children.OfType<TextBlock>().Single(t => t.Text == count);
                Check(timeline[1], pill, count, label.Foreground);
            }
            Click(timeline[0]);
            if (theme == GameShopTheme.Closure)
                Save(panel, Path.Combine(Output, $"hotfix-{night}.png"));
            CheckBadge(First(view), "新增");
            Click(view.Back);
            Click(timeline[1]);
            Choose(view.Categories, "首领");
            foreach (int width in new[] { 280, 310, 400 })
            {
                panel.Width = width;
                Pump();
                var grid = Assert.Single(Descendants<UniformGrid>(First(view)));
                Assert.Equal(2, grid.Columns);
                Assert.Equal(2, grid.Children.Count);
                foreach (var box in Descendants<Viewbox>(grid))
                {
                    var line = Assert.IsType<TextBlock>(box.Child);
                    Assert.Equal(TextWrapping.NoWrap, line.TextWrapping);
                    var bounds = line.TransformToAncestor(grid).TransformBounds(new Rect(line.RenderSize));
                    Assert.InRange(bounds.Left, -.5, grid.ActualWidth);
                    Assert.InRange(bounds.Right, bounds.Left, grid.ActualWidth + .5);
                }
                if (theme == GameShopTheme.Closure || width == 310)
                    Save(panel, Path.Combine(Output, $"{theme}-{night}-boss-{width}.png"));
            }
            var first = First(view);
            UiVisualAssertions.EnsureVisibleForContrast(first);
            var image = Capture(first, null);
            var lines = Descendants<TextBlock>(first).ToArray();
            Assert.Contains(lines, t => t.Text == "规程等级 20");
            Assert.Contains(lines, t => t.Text == "终极模拟");
            CheckBadge(first, "调整");
            CheckBadge(first, "×1.1");
            CheckBadge(first, "终极模拟 ×1.65");
            var runs = lines.SelectMany(t => t.Inlines.OfType<Run>()).ToArray();
            Assert.Contains(runs, r => r.Text == "3,940,000" && r.Foreground == first.FindResource("TextPrimaryBrush"));
            Assert.Contains(runs, r => r.Text == "4,334,000" && r.Foreground == first.FindResource("DangerBrush"));
            Assert.Contains(runs, r => r.Text == "6,501,000" && r.Foreground == first.FindResource("DangerBrush"));
            foreach (var key in new[] { "TextPrimaryBrush", "TextSecondaryBrush", "AccentBrush", "DangerBrush", "SuccessTextBrush" })
            {
                var ink = (Brush)first.FindResource(key);
                UiVisualAssertions.VerifyContrast(ratios, $"{theme}-{night}-{key}", image, first, first, ink, new Point(5, 16));
            }
            panel.EnemyVm.CurrentMode = "规程等级5";
            Pump();
            Assert.Contains(Descendants<TextBlock>(First(view)), t => t.Text.Contains("规程等级5"));
            panel.EnemyVm.CurrentMode = null;
            view.Search.Text = "隐秘核心";
            Pump();
            CheckBadge(First(view), "隐秘核心");
            if (theme == GameShopTheme.Closure) Save(panel, Path.Combine(Output, $"hidden-{night}.png"));
            view.Search.Text = "假想敌：械";
            Pump();
            CheckBadge(First(view), "×0.8");
            Assert.Contains(Descendants<TextBlock>(First(view)).SelectMany(t => t.Inlines.OfType<Run>()),
                r => r.Foreground == first.FindResource("SuccessTextBrush"));
            view.Search.Text = "假想敌：鳍";
            Pump();
            Assert.Contains(Descendants<TextBlock>(view.Rows), t => t.Text == "×0.885");
            if (theme == GameShopTheme.Closure) Save(panel, Path.Combine(Output, $"boss-ratio-{night}.png"));
            view.Search.Text = "盐风主教";
            Pump();
            CheckBadge(First(view), "×1");
            ClearSearch(view);
            foreach (var category in new[] { "敌人", "盟约", "策略", "装备", "其他", "干员" })
            {
                Choose(view.Categories, category);
                if (category == "干员" && theme == GameShopTheme.Closure)
                    Save(panel, Path.Combine(Output, $"operator-added-{night}.png"));
                if (category == "干员") Choose(view.Types, "调整");
                if (theme == GameShopTheme.Closure) Save(panel, Path.Combine(Output, $"{category}-{night}.png"));
                if (category is "其他" or "敌人" && theme == GameShopTheme.Closure)
                {
                    Choose(view.Types, "调整");
                    Save(panel, Path.Combine(Output, $"{category}-adjusted-{night}.png"));
                    Choose(view.Types, "全部");
                }
            }
            view.Search.Text = "艾丽妮";
            Pump();
            var gold = First(view);
            var tier = Descendants<TextBlock>(gold).Single(t => t.Name == "Tier");
            Assert.Same(gold.FindResource("Tier5Brush"), Descendants<Border>(gold).Single(b => b.Name == "IconFrame").BorderBrush);
            Check(gold, Descendants<Border>(gold).First(b => b.Name == "Frame"), "tier5", tier.Foreground, 6);
            view.Search.Text = "角峰";
            Pump();
            var op = First(view);
            if (theme == GameShopTheme.Closure) Save(panel, Path.Combine(Output, $"traits-{night}.png"));
            Assert.Same(op.FindResource($"Tier{((VersionComparison)op.DataContext).Entry.Tier}Brush"),
                Descendants<Border>(op).Single(b => b.Name == "IconFrame").BorderBrush);
            foreach (string label in new[] { "原效果", "现效果" })
            {
                var frame = Descendants<Border>(op).First(b => b.BorderThickness.Left == 3 &&
                    b.Child is StackPanel stack && stack.Children[0] is TextBlock t && t.Text == label);
                var content = (StackPanel)frame.Child;
                Check(op, frame, label, ((TextBlock)content.Children[0]).Foreground, 6);
                Assert.DoesNotContain(Descendants<TextBlock>(content), t => t.Text is "普通" or "精锐");
                foreach (string key in new[] { "TextPrimaryBrush", "DangerBrush", "SuccessTextBrush", "AccentBrush" })
                    Check(op, frame, "field-" + key, (Brush)op.FindResource(key), 6);
            }
            view.Search.Text = "承曦格雷伊";
            Pump();
            CheckBadge(First(view), "普通");
            CheckBadge(First(view), "精锐");
            ClearSearch(view);
            Choose(view.Types, "移除");
            CheckBadge(First(view), "移除");
            Click(view.Back);
            var patch = data.VersionChanges[1];
            view.SetTimeline([data.VersionChanges[0], patch, VersionChangesTests.Third(patch)]);
            Pump();
            Click(Descendants<Button>(view.Versions).ElementAt(1));
            var comparisons = view.Rows.Items.Cast<VersionComparison>().ToArray();
            foreach (var (status, key) in new[] { ("后续再改", "WarningTextBrush"), ("沿用至今", "AccentBrush"), ("后续移出", "DangerBrush") })
            {
                view.Search.Text = comparisons.First(r => r.Status == status).Entry.Name;
                Pump();
                var target = First(view);
                var badge = Descendants<Border>(target).Single(b => b.Name == "StatusBadge");
                UiVisualAssertions.EnsureVisibleForContrast(badge);
                var label = Assert.IsType<TextBlock>(badge.Child);
                Assert.Equal(status == "沿用至今" ? status : $"{status} · V3.2", label.Text);
                if (status == "后续移出")
                {
                    Assert.Single(Descendants<TextBlock>(target), t => t.Text == "当前（V3.2）");
                    Assert.Contains(Descendants<TextBlock>(target), t => InlineText(t) == "已移出");
                }
                if (status == "后续移出" && theme == GameShopTheme.Closure)
                    Save(panel, Path.Combine(Output, $"removed-later-{night}.png"));
                Assert.Same(target.FindResource(key), label.Foreground);
                Assert.Same(target.FindResource(status switch
                {
                    "后续再改" => "WarningTintBrush", "后续移出" => "DangerSoftBrush", _ => "AccentSoftBrush"
                }), badge.Background);
                UiVisualAssertions.VerifyContrast(ratios, $"{theme}-{night}-{status}", Capture(target, null),
                    badge, target, label.Foreground, new Point(3, badge.ActualHeight / 2));
            }
            view.Search.Text = "二重奏";
            Pump();
            if (theme == GameShopTheme.Closure) Save(panel, Path.Combine(Output, $"three-states-{night}.png"));
            Click(view.Back);
            view.SetTimeline(data.VersionChanges);
            Pump();
        }
        Directory.CreateDirectory(Output);
        File.WriteAllText(Path.Combine(Output, $"contrast-{theme}.json"), JsonSerializer.Serialize(ratios));
    }, nameof(SixTabsAndContrast) + theme);
}
