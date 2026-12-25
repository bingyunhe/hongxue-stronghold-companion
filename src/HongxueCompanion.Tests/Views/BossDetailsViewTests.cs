using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class BossDetailsViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task SharedDetails(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var catalogue = new BossDataService();
        catalogue.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data")).GetAwaiter().GetResult();
        var armor = catalogue.Lookup("假想敌：胄")!;
        var bishop = catalogue.Lookup("盐风主教昆图斯")!;
        var enemy = new EnemyViewModel { CurrentMode = "标准模拟" };
        var view = new ReferenceCatalogueView();
        view.SetBosses([armor, bishop], enemy);
        var host = new Window { Width = 350, Height = 560, Left = -20000, Top = -20000, ShowInTaskbar = false,
            ShowActivated = false, Content = view, FontWeight = FontWeights.Bold };
        host.Show();
        Pump();
        var buttons = Descendants<Button>(view.Entries).Where(b => view.Entries.Items.Contains(b.DataContext)).ToArray();
        void Hover(Button button)
        {
            button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            Pump();
            Assert.Equal("单击固定", view.PinnedLabel.Text);
        }

        void Capture(FrameworkElement element, string name)
        {
            var output = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "boss-details"));
            var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * 1.5),
                (int)Math.Ceiling(element.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            image.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(output.FullName, $"{theme}-{night}-{name}.png"));
            encoder.Save(file);
        }

        Hover(buttons[0]);
        var health = Assert.IsType<BossDetails>(view.BossDetailsHost.Content).Health;
        Assert.Equal("标准模拟", health.CurrentBossHp?.Name);
        Capture(view.DetailsCard, "armor");
        Assert.Equal(340, view.DetailsCard.ActualWidth, 1);
        HoverDetails.Current!.MaxWidth = 300;
        Pump();
        Assert.Equal(300, view.DetailsCard.ActualWidth, 1);
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.Equal("已固定", view.PinnedLabel.Text);
        Assert.Equal(340, view.DetailsCard.ActualWidth, 1);
        var display = Assert.Single(Descendants<BossHealthView>(view.DetailsCard));
        var scroll = Descendants<ScrollViewer>(view.DetailsCard).Single(s => s.Name == "BossDetailsScroll");
        Assert.Equal(360, scroll.MaxHeight);
        var viewportWidth = scroll.ViewportWidth;
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        Pump();
        Assert.Equal(viewportWidth, scroll.ViewportWidth);
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        enemy.CurrentMode = "规程等级20";
        Pump();
        Assert.Equal("规程等级20", health.CurrentBossHp?.Name);
        Assert.True(display.ShowFeaturedHp && display.CurrentBossHpCard.IsVisible);
        Assert.Equal(health.CurrentBossHp!.Hp, display.CurrentBossHpText.Text);
        Assert.True(display.HiddenSection.IsVisible);
        Color BrushColor(string key) => ((SolidColorBrush)display.FindResource(key)).Color;
        var surface = BrushColor("CardBackgroundBrush");
        var hidden = Composite(BrushColor("EliteTintBrush"), surface);
        var gold = BrushColor("EliteTextBrush");
        Assert.True(Ratio(gold, hidden) >= 4.5 && Ratio(gold, BrushColor("SectionBackgroundBrush")) >= 4.5);
        Assert.True(Ratio(BrushColor("TextSecondaryBrush"), surface) >= 4.5);
        Assert.False(display.OtherBossHpExpander.IsExpanded);
        var lines = Descendants<TextBlock>(display).Where(t => TooltipText.GetAbility(t) != null).ToArray();
        Assert.Equal(7, lines.Length);
        Assert.All(lines, line =>
        {
            Assert.Equal(FontWeights.Normal, line.FontWeight);
            Assert.DoesNotMatch("[<>]", InlineText(line));
        });
        Assert.Equal("【灭顶之灾】", Assert.IsType<Run>(lines[1].Inlines.FirstInline).Text);
        Assert.Contains(lines[1].Inlines.OfType<InlineUIContainer>(),
            badge => badge.Child is Border { Child: TextBlock { Text: "晕眩" } });
        scroll.ScrollToBottom();
        Pump();
        Assert.True(scroll.VerticalOffset > 0);
        Capture(view.DetailsCard, "pinned");
        enemy.CurrentMode = null;
        Pump();
        Assert.True(display.OtherBossHpExpander.IsExpanded);
        Assert.Equal(Visibility.Collapsed, display.CurrentBossHpCard.Visibility);
        Assert.Equal(25, display.MultiBossHpItems.Items.Count + display.SingleBossHpItems.Items.Count);
        Assert.IsType<Decorator>(PinnedDetails.Current!.Content).MaxWidth = 300;
        Pump();
        Assert.Equal(300, view.DetailsCard.ActualWidth, 1);
        view.CloseDetails();
        Pump();
        Hover(buttons[1]);
        display = Assert.Single(Descendants<BossHealthView>(view.DetailsCard));
        Assert.Equal(Visibility.Collapsed, display.HiddenSection.Visibility);
        Assert.True(display.OtherBossHpExpander.IsExpanded);
        Capture(view.DetailsCard, "bishop");
        view.CloseDetails();

        var history = new SklandHistoryView();
        host.Content = history;
        Pump();
        var tip = (HoverDetails)history.FindResource("HistoryDetailTip");
        var details = new BossDetails(armor);
        details.Health.SelectHistoryDifficulty("终极模拟");
        tip.Open(history, details, (DataTemplate)history.FindResource("HistoryBossDetails"));
        Pump();
        Assert.True(tip.IsOpen);
        display = Assert.Single(Descendants<BossHealthView>(tip));
        Assert.True(display.CurrentBossHpCard.IsVisible);
        Assert.Equal(details.Health.HistoryBossHp.Single().Hp, display.CurrentBossHpText.Text);
        Assert.False(display.OtherBossHpExpander.IsExpanded);
        Assert.DoesNotContain(Descendants<TextBlock>(tip), block => block.Text == "单击固定");
        Capture(tip, "history");
        Assert.Equal(340, tip.ActualWidth, 1);
        tip.MaxWidth = 300;
        Pump();
        Assert.Equal(300, Descendants<Border>(tip).Single(b => b.Child is ContentPresenter { Content: BossDetails }).ActualWidth, 1);
        tip.Close();
        var range = new BossDetails(catalogue.Lookup("“萨米的意志”")!);
        range.Health.SelectHistoryDifficulty("规程等级 9-14");
        tip.Open(history, range, (DataTemplate)history.FindResource("HistoryBossDetails"));
        Pump();
        display = Assert.Single(Descendants<BossHealthView>(tip));
        Assert.False(display.CurrentBossHpCard.IsVisible);
        Assert.Equal(6, range.Health.HistoryBossHp.Count);
        Assert.Equal(0, Descendants<ScrollViewer>(tip).Single(s => s.Name == "BossDetailsScroll").ScrollableHeight);
        if (theme == GameShopTheme.Closure && !night) Capture(tip, "history-range");
        tip.Close();

        enemy.CurrentMode = "险境模拟";
        enemy.Update(new(armor.Name, [], []), armor, []);
        var run = new EnemyView { DataContext = enemy };
        host.Width = 280;
        host.Content = run;
        Pump();
        Assert.Equal(enemy.CurrentBossHp!.Hp, run.BossHpText.Text);
        Assert.True(run.BossHpText.IsVisible);
        Assert.False(run.HealthView.CurrentBossHpCard.IsVisible);
        Assert.True(run.HealthView.HiddenSection.IsVisible);
        Capture(run, "run");
        enemy.SetHealthLevels([new() { Name = "险境模拟", Group = "multi", Hp = 120000 }]);
        Pump();
        Assert.True(run.BossHpText.IsVisible);
        Assert.Equal("12 万", run.BossHpText.Text);
        Assert.False(run.HiddenBossHpText.IsVisible);
        enemy.SetHealthLevels(armor.Hp);
        Pump();
        Assert.All(Descendants<Viewbox>(run.HealthView).Where(box => box.IsVisible), box =>
            Assert.True(box.ActualWidth >= box.Child.RenderSize.Width * 0.85, "A numeric comparison is too small"));
        var immune = new BossInfo { Name = "测试", Stats = armor.Stats! with { EffectiveControls = [] } };
        enemy.Update(new(immune.Name, ["特训敌人·元素"], []), immune, [new()]);
        Pump();
        Assert.Contains(Descendants<TextBlock>(run), text => text.IsVisible && text.Text == "免疫全部常见控制");
        var toggle = Descendants<ToggleButton>(run.BossExpander).First();
        Assert.Null(toggle.FocusVisualStyle);
        toggle.IsChecked = false;
        Pump();
        Assert.False(run.HealthView.IsVisible);
        toggle.IsChecked = true;
        Pump();
        Assert.True(run.HealthView.IsVisible);
        Assert.False(run.HiddenBossExpander.IsVisible);
        toggle.IsChecked = false;
        var result = new EnemyResult(bishop.Name, ["特训敌人·元素"], []) { HiddenBossName = armor.Name };
        enemy.Update(result, bishop, [new()], armor);
        Pump();
        Assert.True(run.HiddenBossExpander.IsVisible);
        Assert.False(run.HiddenBossExpander.IsExpanded);
        Assert.False(run.HiddenHealthView.IsVisible);
        Assert.NotNull(enemy.HiddenBoss!.CurrentBossHp!.HiddenHp);
        Assert.Equal(enemy.HiddenBoss.CurrentBossHp.HiddenHp, run.HiddenRoundHpText.Text);
        Capture(run, "hidden");
        run.HiddenBossExpander.IsExpanded = true;
        Pump();
        Assert.True(run.HiddenHealthView.IsVisible);
        Assert.True(run.HiddenHealthView.HiddenSection.IsVisible);
        Capture(run, "hidden-details");
        enemy.Clear();
        Pump();
        Assert.False(run.HiddenBossExpander.IsVisible);
        enemy.Update(result, bishop, [new()], armor);
        Pump();
        Assert.False(run.HiddenBossExpander.IsExpanded);
        host.Close();
    }, $"boss-details-{theme}-{night}");
}
