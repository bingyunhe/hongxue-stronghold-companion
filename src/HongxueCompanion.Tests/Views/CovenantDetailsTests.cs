using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Shapes;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;
using Path = System.IO.Path;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    [InlineData(GameShopTheme.Terminal, true)]
    public Task CovenantDetailsTests_RequirementsEffectsAndClauses(GameShopTheme theme, bool night) => ui.RunAsync(() =>
    {
        ThemeManager.Apply(theme, night);
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var (covenants, _) = store.LoadCovenantsAsync().GetAwaiter().GetResult();
        var ops = store.LoadOperatorsAsync().GetAwaiter().GetResult();
        var shots = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "covenant-details"));
        var button = new Button { FontWeight = FontWeights.Bold };
        var host = new Window { Width = 350, Height = 480, Top = -20000, Left = -20000, Content = button,
            ShowActivated = false, ShowInTaskbar = false };
        host.Show();
        var tip = new HoverDetails();
        var template = (DataTemplate)host.FindResource("ScrollableCovenantDetails");
        foreach (var info in covenants.Append(new CovenantInfo { Name = "缺少效果", ActivateCount = 2 }))
        {
            bool sample = info.Name is "萨尔贡" or "绝技" or "协防干员" or "维多利亚";
            if (!sample && (night || theme != GameShopTheme.Closure)) continue;
            var item = new PlannerCovenantItem(info, (_, _) => { }, true)
            {
                ExtraCarriers = info.Name == "萨尔贡" ? 1 : 0,
                Members = ops.Where(o => o.CoreCovenants.Contains(info.Name) || o.AdditionalCovenants.Contains(info.Name))
                    .Select(o => new PlannerCovenantMember(o.Name, o.IconPath, o.Tier, false, o)).ToList()
            };
            tip.Open(button, item, template);
            host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var frame = Descendants<Border>(tip).Single(b => b.Name == "CovenantFrame");
            Assert.Equal(FontWeights.Normal, TextElement.GetFontWeight(frame));
            Assert.Equal(300, frame.ActualWidth, 1);
            var blocks = Descendants<Border>(frame).Where(b => b.Name == "EffectBox").ToArray();
            var labels = Descendants<TextBlock>(frame).Where(t => t.IsVisible).ToArray();
            var headings = labels.Where(t => t.Name == "Requirement").Select(t => t.Text).ToArray();
            var bodies = labels.Where(t => t.Name == "ClauseText").ToArray();
            Assert.Equal(item.Effects.SelectMany(e => e.Text.Split('；')), bodies.Select(t =>
                string.Concat(t.Inlines.OfType<Run>().Select(r => r.Text))));
            Assert.All(bodies, t =>
            {
                Assert.Equal(FontWeights.Normal, t.FontWeight);
                Assert.Equal(12, t.FontSize);
                Assert.Equal(19, t.LineHeight);
                Assert.True(t.ActualHeight >= 18);
            });
            foreach (var effect in item.Effects.Where(e => e.HasCondition))
                Assert.Contains(headings, heading => heading.Contains(effect.Condition));
            if (item.UsesNativeMembers)
            {
                Assert.Contains(headings, h => h.Contains(item.FirstRequirement));
                Assert.Contains(headings, h => h.Contains(item.SecondRequirement));
                Assert.Contains(labels, t => t.Text == item.MemberSummary);
            }
            else
            {
                Assert.DoesNotContain(labels, t => t.Text is "Ⅰ" or "Ⅱ" || t.Text == item.MemberSummary);
            }
            if (info.Name == "萨尔贡")
            {
                Assert.Equal(2, blocks.Length);
                Assert.Equal(["3 人触发", "6 人 · 在场6名不同的【萨尔贡】干员"], headings);
                Assert.Same(frame.FindResource("SectionBackgroundBrush"), blocks[0].Background);
                Assert.Same(frame.FindResource("EliteTintBrush"), blocks[1].Background);
                Assert.Single(Descendants<Line>(blocks[1]), l => l.IsVisible && l.Name == "ClauseDivider");
                Assert.Equal(3, bodies.Length);
                var runs = bodies.SelectMany(t => t.Inlines.OfType<Run>()).ToArray();
                Assert.Contains(runs, r => r.Text == "(20+0.025×层数)%" && r.FontWeight == FontWeights.Bold);
                Assert.Contains(runs, r => r.Text == "（至多60%）" && r.FontSize == 11 &&
                    r.Foreground == frame.FindResource("TextSecondaryBrush"));
                Assert.Contains(labels, t => t.Text == "支持转职");
                Assert.Equal(item.Members.Count, Descendants<Avatar>(frame).Count());
            }
            if (info.Name == "维多利亚")
            {
                Assert.Equal(3, blocks.Length);
                Assert.Equal("每叠加25层", headings[1]);
                Assert.StartsWith("6 人 · 在场6名", headings[2]);
            }
            if (sample)
            {
                Assert.Equal(0, Descendants<ScrollViewer>(tip).First().ScrollableHeight);
                Save(frame, Path.Combine(shots.FullName, $"{theme}-{night}-{info.Name}.png"));
            }
            tip.Close();
        }
        host.Close();
    }, $"CovenantDetails-{theme}-{night}");
}
