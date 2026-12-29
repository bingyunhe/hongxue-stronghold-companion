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
    public Task NavigationFiltersAndReload() => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        var cards = Descendants<Button>(view.Versions).ToArray();
        Assert.Equal(data.VersionChanges.Count, cards.Length);
        Click(cards[^1]);
        Assert.True(view.Overview.IsVisible);
        Assert.Contains("143", view.Summary.Text);
        Click(view.Back);
        Click(cards[0]);
        Assert.Equal("V3_1 → V3_1_1", view.Chain.Text);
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
        Assert.Equal("V3_1 → V3_1_1 → V3_2", view.Chain.Text);
        Assert.Null(PinnedDetails.Current);
        Assert.Single(view.Rows.Items);
        Click(view.Clear);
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
        Assert.Equal("V3_1 → V3_1_1 → V3_2", view.Chain.Text);
        Assert.Contains(view.Rows.Items.Cast<VersionComparison>(), v => v.Status == "沿用至今");
        Assert.Contains(view.Rows.Items.Cast<VersionComparison>(), v => v.Status == "后续再改");
        var lines = Descendants<TextBlock>(First(view)).Select(t => string.Concat(t.Inlines.OfType<Run>().Select(r => r.Text))).ToArray();
        Assert.True(lines.Contains("当前  5"), string.Join(" / ", lines));
        Choose(view.Categories, "策略");
        var states = Descendants<TextBlock>(First(view)).Select(t => string.Concat(t.Inlines.OfType<Run>().Select(r => r.Text))).ToArray();
        Assert.Contains("前版  24", states);
        Assert.Contains("选中  18", states);
        Assert.Contains("当前  21", states);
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
        Click(Descendants<Button>(view.Versions).First());
        foreach (string category in GameVersion.Categories)
        {
            Choose(view.Categories, category);
            var target = First(view);
            view.ShowDetails(target, false);
            Pump();
            if (category == "机变")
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
        var tactic = data.Tactics.First(t => t.AidCovenant.Length > 0);
        var bounty = data.Bounties[0];
        var basis = patch.Changes[0];
        Click(view.Back);
        view.SetTimeline([data.VersionChanges[0], patch with { Changes = [
            basis with { Category = "机变", Kind = "战术", Key = tactic.Id, Name = tactic.Name },
            basis with { Category = "敌人", Kind = "悬赏", Key = bounty.Id, Name = bounty.Title }] }]);
        Pump();
        Click(Descendants<Button>(view.Versions).First());
        Click(First(view));
        Assert.Contains(Descendants<TextBlock>(PinnedDetails.Current!), t => t.Text == tactic.Name);
        Choose(view.Categories, "敌人");
        Click(First(view));
        Assert.IsType<EnemyBounties>(Assert.Single(Descendants<EnemyDetails>(PinnedDetails.Current!)).Content);
    }, nameof(CatalogueCardsAndNoEmptyPopups));

    private static RenderTargetBitmap Capture(FrameworkElement root, string? name)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        if (name != null) UiVisualAssertions.SaveOptional(bitmap, Path.Combine(Output, name + ".png"));
        return bitmap;
    }

    [Fact]
    public Task ScaledCardsAndPinnedThemeSwitch() => WithPanel((panel, data) =>
    {
        var view = panel.VersionView;
        Click(Descendants<Button>(view.Versions).First());
        foreach (int percent in new[] { 125, 150, 100 })
        {
            panel.UiScaleSlider.Value = percent;
            Pump();
            Assert.Equal(percent / 100d, WindowUiScale.SourceScale(First(view)), 3);
            Assert.True(view.Rows.ActualHeight > 0);
            view.ShowDetails(First(view), false);
            Pump();
            var hover = Assert.IsType<HoverDetails>(HoverDetails.Current);
            Assert.Equal(percent / 100d, hover.LayoutTransform.Value.M11, 3);
            Assert.IsType<OperatorDetailCard>(hover.Content);
            view.CloseDetails();
        }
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
                if (theme == GameShopTheme.Closure && width is 280 or 400)
                    Save(panel, Path.Combine(Output, $"timeline-{night}-{width}.png"));
            }
            panel.Width = 310;
            Pump();
            Click(Descendants<Button>(view.Versions).First());
            Choose(view.Categories, "首领");
            var first = First(view);
            UiVisualAssertions.EnsureVisibleForContrast(first);
            var image = Capture(first, null);
            var lines = Descendants<TextBlock>(first).ToArray();
            Assert.Contains(lines, t => t.Text.Contains("规程等级8"));
            Assert.Contains(lines, t => t.Text.Contains("终极模拟"));
            Assert.Contains(lines, t => t.Text.Contains("+65%"));
            var runs = lines.SelectMany(t => t.Inlines.OfType<Run>()).ToArray();
            Assert.Contains(runs, r => r.Text == "945,600" && r.Foreground == first.FindResource("DangerBrush"));
            Assert.Contains(runs, r => r.Text == "1,040,160" && r.Foreground == first.FindResource("SuccessTextBrush"));
            foreach (var key in new[] { "TextPrimaryBrush", "TextSecondaryBrush", "AccentBrush", "DangerBrush", "SuccessTextBrush" })
            {
                var ink = (Brush)first.FindResource(key);
                Assert.Contains(runs, r => r.Foreground == ink);
                UiVisualAssertions.VerifyContrast(ratios, $"{theme}-{night}-{key}", image, first, first, ink, new Point(5, 16));
            }
            if (theme == GameShopTheme.Closure)
            {
                Save(panel, Path.Combine(Output, $"boss-{night}.png"));
                panel.EnemyVm.CurrentMode = "规程等级5";
                Pump();
                Assert.Contains(Descendants<TextBlock>(First(view)), t => t.Text.Contains("规程等级5"));
                panel.EnemyVm.CurrentMode = null;
                Choose(view.Categories, "干员");
                Choose(view.Types, "调整");
                Save(panel, Path.Combine(Output, $"detail-{night}.png"));
            }
            Click(view.Back);
            var patch = data.VersionChanges[1];
            view.SetTimeline([data.VersionChanges[0], patch, VersionChangesTests.Third(patch)]);
            Pump();
            Click(Descendants<Button>(view.Versions).ElementAt(1));
            var comparisons = view.Rows.Items.Cast<VersionComparison>().ToArray();
            foreach (var (status, key) in new[] { ("后续再改", "WarningTextBrush"), ("沿用至今", "TextSecondaryBrush"), ("后续移出", "DangerBrush") })
            {
                view.Search.Text = comparisons.First(r => r.Status == status).Entry.Name;
                Pump();
                var target = First(view);
                var badge = Descendants<Border>(target).Single(b => b.Name == "StatusBadge");
                UiVisualAssertions.EnsureVisibleForContrast(badge);
                var label = Assert.IsType<TextBlock>(badge.Child);
                Assert.Equal(status, label.Text);
                Assert.Same(target.FindResource(key), label.Foreground);
                Assert.Same(target.FindResource(status == "后续再改" ? "WarningTintBrush" : "NeutralTintBrush"), badge.Background);
                UiVisualAssertions.VerifyContrast(ratios, $"{theme}-{night}-{status}", Capture(target, null),
                    badge, target, label.Foreground, new Point(3, badge.ActualHeight / 2));
            }
            Click(view.Back);
            view.SetTimeline(data.VersionChanges);
            Pump();
        }
        Directory.CreateDirectory(Output);
        File.WriteAllText(Path.Combine(Output, $"contrast-{theme}.json"), JsonSerializer.Serialize(ratios));
    }, nameof(SixTabsAndContrast) + theme);
}
