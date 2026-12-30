using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Converters;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

public sealed partial class AutoPlanViewTests
{
    private static void VerifyOptions(FrameworkElement popup, PlannerPlaceholderItem item, string owned)
    {
        var rows = Descendants<FrameworkElement>(popup).Where(r => r.Name == "row" && r.DataContext is PlaceholderOption).ToList();
        Assert.Equal(item.Options.Select(o => o.Text), rows.Select(r => ((PlaceholderOption)r.DataContext).Text));
        Assert.Equal(item.Slot.Candidates, Descendants<Avatar>(popup).Select(a => a.Text));
        var grid = Assert.Single(Descendants<UniformGrid>(popup));
        Assert.Equal(item.Slot.Candidates.Count >= 9 ? 2 : 1, grid.Columns);
        Assert.Equal(grid.Columns == 2 ? 536 : 276, popup.ActualWidth);
        Assert.Equal(item.Slot.Candidates.Count, grid.Children.Count);
        if (item.Slot.Candidates.Count <= 20) Assert.Equal(0, Assert.Single(Descendants<ScrollViewer>(popup)).ScrollableHeight);
        Assert.Equal(13, Assert.Single(Descendants<TextBlock>(popup), t => t.Text == item.Summary).FontSize);
        Assert.Equal(item.Slot.IsSelected, ((PlaceholderOption)rows[0].DataContext).IsReset);
        Assert.Equal(item.Slot.IsSelected ? 1 : 0,
            Descendants<TextBlock>(popup).Count(t => t.IsVisible && t.Text == "↺ 恢复占位"));
        foreach (var row in rows)
        {
            var option = (PlaceholderOption)row.DataContext;
            var labels = Descendants<TextBlock>(row).Where(t => t.IsVisible).ToList();
            if (option.IsReset)
            {
                Assert.Null(option.Name);
                Assert.True(row.ActualWidth >= popup.ActualWidth - 32);
                Assert.True(row.TranslatePoint(new Point(0, row.ActualHeight), popup).Y <= grid.TranslatePoint(default, popup).Y);
                Assert.Empty(Descendants<Avatar>(row));
                Assert.Equal("↺ 恢复占位", Assert.Single(labels).Text);
                Assert.Equal(FontWeights.Bold, labels[0].FontWeight);
                Assert.Equal(13, labels[0].FontSize);
                continue;
            }
            var avatar = Assert.Single(Descendants<Avatar>(row));
            Assert.Equal(30, avatar.ActualWidth, 1e-6);
            Assert.Equal(30, avatar.ActualHeight, 1e-6);
            Assert.Equal(option.IconPath, avatar.Source);
            Assert.Equal(option.Name, avatar.Text);
            if (option.IconPath.Length > 0)
            {
                var photo = Assert.Single(Descendants<Border>(avatar), b => b.Background is ImageBrush);
                Assert.Same(LocalPathToImageConverter.LoadCached(option.IconPath), ((ImageBrush)photo.Background).ImageSource);
            }
            else Assert.Contains(labels, t => t.Text == avatar.Text[..1]);
            var name = Assert.Single(labels, t => t.Name == "optionName");
            Assert.Equal(option.Name, name.Text);
            Assert.Equal(13, name.FontSize);
            var tier = Assert.Single(labels, t => t.Name == "optionTier");
            Assert.Equal("ⅠⅡⅢⅣⅤⅥ"[option.Tier - 1].ToString(), tier.Text);
            Assert.Equal(12, tier.FontSize);
            Assert.Equal(FontWeights.Bold, tier.FontWeight);
            Assert.Equal(option.Name == owned, option.IsOwned);
            foreach (var badge in new[] { "已持有", "自选", "三连" })
            {
                var tag = labels.SingleOrDefault(t => t.Text == badge);
                Assert.Equal(option.Text.Contains(badge), tag != null);
                if (tag != null) Assert.Equal(11, tag.FontSize);
            }
        }
    }

    [Theory, Trait("Layer", "ThemeMatrix")]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(14)]
    [InlineData(20)]
    public Task PlaceholderTooltipAvatars(int count) => ui.RunAsync(() =>
    {
        // 真实图标与六个阶位，给五字名同时加三枚标签，另加一项缺图回退。
        var operators = CreatePlanner().Operators;
        string[] names = ["野鬃", "砾", "瑕光", "远牙", "薇薇安娜", "耀骑士临光"];
        var pool = names.Select(name => operators.Single(o => o.Name == name)).ToDictionary(o => o.Name);
        const string owned = "耀骑士临光";
        pool[owned].IsCustom = true;
        pool.Add("缺图", new Operator { Name = "缺图", Tier = 1 });
        foreach (var op in operators.Where(o => !pool.ContainsKey(o.Name) && o.Tier is > 0 and <= 6).Take(count - pool.Count))
            pool.Add(op.Name, op);
        var slot = new CovenantPlaceholder(owned, null, pool.Keys.ToArray()) { IsSelected = true };
        var model = new PlannerPlaceholderItem(slot, pool, new HashSet<string> { owned }, 5);
        Assert.Equal("6 阶  耀骑士临光 · 自选 · 三连 · 已持有", model.Options.Single(o => o.Name == owned).Text);
        var view = new LineupPlannerView();
        var cards = new ItemsControl { Style = (Style)view.FindResource("PlaceholderCards"),
            DataContext = new { Placeholders = new[] { model } } };
        cards.Resources.MergedDictionaries.Add(view.Resources);
        var host = new Window { Content = cards, Width = 280, Height = 300, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var ratios = new Dictionary<string, double>();

        void Capture(FrameworkElement popup, string key)
        {
            UiVisualAssertions.EnsureVisibleForContrast(popup);
            VerifyOptions(popup, model, owned);
            Assert.Equal(count <= 8 ? 276 : 536, popup.ActualWidth);
            Assert.InRange(popup.ActualHeight, 1, popup is HoverDetails ? 420 : 440);
            var scroll = Assert.Single(Descendants<ScrollViewer>(popup));
            Assert.Equal(0, scroll.ScrollableWidth);
            Assert.Equal(0, scroll.ScrollableHeight);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(popup.ActualWidth), (int)Math.Ceiling(popup.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            bitmap.Render(popup);
            UiVisualAssertions.SaveOptional(bitmap, Path.Combine(TestOutput.Directory, "placeholder-2col-and-route", $"{count}-{key}.png"));
            var bounds = new List<Rect>();
            foreach (var text in Descendants<TextBlock>(popup).Where(t => t.IsVisible && t.Text.Length > 0))
            {
                var probe = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight };
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(text.ActualWidth + .5 >= probe.DesiredSize.Width && text.ActualHeight + .5 >= probe.DesiredSize.Height,
                    $"{key} {text.Text} {text.RenderSize} / {probe.DesiredSize}");
                var rect = text.TransformToAncestor(popup).TransformBounds(new Rect(text.RenderSize));
                Assert.InRange(rect.Left, 0, popup.ActualWidth - rect.Width + .5);
                Assert.InRange(rect.Top, 0, popup.ActualHeight - rect.Height + .5);
                Assert.DoesNotContain(bounds, b => Rect.Intersect(b, rect).Width > .5 && Rect.Intersect(b, rect).Height > .5);
                bounds.Add(rect);
                UiVisualAssertions.VerifyContrast(ratios, $"{key}-{bounds.Count}-{text.Text}", bitmap, text, popup,
                    text.Foreground, new Point(-2, text.ActualHeight / 2));
            }
        }

        try
        {
            host.Show();
            Pump();
            var button = Assert.Single(Descendants<Button>(cards), b => b.Name == "slotChoice");
            foreach (var theme in Enum.GetValues<GameShopTheme>())
            {
                ThemeManager.Apply(theme, false);
                Pump();
                button.RaiseEvent((ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                    BindingFlags.NonPublic | BindingFlags.Instance, null, [true], null)!);
                Pump();
                var tip = Assert.IsType<HoverDetails>(button.ToolTip);
                Assert.True(tip.IsOpen);
                Capture(tip, $"{theme}-light-hover");
                ThemeManager.Apply(theme, true);
                Pump();
                Capture(tip, $"{theme}-dark-hover");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Assert.False(tip.IsOpen);
                Assert.True(button.ContextMenu.IsOpen);
                Capture(button.ContextMenu, $"{theme}-dark-menu");
                ThemeManager.Apply(theme, false);
                Pump();
                Capture(button.ContextMenu, $"{theme}-light-menu");
                button.ContextMenu.IsOpen = false;
                Pump();
            }
            File.WriteAllText(Path.Combine(TestOutput.Directory, $"contrast-placeholder-tooltip-avatars-{count}.json"), JsonSerializer.Serialize(ratios));
        }
        finally
        {
            HoverDetails.Current?.Close();
            host.Close();
            ThemeManager.Apply(GameShopTheme.Terminal, true);
        }
    }, nameof(PlaceholderTooltipAvatars));

    [Fact, Trait("Layer", "ThemeMatrix")]
    public Task PlaceholderTrackingSwitchAndMixedTitles() => ui.RunAsync(() =>
    {
        var (vm, operators, _, bans) = CreatePlanner();
        // Reserve a three-person core case independently of the default endgame ranking.
        bans.SetBans(operators.Where(o => o.CoreCovenants.Contains("莱塔尼亚")).Skip(3).Select(o => o.Name));
        var view = new LineupPlannerView { DataContext = vm };
        var host = new Window { Content = view, Width = 280, Height = 600, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var ratios = new Dictionary<string, double>();
        void Matrix(FrameworkElement area, string state)
        {
            foreach (var width in new[] { 280, 310, 400 })
            foreach (var theme in new[] { GameShopTheme.Closure, GameShopTheme.Terminal, GameShopTheme.Ursus })
            foreach (var night in new[] { false, true })
            {
                host.Width = width;
                ThemeManager.Apply(theme, night);
                Pump();
                UiVisualAssertions.EnsureVisibleForContrast(area);
                if (state == "manual")
                {
                    var track = Descendants<Button>((Panel)area.Parent).Single(b => Equals(b.Content, "追踪"));
                    UiVisualAssertions.EnsureVisibleForContrast(track);
                    Assert.InRange(track.TranslatePoint(default, view).Y, 0, view.ActualHeight - track.ActualHeight + 1);
                }
                Assert.InRange(view.ActualWidth, width - 1, width + 1);
                var key = $"{state}-{theme}-{(night ? "dark" : "light")}-{width}";
                var texts = Descendants<TextBlock>(area).Where(t => t.IsVisible && t.Text.Length > 0).ToArray();
                Assert.NotEmpty(texts);
                foreach (var text in texts)
                {
                    var bounds = text.TransformToAncestor(view).TransformBounds(new Rect(text.RenderSize));
                    Assert.InRange(bounds.Left, -0.5, view.ActualWidth);
                    Assert.InRange(bounds.Right, bounds.Left + 1, view.ActualWidth + 0.5);
                    var probe = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily,
                        FontWeight = text.FontWeight, TextWrapping = text.TextWrapping, Padding = text.Padding };
                    probe.Measure(new Size(text.ActualWidth + 0.1, double.PositiveInfinity));
                    Assert.True(text.ActualHeight >= probe.DesiredSize.Height - 0.5, $"{key} {text.Text}");
                    if (text.TextWrapping == TextWrapping.NoWrap)
                    {
                        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(text.ActualWidth >= probe.DesiredSize.Width - 1, $"{key} {text.Text}");
                    }
                }
                var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                UiVisualAssertions.SaveOptional(image, Path.Combine(TestOutput.Directory, "placeholder-tracking", key + ".png"));
                if (state is "axis" or "mixed")
                {
                    var title = Assert.Single(texts, t => t.Name == "PlanTitle");
                    if (state == "axis")
                    {
                        Assert.Contains("＋", title.Text);
                        Assert.Contains("附加盟约主轴", Assert.IsType<string>(title.ToolTip));
                        Assert.Contains(texts, t => t.Text == "附加主轴");
                    }
                    else Assert.Contains("3 核心混搭", title.Text);
                    Assert.Contains(texts, t => t.Text.Contains("综合评估"));
                    if (state == "axis") Assert.Contains(texts, t => t.Text.Contains("终局不含 6 人核心"));
                    Assert.DoesNotContain(texts, t => t.Text.Contains("SP8") || t.Text.Contains("本家"));
                    Assert.Contains(texts, t => t.Text.Contains("附加 ") && t.Text.EndsWith("分"));
                    continue;
                }
                var label = Assert.Single(texts, t => t.Text == "占位全追");
                var toggle = Assert.Single(Descendants<CheckBox>(area), c => c.IsVisible);
                Assert.Equal(vm.TrackAllPlaceholders, toggle.IsChecked);
                var boundsToggle = toggle.TransformToAncestor(view).TransformBounds(new Rect(toggle.RenderSize));
                Assert.InRange(boundsToggle.Right, 1, view.ActualWidth);
                Assert.InRange(boundsToggle.Top, 0, view.ActualHeight - boundsToggle.Height);
                UiVisualAssertions.VerifyContrast(ratios, key, image, label, view, label.Foreground, new(0, -2));
                if (state == "route")
                {
                    Assert.Contains(texts, t => t.Text == "追踪路线");
                    Assert.Contains(texts, t => t.Text == "保存路线");
                    var panels = ((Panel)area).Children.Cast<FrameworkElement>().Select(c =>
                        c.TransformToAncestor(view).TransformBounds(new Rect(c.RenderSize))).ToList();
                    Assert.True(panels.Zip(panels.Skip(1)).All(pair => !pair.First.IntersectsWith(pair.Second)));
                }
            }
        }
        try
        {
            host.Show();
            vm.ShowAutoPageCommand.Execute(null);
            Complete(vm.PendingAutoPlan!);
            Pump();
            var axis = vm.AutoPlans.First(p => !p.Source.MainGoal.IsCore);
            var mixed = vm.AutoPlans.First(p => p.Source.MainGoal.IsCore && p.Source.MainGoal.Level == 1);
            axis.IsExpanded = mixed.IsExpanded = true;
            Pump();
            var top = Assert.Single(Descendants<CheckBox>(view.TopTrackAll));
            Assert.True(top.IsChecked);
            top.IsChecked = false;
            Assert.False(vm.TrackAllPlaceholders);
            Matrix((FrameworkElement)view.AutoPlansList.ItemContainerGenerator.ContainerFromIndex(axis.Rank - 1), "axis");
            Matrix((FrameworkElement)view.AutoPlansList.ItemContainerGenerator.ContainerFromIndex(mixed.Rank - 1), "mixed");
            Complete(vm.PlanAutoRouteAsync(axis.Styles[0]));
            Pump();
            Assert.False(vm.TrackAllPlaceholders);
            var toggle = Assert.Single(Descendants<CheckBox>(view.RouteActions));
            Assert.False(toggle.IsChecked);
            toggle.IsChecked = true;
            Assert.True(vm.TrackAllPlaceholders);
            Assert.True(top.IsChecked);
            Matrix(view.RouteActions, "route");
            vm.CloseRouteCommand.Execute(null);
            vm.ShowGoalPageCommand.Execute(null);
            vm.CoreCovenants.First(c => c.Info.Name == "炎").ToggleLevel1Command.Execute(null);
            Complete(vm.PendingSearch!);
            vm.ShowResultPageCommand.Execute(null);
            Pump();
            var manual = Descendants<ContentControl>(view).First(c => c.Name == "ManualTrackAll" && c.IsVisible);
            toggle = Assert.Single(Descendants<CheckBox>(manual));
            Assert.True(toggle.IsChecked);
            toggle.IsChecked = false;
            Assert.False(vm.TrackAllPlaceholders);
            Assert.False(top.IsChecked);
            top.IsChecked = true;
            Assert.True(toggle.IsChecked);
            Matrix(manual, "manual");
            File.WriteAllText(Path.Combine(TestOutput.Directory, "contrast-planner-tracking.json"), JsonSerializer.Serialize(ratios));
        }
        finally { host.Close(); ThemeManager.Apply(GameShopTheme.Terminal, true); }
    }, nameof(PlaceholderTrackingSwitchAndMixedTitles), timeoutSeconds: 120);

    [Fact]
    [Trait("Layer", "ThemeMatrix")]
    public Task PlaceholderCardsAndMenus() => ui.RunAsync(() =>
    {
        var vm = CreatePlanner().Planner;
        var view = new LineupPlannerView { DataContext = vm };
        var host = new Window
        {
            Content = view, Width = 280, Height = 580, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000
        };
        var minima = new Dictionary<string, double>();

        void Capture(FrameworkElement surface, FrameworkElement area, string label)
        {
            UiVisualAssertions.EnsureVisibleForContrast(area);
            var texts = Descendants<TextBlock>(area).Where(t => t.IsVisible && t.Text.Length > 0).ToList();
            Assert.NotEmpty(texts);
            var ratios = new List<double>();
            foreach (var text in texts)
            {
                Assert.Equal(text.Name == "optionName" ? TextTrimming.CharacterEllipsis : TextTrimming.None, text.TextTrimming);
                var probe = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily,
                    FontWeight = text.FontWeight, TextWrapping = text.TextWrapping };
                probe.Measure(new Size(text.ActualWidth + 0.01, double.PositiveInfinity));
                Assert.InRange(text.ActualHeight, probe.DesiredSize.Height - 0.5, double.MaxValue);
                if (text.Name == "optionName")
                {
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(text.ActualWidth + .5 >= probe.DesiredSize.Width, $"{label} {text.Text}");
                }
                var bounds = text.TransformToAncestor(surface).TransformBounds(new Rect(text.RenderSize));
                Assert.InRange(bounds.Left, -0.5, surface.ActualWidth);
                Assert.InRange(bounds.Right, bounds.Left + 1, surface.ActualWidth + 0.5);
                SolidColorBrush? background = null;
                for (var node = VisualTreeHelper.GetParent(text); node != null; node = VisualTreeHelper.GetParent(node))
                    if (node is Border { Background: SolidColorBrush { Color.A: 255 } brush }) { background = brush; break; }
                Assert.NotNull(background);
                var fg = Assert.IsType<SolidColorBrush>(text.Foreground);
                Assert.Equal(255, fg.Color.A);
                var a = Luminance(fg.Color);
                var b = Luminance(background.Color);
                ratios.Add((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05));
            }
            Assert.True(ratios.Min() >= 4.5, $"{label} {ratios.Min()}");
            minima[label] = ratios.Min();
            var size = surface.LayoutTransform.TransformBounds(new Rect(surface.RenderSize));
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height),
                96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            UiVisualAssertions.SaveOptional(bitmap, Path.Combine(TestOutput.Directory, "placeholders", label + ".png"));
            if (label.Contains("-Closure-") && (label.EndsWith("-310-hover") || label.EndsWith("-310-menu")))
                UiVisualAssertions.SaveOptional(bitmap, Path.Combine(TestOutput.Directory, "placeholder-2col-and-route", label + ".png"));
        }

        Button Target(PlannerPlaceholderItem model)
        {
            Pump();
            var button = Assert.Single(Descendants<Button>(view), b => b.IsVisible && b.Name == "slotChoice" && b.DataContext == model);
            UiVisualAssertions.EnsureVisibleForContrast(button);
            var bounds = button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize));
            Assert.InRange(bounds.Top, -1, view.ActualHeight - button.ActualHeight + 1);
            Assert.InRange(bounds.Left, 0, view.ActualWidth - button.ActualWidth);
            return button;
        }

        void Matrix(PlannerPlaceholderItem model, string state)
        {
            var owned = model.Slot.Candidates.First(n => n != model.Slot.Representative);
            vm.SetAutoRunState(new(2, null, new HashSet<string> { owned }));
            foreach (var width in new[] { 280, 310, 400 })
            foreach (var theme in new[] { GameShopTheme.Closure, GameShopTheme.Terminal, GameShopTheme.Ursus })
            foreach (var night in new[] { false, true })
            {
                host.Width = width;
                ThemeManager.Apply(theme, night);
                var button = Target(model);
                Assert.InRange(view.ActualWidth, width - 1, width + 1);
                var label = $"{state}-{theme}-{(night ? "dark" : "light")}-{width}";
                Capture(view, button, label);
                var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                    BindingFlags.NonPublic | BindingFlags.Instance, null, [true], null)!;
                button.RaiseEvent(opening);
                Pump();
                var tip = Assert.IsType<HoverDetails>(button.ToolTip);
                Assert.True(tip.IsOpen);
                VerifyOptions(tip, model, owned);
                Assert.Contains(Descendants<TextBlock>(tip), t => t.Text.Contains($"默认 {model.Slot.Representative}"));
                Capture(tip, tip, label + "-hover");
                var tipScroll = Assert.Single(Descendants<ScrollViewer>(tip));
                UiVisualAssertions.EnsureVisibleForContrast(Descendants<Avatar>(tip).Last(), tipScroll);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Assert.False(tip.IsOpen);
                var menu = button.ContextMenu;
                Assert.True(menu.IsOpen);
                Assert.Equal(model.CandidateOptions.Select(o => o.Name), menu.Items.Cast<PlaceholderOption>().Select(o => o.Name));
                VerifyOptions(menu, model, owned);
                Capture(menu, menu, label + "-menu");
                var menuScroll = Assert.Single(Descendants<ScrollViewer>(menu));
                if (menuScroll.ScrollableHeight > 0)
                {
                    Assert.Equal(0, menuScroll.VerticalOffset);
                    foreach (var avatar in Descendants<Avatar>(menu))
                    {
                        var top = avatar.TranslatePoint(default, menuScroll).Y;
                        Assert.True(top >= menuScroll.ViewportHeight || top + avatar.ActualHeight <= menuScroll.ViewportHeight + .5);
                    }
                }
                if (theme == GameShopTheme.Closure && width == 280)
                {
                    ThemeManager.Apply(theme, !night);
                    Pump();
                    Assert.True(menu.IsOpen);
                    Assert.Same(view.FindResource("CardBackgroundBrush"), menu.Background);
                    Capture(menu, menu, label + "-switched");
                }
                var last = (MenuItem)menu.ItemContainerGenerator.ContainerFromIndex(menu.Items.Count - 1);
                UiVisualAssertions.EnsureVisibleForContrast(last, menuScroll);
                menu.IsOpen = false;
                Pump();
            }
        }

        void Select(PlannerPlaceholderItem item, string? name)
        {
            var button = Target(item);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var menu = button.ContextMenu;
            var entry = Descendants<MenuItem>(menu).Single(m => m.DataContext is PlaceholderOption p && p.Name == name);
            if (name == null)
            {
                Assert.True(((PlaceholderOption)entry.DataContext).IsReset);
                Assert.Empty(Descendants<Avatar>(entry));
                Assert.True(entry.TranslatePoint(default, menu).Y <
                    ((MenuItem)menu.ItemContainerGenerator.ContainerFromIndex(0)).TranslatePoint(default, menu).Y);
            }
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.MenuItemAutomationPeer(entry)).Invoke();
            Pump();
            Assert.False(menu.IsOpen);
        }

        try
        {
            host.Show();
            vm.CurrentTerminalLevel = 2;
            vm.ShowAutoPageCommand.Execute(null);
            Complete(vm.PendingAutoPlan!);
            var plan = vm.AutoPlans.First(p => p.Placeholders.Count > 0);
            var rank = plan.Rank - 1;
            Assert.False(plan.IsExpanded);
            plan.ToggleExpandedCommand.Execute(null);
            var slot = plan.Placeholders.OrderByDescending(p => p.Slot.Candidates.Count).First();
            Matrix(slot, "auto");
            foreach (var scale in new[] { 1.25, 1.5 })
            {
                host.Width = 280 * scale;
                view.LayoutTransform = new ScaleTransform(scale, scale);
                var scaled = Target(slot);
                Assert.InRange(view.ActualWidth, 279, 281);
                Capture(view, scaled, $"auto-scale-{scale}");
            }
            view.ClearValue(FrameworkElement.LayoutTransformProperty);
            host.Width = 280;
            var name = slot.Slot.Candidates.First(n => n != slot.Slot.Representative);
            Select(slot, name);
            var picked = vm.AutoPlans[rank].Placeholders.Single(p => p.Slot.IsSelected);
            Assert.True(vm.AutoPlans[rank].IsExpanded);
            Assert.Single(vm.AutoPlans[rank].Formation.OfType<PlannerOperatorItem>(), o => o.Name == name);
            Assert.Equal(name, picked.Title);
            Capture(view, Target(picked), "auto-bound");
            Select(picked, null);
            Assert.True(vm.AutoPlans[rank].IsExpanded);
            Assert.DoesNotContain(vm.AutoPlans[rank].Placeholders, p => p.Slot.IsSelected);
            Complete(vm.PlanAutoRouteAsync(vm.AutoPlans[rank].Styles[0]));
            var stage = vm.RouteStages.First(s => s.Placeholders.Count > 0);
            vm.SelectRouteStepCommand.Execute(vm.RouteSteps.Single(s => s.Stage == stage));
            var choice = stage.Placeholders.First();
            Matrix(choice, "stage");
            Select(choice, choice.Slot.Representative);
            Assert.Contains(vm.RouteStages.SelectMany(s => s.Placeholders), p => p.Slot.IsSelected);
            vm.CloseRouteCommand.Execute(null);
            vm.ShowGoalPageCommand.Execute(null);
            vm.CoreCovenants.First(c => c.Info.Name == "炎").ToggleLevel1Command.Execute(null);
            Complete(vm.PendingSearch!);
            vm.ShowResultPageCommand.Execute(null);
            var manual = vm.VisibleLineups.First(l => l.Placeholders.Count > 0);
            manual.IsExpanded = true;
            var manualSlot = manual.Placeholders[0];
            Matrix(manualSlot, "manual");
            Select(manualSlot, manualSlot.Slot.Representative);
            Assert.Contains(vm.VisibleLineups.SelectMany(l => l.Placeholders), p => p.Slot.IsSelected);
            File.WriteAllText(Path.Combine(TestOutput.Directory, "contrast-placeholders.json"), JsonSerializer.Serialize(minima));
        }
        finally
        {
            HoverDetails.Current?.Close();
            host.Close();
        }
    }, nameof(PlaceholderCardsAndMenus), timeoutSeconds: 120);
}
