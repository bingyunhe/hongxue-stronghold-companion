using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

public sealed partial class AutoPlanViewTests
{
    [Fact]
    public Task AutoCardDensity() => ui.RunAsync(() =>
    {
        var vm = CreatePlanner().Planner;
        vm.ShowAutoPageCommand.Execute(null);
        Complete(vm.PendingAutoPlan!);
        var view = new LineupPlannerView { DataContext = vm, Width = 310, Height = 616 };
        var surface = new Canvas();
        surface.Children.Add(view);
        var host = new Window { Content = surface, Width = 310, Height = 600, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            host.Show();
            var measurements = new List<object>();
            foreach (var width in new[] { 280, 310, 400 })
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var dark in new[] { false, true })
            {
                host.Width = view.Width = width;
                ThemeManager.Apply(theme, dark);
                Pump();
                Assert.Equal(width, view.ActualWidth);
                Assert.Equal(616, view.ActualHeight);
                var cards = Enumerable.Range(0, vm.AutoPlans.Count).Select(i =>
                    (FrameworkElement)view.AutoPlansList.ItemContainerGenerator.ContainerFromIndex(i)).ToArray();
                var bounds = cards.Select(c => c.TransformToAncestor(view).TransformBounds(new Rect(c.RenderSize))).ToArray();
                var bottom = view.AutoPlanScroll.TranslatePoint(new Point(0, view.AutoPlanScroll.ActualHeight), view).Y;
                var visible = bounds.Sum(b => Math.Clamp((bottom - b.Top) / b.Height, 0, 1));
                var complete = bounds.Count(b => b.Bottom <= bottom);
                var key = $"density-{theme}-{(dark ? "dark" : "light")}-{width}";
                var measurement = new
                {
                    Key = key, Width = view.ActualWidth, Height = view.ActualHeight, FirstTop = bounds[0].Top,
                    Heights = bounds.Select(b => b.Height), Bottom = bottom, Complete = complete, Visible = visible
                };
                measurements.Add(measurement);
                var image = new RenderTargetBitmap(width, 616, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                if (width == 310 && theme == GameShopTheme.Closure && !dark)
                {
                    File.WriteAllText(Path.Combine(TestOutput.Directory, "auto-density.json"), JsonSerializer.Serialize(measurement));
                    UiVisualAssertions.SaveOptional(image, Path.Combine(TestOutput.Directory, "compact-auto", "density.png"));
                }
                else UiVisualAssertions.SaveOptional(image, Path.Combine(TestOutput.Directory, "compact-auto", key + ".png"));
                Assert.True(visible >= (width >= 310 ? 2.8 : 2), $"{key} visible cards: {visible:F2}");
                Assert.True(complete >= 2);
                if (width == 310)
                {
                    Assert.True(complete == 3, $"{key}: {complete} complete, first top {bounds[0].Top:F2}, " +
                        $"first height {bounds[0].Height:F2}, third bottom {bounds[2].Bottom:F2}, viewport bottom {bottom:F2}");
                    Assert.Equal(147.34, bounds[0].Height, .1);
                }
            }
            File.WriteAllText(Path.Combine(TestOutput.Directory, "auto-density-matrix.json"), JsonSerializer.Serialize(measurements));
        }
        finally { host.Close(); ThemeManager.Apply(GameShopTheme.Terminal, true); }
    }, nameof(AutoCardDensity));

    [Fact, Trait("Layer", "ThemeMatrix")]
    public Task CompactAutoCardsAndStrategy() => ui.RunAsync(() =>
    {
        var vm = CreatePlanner().Planner;
        var view = new LineupPlannerView { DataContext = vm };
        var host = new Window { Content = view, Width = 310, Height = 600, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var ratios = new Dictionary<string, double>();

        void Matrix(string state, FrameworkElement card)
        {
            foreach (var width in new[] { 280, 310, 400 })
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var dark in new[] { false, true })
            {
                host.Width = width;
                ThemeManager.Apply(theme, dark);
                Pump();
                var key = $"{state}-{theme}-{(dark ? "dark" : "light")}-{width}";
                UiVisualAssertions.EnsureVisibleForContrast(state == "mech" ? view.StrategyHeader : card);
                Assert.InRange(view.ActualWidth, width - 1, width + 1);
                var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                UiVisualAssertions.SaveOptional(image, Path.Combine(TestOutput.Directory, "compact-auto", key + ".png"));
                var toggles = Descendants<CheckBox>(view.StrategyHeader).Where(c => c.IsVisible).ToArray();
                Assert.Equal(state == "mech" ? 3 : 2, toggles.Length);
                var header = Descendants<TextBlock>(view.StrategyHeader).Where(t => t.IsVisible && t.Text.Length > 0).ToArray();
                Assert.Equal(toggles.Length + 1, header.Length);
                var rectangles = header.Cast<FrameworkElement>().Concat(toggles).Select(e =>
                    e.TransformToAncestor(view).TransformBounds(new Rect(e.RenderSize))).ToArray();
                foreach (var rect in rectangles)
                {
                    Assert.InRange(rect.Left, 0, view.ActualWidth - rect.Width + .5);
                    Assert.InRange(rect.Top, 0, view.AutoPlanScroll.TranslatePoint(default, view).Y - rect.Height + .5);
                    Assert.Single(rectangles, r => Rect.Intersect(rect, r).Width > .5 && Rect.Intersect(rect, r).Height > .5);
                }
                foreach (var t in header)
                    UiVisualAssertions.VerifyContrast(ratios, key + t.Text, image, t, view, t.Foreground, new(0, -2));
                if (state == "mech") continue;

                var tiles = Descendants<FrameworkElement>(card).Where(g => g.Name is "frame" or "slotTile").ToArray();
                Assert.Contains(tiles, t => t.Name == "slotTile");
                Assert.Contains(tiles, t => t.Name == "frame");
                var plan = (AutoPlanItem)card.DataContext;
                Assert.Equal(plan.Source.Final.People, tiles.Length);
                Assert.Equal(plan.Formation, tiles.Select(t => t.DataContext));
                var slots = tiles.Where(t => t.Name == "slotTile").ToArray();
                Assert.Equal(plan.Placeholders.Count(p => !p.Slot.IsSelected), slots.Length);
                Assert.Equal(plan.VisibleOperators.Count(), tiles.Length - slots.Length);
                Assert.Equal(state == "picked" ? 1 : 2, slots.Count(t =>
                    ((PlannerPlaceholderItem)t.DataContext).Slot.RequiredCovenant == plan.MainCovenant));
                var panel = Assert.IsType<WrapPanel>(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(tiles[0])));
                AvatarStripAssertions.Check(tiles, (int)(panel.ActualWidth / 35), 34, 1);
                foreach (var tile in tiles)
                    Assert.InRange(tile.TranslatePoint(default, card).X, 1, card.ActualWidth - 35);
                var texts = Descendants<TextBlock>(card).Where(t => t.IsVisible && t.Text.Length > 0).ToArray();
                var title = Assert.Single(texts, t => t.Name == "PlanTitle");
                var score = Assert.Single(texts, t => t.Text == ((AutoPlanItem)card.DataContext).ScoreText);
                Assert.True(title.TranslatePoint(new Point(title.ActualWidth, 0), view).X <= score.TranslatePoint(default, view).X);
                foreach (var t in texts)
                {
                    var rect = t.TransformToAncestor(view).TransformBounds(new Rect(t.RenderSize));
                    Assert.InRange(rect.Left, -.5, view.ActualWidth - rect.Width + .5);
                    var probe = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontFamily = t.FontFamily,
                        FontWeight = t.FontWeight, TextWrapping = t.TextWrapping, Padding = t.Padding };
                    probe.Measure(new Size(t.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : t.ActualWidth + .1, double.PositiveInfinity));
                    Assert.True(t.ActualWidth + 1 >= probe.DesiredSize.Width && t.ActualHeight + .5 >= probe.DesiredSize.Height,
                        $"{key} {t.Text}: {t.RenderSize} / {probe.DesiredSize}");
                }
                UiVisualAssertions.VerifyContrast(ratios, key + "-title", image, title, view, title.Foreground, new(-2, 4));
                UiVisualAssertions.VerifyContrast(ratios, key + "-score", image, score, view, score.Foreground, new(-2, 4));
                var buttons = Descendants<Button>(card).Where(b => b.DataContext is AutoStyleChoice).ToArray();
                Assert.Equal(2, buttons.Length);
                foreach (var button in buttons)
                    UiVisualAssertions.VerifyContrast(ratios, key + "-" + button.Content, image, button, view, button.Foreground,
                        new(6, button.ActualHeight / 2));
                foreach (var pill in texts.Where(t => t.Name == "pillText"))
                    UiVisualAssertions.VerifyContrast(ratios, key + "-" + pill.Text, image, pill, view, pill.Foreground, new(-2, 5));
                foreach (var slot in slots)
                {
                    var item = Assert.IsType<PlannerPlaceholderItem>(slot.DataContext);
                    var labels = Descendants<TextBlock>(slot).ToArray();
                    Assert.Equal(new[] { item.ShortName, "任意" }, labels.Select(t => t.Text));
                    Assert.NotEmpty(Assert.Single(Descendants<System.Windows.Shapes.Rectangle>(slot)).StrokeDashArray);
                    foreach (var t in labels)
                        UiVisualAssertions.VerifyContrast(ratios, $"{key}-{item.Slot.Representative}-{t.Text}", image, t, view,
                            t.Foreground, new(2, t.ActualHeight / 2));
                }
                var fold = Assert.Single(texts, t => t.Text.Contains("展开叠层") || t.Text.Contains("收起详情"));
                UiVisualAssertions.VerifyContrast(ratios, key + "-fold", image, fold, view, fold.Foreground, new(-2, 4));
                if (state is "expanded" or "picked")
                {
                    var model = (AutoPlanItem)card.DataContext;
                    Assert.Contains(texts, t => t.Text == model.StackText);
                    Assert.Contains(texts, t => t.Text == model.StyleReason);
                    Assert.Contains(Descendants<Button>(card), b => b.Name == "slotChoice");
                    var stack = Assert.Single(texts, t => t.Text == model.StackText);
                    UiVisualAssertions.VerifyContrast(ratios, key + "-stack", image, stack, view, stack.Foreground, new(-3, 4));
                    var reason = Assert.Single(texts, t => t.Text == model.StyleReason);
                    UiVisualAssertions.VerifyContrast(ratios, key + "-reason", image, reason, view, reason.Foreground, new(-2, 5));
                }
                else Assert.DoesNotContain(Descendants<Button>(card), b => b.Name == "slotChoice");
            }
        }

        try
        {
            host.Show();
            vm.ShowAutoPageCommand.Execute(null);
            Complete(vm.PendingAutoPlan!);
            Pump();
            Assert.True(vm.TrackAllPlaceholders);
            Assert.False(view.EliteToggle.IsVisible);
            Assert.All(vm.AutoPlans, p => Assert.False(p.IsExpanded));
            var plan = vm.AutoPlans.First(p => p.Placeholders.Count(s => s.Slot.RequiredCovenant == p.MainCovenant) == 2);
            FrameworkElement GetCard() => (FrameworkElement)view.AutoPlansList.ItemContainerGenerator.ContainerFromIndex(plan.Rank - 1);
            var card = GetCard();
            Matrix("collapsed", card);
            var pair = plan.Placeholders.Where(p => p.Slot.RequiredCovenant == plan.MainCovenant).ToArray();
            Assert.NotEqual(pair[0].Slot.Representative, pair[1].Slot.Representative);
            foreach (var item in pair)
            {
                var tile = Assert.Single(Descendants<Button>(card), t => t.Name == "slotTile" && t.DataContext == item);
                var owned = item.Slot.Representative;
                vm.SetAutoRunState(new(2, null, new HashSet<string> { owned }));
                var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                    BindingFlags.NonPublic | BindingFlags.Instance, null, [true], null)!;
                tile.RaiseEvent(opening);
                Pump();
                var tip = Assert.IsType<HoverDetails>(tile.ToolTip);
                Assert.True(tip.IsOpen);
                Assert.Contains(Descendants<TextBlock>(tip), t => t.Text == $"任意·{plan.MainCovenant}   默认 {owned}");
                VerifyOptions(tip, item, owned);
                tip.Close();
            }
            var fold = Assert.Single(Descendants<Button>(card), b => b.Name == "toggleDetails");
            fold.Command.Execute(null);
            Assert.True(plan.IsExpanded);
            Matrix("expanded", card);
            int index = plan.Formation.ToList().IndexOf(pair[1]);
            var name = pair[1].Slot.Candidates.Except(plan.Operators.Select(o => o.Name)).First();
            vm.ChoosePlaceholder(pair[1], name);
            Pump();
            card = GetCard();
            var updated = (AutoPlanItem)card.DataContext;
            Assert.True(updated.IsExpanded);
            Assert.Equal(name, Assert.IsType<PlannerOperatorItem>(updated.Formation[index]).Name);
            Assert.Single(Descendants<Avatar>(card), a => a.Name == "av" && a.Text == name);
            Assert.Contains(updated.Formation.OfType<PlannerPlaceholderItem>(), p => p.Slot.Representative == pair[0].Slot.Representative);
            Matrix("picked", card);
            fold = Assert.Single(Descendants<Button>(card), b => b.Name == "toggleDetails");
            fold.Command.Execute(null);
            Pump();
            Assert.False(updated.IsExpanded);
            Assert.DoesNotContain(Descendants<Button>(card), b => b.Name == "slotChoice");
            var compact = Descendants<TextBlock>(view).Single(t => t.Name == "CompactLockLabel" && t.IsVisible);
            view.AutoLockSearchBox.Text = "鸿雪";
            Pump();
            Assert.False(compact.IsVisible);
            Assert.Contains(vm.LockSuggestions, o => o.Name == "鸿雪");
            vm.LockOperatorCommand.Execute("鸿雪");
            Complete(vm.PendingAutoPlan!);
            Pump();
            Assert.True(vm.HasLocked);
            Assert.False(compact.IsVisible);
            Assert.NotEmpty(view.AutoLockedOperatorsList.Items);
            vm.ClearLockedCommand.Execute(null);
            Complete(vm.PendingAutoPlan!);
            Pump();
            Assert.True(compact.IsVisible);
            foreach (var choice in vm.StrategyChoices)
            {
                vm.SelectStrategyCommand.Execute(choice);
                Complete(vm.PendingAutoPlan!);
                Pump();
                Assert.Equal(choice.Strategy == PlannerStrategy.Mech, view.EliteToggle.IsVisible);
                if (!vm.IsMechStrategy) continue;
                Assert.True(view.EliteToggle.IsEnabled);
                view.EliteToggle.IsChecked = true;
                Complete(vm.PendingAutoPlan!);
                Assert.True(vm.MechElite);
                Matrix("mech", view.StrategyHeader);
            }
            File.WriteAllText(Path.Combine(TestOutput.Directory, "contrast-compact-auto.json"), JsonSerializer.Serialize(ratios));
        }
        finally { host.Close(); ThemeManager.Apply(GameShopTheme.Terminal, true); }
    }, nameof(CompactAutoCardsAndStrategy), timeoutSeconds: 120);
}
