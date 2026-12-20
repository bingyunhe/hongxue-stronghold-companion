using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [Theory]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task AvatarTests_TransparentEquipmentAndMissingIcon(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var cells = new UniformGrid { Columns = 2 };
        var surface = new Border
        {
            Child = cells, Padding = new Thickness(8, 8, 3, 3),
            Background = (Brush)Application.Current.FindResource("PanelBackgroundBrush")
        };
        foreach (var name in new[] { "源石溶剂", "天马之枪", "催泪瓦斯", "缺失图标" })
        {
            var cell = new EquipmentCell
            {
                DataContext = new Equipment { Name = name, IconPath = $"icons/equipment/{name}.png" }
            };
            cells.Children.Add(cell);
        }
        var host = new Window
        {
            Content = surface, Width = 380, SizeToContent = SizeToContent.Height, Left = -20000, Top = -20000,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false
        };
        host.Show();
        host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        foreach (EquipmentCell cell in cells.Children)
        {
            var initial = Assert.Single(cell.Icon.Children.OfType<TextBlock>());
            Assert.Equal(cell.Icon.Text[..1], initial.Text);
            bool missing = cell.Icon.Text == "缺失图标";
            Assert.Equal(missing ? Visibility.Visible : Visibility.Collapsed, initial.Visibility);
            Assert.Equal(!missing, cell.Icon.Children.OfType<Border>().Any(b => b.Background is ImageBrush));
        }
        var shots = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "equipment-avatars"));
        Save(surface, Path.Combine(shots.FullName, $"{theme}-{night}.png"));

        var avatar = new Avatar { Text = "源石溶剂" };
        var fallback = Assert.Single(avatar.Children.OfType<TextBlock>());
        Assert.Equal(Visibility.Visible, fallback.Visibility);
        avatar.Source = "icons/equipment/源石溶剂.png";
        Assert.Equal(Visibility.Collapsed, fallback.Visibility);
        avatar.Source = null;
        Assert.Equal(Visibility.Visible, fallback.Visibility);
        avatar.Source = "icons/equipment/催泪瓦斯.png";
        avatar.Source = "icons/equipment/缺失图标.png";
        Assert.Equal(Visibility.Visible, fallback.Visibility);
    }, $"AvatarTests-{theme}-{night}");

    [Theory]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    public Task EquipmentCardTests_PriceAndEliteComparison(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var (items, manual) = store.LoadEquipmentAsync().GetAwaiter().GetResult();
        var (covenants, changes) = store.LoadCovenantsAsync().GetAwaiter().GetResult();
        var equipment = new EquipmentBrowseViewModel();
        equipment.LoadEquipment(items, ["卡西米尔"], manual, changes);
        var solvent = items.Single(e => e.Name == "源石溶剂");
        var shots = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "equipment-card"));
        var host = new Window
        {
            Width = 360, Height = 600, Left = -20000, Top = -20000, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, ShowActivated = false
        };
        host.Show();
        static string RunText(TextBlock block) => string.Concat(block.Inlines.OfType<Run>().Select(run => run.Text));
        EquipmentCard Capture(Equipment item, string sample)
        {
            var cell = new EquipmentCell { DataContext = item, FontWeight = FontWeights.Bold };
            host.Content = cell;
            host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var tip = OpenRichTip(cell.CardBorder);
            var card = Assert.Single(Descendants<EquipmentCard>(tip));
            Assert.False(card.ShowTrackingButton);
            var frame = card.Frame;
            frame.UpdateLayout();
            Assert.Equal(FontWeights.Normal, tip.FontWeight);
            Assert.Equal(FontWeights.Normal, card.FontWeight);
            Assert.Equal(FontWeights.Normal, card.EffectText.FontWeight);
            Assert.Equal(288, frame.ActualWidth, 1);
            Assert.Equal(frame.ActualWidth, tip.ActualWidth, 1);
            Assert.Equal(0, Assert.IsType<ScrollViewer>(frame.Child).ScrollableHeight);
            Assert.True(card.PricePill.ActualWidth > 0);
            Assert.True(card.PricePill.TranslatePoint(new Point(card.PricePill.ActualWidth, 0), card).X <= card.ActualWidth);
            Assert.True(card.EffectText.TranslatePoint(new Point(0, card.EffectText.ActualHeight), frame).Y <= frame.ActualHeight);
            Save(frame, Path.Combine(shots.FullName, $"{theme}-{night}-{sample}.png"));
            return card;
        }

        var card = Capture(solvent, "comparison");
        Assert.Equal(Visibility.Visible, card.PricePill.Visibility);
        Assert.Equal("1 资金", Assert.Single(Descendants<TextBlock>(card.PricePill)).Text);
        Assert.Equal(Visibility.Visible, card.Legend.Visibility);
        var runs = card.EffectText.Inlines.OfType<Run>();
        var normal = Assert.Single(runs, r => r.Text == "+40%");
        var elite = Assert.Single(runs, r => r.Text == "(+60%)");
        Assert.Same(card.FindResource("TextPrimaryBrush"), normal.Foreground);
        Assert.Equal(FontWeights.Normal, normal.FontWeight);
        Assert.Same(card.FindResource("EliteBrush"), elite.Foreground);
        Assert.Equal(FontWeights.Bold, elite.FontWeight);

        var deposit = items.Single(e => e.Name == "定期存折");
        card = Capture(items.Single(e => e.Name == "不退者力场"), "recipe");
        Assert.True(card.NoEliteText.IsVisible);
        Assert.Equal("不可精锐", card.NoEliteText.Text);
        Assert.True(card.RecipeBar.IsVisible);
        Assert.Equal("不退者之盾", card.Partner.Text);
        Assert.Equal("不退者卫护系统", card.Result.Text);
        Assert.DoesNotContain("组合为", RunText(card.EffectText));
        card = Capture(items.Single(e => e.Name == "卡西米尔竞技旗"), "job-change");
        Assert.True(card.JobChangeBadge.IsVisible);
        Assert.Equal("普通 (精锐)", RunText(card.Legend));
        Assert.Equal(FontWeights.Bold, card.Legend.Inlines.LastInline!.FontWeight);
        Assert.True(card.Legend.IsVisible);
        Assert.False(card.NoEliteText.IsVisible);
        card = Capture(deposit, "no-elite");
        Assert.True(card.DisposableBadge.IsVisible);
        Assert.True(card.NoEliteText.IsVisible);
        Assert.Same(card.FindResource("DangerBrush"), card.EffectText.Inlines.FirstInline!.Foreground);
        Assert.Equal(Visibility.Collapsed, card.Legend.Visibility);
        Assert.Equal(deposit.Normal.EffectDescription, RunText(card.EffectText));
        if (theme != GameShopTheme.Closure)
        {
            var longName = items.Single(e => e.Name == "伊比利亚骨刺刀");
            longName.Name = "伊比利亚骨刺刀（超长装备名称换行测试）";
            card = Capture(longName, "long-name");
        }

        card.DataContext = new Equipment { Normal = { EffectDescription = "回复生命" }, Elite = { EffectDescription = "获得护盾" } };
        Assert.Equal(Visibility.Collapsed, card.PricePill.Visibility);
        Assert.Equal(Visibility.Visible, card.Legend.Visibility);
        Assert.Equal("普通：回复生命\n精锐：获得护盾", RunText(card.EffectText));
        card.DataContext = new Equipment { Normal = { EffectDescription = "回复生命" }, Elite = { EffectDescription = "回复生命" } };
        Assert.Equal(Visibility.Collapsed, card.Legend.Visibility);
        Assert.Equal("回复生命", RunText(card.EffectText));
        host.Close();

        var ops = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        ops.AddRange(store.LoadCustomOperatorsAsync().GetAwaiter().GetResult());
        var calculator = new CovenantCalculator(ops, covenants, changes);
        var root = Directory.CreateTempSubdirectory("equipment-provider-");
        var bans = new BanViewModel();
        var panel = new SidePanelWindow(new(), equipment, new(), new(), bans, new(),
            new(new LineupStore(Path.Combine(root.FullName, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(root.FullName, "share")), ops, items, [], new(root.FullName),
            theme, new() { FreeMovement = true })
        {
            Width = 360, Height = Math.Min(600, SystemParameters.WorkArea.Height), Left = -20000, Top = -20000,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0
        };
        try
        {
            panel.Show();
            panel.MainTabs.SelectedItem = panel.CodexTab;
            panel.CodexSegment.SelectedIndex = 1;
            ThemeManager.Apply(theme, night);
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var coin = Descendants<EquipmentCell>(panel.EquipmentView).Single(c => c.DataContext is Equipment { Name: "盟约之币" });
            coin.BringIntoView();
            panel.UpdateLayout();
            void CheckProviders(bool banned, bool capture = false)
            {
                var tip = OpenRichTip(coin.CardBorder);
                var detail = Assert.Single(Descendants<EquipmentCard>(tip));
                Assert.True(detail.ProviderBar.IsVisible);
                Assert.Equal(3, detail.Providers.Items.Count);
                var labels = Descendants<TextBlock>(detail.Providers).Where(t => t.IsVisible).ToArray();
                Assert.Equal(banned ? 1 : 0, labels.Count(t => t.Text == "已禁"));
                Assert.Equal(banned, labels.Single(t => t.Text == "异客").TextDecorations.Any(d => d.Location == TextDecorationLocation.Strikethrough));
                Assert.Empty(labels.Single(t => t.Text == "乌有").TextDecorations);
                Assert.Same(detail.FindResource("DangerBrush"), detail.EffectText.Inlines.FirstInline!.Foreground);
                if (capture) Save(detail.Frame, Path.Combine(shots.FullName, $"{theme}-{night}-providers.png"));
                tip.Close();
            }
            CheckProviders(false);
            bans.ToggleBan("异客");
            CheckProviders(true, true);
            bans.ToggleBan("异客");
            CheckProviders(false);
            bans.SetCovenantBans(["萨尔贡"]);
            CheckProviders(true);
            bans.ClearRunBans();
            CheckProviders(false);
            var tip = OpenRichTip(coin.CardBorder);
            var detail = Assert.Single(Descendants<EquipmentCard>(tip));
            detail.DataContext = items.Single(e => e.Name == "终极维式重锤");
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var names = Descendants<TextBlock>(detail.Providers).Where(t => t.IsVisible).Select(t => t.Text);
            Assert.Equal(["凯瑟琳", "精"], names);
            detail.DataContext = deposit;
            Assert.False(detail.ProviderBar.IsVisible);
            tip.Close();
        }
        finally
        {
            panel.Close();
            root.Delete(true);
        }
    }, $"EquipmentCard-{theme}-{night}");

    [Fact]
    public Task EquipmentCardTests_PickerSummaries() => ui.RunAsync(() =>
    {
        var priced = new Equipment { Name = "定期存折", Tier = 3, Price = 2, Categories = ["经济"] };
        var unknown = new Equipment { Name = "未知装备", Tier = 3 };
        Assert.StartsWith("定期存折 · T3 · 2 资金 · 经济\n", new EquipmentPickRow(priced, null, false).Summary);
        Assert.StartsWith("未知装备 · T3\n", new EquipmentPickRow(unknown, null, false).Summary);
        var dialog = new SimplePickerDialog([priced, unknown], null, false);
        var rows = dialog.ItemsList.Items.Cast<SimplePickerDialog.PickerItem>();
        Assert.StartsWith("定期存折 · T3 · 2 资金\n", rows.Single(r => r.Key == priced.Name).Summary);
        Assert.StartsWith("未知装备 · T3\n", rows.Single(r => r.Key == unknown.Name).Summary);
    }, nameof(EquipmentCardTests_PickerSummaries));
}
