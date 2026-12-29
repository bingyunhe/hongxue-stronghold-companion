using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Converters;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using HongxueCompanion.Tests.Data;
using Moq;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class GameDataHotReloadTests(WpfTestHost ui)
{
    private const string Version = "1.13.3";
    private const string Icon = "icons/operators/折光.png";
    private const string Stable = "icons/operators/角峰.png";

    private static DataManifest BuildDelta(string directory)
    {
        var source = DataAssetResolver.Builtin;
        void Change(string name, Action<JsonNode> update)
        {
            var json = JsonNode.Parse(File.ReadAllBytes(source.RequirePath(name)))!;
            update(json);
            File.WriteAllText(Path.Combine(directory, name), json.ToJsonString());
        }
        Change("placement_damage_samples.json", json =>
        {
            var entries = json.AsArray();
            entries.Single(r => r!["name"]!.ToString() == "霜叶")!["normal"] = 80000;
            entries.Single(r => r!["name"]!.ToString() == "斩业星熊")!["normal"] = 200000;
        });
        Change("placement_wave_samples.json", json =>
        {
            var map = json.AsArray().Single(r => r!["map"]!.ToString() == "desert_crates")!;
            map["waves"]![0] = Convert.ToBase64String(Enumerable.Repeat((byte)255, 189).ToArray());
        });
        Change("operators.json", json =>
        {
            var op = json["operators"]!.AsArray().Single(o => o!["name"]!.ToString() == "折光")!;
            op["normal"]!["traits"]![0]!["traitDescription"] = "离线热更试验";
        });
        Change("search_keys.json", json => json["initials"]!["折光"] = "qxyz");
        Change("bounties.json", json =>
        {
            var rows = json["entries"]!.AsArray();
            var extra = rows[0]!.DeepClone();
            extra["id"] = "offline";
            extra["title"] = "离线悬赏";
            rows.Add(extra);
        });
        Change("covenants.json", json =>
        {
            json["covenants"]!.AsArray().Single(c => c!["name"]!.ToString() == "莱塔尼亚")!["activateCount"] = 1;
            json["jobChangeEquipmentToCovenant"]!["离线转职"] = "莱塔尼亚";
        });
        Directory.CreateDirectory(Path.Combine(directory, "icons", "operators"));
        File.Copy(source.RequirePath(Stable), Path.Combine(directory, Icon));
        string[] files = ["operators.json", "search_keys.json", "bounties.json", "covenants.json", Icon,
            "placement_damage_samples.json", "placement_wave_samples.json"];
        return new(1, "2099.1.1.1", Version, [.. files.Select(path => HotDataAndSnapshotTests.Asset(directory, path))], []);
    }

    internal static void PumpUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { if (done() || DateTime.UtcNow > deadline) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.True(done(), "等待热切换超时");
    }

    internal static void Run(Func<Task> test)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var task = test();
            PumpUntil(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
        }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
    }

    [Fact]
    public Task RepeatedReloadsReleaseRetiredSnapshotsAndReaders() => ui.RunAsync(() => Run(async () =>
    {
        var root = Directory.CreateTempSubdirectory("hxc-retired-");
        var store = new HotDataStore(DataAssetResolver.Builtin.BuiltinDirectory, root.FullName);
        var oldIndex = SearchMatch.Current;
        var oldCatalog = EnemyCatalog.Default;
        var oldBounties = CodexBounty.Load();
        var panel = UpdateAndTrayTests.CreatePanel(new SettingsManager(root.FullName));
        try
        {
            panel.Height = 580;
            var stage = root.CreateSubdirectory("stage").FullName;
            var delta = BuildDelta(stage);
            var (reload, scanner, passive) = await CreateSessionAsync(store, panel);
            using (scanner)
            using (passive)
            using (reload)
            {
                panel.InitHotData(reload, new HotDataUpdateService(store, Version), false, false);
                panel.Show();
                var retired = new List<(WeakReference Snapshot, WeakReference Reader)>();
                for (int i = 0; i < 3; i++)
                {
                    retired.Add(CurrentReferences(reload, scanner));
                    await reload.StageAndActivateAsync(stage, delta);
                    Assert.True(reload.Current.IsHotDataActive);
                    Assert.NotNull(LocalPathToImageConverter.LoadCached(Icon));
                    retired.Add(CurrentReferences(reload, scanner));
                    await reload.ResetToBuiltinAsync();
                    Assert.False(reload.Current.IsHotDataActive);
                    Assert.NotNull(LocalPathToImageConverter.LoadCached(Icon));
                }

                for (int pass = 0; pass < 3; pass++)
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                }
                Assert.All(retired, pair =>
                {
                    Assert.False(pair.Snapshot.IsAlive, "旧 GameDataSnapshot 仍被引用");
                    Assert.False(pair.Reader.IsAlive, "旧 LiveFieldReader 仍被引用");
                });
                Assert.Equal($"{reload.Current.DataVersion}（内置）", panel.HotDataVersion.Text);
                Assert.NotNull(scanner.LiveReader);
            }
        }
        finally
        {
            panel.Close();
            LocalPathToImageConverter.UseResolver(DataAssetResolver.Builtin, [Icon]);
            SearchMatch.Apply(oldIndex);
            EnemyCatalog.SetDefault(oldCatalog);
            CodexBounty.Apply(oldBounties);
            root.Delete(true);
        }
    }), nameof(RepeatedReloadsReleaseRetiredSnapshotsAndReaders));

    // Keep the initial Prepared and each strong target out of the collecting stack frame.
    private static async Task<(GameDataReloadCoordinator, OcrScannerService, PassiveCaptureCoordinator)> CreateSessionAsync(
        HotDataStore store, SidePanelWindow panel)
    {
        var baseline = await Task.Run(() => store.LoadAtStartupAsync(Version,
            resolver => GameDataReloadCoordinator.PrepareAsync(resolver, null)));
        GameDataReloadCoordinator.Publish(baseline);
        var ocr = Mock.Of<IOcrEngine>();
        var scanner = new OcrScannerService(() => null, new GarrisonProtocolMode().OcrStrategy,
            new(ocr, baseline.Data.ShopNames), ocr, new(), baseline.Data.ShopNames) { LiveReader = baseline.Reader };
        var passive = new PassiveCaptureCoordinator(() => (scanner.RunRevision, 0));
        var reload = new GameDataReloadCoordinator(store, Version, baseline.Data,
            (next, reader) => passive.TryReloadGameData(next, scanner, reader), panel.ReloadGameData, () => false);
        return (reload, scanner, passive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference) CurrentReferences(GameDataReloadCoordinator reload, OcrScannerService scanner)
    {
        Assert.NotNull(scanner.LiveReader);
        return (new(reload.Current), new(scanner.LiveReader));
    }

    [Theory]
    [InlineData("idle")]
    [InlineData("passive")]
    [InlineData("visual")]
    [InlineData("publish")]
    public Task ReloadAndReset(string gate) => ui.RunAsync(() => Run(async () =>
    {
        var root = Directory.CreateTempSubdirectory("hxc-reload-");
        var store = new HotDataStore(DataAssetResolver.Builtin.BuiltinDirectory, root.FullName);
        var oldIndex = SearchMatch.Current;
        var oldCatalog = EnemyCatalog.Default;
        var oldBounties = CodexBounty.Load();
        SidePanelWindow? panel = null;
        try
        {
            var stage = root.CreateSubdirectory("stage").FullName;
            var manifest = BuildDelta(stage);
            var baseline = await Task.Run(() => store.LoadAtStartupAsync(Version,
                resolver => GameDataReloadCoordinator.PrepareAsync(resolver, null)));
            GameDataReloadCoordinator.Publish(baseline);
            var data = baseline.Data;
            var custom = data.Operators.First(o => o.IsCustom);
            custom.SetRosterEntry(new(custom.Name, 5));
            var original = LocalPathToImageConverter.LoadCached(Icon);
            var stable = LocalPathToImageConverter.LoadCached(Stable);
            Assert.NotNull(original);
            Assert.NotNull(stable);
            var setting = new SettingsManager(root.FullName);
            var rules = data.CovenantCalculator.EquipmentRules;
            var lineups = new LineupStore(Path.Combine(root.FullName, "lineups"), rules);
            var lineup = new Lineup { Id = "local", Name = "本地阵容", Slots = [new() { OperatorName = "折光" }] };
            await lineups.SaveAsync(lineup);
            var vm = new LineupViewModel(lineups, data.CovenantCalculator);
            vm.LoadLineups([lineup]);
            var tracking = new TrackingViewModel();
            tracking.TrackLineup(lineup);
            await setting.SaveTrackingStateAsync(tracking.CaptureState());
            var files = Directory.GetFiles(root.FullName, "*.json", SearchOption.AllDirectories)
                .Where(f => f.EndsWith("tracking.json") || f.EndsWith("local.json")).ToArray();
            Assert.Equal(2, files.Length);
            var unchanged = files.Select(f => (File.GetLastWriteTimeUtc(f), File.ReadAllText(f))).ToArray();
            var operators = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.Default };
            operators.LoadOperators([.. data.Operators]);
            panel = new SidePanelWindow(operators, new(), tracking, new(), new(), new(), vm,
                new(rules, Path.Combine(root.FullName, "share")), data.Operators, data.Equipment, data.Strategies,
                setting, GameShopTheme.Terminal, new() { FreeMovement = true }, covenants: data.Covenants)
                { Width = 310, Height = 580, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            var deploy = panel.TrackingView.DeployPage;
            if (gate == "idle")
            {
                deploy.Initialize(data.Operators.GroupBy(o => o.Name).ToDictionary(g => g.Key, g => g.First()),
                    data.Covenants, data.BoardData, tracking, setting,
                    new() { ManualMap = "desert_crates", Owned = ["霜叶"], Mode = PlacementMode.Combat },
                    false, data.RoundRoutes, data.PlacementSamples);
                PumpUntil(() => deploy.CurrentPlan != null);
            }
            var originalPlan = deploy.CurrentPlan;
            panel.SetCodexTactics(data.Tactics);
            panel.CodexSegment.SelectedIndex = 4;
            var catalogue = Assert.IsType<ReferenceCatalogueView>(panel.ReferenceHost.Content);
            catalogue.SearchBox.Text = "离线悬赏";
            Assert.Empty(catalogue.Entries.Items);
            var ocr = Mock.Of<IOcrEngine>();
            var state = new Core.GameState.GameState();
            using var scanner = new OcrScannerService(() => null, new GarrisonProtocolMode().OcrStrategy,
                new(ocr, data.ShopNames), ocr, state, data.ShopNames) { LiveReader = baseline.Reader };
            var ready = new TaskCompletionSource<Action<Envelope>>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var passive = new PassiveCaptureCoordinator(() => (scanner.RunRevision, 0), (emit, token) =>
            {
                var done = new TaskCompletionSource<CaptureState>(TaskCreationOptions.RunContinuationsAsynchronously);
                token.Register(() => done.TrySetResult(CaptureState.Off));
                ready.SetResult(emit);
                return done.Task;
            }) { Timeline = new(data.EffectCatalog) };
            using var reload = new GameDataReloadCoordinator(store, Version, data,
                (next, reader) => passive.TryReloadGameData(next, scanner, reader), panel.ReloadGameData, () => false);
            int events = 0;
            reload.SnapshotChanged += next =>
            {
                Assert.True(panel.Dispatcher.CheckAccess());
                Assert.Same(next.CovenantCalculator, vm.Calculator);
                Assert.Same(next.EnemyCatalog, EnemyCatalog.Default);
                Assert.Same(next.EffectCatalog, passive.Timeline.Catalog);
                events++;
            };
            SklandPublishWindow? preview = null;
            Action<Envelope>? send = null;
            if (gate == "passive")
            {
                passive.Start();
                send = await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
                send(new(1, 1, 1, new(EventKind.Scene, View: ViewOwnership.Own, Round: new(4, 3))));
                Assert.Equal((byte)4, passive.Current.Round.Value?.Round);
            }
            if (gate == "visual") state.ShopItems = [new() { Name = "折光" }];
            if (gate == "publish")
            {
                preview = new(lineup, data.Strategies, panel.SklandAccount, data.CovenantCalculator)
                    { Width = 400, Height = 580, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                preview.Show();
            }
            await reload.StageAndActivateAsync(stage, manifest);
            if (gate != "idle")
            {
                Assert.NotNull(reload.PendingSnapshot);
                Assert.False(reload.TryApplyPending());
                Assert.Same(data, reload.Current);
                Assert.Equal(0, events);
                Assert.Same(original, LocalPathToImageConverter.LoadCached(Icon));
                custom.SetRosterEntry(new(custom.Name, 6));
                preview?.Close();
                state.ShopItems = [];
                send?.Invoke(new(1, 2, 2, new(EventKind.Scene, View: ViewOwnership.Own, Round: new(4, 7))));
                PumpUntil(() => reload.PendingSnapshot == null);
            }
            Assert.Equal(1, events);
            Assert.True(reload.Current.IsHotDataActive);
            Assert.Equal(custom.RosterEntry, reload.Current.Operators.Single(o => o.IsCustom && o.Name == custom.Name).RosterEntry);
            Assert.Equal("离线热更试验", operators.FilteredOperators.Single(o => o.Name == "折光").Normal.Traits[0].TraitDescription);
            Assert.True(SearchMatch.Matches("qxyz", "折光"));
            Assert.NotNull(EnemyBounties.Find("离线悬赏"));
            Assert.Same(catalogue, panel.ReferenceHost.Content);
            Assert.Single(catalogue.Entries.Items.Cast<object>());
            Assert.Equal(data.Tactics.Count + data.Bounties.Count + 1, ((ListBoxItem)panel.CodexSegment.Items[4]).Tag);
            Assert.NotSame(original, LocalPathToImageConverter.LoadCached(Icon));
            Assert.Same(stable, LocalPathToImageConverter.LoadCached(Stable));
            Assert.True(tracking.IsTracked("折光"));
            Assert.Same(lineup, Assert.Single(vm.Lineups));
            Assert.True(vm.ComputeStats(lineup).Single(s => s.Name == "莱塔尼亚").Activated);
            Assert.Equal("莱塔尼亚", vm.Calculator.EquipmentRules.EquipmentToCovenant["离线转职"]);
            Assert.Equal(1, panel.PlannerVm.CovenantDetails.Single(c => c.Name == "莱塔尼亚").Info.ActivateCount);
            Assert.NotSame(baseline.Reader, scanner.LiveReader);
            Assert.Contains("折光", scanner.PurchaseTargets!());
            Assert.NotNull(scanner.RoundEnemyReader);
            Assert.NotNull(scanner.BoardRecognizer);
            Assert.NotSame(data.EnemyCatalog, EnemyCatalog.Default);
            if (gate == "idle")
            {
                PumpUntil(() => deploy.CurrentPlan != null && deploy.CurrentPlan != originalPlan);
                Assert.NotEqual(originalPlan!.Total, deploy.CurrentPlan!.Total);
                var samples = reload.Current.PlacementSamples;
                Assert.Equal(80000, samples.GetDamage("霜叶")!.Value.Normal);
                Assert.All(samples.GetWave("desert_crates", 0)!.Value, value => Assert.Equal(255, value));
                Assert.NotEqual(80000, data.PlacementSamples.GetDamage("霜叶")!.Value.Normal);
                Assert.Contains(data.PlacementSamples.GetWave("desert_crates", 0)!.Value, value => value != 255);
                panel.PlannerVm.NotifyOperatorSelectionChanged();
                var planner = Assert.IsType<LineupPlanner>(typeof(LineupPlannerViewModel).GetProperty("_planner",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(panel.PlannerVm));
                Assert.Same(samples, planner.Samples);
                var chen = new PlannedLineup(1, 0, [new("赤刃明霄陈", null, [])], new Dictionary<string, int>(), false);
                var hoshi = chen with { Operators = [new("斩业星熊", null, [])] };
                string[] pair = ["赤刃明霄陈", "斩业星熊"];
                Assert.Same(hoshi, planner.BestCoreTeam([chen, hoshi], chen, pair));
                Assert.Same(chen, new LineupPlanner([], []).BestCoreTeam([chen, hoshi], chen, pair));

                File.WriteAllText(Path.Combine(stage, "operators.json"), "{");
                var invalid = manifest with { DataVersion = "2099.1.1.2",
                    Files = [HotDataAndSnapshotTests.Asset(stage, "operators.json")] };
                await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => reload.StageAndActivateAsync(stage, invalid));
                const string waveFile = "placement_wave_samples.json";
                File.WriteAllText(Path.Combine(stage, waveFile), "[]");
                var badSamples = manifest with { DataVersion = "2099.1.1.3",
                    Files = [HotDataAndSnapshotTests.Asset(stage, waveFile)] };
                await Assert.ThrowsAsync<InvalidDataException>(() => reload.StageAndActivateAsync(stage, badSamples));
                Assert.Same(samples, reload.Current.PlacementSamples);
                Assert.Equal(1, events);
                Assert.Equal(manifest.DataVersion, reload.Current.DataVersion);
            }
            await reload.ResetToBuiltinAsync();
            Assert.Equal(2, events);
            Assert.False(reload.Current.IsHotDataActive);
            if (gate == "idle")
            {
                PumpUntil(() => deploy.CurrentPlan?.Total == originalPlan!.Total);
                Assert.Equal(data.PlacementSamples.GetDamage("霜叶"), reload.Current.PlacementSamples.GetDamage("霜叶"));
            }
            Assert.Null(EnemyBounties.Find("离线悬赏"));
            Assert.Empty(catalogue.Entries.Items);
            Assert.False(SearchMatch.Matches("qxyz", "折光"));
            Assert.False(vm.Calculator.EquipmentRules.EquipmentToCovenant.ContainsKey("离线转职"));
            Assert.True(tracking.IsTracked("折光"));
            Assert.Same(stable, LocalPathToImageConverter.LoadCached(Stable));
            Assert.Equal(unchanged, files.Select(f => (File.GetLastWriteTimeUtc(f), File.ReadAllText(f))));
        }
        finally
        {
            panel?.Close();
            LocalPathToImageConverter.UseResolver(DataAssetResolver.Builtin, [Icon]);
            SearchMatch.Apply(oldIndex);
            EnemyCatalog.SetDefault(oldCatalog);
            CodexBounty.Apply(oldBounties);
            root.Delete(true);
        }
    }), nameof(ReloadAndReset));
}
