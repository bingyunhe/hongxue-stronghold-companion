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
    [Fact, Trait("Layer", "ThemeMatrix")]
    public Task CollapsedFormation() => ui.RunAsync(() =>
    {
        var vm = CreatePlanner().Planner;
        var view = new LineupPlannerView { DataContext = vm };
        var host = new Window { Content = view, Width = 310, Height = 600, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var sizes = new List<object>();
        var ratios = new Dictionary<string, double>();

        void Pick(Func<object> getCard)
        {
            Pump();
            ItemsControl GetStrip() => Descendants<ItemsControl>(view).Single(c => c.IsVisible && c.DataContext == getCard()
                && c.Name is "mini" or "avatars" or "AutoFormation");
            var strip = GetStrip();
            var button = Descendants<Button>(strip).First(b => b.Name == "slotTile");
            var slot = (PlannerPlaceholderItem)button.DataContext;
            int index = strip.Items.IndexOf(slot);
            var before = strip.Items.Count;
            UiVisualAssertions.EnsureVisibleForContrast(button);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var menu = button.ContextMenu;
            Assert.True(menu.IsOpen);
            var name = slot.Slot.Candidates.First(n => n != slot.Slot.Representative);
            var choice = Descendants<MenuItem>(menu).Single(m => m.DataContext is PlaceholderOption o && o.Name == name);
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.MenuItemAutomationPeer(choice)).Invoke();
            Pump();
            Assert.False(menu.IsOpen);
            var updated = GetStrip();
            Assert.Equal(before, updated.Items.Count);
            var entry = (ContentPresenter)updated.ItemContainerGenerator.ContainerFromIndex(index);
            Assert.Equal(name, Assert.Single(Descendants<Avatar>(entry)).Text);
            Assert.DoesNotContain(Descendants<Button>(entry), b => b.Name == "slotTile");
            Assert.False(getCard() switch
            {
                RouteStageItem stage => stage.IsExpanded,
                PlannerLineupItem lineup => lineup.IsExpanded,
                AutoPlanItem plan => plan.IsExpanded,
                _ => throw new InvalidOperationException()
            });
        }

        void Measure(object model, string label)
        {
            Pump();
            var card = Descendants<Border>(view).Single(b => b.Name == "card" && b.IsVisible && b.DataContext == model);
            var strip = Descendants<ItemsControl>(card).Single(c => c.Name is "mini" or "avatars");
            Assert.DoesNotContain(Descendants<ItemsControl>(card), c => c.Name is "compactChoices" or "miniChoices");
            Assert.DoesNotContain(Descendants<Button>(card), b => b.Name == "slotChoice" && b.IsVisible);
            var tiles = Descendants<ContentPresenter>(strip).Where(p => VisualTreeHelper.GetParent(p) is WrapPanel)
                .Select(p => (FrameworkElement)VisualTreeHelper.GetChild(p, 0)).ToArray();
            var slots = tiles.OfType<Button>().ToArray();
            Assert.NotEmpty(slots);
            Assert.Equal(8, tiles.Length);
            Assert.Equal(8 - slots.Length, Descendants<Avatar>(strip).Count());
            foreach (var width in new[] { 280, 310, 400 })
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var dark in new[] { false, true })
            {
                host.Width = width;
                ThemeManager.Apply(theme, dark);
                Pump();
                UiVisualAssertions.EnsureVisibleForContrast(card);
                var key = $"{label}-{theme}-{(dark ? "dark" : "light")}-{width}";
                Assert.InRange(view.ActualWidth, width - 1, width + 1);
                AvatarStripAssertions.Check(tiles, (int)(strip.ActualWidth / 35), 34, 1);
                if (width >= 310)
                {
                    Assert.Equal(35, strip.ActualHeight);
                    Assert.True(card.ActualHeight < (model is RouteStageItem ? 90 : 130));
                }
                foreach (var tile in tiles)
                    Assert.InRange(tile.TranslatePoint(default, card).X, 1, card.ActualWidth - 35);
                sizes.Add(new { key, card.ActualHeight, card.ActualWidth, Strip = strip.ActualWidth, Slots = slots.Length, Operators = 8 - slots.Length });
                var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                UiVisualAssertions.SaveOptional(image, Path.Combine(TestOutput.Directory, "placeholder-2col-and-route", key + ".png"));
                foreach (var slot in slots)
                {
                    var item = (PlannerPlaceholderItem)slot.DataContext;
                    Assert.NotEmpty(Assert.Single(Descendants<System.Windows.Shapes.Rectangle>(slot)).StrokeDashArray);
                    var texts = Descendants<TextBlock>(slot).ToArray();
                    Assert.Equal(new[] { item.ShortName, "任意" }, texts.Select(t => t.Text));
                    foreach (var text in texts)
                        UiVisualAssertions.VerifyContrast(ratios, $"{key}-{item.Slot.Representative}-{text.Text}", image,
                            text, view, text.Foreground, new Point(2, text.ActualHeight / 2));
                }
            }
            host.Width = 310;
            Pump();
        }

        try
        {
            host.Show();
            ThemeManager.Apply(GameShopTheme.Closure, false);
            vm.ShowAutoPageCommand.Execute(null);
            Complete(vm.PendingAutoPlan!);
            var plan = vm.AutoPlans.First(p => p.Placeholders.Count(s => s.Slot.RequiredCovenant == p.MainCovenant) == 2);
            var other = vm.AutoPlans.First(p => p != plan && p.Placeholders.Count > 0);
            Pick(() => vm.AutoPlans[other.Rank - 1]);
            Complete(vm.PlanAutoRouteAsync(plan.Styles[0]));
            foreach (var stage in vm.RouteStages) stage.IsExpanded = false;
            Measure(vm.RouteStages.Last(), "auto-route");
            var past = Descendants<Border>(view.RouteStagesList).First(b =>
                b.Name == "card" && b.DataContext is RouteStageItem { IsPast: true, Placeholders.Count: > 0 });
            Assert.Equal(.7, past.Opacity);
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            foreach (var dark in new[] { false, true })
            {
                ThemeManager.Apply(theme, dark);
                Pump();
                UiVisualAssertions.EnsureVisibleForContrast(past);
                var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                var key = $"past-{theme}-{(dark ? "dark" : "light")}";
                UiVisualAssertions.SaveOptional(image, Path.Combine(TestOutput.Directory, "placeholder-2col-and-route", key + ".png"));
                var labels = Descendants<Button>(past).Where(b => b.Name == "slotTile").SelectMany(Descendants<TextBlock>).ToArray();
                Assert.NotEmpty(labels);
                // 再渲染一次实心前景色块，直接读出整卡淡化后的合成文字色。
                foreach (var label in labels) label.Background = label.Foreground;
                Pump();
                var inks = new RenderTargetBitmap(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
                inks.Render(view);
                foreach (var label in labels)
                {
                    label.ClearValue(TextBlock.BackgroundProperty);
                    var sample = new Point(2, label.ActualHeight / 2);
                    var point = label.TranslatePoint(sample, view);
                    var pixel = new byte[4];
                    inks.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
                    var color = Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
                    var slot = (PlannerPlaceholderItem)label.DataContext;
                    UiVisualAssertions.VerifyContrast(ratios, $"{key}-{slot.Slot.Representative}-{label.Text}", image,
                        label, view, new SolidColorBrush(color), sample);
                }
            }
            var rings = Descendants<System.Windows.Shapes.Rectangle>(view.RouteStagesList).Where(r => r.Name == "roleRing").ToList();
            Assert.Contains(rings, r => r.DataContext is RouteOperatorItem { IsFinal: false });
            Assert.Contains(rings, r => r.DataContext is RouteOperatorItem { IsFinal: true });
            foreach (var ring in rings)
            {
                var op = (RouteOperatorItem)ring.DataContext;
                Assert.Equal(!op.IsFinal, ring.StrokeDashArray?.Count > 0);
                Assert.Same(view.FindResource(op.IsFinal ? "FinalBrush" : "TransitionBrush"), ring.Stroke);
                Assert.Equal(.7, ((Grid)ring.Parent).Opacity);
            }
            Pick(() => vm.RouteStages.Last());
            vm.CloseRouteCommand.Execute(null);
            vm.ShowGoalPageCommand.Execute(null);
            vm.CoreCovenants.First(c => c.Info.Name == "炎").ToggleLevel1Command.Execute(null);
            Complete(vm.PendingSearch!);
            vm.ShowResultPageCommand.Execute(null);
            vm.SelectedVariant = vm.VariantCells.First(c => c.People == 8 && c.HasResults);
            var manual = vm.VisibleLineups.First(l => l.Placeholders.Count > 0 && l.Operators.Count == 8);
            manual.IsExpanded = false;
            Measure(manual, "manual");
            Complete(vm.PlanRouteAsync(manual));
            foreach (var stage in vm.RouteStages) stage.IsExpanded = false;
            Measure(vm.RouteStages.Last(), "manual-route");
            Pick(() => vm.RouteStages.Last());
            vm.CloseRouteCommand.Execute(null);
            Pick(() => vm.VisibleLineups[manual.Rank - 1]);
            File.WriteAllText(Path.Combine(TestOutput.Directory, "collapsed-formation.json"), JsonSerializer.Serialize(sizes));
            File.WriteAllText(Path.Combine(TestOutput.Directory, "contrast-collapsed-formation.json"), JsonSerializer.Serialize(ratios));
        }
        finally
        {
            HoverDetails.Current?.Close();
            host.Close();
            ThemeManager.Apply(GameShopTheme.Terminal, true);
        }
    }, nameof(CollapsedFormation));
}
