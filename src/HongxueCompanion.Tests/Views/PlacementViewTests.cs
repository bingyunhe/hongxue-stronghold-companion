using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using Moq;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class PlacementViewTests(WpfTestHost ui)
{
    private static DeployView Create(GameDataSnapshot data, DeployPoolState state, IPlacementPlanService? service = null)
    {
        var view = new DeployView();
        view.Initialize(data.Operators.ToDictionary(o => o.Name), data.Covenants, data.BoardData,
            new TrackingViewModel(), new SettingsManager(Path.Combine(TestOutput.Directory, Guid.NewGuid().ToString("N"))),
            state, true, planning: service);
        return view;
    }

    private static LiveRoster Live(string map)
    {
        LiveUnit[] units = new[] { "罗比菈塔", "塞雷娅", "角峰", "涤火杰西卡" }.Select((name, index) =>
            new LiveUnit(new(new(index + 1, 0), 3, default, [], null), index, name, null, true, false)
                { Facing = index == 3 ? null : Facing.Down }).ToArray();
        return new(map, 4, units)
        {
            Observations = [new FieldObservation(Guid.NewGuid(), new(DateTimeOffset.Now, "", []), map, 4, units, [])
                { PersonalBoard = true }]
        };
    }

    [Fact, Trait("Layer", "ThemeMatrix")]
    public Task SixThemesSwitchInPlaceWithNarrowBills() => ui.RunAsync(() => GameDataHotReloadTests.Run(async () =>
    {
        var data = await GameDataSnapshot.LoadAsync(DataAssetResolver.Builtin);
        var state = new DeployPoolState { ManualMap = "palace",
            Owned = ["罗比菈塔", "塞雷娅", "角峰", "涤火杰西卡", "慕斯", "维娜·维多利亚", "哈洛德", "白铁", "星源"] };
        var view = Create(data, state);
        var host = new Window { Content = view, Width = 310, Height = 590, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        try
        {
            host.Show();
            await view.ReplanAsync();
            Pump();
            Assert.False(view.MoveCard.IsVisible);
            Assert.False(view.MinimizeMoves.IsChecked);
            double boardTop = view.BoardCard.TranslatePoint(default, view).Y;
            view.ShowLiveRoster(Live("palace"), true);
            view.MinimizeMoves.IsChecked = true;
            await view.ReplanAsync();
            Pump();
            Assert.InRange(Math.Abs(boardTop - view.BoardCard.TranslatePoint(default, view).Y), 0, 1);
            Assert.NotNull(view.CurrentPlan!.Moves);
            Assert.True(view.LayerCard.IsVisible);
            Assert.Contains("星源", view.ConditionalLayers.Text);
            Assert.True(view.MoveCard.IsVisible);
            var folder = Path.Combine(TestOutput.Directory, "placement-v2");
            Directory.CreateDirectory(folder);
            foreach (var theme in Enum.GetValues<GameShopTheme>())
                foreach (bool night in new[] { false, true })
                {
                    ThemeManager.Apply(theme, night);
                    foreach (int width in new[] { 280, 310, 400 })
                    {
                        host.Width = width + (host.ActualWidth - view.ActualWidth);
                        Pump();
                        string label = $"{theme}-{(night ? "dark" : "light")}-{width}";
                        Assert.Same(view.FindResource("TextPrimaryBrush"), view.LayerTitle.Foreground);
                        Assert.Same(view.FindResource("CardBackgroundBrush"), view.MoveCard.Background);
                        Assert.InRange(view.ActualWidth, width - 1d, width + 1d);
                        var labels = Descendants<TextBlock>(view.MoveCard).Concat(Descendants<TextBlock>(view.LayerCard))
                            .Where(x => x.IsVisible).ToArray();
                        Assert.Contains(labels, t => t.Name == "LayerSources" && t.Text.Contains("罗比菈塔"));
                        Assert.Contains(labels, t => t.Name == "LayerValue" && t.Text.StartsWith('+'));
                        var ratios = new Dictionary<string, double>();
                        UiVisualAssertions.EnsureVisibleForContrast(view.LayerCard, view.Scroller);
                        UiVisualAssertions.EnsureVisibleForContrast(view.MoveCard, view.Scroller);
                        var shot = Capture(view);
                        foreach (double dpi in new[] { 120d, 144d })
                        {
                            var scaled = Capture(view, dpi);
                            Assert.Equal((int)Math.Ceiling(view.ActualWidth * dpi / 96), scaled.PixelWidth);
                            Assert.Equal((int)Math.Ceiling(view.ActualHeight * dpi / 96), scaled.PixelHeight);
                        }
                        foreach (var text in labels)
                        {
                            UiVisualAssertions.EnsureVisibleForContrast(text, view.Scroller);
                            var left = text.TranslatePoint(default, view).X;
                            Assert.InRange(left, 0, view.ActualWidth - text.ActualWidth + 1);
                            Assert.True(text.ActualHeight >= text.FontSize);
                            var image = Capture(view);
                            UiVisualAssertions.VerifyContrast(ratios, $"{label}-{text.Name}-{ratios.Count}", image,
                                text, view, text.Foreground, new(-3, text.ActualHeight / 2));
                        }
                        Assert.InRange(view.MinimizeMoves.TranslatePoint(new Point(view.MinimizeMoves.ActualWidth, 0), view).X, 0, view.ActualWidth);
                        File.WriteAllText(Path.Combine(folder, $"contrast-{label}.json"), JsonSerializer.Serialize(ratios));
                        UiVisualAssertions.SaveOptional(shot, Path.Combine(folder, label + ".png"));
                    }
                }
            view.ModeList.SelectedIndex = 0;
            Assert.False(view.MoveCard.IsVisible);
            Assert.False(view.LayerCard.IsVisible);
        }
        finally { host.Close(); }
    }), nameof(SixThemesSwitchInPlaceWithNarrowBills));

    private static RenderTargetBitmap Capture(FrameworkElement view, double dpi = 96)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * dpi / 96),
            (int)Math.Ceiling(view.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        image.Render(view);
        return image;
    }

    [Fact]
    public Task ReplacedRequestCannotPublishDuringDebounceOrReload() => ui.RunAsync(() => GameDataHotReloadTests.Run(async () =>
    {
        var data = await GameDataSnapshot.LoadAsync(DataAssetResolver.Builtin);
        foreach (var change in new[] { "map", "pool", "toggle", "reload" })
        {
            var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var state = new DeployPoolState { ManualMap = "palace", Owned = ["角峰", "罗比菈塔"] };
            var service = new Mock<IPlacementPlanService>();
            var planner = new PlacementPlanner(data.Operators.ToDictionary(o => o.Name), data.Covenants);
            int calls = 0;
            service.Setup(x => x.Plan(It.IsAny<PlacementPlanRequest>(), It.IsAny<CancellationToken>()))
                .Returns((PlacementPlanRequest request, CancellationToken token) =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        started.SetResult(token);
                        Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
                    }
                    return planner.Plan(request with { Options = request.Options with { Iterations = 100, Restarts = 1 } }, default);
                });
            var view = Create(data, state, service.Object);
            view.ShowLiveRoster(Live("palace"), true);
            List<PlacementPlan> published = [];
            view.PlanChanged += plan => { if (plan != null) published.Add(plan); };
            var old = view.ReplanAsync();
            var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            try
            {
                switch (change)
                {
                    case "map":
                        view.ShowLiveRoster(Live("snow"), true);
                        break;
                    case "pool":
                        state.SetOwned("罗比菈塔", false);
                        view.RefreshCustomRoster();
                        break;
                    case "toggle":
                        view.MinimizeMoves.IsChecked = true;
                        break;
                    case "reload":
                        view.ReloadGameData(data);
                        break;
                }
                Assert.True(token.IsCancellationRequested, change);
                await view.ReplanAsync();
                var latest = view.CurrentPlan;
                Assert.NotNull(latest);
                Assert.Equal(change == "map" ? "snow" : "palace", latest.Map.Id);
                Assert.Equal(change == "pool" ? 1 : 2, latest.Placed.Count);
                release.Set();
                await old;
                Assert.Same(latest, view.CurrentPlan);
                Assert.Same(latest, Assert.Single(published));
            }
            finally { release.Set(); }
        }
    }), nameof(ReplacedRequestCannotPublishDuringDebounceOrReload));
}
