using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.App;
using HongxueCompanion.App.Converters;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Tests.Services;
using static HongxueCompanion.Tests.Views.GameDataHotReloadTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class HotDataSettingsViewTests(WpfTestHost ui)
{
    [Theory]
    [InlineData(ConfigurationScope.Full)]
    [InlineData(ConfigurationScope.Software)]
    [InlineData(ConfigurationScope.Lineups)]
    public async Task MigratesAndExportsPreferenceWithoutCache(ConfigurationScope scope)
    {
        var root = Directory.CreateTempSubdirectory("hxc-config-");
        try
        {
            const string file = "hot-data-update.json";
            File.WriteAllText(Path.Combine(root.FullName, file), "false");
            var settings = new SettingsManager(root.FullName);
            Assert.False(await settings.LoadHotDataUpdateAsync());
            using (File.Open(Path.Combine(settings.PreferencesDirectory, file), FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.False(await settings.LoadHotDataUpdateAsync());
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("cache/hotdata").FullName, "active.json"), "{}");
            var archive = Path.Combine(root.FullName, "config.zip");
            ConfigurationArchive.Export(root.FullName, archive, scope);
            using (var zip = ZipFile.OpenRead(archive))
            {
                bool included = scope != ConfigurationScope.Lineups;
                Assert.Equal(included, zip.GetEntry("files/settings/" + file) != null);
                using var manifest = JsonDocument.Parse(zip.GetEntry("configuration-manifest.json")!.Open());
                Assert.Equal(included, manifest.RootElement.GetProperty("Files").EnumerateArray()
                    .Any(entry => entry.GetProperty("Path").GetString() == "settings/" + file));
                Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("cache/") || e.Name == "active.json");
            }
            await settings.SaveHotDataUpdateAsync(true);
            ConfigurationArchive.StageImport(root.FullName, archive);
            Assert.True(ConfigurationArchive.ApplyPending(root.FullName)!.Succeeded);
            Assert.Equal(scope == ConfigurationScope.Lineups, await settings.LoadHotDataUpdateAsync());
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public Task CheckApplyResetAndSwitchOpenThemes() => ui.RunAsync(() => Run(async () =>
    {
        const string app = "1.13.3";
        var root = Directory.CreateTempSubdirectory("hxc-card-");
        var settings = new SettingsManager(root.FullName);
        var store = new HotDataStore(DataAssetResolver.Builtin.BuiltinDirectory, root.FullName);
        var oldIndex = SearchMatch.Current;
        var oldCatalog = EnemyCatalog.Default;
        var oldBounties = CodexBounty.Load();
        var feed = Environment.GetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable);
        var panel = UpdateAndTrayTests.CreatePanel(settings);
        var readers = new List<LiveFieldReader>();
        try
        {
            Environment.SetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable, "http://127.0.0.1:12345/");
            var data = await Task.Run(() => store.LoadAtStartupAsync(app, r => GameDataSnapshot.LoadAsync(r)));
            var next = new DataManifest(1, "2099.12.27.1", app,
                [data.ActiveManifest!.Files.Single(f => f.Path == "bosses.json")], []);
            DataManifest? remote = null;
            var handler = new DataChannelHandler(_ => remote == null ? null : HotDataUpdateServiceTests.Json(remote));
            using var http = new HttpClient(handler);
            bool busy = false;
            using var reload = new GameDataReloadCoordinator(store, app, data, (_, reader) =>
            {
                readers.Add(reader);
                return true;
            }, _ => { }, () => busy);
            panel.Height = 580;
            panel.InitHotData(reload, new HotDataUpdateService(store, app, http), await settings.LoadHotDataUpdateAsync(), false);
            panel.Show();
            Click(panel.SettingsButton);
            panel.SettingsCategoryList.SelectedIndex = 3;
            await Task.Delay(350);
            Assert.True(panel.HotDataToggle.IsChecked);
            Assert.Equal("空闲", panel.HotDataStatusText.Text);
            Assert.Contains("内置", panel.HotDataVersion.Text);
            Assert.Contains($"游戏数据版本：{data.DataVersion}（内置）", FeedbackReport.Prepare(current: data.Resolver).Environment);
            Assert.False(panel.ResetHotDataButton.IsVisible);
            Assert.False(panel.ApplyHotDataButton.IsVisible);
            Capture(panel, "builtin");

            panel.HotDataToggle.IsChecked = false;
            Click(panel.HotDataToggle);
            PumpUntil(() => panel.HotDataToggle.IsEnabled);
            Assert.False(await new SettingsManager(root.FullName).LoadHotDataUpdateAsync());
            await panel.CheckHotDataAsync(manual: false);
            Assert.Empty(handler.Requests);
            Check();
            Assert.Contains("检查失败", panel.HotDataStatusText.Text);
            Capture(panel, "failed");
            remote = next with { MinAppVersion = "99.0" };
            Check();
            Assert.Contains("请先更新主程序", panel.HotDataStatusText.Text);
            Capture(panel, "upgrade");
            remote = data.ActiveManifest;
            Check();
            Assert.Equal("已是最新", panel.HotDataStatusText.Text);
            remote = next;
            Click(panel.CheckHotDataButton);
            Assert.Contains("正在检查", panel.HotDataStatusText.Text);
            await panel.CheckHotDataAsync(manual: true);
            PumpUntil(() => panel.CheckHotDataButton.IsEnabled);
            Assert.Equal(4, handler.Requests.Count);
            Assert.Equal(next.DataVersion, reload.Current.DataVersion);
            Assert.True(panel.ResetHotDataButton.IsVisible);
            Assert.Contains("热更新", panel.HotDataVersion.Text);
            Capture(panel, "active");

            panel.HotDataToggle.IsChecked = true;
            Click(panel.HotDataToggle);
            PumpUntil(() => panel.HotDataToggle.IsEnabled);
            Assert.True(await settings.LoadHotDataUpdateAsync());
            busy = true;
            remote = next with { DataVersion = "2099.12.27.2" };
            await panel.CheckHotDataAsync(manual: false);
            Assert.Equal(remote.DataVersion, reload.PendingSnapshot?.DataVersion);
            Assert.True(panel.ApplyHotDataButton.IsVisible);
            Assert.Contains("局末", panel.HotDataStatusText.Text);
            Click(panel.ApplyHotDataButton);
            Assert.Equal(next.DataVersion, reload.Current.DataVersion);
            var report = FeedbackReport.Prepare(current: reload.Current.Resolver, pending: reload.PendingSnapshot!.Resolver);
            Assert.Contains($"游戏数据版本：{next.DataVersion}（热更新，内置 {data.DataVersion}），待生效 {remote.DataVersion}", report.Environment);
            Assert.DoesNotContain(root.FullName, report.Environment);
            Assert.DoesNotContain("127.0.0.1", report.Environment);
            var archive = Path.Combine(root.FullName, "feedback.zip");
            report.Export(archive, "热更", "", "", false);
            using (var zip = ZipFile.OpenRead(archive))
                Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("cache/") || e.Name == "active.json");

            foreach (var theme in new[] { GameShopTheme.Terminal, GameShopTheme.Ursus, GameShopTheme.Closure })
            foreach (var night in new[] { false, true })
            {
                ThemeManager.Apply(theme, night);
                foreach (int width in new[] { 280, 310, 400 })
                {
                    panel.Width = width;
                    await Task.Delay(35);
                    Assert.InRange(panel.SidebarRoot.ActualWidth, width - 1d, width + 1d);
                    Assert.Same(panel.FindResource("TextSecondaryBrush"), panel.HotDataStatusText.Foreground);
                    Capture(panel, $"{theme}-{(night ? "Dark" : "Light")}-{width}");
                }
            }
            busy = false;
            Click(panel.ApplyHotDataButton);
            Assert.Null(reload.PendingSnapshot);
            Assert.Equal(remote.DataVersion, reload.Current.DataVersion);
            Assert.False(panel.ApplyHotDataButton.IsVisible);
            Click(panel.ResetHotDataButton);
            PumpUntil(() => panel.CheckHotDataButton.IsEnabled);
            Assert.False(reload.Current.IsHotDataActive);
            Assert.False(panel.ResetHotDataButton.IsVisible);
            Assert.Equal("已回退内置", panel.HotDataStatusText.Text);
            Capture(panel, "reset");
            remote = null;
            await panel.CheckHotDataAsync(manual: false);
            Assert.Equal("已回退内置", panel.HotDataStatusText.Text);

            void Check()
            {
                Click(panel.CheckHotDataButton);
                PumpUntil(() => panel.CheckHotDataButton.IsEnabled);
            }
        }
        finally
        {
            panel.Close();
            Environment.SetEnvironmentVariable(HotDataUpdateService.FeedOverrideVariable, feed);
            foreach (var reader in readers) reader.Dispose();
            LocalPathToImageConverter.UseResolver(DataAssetResolver.Builtin, []);
            SearchMatch.Apply(oldIndex);
            EnemyCatalog.SetDefault(oldCatalog);
            CodexBounty.Apply(oldBounties);
            root.Delete(true);
        }
    }), nameof(CheckApplyResetAndSwitchOpenThemes));

    private static void Click(ButtonBase button)
    {
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static void Capture(SidePanelWindow panel, string label)
    {
        var card = panel.HotDataCard;
        UiVisualAssertions.EnsureVisibleForContrast(card, panel.SettingsScroll);
        var folder = Directory.CreateDirectory(Path.Combine(TestOutput.Directory, "hot-data"));
        var originalDpi = VisualTreeHelper.GetDpi(panel);
        try
        {
            foreach (int dpi in new[] { 96, 120, 144 })
            {
                VisualTreeHelper.SetRootDpi(panel, new DpiScale(dpi / 96d, dpi / 96d));
                panel.UpdateLayout();
                Assert.Equal(dpi, VisualTreeHelper.GetDpi(card).PixelsPerInchX, 2);
                VerifyLayout(panel);
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth * dpi / 96),
                    (int)Math.Ceiling(card.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
                var drawing = new DrawingVisual();
                using (var context = drawing.RenderOpen())
                {
                    context.DrawRectangle(panel.SettingsPanel.Background, null, new Rect(card.RenderSize));
                    context.DrawRectangle(new VisualBrush(card), null, new Rect(card.RenderSize));
                }
                bitmap.Render(drawing);
                UiVisualAssertions.Save(bitmap, Path.Combine(folder.FullName, $"{label}-{dpi}.png"));
                if (dpi != 96) continue;
                var ratios = new Dictionary<string, double>();
                foreach (var text in new[] { panel.HotDataStatusText, panel.HotDataVersion })
                    UiVisualAssertions.VerifyContrast(ratios, text.Name, bitmap, text, card, text.Foreground, new Point(-3, 4));
                File.WriteAllText(Path.Combine(folder.FullName, $"contrast-{label}.json"), JsonSerializer.Serialize(ratios));
            }
        }
        finally { VisualTreeHelper.SetRootDpi(panel, originalDpi); }
    }

    private static void VerifyLayout(SidePanelWindow panel)
    {
        var card = panel.HotDataCard;
        var controls = new FrameworkElement[] { panel.CheckHotDataButton, panel.ApplyHotDataButton, panel.ResetHotDataButton,
            panel.HotDataToggle, panel.HotDataStatusText, panel.HotDataVersion };
        var bounds = new List<Rect>();
        foreach (var control in controls.Where(c => c.IsVisible))
        {
            var rect = control.TransformToAncestor(card).TransformBounds(new Rect(control.RenderSize));
            Assert.True(new Rect(card.RenderSize).Contains(rect));
            Assert.True(control.ActualWidth >= control.DesiredSize.Width - control.Margin.Left - control.Margin.Right - 1);
            Assert.True(control.ActualHeight >= control.DesiredSize.Height - control.Margin.Top - control.Margin.Bottom - 1);
            Assert.DoesNotContain(bounds, r => Rect.Intersect(rect, r) is { Width: > 0, Height: > 0 });
            bounds.Add(rect);
        }
    }
}
