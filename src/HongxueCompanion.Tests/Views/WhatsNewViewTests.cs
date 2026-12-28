using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;
using static HongxueCompanion.Tests.Views.GameDataHotReloadTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class WhatsNewViewTests(WpfTestHost ui)
{
    private static readonly string Folder = Path.Combine(TestOutput.Directory, "whats-new");
    private static UpdateHistoryEntry Release => UpdateHistory.FindCurrent(
        UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json")), SidePanelWindow.AppVersion)!;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void CheckButton(Button button, FrameworkElement root)
    {
        Assert.True(button.IsVisible && button.IsEnabled, button.Name);
        Assert.Null(button.FocusVisualStyle);
        var bounds = button.TransformToAncestor(root).TransformBounds(new Rect(button.RenderSize));
        Assert.InRange(bounds.Left, -0.5, root.ActualWidth - bounds.Width + 0.5);
        Assert.InRange(bounds.Top, -0.5, root.ActualHeight - bounds.Height + 0.5);
        Assert.True(button.ActualWidth >= button.DesiredSize.Width - button.Margin.Left - button.Margin.Right - 0.5);
    }

    private static RenderTargetBitmap Capture(FrameworkElement root, string label, int dpi = 96)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi / 96),
            (int)Math.Ceiling(root.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen())
            drawing.DrawRectangle((Brush)root.FindResource("PanelBackgroundBrush"), null, new Rect(root.RenderSize));
        image.Render(background);
        image.Render(root);
        UiVisualAssertions.SaveOptional(image, Path.Combine(Folder, label + ".png"));
        return image;
    }

    [Trait("Layer", "ThemeMatrix")]
    [Fact]
    public Task SixThemesUpdateWhileOpenAndKeepTextReadable() => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var settings = new SettingsManager(folder.FullName);
        var panel = UpdateAndTrayTests.CreatePanel(settings);
        panel.Height = 530;
        var state = await WhatsNewStateStore.LoadAsync(settings, Release, true);
        await state.MarkReadAsync(Release.Highlights![0].Id);
        var dialog = new WhatsNewWindow(state) { Opacity = 0, ShowActivated = false };
        var history = new UpdateHistoryWindow([Release], () => { }) { Height = 450, Opacity = 0, ShowActivated = false };
        try
        {
            await panel.InitWhatsNew(true);
            panel.Show();
            dialog.Show();
            history.Show();
            Pump();
            Assert.Null(dialog.HighlightScroll.FocusVisualStyle);
            Assert.Same(dialog.FindResource("SidePanelScrollViewer"), dialog.HighlightScroll.Style);
            Assert.All(Descendants<Button>(dialog), b => Assert.Null(b.FocusVisualStyle));
            Assert.Single(Descendants<TextBlock>(dialog), t => t.Name == "ReadLabel" && t.IsVisible);
            Assert.Equal(Release.Highlights.Length - 1, Descendants<System.Windows.Shapes.Ellipse>(dialog)
                .Count(dot => dot.Name == "UnreadDot" && dot.IsVisible));
            foreach (var theme in new[] { GameShopTheme.Closure, GameShopTheme.Terminal, GameShopTheme.Ursus })
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(theme, night);
                Pump();
                var label = $"{theme}-{(night ? "dark" : "light")}";
                var root = (Border)dialog.Content;
                var header = (Border)history.Content;
                Assert.Same(dialog.FindResource("TitleTextBrush"), dialog.Heading.Foreground);
                Assert.Same(panel.FindResource("AccentSoftBrush"), panel.WhatsNewBanner.Background);
                var text = Descendants<TextBlock>(dialog.HighlightList).Where(t => t.IsVisible).ToList();
                var action = Descendants<Button>(dialog.HighlightList).First();
                var samples = new (FrameworkElement Element, FrameworkElement Root, double X)[]
                {
                    (dialog.Heading, root, 5), (dialog.VersionBadge, root, -3),
                    (text.First(t => t.Name == "ItemTitle"), root, -3),
                    (text.First(t => t.Name == "ReadLabel"), root, -3),
                    (text.First(t => t.Name == "Summary"), root, -3),
                    (text.First(t => t.Name == "PathHint"), root, -3),
                    (action, root, 4), (dialog.ReadAll, root, 5), (dialog.ViewHistory, root, 5),
                    (panel.WhatsNewText, panel.SidebarRoot, -3), (panel.DismissWhatsNew, panel.SidebarRoot, 3),
                    (panel.OpenWhatsNew, panel.SidebarRoot, 4), (history.OpenHighlights, header, 4)
                };
                foreach (var (element, _, _) in samples) UiVisualAssertions.EnsureVisibleForContrast(element);
                var images = new Dictionary<FrameworkElement, BitmapSource>
                {
                    [root] = Capture(root, label + "-highlights"),
                    [header] = Capture(header, label + "-history"),
                    [panel.SidebarRoot] = Capture(panel.SidebarRoot, label + "-banner")
                };
                var ratios = new Dictionary<string, double>();
                foreach (var (element, surface, x) in samples)
                {
                    var ink = element is TextBlock block ? block.Foreground : ((Button)element).Foreground;
                    UiVisualAssertions.VerifyContrast(ratios, label + element.Name, images[surface], element, surface,
                        ink, new Point(x, element.ActualHeight / 2));
                }
                Directory.CreateDirectory(Folder);
                File.WriteAllText(Path.Combine(Folder, $"contrast-{label}.json"), JsonSerializer.Serialize(ratios));
            }
        }
        finally { history.Close(); dialog.Close(); panel.Close(); folder.Delete(true); }
    }), nameof(SixThemesUpdateWhileOpenAndKeepTextReadable));

    [Theory]
    [InlineData(.75, 280, false)]
    [InlineData(1, 310, true)]
    [InlineData(1.5, 280, true)]
    [InlineData(1, 400, false)]
    public Task LayoutAndUpdatePriority(double scale, int width, bool night) => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var settings = new SettingsManager(folder.FullName);
        var appearance = new SidebarAppearance { UiScale = scale };
        WindowUiScale.Initialize(appearance);
        var panel = UpdateAndTrayTests.CreatePanel(settings, appearance);
        panel.Height = 548;
        var state = await WhatsNewStateStore.LoadAsync(settings, Release, true);
        var dialog = new WhatsNewWindow(state) { Width = 280, Height = 350, Opacity = 0, ShowActivated = false };
        try
        {
            await panel.InitWhatsNew(true);
            panel.Show();
            panel.Width = width * scale;
            dialog.Show();
            ThemeManager.Apply(GameShopTheme.Closure, night);
            Pump();
            Assert.Equal(scale, WindowUiScale.ScaleOf(dialog), 3);
            Assert.Equal(width, panel.SidebarRoot.ActualWidth, 0);
            Assert.True(dialog.HighlightScroll.ScrollableHeight > 0);
            Assert.True(panel.WhatsNewBanner.IsVisible);
            Assert.Equal(TextTrimming.CharacterEllipsis, panel.WhatsNewText.TextTrimming);
            var dialogRoot = (Border)dialog.Content;
            var original = VisualTreeHelper.GetDpi(dialog);
            var panelDpi = VisualTreeHelper.GetDpi(panel);
            var client = (FrameworkElement)VisualTreeHelper.GetParent(panel.SidebarRoot);
            foreach (var dpi in new[] { 96, 120, 144 })
            {
                VisualTreeHelper.SetRootDpi(dialog, new DpiScale(dpi / 96d, dpi / 96d));
                VisualTreeHelper.SetRootDpi(panel, new DpiScale(dpi / 96d, dpi / 96d));
                dialog.UpdateLayout();
                panel.UpdateLayout();
                Assert.Equal(dpi, VisualTreeHelper.GetDpi(panel.WhatsNewBanner).PixelsPerInchX, 2);
                Assert.Equal(dpi, VisualTreeHelper.GetDpi(dialog.ReadAll).PixelsPerInchX, 2);
                foreach (var button in new[] { dialog.CloseButton, dialog.ReadAll, dialog.ViewHistory })
                    CheckButton(button, dialogRoot);
                CheckButton(panel.OpenWhatsNew, panel.WhatsNewBanner);
                CheckButton(panel.DismissWhatsNew, panel.WhatsNewBanner);
                Assert.True(panel.WhatsNewText.TranslatePoint(new Point(panel.WhatsNewText.ActualWidth, 0), panel.OpenWhatsNew).X <= 0);
                Assert.True(panel.OpenWhatsNew.TranslatePoint(new Point(panel.OpenWhatsNew.ActualWidth, 0), panel.DismissWhatsNew).X <= 0);
                Capture(dialogRoot, $"small-{width}-{scale}-{dpi}", dpi);
                Capture(client, $"sidebar-{width}-{scale}-{dpi}", dpi);
            }
            VisualTreeHelper.SetRootDpi(dialog, original);
            VisualTreeHelper.SetRootDpi(panel, panelDpi);
            dialog.HighlightScroll.ScrollToBottom();
            Pump();
            CheckButton(Descendants<Button>(dialog.HighlightList).Last(), dialogRoot);
            Capture(dialogRoot, $"small-end-{width}-{scale}");
            panel.PresentAvailableUpdate(new UpdateInfo("v99.9.9", "99.9.9", "更新", "https://example.org/a.zip", "a.zip", null));
            Pump();
            Assert.True(panel.UpdateBanner.IsVisible);
            Assert.False(panel.WhatsNewBanner.IsVisible);
            Click(panel.SkipVersionButton);
            PumpUntil(() => panel.WhatsNewBanner.IsVisible);
            Assert.False(panel.UpdateBanner.IsVisible);
            Click(panel.DismissWhatsNew);
            PumpUntil(() => !panel.WhatsNewBanner.IsVisible && File.Exists(Path.Combine(settings.PreferencesDirectory, "whats-new.json")));
            Assert.False((await WhatsNewStateStore.LoadAsync(settings, Release, true)).HasUnread);
        }
        finally { dialog.Close(); panel.Close(); folder.Delete(true); }
    }), nameof(LayoutAndUpdatePriority));

    [Fact]
    public Task AllRoutesSelectVisibleTargetsAndCleanUpPulses() => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var panel = UpdateAndTrayTests.CreatePanel(new SettingsManager(folder.FullName));
        panel.Height = 420;
        try
        {
            panel.Show();
            Pump();
            var routes = new Dictionary<string, FrameworkElement>
            {
                ["tab:codex"] = panel.CodexTab, ["tab:tracking"] = panel.TrackingTab,
                ["tab:lineups"] = panel.LineupsTab, ["tab:runinfo"] = panel.RunInfoTab, ["tab:history"] = panel.HistoryTab,
                ["tracking:map"] = (ListBoxItem)panel.TrackingView.TrackingPageList.Items[2],
                ["tracking:checklist"] = (ListBoxItem)panel.TrackingView.TrackingPageList.Items[0],
                ["history:matches"] = (ListBoxItem)panel.HistoryView.SectionTabs.Items[1],
                ["settings:game"] = (TabItem)panel.SettingsCategoryList.Items[0],
                ["settings:game:auto-recognition"] = panel.AutoRecognitionRow,
                ["settings:game:passive"] = panel.PassiveCaptureRow,
                ["settings:game:shop-markers"] = panel.ShopMarkers,
                ["settings:interface"] = (TabItem)panel.SettingsCategoryList.Items[1],
                ["settings:interface:navigation"] = panel.NavigationOptions,
                ["settings:keys"] = (TabItem)panel.SettingsCategoryList.Items[2],
                ["settings:about"] = (TabItem)panel.SettingsCategoryList.Items[3],
                ["settings:about:update"] = panel.UpdateCard,
                ["settings:about:network"] = panel.NetworkCard,
                ["settings:about:hotdata"] = panel.HotDataCard
            };
            Assert.True(UpdateHighlightTargets.All.SetEquals(routes.Keys));
            var local = panel.HotDataCard.ReadLocalValue(Border.BorderBrushProperty);
            foreach (var (key, target) in routes)
            {
                panel.NavigateToHighlight(key);
                PumpUntil(() => AdornerLayer.GetAdornerLayer(target)?.GetAdorners(target) != null);
                Pump();
                Assert.True(target.IsVisible && target.ActualHeight > 0, key);
                if (target is TabItem tab) Assert.True(tab.IsSelected, key);
                else if (target is ListBoxItem item) Assert.True(item.IsSelected, key);
                else
                {
                    var y = target.TranslatePoint(default, panel.SettingsScroll).Y;
                    Assert.True(y >= -1 && y <= Math.Max(0, panel.SettingsScroll.ViewportHeight - target.ActualHeight) + 1,
                        $"{key} y={y}, height={target.ActualHeight}, viewport={panel.SettingsScroll.ViewportHeight}");
                }
                var adorners = AdornerLayer.GetAdornerLayer(target).GetAdorners(target);
                Assert.True(adorners?.Length == 1, key);
                Assert.False(adorners[0].IsHitTestVisible);
                Assert.True(adorners[0].IsVisible);
            }
            var layer = AdornerLayer.GetAdornerLayer(panel.HotDataCard);
            var pulse = Assert.Single(layer.GetAdorners(panel.HotDataCard));
            var border = Assert.Single(Descendants<Border>(pulse), b => b.Effect == null);
            await Task.Delay(200);
            Assert.True(pulse.HasAnimatedProperties && pulse.Opacity < 1);
            Assert.True(panel.SettingsScroll.VerticalOffset > 0);
            foreach (var night in new[] { true, false })
            {
                ThemeManager.Apply(GameShopTheme.Closure, night);
                Pump();
                Assert.Same(panel.FindResource("EliteBrush"), border.BorderBrush);
                Assert.Same(panel.FindResource("BorderBrush"), panel.HotDataCard.BorderBrush);
                Capture((FrameworkElement)VisualTreeHelper.GetParent(layer), $"pulse-{night}");
            }
            await Task.Delay(2500);
            Pump();
            Assert.Null(layer.GetAdorners(panel.HotDataCard));
            Assert.False(pulse.HasAnimatedProperties);
            Assert.Same(local, panel.HotDataCard.ReadLocalValue(Border.BorderBrushProperty));
            panel.NavigateToHighlight("settings:about:hotdata");
            Pump();
            Assert.Single(layer.GetAdorners(panel.HotDataCard));
            panel.Close();
            Assert.Null(layer.GetAdorners(panel.HotDataCard));
        }
        finally { panel.Close(); folder.Delete(true); }
    }), nameof(AllRoutesSelectVisibleTargetsAndCleanUpPulses));

    private static FrameworkElement PanelWithAdorners(SidePanelWindow panel) =>
        (FrameworkElement)VisualTreeHelper.GetParent(AdornerLayer.GetAdornerLayer(panel.SidebarRoot));

    private static void CheckDocked(SidePanelWindow panel, WhatsNewWindow dialog, bool right)
    {
        var side = User32.ReadWindowRect(new WindowInteropHelper(panel).Handle);
        var bounds = User32.ReadWindowRect(new WindowInteropHelper(dialog).Handle);
        var work = User32.GetMonitorGeometry(side.Left + side.Width / 2, side.Top + side.Height / 2).WorkArea;
        Assert.InRange(bounds.Left, work.Left, work.Right - bounds.Width);
        Assert.InRange(bounds.Top, work.Top, work.Bottom - bounds.Height);
        Assert.True(right ? bounds.Left >= side.Right : bounds.Right <= side.Left);
        var x = Math.Min(bounds.Left, side.Left);
        var y = Math.Min(bounds.Top, side.Top);
        var image = new RenderTargetBitmap(Math.Max(bounds.Right, side.Right) - x, Math.Max(bounds.Bottom, side.Bottom) - y,
            96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(panel.Background, null, new Rect(0, 0, image.PixelWidth, image.PixelHeight));
            context.DrawRectangle(new VisualBrush(PanelWithAdorners(panel)), null, new Rect(side.Left - x, side.Top - y, side.Width, side.Height));
            context.DrawRectangle(new VisualBrush((Border)dialog.Content), null, new Rect(bounds.Left - x, bounds.Top - y, bounds.Width, bounds.Height));
        }
        image.Render(drawing);
        UiVisualAssertions.SaveOptional(image, Path.Combine(Folder, right ? "nonmodal-docked-right.png" : "nonmodal-docked-left.png"));
    }

    private static Border CheckPulse(FrameworkElement target)
    {
        var pulse = Assert.Single(AdornerLayer.GetAdornerLayer(target).GetAdorners(target));
        Assert.False(pulse.IsHitTestVisible);
        Assert.False(pulse.IsClipEnabled);
        var borders = Descendants<Border>(pulse).ToArray();
        Assert.Equal(2, borders.Length);
        var outline = Assert.Single(borders, b => b.Effect == null);
        var glow = Assert.Single(borders, b => b.Effect != null);
        Assert.InRange(glow.Opacity, 0.1, 0.7);
        Assert.True(glow.ActualWidth > outline.ActualWidth && glow.ActualHeight > outline.ActualHeight);
        Assert.Same(target.FindResource("EliteBrush"), outline.BorderBrush);
        Assert.Same(outline.BorderBrush, glow.BorderBrush);
        AssertBounds(pulse, 0);
        AssertBounds(outline, 3);
        return outline;

        void AssertBounds(FrameworkElement element, double expansion)
        {
            var expected = target.PointToScreen(new Point(-expansion, -expansion));
            var end = target.PointToScreen(new Point(target.ActualWidth + expansion, target.ActualHeight + expansion));
            var origin = element.PointToScreen(default);
            var corner = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            Assert.InRange(Math.Abs(expected.X - origin.X), 0, 1);
            Assert.InRange(Math.Abs(expected.Y - origin.Y), 0, 1);
            Assert.InRange(Math.Abs(end.X - corner.X), 0, 1);
            Assert.InRange(Math.Abs(end.Y - corner.Y), 0, 1);
        }
    }

    [Trait("Layer", "ThemeMatrix")]
    [Fact]
    public Task FirstNavigationAlignsAfterSlideAndKeepsGoldVisibleAcrossThemes() => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var panel = UpdateAndTrayTests.CreatePanel(new SettingsManager(folder.FullName));
        panel.Height = 420;
        try
        {
            panel.Show();
            Pump();
            Assert.True(panel.CodexTab.IsSelected);
            var checklist = (ListBoxItem)panel.TrackingView.TrackingPageList.Items[0];
            panel.NavigateToHighlight("tracking:checklist");
            Assert.Null(AdornerLayer.GetAdornerLayer(checklist)?.GetAdorners(checklist));
            await Task.Delay(350);
            Pump();
            Assert.Equal(0, panel.TrackingView.RenderTransform.Value.OffsetY);
            Assert.True(checklist.IsSelected);
            CheckPulse(checklist);
            var segment = (Border)checklist.Template.FindName("seg", checklist);
            foreach (var theme in new[] { GameShopTheme.Closure, GameShopTheme.Terminal, GameShopTheme.Ursus })
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(theme, night);
                panel.NavigateToHighlight("tracking:checklist");
                Pump();
                var outline = CheckPulse(checklist);
                var gold = Assert.IsType<SolidColorBrush>(outline.BorderBrush).Color;
                var selection = Assert.IsType<SolidColorBrush>(segment.Background).Color;
                Assert.Same(panel.FindResource("AccentSolidBrush"), segment.Background);
                Assert.True(gold.R > gold.G && gold.G > gold.B);
                Assert.True(Math.Max(Math.Abs(gold.R - selection.R), Math.Max(Math.Abs(gold.G - selection.G),
                    Math.Abs(gold.B - selection.B))) >= 120, $"{theme} {night}: {gold} / {selection}");
                Capture(PanelWithAdorners(panel), $"pulse-checklist-{theme}-{night}");
            }

            panel.NavigateToHighlight("settings:about:hotdata");
            Assert.Null(AdornerLayer.GetAdornerLayer(panel.HotDataCard)?.GetAdorners(panel.HotDataCard));
            await Task.Delay(350);
            Pump();
            Assert.Equal(0, panel.SettingsPanel.RenderTransform.Value.OffsetX);
            Assert.True(panel.SettingsScroll.VerticalOffset > 0);
            Assert.InRange(panel.HotDataCard.TranslatePoint(default, panel.SettingsScroll).Y, 0,
                panel.SettingsScroll.ViewportHeight - panel.HotDataCard.ActualHeight + 1);
            CheckPulse(panel.HotDataCard);
            Capture(PanelWithAdorners(panel), "pulse-hotdata");
            var layer = AdornerLayer.GetAdornerLayer(panel.HotDataCard);
            panel.Hide();
            Assert.Null(layer.GetAdorners(panel.HotDataCard));
        }
        finally { panel.Close(); folder.Delete(true); }
    }), nameof(FirstNavigationAlignsAfterSlideAndKeepsGoldVisibleAcrossThemes));

    [Fact]
    public Task RapidJumpsLeaveOnlyTheLastPulse() => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var panel = UpdateAndTrayTests.CreatePanel(new SettingsManager(folder.FullName));
        panel.Height = 490;
        try
        {
            panel.Show();
            Pump();
            panel.NavigateToHighlight("tracking:checklist");
            panel.NavigateToHighlight("tracking:map");
            panel.NavigateToHighlight("settings:about:hotdata");
            panel.NavigateToHighlight("settings:about:network");
            panel.NavigateToHighlight("history:matches");
            await Task.Delay(450);
            Pump();
            Assert.True(panel.HistoryTab.IsSelected);
            CheckPulse((ListBoxItem)panel.HistoryView.SectionTabs.SelectedItem);
            Assert.Single(Descendants<Adorner>(PanelWithAdorners(panel)));
            Capture(PanelWithAdorners(panel), "pulse-matches");
            panel.NavigateToHighlight("tracking:checklist");
            panel.Close();
            await Task.Delay(300);
            Assert.Empty(Descendants<Adorner>(panel));
        }
        finally { panel.Close(); folder.Delete(true); }
    }), nameof(RapidJumpsLeaveOnlyTheLastPulse));

    [Fact]
    public Task GoToMarksOneAndHiddenTabsStayHidden() => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var settings = new SettingsManager(folder.FullName);
        var panel = UpdateAndTrayTests.CreatePanel(settings);
        panel.Height = 510;
        panel.Left = SystemParameters.WorkArea.Left + 8;
        panel.Top = SystemParameters.WorkArea.Top + 10;
        try
        {
            await panel.InitWhatsNew(true);
            panel.Show();
            Pump();
            Click(panel.OpenWhatsNew);
            Pump();
            var dialog = Assert.Single(panel.OwnedWindows.OfType<WhatsNewWindow>());
            Assert.Same(panel, dialog.Owner);
            Click(panel.OpenWhatsNew);
            Assert.Same(dialog, Assert.Single(panel.OwnedWindows.OfType<WhatsNewWindow>()));
            Click(Descendants<Button>(dialog.HighlightList).First());
            Pump();
            Assert.True(dialog.IsVisible);
            Assert.Single(Descendants<TextBlock>(dialog), t => t.Name == "ReadLabel" && t.IsVisible);
            Assert.Contains("2 条未读", panel.WhatsNewText.Text);
            Assert.True(panel.TrackingTab.IsSelected && panel.TrackingView.ShoppingPage.IsVisible);
            Assert.True(panel.WhatsNewBanner.IsVisible);
            var target = (ListBoxItem)panel.TrackingView.TrackingPageList.SelectedItem;
            PumpUntil(() => AdornerLayer.GetAdornerLayer(target)?.GetAdorners(target) != null);
            Pump();
            CheckDocked(panel, dialog, right: true);
            PumpUntil(() => File.Exists(Path.Combine(settings.PreferencesDirectory, "whats-new.json")));
            var state = await WhatsNewStateStore.LoadAsync(settings, Release, true);
            Assert.True(state.IsRead(Release.Highlights![0].Id));
            Assert.True(state.HasUnread);
            panel.InitNavigation(new(Tracking: false));
            var selected = panel.MainTabs.SelectedItem;
            panel.NavigateToHighlight("tracking:map");
            await Task.Delay(250);
            Assert.Same(selected, panel.MainTabs.SelectedItem);
            Assert.False(panel.TrackingNavigationToggle.IsChecked);
            Assert.Equal(Visibility.Collapsed, panel.TrackingTab.Visibility);
            Assert.True(panel.ToastBorder.IsVisible);
            Assert.Contains("设置 → 界面", panel.ToastText.Text);
            Capture(panel.SidebarRoot, "hidden-tab");
            panel.Close();
            Assert.False(dialog.IsVisible);
        }
        finally { panel.Close(); folder.Delete(true); }
    }), nameof(GoToMarksOneAndHiddenTabsStayHidden));

    [Fact]
    public Task HistoryClosesDockedWindowBeforeModalAndReopensOnLeft() => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var panel = UpdateAndTrayTests.CreatePanel(new SettingsManager(folder.FullName));
        panel.Height = 520;
        panel.Left = SystemParameters.WorkArea.Right - panel.Width - 8;
        panel.Top = SystemParameters.WorkArea.Top + 12;
        try
        {
            await panel.InitWhatsNew(true);
            panel.Show();
            Pump();
            Click(panel.OpenWhatsNew);
            Pump();
            foreach (var fromDialog in new[] { true, false })
            {
                var dialog = Assert.Single(panel.OwnedWindows.OfType<WhatsNewWindow>());
                CheckDocked(panel, dialog, right: false);
                var inspect = panel.Dispatcher.InvokeAsync(() =>
                {
                    var history = Assert.Single(panel.OwnedWindows.OfType<UpdateHistoryWindow>());
                    try
                    {
                        history.Height = 540;
                        Assert.False(dialog.IsVisible);
                        Assert.Empty(panel.OwnedWindows.OfType<WhatsNewWindow>());
                        Click(history.OpenHighlights);
                    }
                    finally { if (history.IsVisible) history.Close(); }
                }, DispatcherPriority.Loaded);
                Click(fromDialog ? dialog.ViewHistory : panel.UpdateHistoryButton);
                await inspect.Task;
                Pump();
                var reopened = Assert.Single(panel.OwnedWindows.OfType<WhatsNewWindow>());
                Assert.True(reopened.IsVisible);
                Assert.NotSame(dialog, reopened);
                Assert.True(panel.WhatsNewBanner.IsVisible);
            }
        }
        finally { panel.Close(); folder.Delete(true); }
    }), nameof(HistoryClosesDockedWindowBeforeModalAndReopensOnLeft));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DialogDismissalRemainsReviewable(bool close) => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        var settings = new SettingsManager(folder.FullName);
        var panel = UpdateAndTrayTests.CreatePanel(settings);
        panel.Height = 510;
        try
        {
            await panel.InitWhatsNew(true);
            panel.Show();
            Pump();
            Click(panel.OpenWhatsNew);
            Pump();
            var dialog = Assert.Single(panel.OwnedWindows.OfType<WhatsNewWindow>());
            Click(close ? dialog.CloseButton : dialog.ReadAll);
            Assert.False(dialog.IsVisible);
            PumpUntil(() => !panel.WhatsNewBanner.IsVisible && File.Exists(Path.Combine(settings.PreferencesDirectory, "whats-new.json")));
            var state = await WhatsNewStateStore.LoadAsync(settings, Release, true);
            Assert.False(state.HasUnread);
            var review = new WhatsNewWindow(state) { Opacity = 0, ShowActivated = false };
            review.Show();
            Pump();
            Assert.Equal(Release.Highlights!.Length, Descendants<TextBlock>(review).Count(t => t.Name == "ReadLabel" && t.IsVisible));
            string? destination = null;
            review.HighlightRead += key => destination = key;
            Click(Descendants<Button>(review.HighlightList).First());
            Assert.Equal(Release.Highlights[0].TargetKey, destination);
            Assert.True(review.IsVisible);
            review.Close();
        }
        finally { panel.Close(); folder.Delete(true); }
    }), nameof(DialogDismissalRemainsReviewable));

    [Fact]
    public Task InformationalCardsAndHistoryCallback() => ui.RunAsync(() => Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var entry = Release with { Highlights = [new("info", "说明", "无需跳转")] };
            var store = await WhatsNewStateStore.LoadAsync(new SettingsManager(folder.FullName), entry, true);
            var dialog = new WhatsNewWindow(store) { Opacity = 0, ShowActivated = false };
            dialog.Show();
            Pump();
            var action = Assert.Single(Descendants<Button>(dialog.HighlightList));
            Assert.Equal("知道了", action.Content);
            Click(action);
            PumpUntil(() => File.Exists(Path.Combine(folder.FullName, "settings", "whats-new.json")));
            Assert.Equal("已了解", action.Content);
            Assert.False(store.HasUnread);
            Assert.True(dialog.IsVisible);
            var openedHistory = false;
            dialog.HistoryRequested += () => openedHistory = !dialog.IsVisible;
            Click(dialog.ViewHistory);
            Assert.True(openedHistory);
            var count = 0;
            var history = new UpdateHistoryWindow([entry], () => count++) { Height = 480, Opacity = 0, ShowActivated = false };
            history.Show();
            Pump();
            Assert.True(history.OpenHighlights.IsVisible);
            Assert.Null(history.OpenHighlights.FocusVisualStyle);
            Assert.IsType<Border>(history.HintText.Parent);
            Click(history.OpenHighlights);
            Assert.Equal(1, count);
            Assert.False(history.IsVisible);
            foreach (var hidden in new[] { new UpdateHistoryWindow([entry]),
                new UpdateHistoryWindow([entry with { Highlights = null }], () => count++),
                new UpdateHistoryWindow([entry with { Version = "v0.1.0" }], () => count++) })
            {
                Assert.Equal(Visibility.Collapsed, hidden.OpenHighlights.Visibility);
                hidden.Close();
            }
        }
        finally { folder.Delete(true); }
    }), nameof(InformationalCardsAndHistoryCallback));
}
