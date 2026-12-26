using HongxueCompanion.Core.Data;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using HongxueCompanion.Core.ViewModels;
using Moq;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class DualSourceFusionTests
{
    private static readonly ShopEconomy Visual = new(8, 15, 7, false, "绝境模拟", true);
    private static PassiveMatchSnapshot Own(byte? phase = 3, byte level = 4, byte cost = 12) => new()
    {
        ViewOwnership = ViewOwnership.Own, MatchGeneration = 1, BattleStreamGeneration = 2, BattleSequence = 1,
        Round = FieldGroup<RoundState>.Complete(new(9, phase), 30),
        Economy = FieldGroup<EconomyState>.Complete(new(21, level, 2, cost, []), 30)
    };

    private static OcrScannerService Scanner()
    {
        var ocr = Mock.Of<IOcrEngine>();
        return new(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), []);
    }

    [Fact]
    public void ArbitrationKeepsFundsProjectionRosterAndOpeningIndependent()
    {
        var snapshot = Own() with
        {
            Mode = "规程等级7", MapId = "desert_crates", Diy = [],
            Roster = FieldGroup<System.Collections.Immutable.ImmutableArray<Piece>>.Complete([], 1).Stale(),
            Preview = new(9, ["源石虫"]) { FromPreview = true }
        };
        var view = new RecognitionArbitration(DualSourceFusion.Read(snapshot, 0, 0), PassiveMapLocked: true);
        Assert.Equal(new(DisplaySource.Passive, FrameEvidence.LocateAnchor, TriggerMode.EventWake, "passive-ready"), view.Shop);
        Assert.Equal(new(DisplaySource.Passive, FrameEvidence.PreparationHud, TriggerMode.EventWake, "passive-ready"), view.Economy);
        Assert.Equal(new(DisplaySource.Hybrid, FrameEvidence.ProjectBoard | FrameEvidence.VisualRoster,
            TriggerMode.Periodic, "roster-stale"), view.Board);
        Assert.Equal(new(DisplaySource.Passive, FrameEvidence.None, TriggerMode.EventWake, "passive-ready"), view.Enemies);
        Assert.Equal(new(DisplaySource.Passive, FrameEvidence.None, TriggerMode.EventWake, "passive-ready"), view.Opening);
        var restored = view with { Source = view.Source with { RosterStale = false, Roster = [] } };
        Assert.Equal("map-locked", restored.Board.Reason);
        Assert.True(restored.Board.Needs(FrameEvidence.ProjectBoard | FrameEvidence.PassiveRoster));
        Assert.False(restored.Board.Needs(FrameEvidence.SearchMap));
        Assert.True((restored with { PassiveMapLocked = false }).Board.Needs(FrameEvidence.SearchMap));

        var dismissed = view with { PreviewDismissed = true };
        Assert.Equal(new(DisplaySource.None, FrameEvidence.None, TriggerMode.Sleep, "preview-dismissed"), dismissed.Enemies);
        Assert.Equal(new(DisplaySource.Visual, FrameEvidence.EnemyPanel | FrameEvidence.PreparationHud,
            TriggerMode.Manual, "manual-override"), (dismissed with { ManualEnemies = true }).Enemies);
        Assert.Equal(new(DisplaySource.Visual, FrameEvidence.OpeningLens | FrameEvidence.PreparationHud,
            TriggerMode.Manual, "manual-override"), (view with { ManualOpening = true }).Opening);
        var partial = view with { Source = view.Source with { Diy = default, OpeningEnemies = new("首领", [], []) } };
        Assert.Equal(FrameEvidence.CustomRoster, partial.Opening.FrameEvidence);
    }

    [Fact]
    public void LifecycleSuspendsAutomaticWorkButPreservesManualExceptions()
    {
        var view = new RecognitionArbitration(DualSourceFusion.Read(Own(4) with { Mode = "标准模拟", Diy = [] }, 0, 0));
        Assert.Equal(TriggerMode.Sleep, view.Board.TriggerMode);
        Assert.Equal("battle", view.Shop.Reason);
        Assert.Equal(DisplaySource.Passive, view.Economy.DisplaySource);
        Assert.Equal(TriggerMode.Sleep, view.Economy.TriggerMode);
        var ended = new RecognitionArbitration(default, RunEnded: true);
        Assert.Equal("run-ended", ended.Enemies.Reason);
        Assert.Equal(TriggerMode.Sleep, ended.Opening.TriggerMode);
        var manual = new RecognitionArbitration(default, Enabled: false, ManualOpening: true, ManualEnemies: true);
        Assert.Equal("recognition-off", manual.Shop.Reason);
        Assert.Equal(TriggerMode.Manual, manual.Opening.TriggerMode);
        Assert.Equal(TriggerMode.Manual, manual.Enemies.TriggerMode);
    }

    [Fact]
    public void PartialEconomyDistinguishesHudPollingFromActionEvidence()
    {
        var snapshot = Own(null) with { Mode = "标准模拟" };
        var phase = new RecognitionArbitration(DualSourceFusion.Read(snapshot, 0, 0));
        Assert.Equal(new(DisplaySource.Hybrid, FrameEvidence.PreparationHud, TriggerMode.EventWake, "phase-missing"), phase.Economy);
        var stale = new RecognitionArbitration(DualSourceFusion.Read(snapshot with { Economy = snapshot.Economy.Stale() }, 0, 0));
        Assert.Equal(new(DisplaySource.Hybrid, FrameEvidence.PreparationHud | FrameEvidence.VisualHud | FrameEvidence.TerminalLevel,
            TriggerMode.Periodic, "economy-stale"), stale.Economy);
        Assert.Equal("partial-round-only", new RecognitionArbitration(DualSourceFusion.Read(Own() with { Economy = default }, 0, 0)).Economy.Reason);
        var loading = new RecognitionArbitration(DualSourceFusion.Read(Own(1), 0, 0));
        Assert.Equal("economy-loading", loading.Economy.Reason);
        Assert.True(loading.Economy.Needs(FrameEvidence.VisualHud | FrameEvidence.RegulationLevel | FrameEvidence.PreparationHud));
        Assert.False(loading.Economy.Needs(FrameEvidence.TerminalLevel));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EitherSpectatingSourceVetoesPersonalEvidence(bool visual)
    {
        var snapshot = Own() with { ViewOwnership = visual ? ViewOwnership.Own : ViewOwnership.Spectating, Roster = new([], 1, DataFreshness.Complete) };
        var view = new RecognitionArbitration(DualSourceFusion.Read(snapshot, 0, 0), VisualSpectating: visual);
        Assert.True(view.Spectating);
        Assert.Equal("spectating", view.Shop.Reason);
        Assert.True(view.Shop.Needs(FrameEvidence.FullVisual));
        Assert.True(view.Economy.Needs(FrameEvidence.VisualHud));
        Assert.False(view.Board.Needs(FrameEvidence.PassiveRoster));
        Assert.True(view.Enemies.Needs(FrameEvidence.EnemyPanel | FrameEvidence.PreparationHud));
        Assert.True(view.Opening.Needs(FrameEvidence.OpeningLens | FrameEvidence.PreparationHud));
    }

    [Theory]
    [InlineData(0, 311, "missing-diy")]
    [InlineData(6, 38, "invalid-slot")]
    [InlineData(1, 38, "duplicate-slot")]
    [InlineData(0, 38, "layout-mismatch")]
    public void ShopFallbackHasSpecificReasonWithoutDisablingFunds(byte slot, ushort id, string reason)
    {
        var snapshot = Own() with { Economy = FieldGroup<EconomyState>.Complete(new(21, 4, 0, 5,
            [new(slot, 2, id, false), new(1, 3, 38, false)]), 1) };
        var layout = new ShopLayout(1920, 1080, GameShopTheme.Terminal, reason == "layout-mismatch" ? 550 : 1448, 243);
        var view = new RecognitionArbitration(DualSourceFusion.Read(snapshot, 0, 0));
        Assert.Equal(new(DisplaySource.Visual, FrameEvidence.FullVisual, TriggerMode.Periodic, reason), view.ShopFor(layout));
        Assert.Null(view.Source.ShopItems(layout));
        Assert.False(view.Economy.Needs(FrameEvidence.VisualHud));
    }

    [Theory]
    [InlineData(1, 4, 3)]
    [InlineData(2, 5, 102)]
    [InlineData(4, 6, 3)]
    [InlineData(5, 5, 3)]
    [InlineData(6, 6, 3)]
    public void ShelfUsesFixedSlotsAndCountsOnlyOperators(byte level, int count, byte phase)
    {
        var own = Own(phase, level) with
        {
            Diy = [new(11, 1)],
            Economy = FieldGroup<EconomyState>.Complete(new(21, level, 0, 5,
                [new((byte)(count - 1), 5, 311, false), new(2, 3, 312, false), new(0, 2, 38, true)]), 2)
        };
        var fusion = DualSourceFusion.Read(own, 0, 0);
        var layout = new ShopLayout(1920, 1080, GameShopTheme.Terminal, 1448, 243);
        Assert.Equal(count, fusion.ShopSize);
        var cards = fusion.ShopItems(layout)!;
        Assert.Equal(["Misery(卫戍协议)", "炎国短刀", "风絮"], cards.Select(c => c.Name));
        Assert.Equal([5, 3, 2], cards.Select(c => c.Price));
        Assert.Equal(2, fusion.OperatorSlots);
        Assert.Equal(count switch { 4 => .374, 5 => .248, _ => .121 }, Assert.IsType<ShopOffer>(cards[0]).Slot.Left, .001);
        Assert.Equal(layout.Slot(2), Assert.IsType<ShopOffer>(cards[1]).Slot);
        Assert.Equal(.754, Assert.IsType<ShopOffer>(cards[2]).Slot.Left, .001);
        Assert.Null(fusion.ShopItems(layout with { RightmostLeft = 550 }));
        Assert.Null(fusion.ShopItems(layout with { RightmostLeft = 1800 }));
        Assert.Equal(level switch { 1 => 4, 6 => 6, _ => 5 }, DualSourceFusion.Read(Own(phase, level), 0, 0).ShopSize);
        Assert.Null(DualSourceFusion.Read(own with { Diy = default }, 0, 0).ShopItems(layout));
        Assert.Null(DualSourceFusion.Read(own with { Economy = own.Economy.Stale() }, 0, 0).ShopItems(layout));
    }

    [Fact]
    public void EquipmentUsesItsOwnSlotAndUnknownIdsStayEmpty()
    {
        var fusion = DualSourceFusion.Read(Own(level: 1) with
        {
            Economy = FieldGroup<EconomyState>.Complete(new(19, 1, 0, 5,
                [new(3, 1, 350, false), new(2, 1, 65535, false), new(1, 2, 116, false), new(0, 2, 168, false)]), 2)
        }, 0, 0);
        var layout = new ShopLayout(1280, 720, GameShopTheme.Terminal, 934, 162);
        var cards = fusion.ShopItems(layout)!;
        Assert.Equal(["源石溶剂", "慕斯", "摆渡人"], cards.Select(c => c.Name));
        Assert.Equal(2, fusion.OperatorSlots);
        Assert.Equal(layout.Slot(3), Assert.IsType<ShopOffer>(cards[0]).Slot);
        Assert.Equal(layout.Slot(1), Assert.IsType<ShopOffer>(cards[1]).Slot);
        Core.GameState.GameStateUpdater.UpdateShopTracking(cards, [new() { Name = "源石溶剂", Type = TrackingType.Equipment }]);
        Assert.True(cards[0].Marker.Visible);
        Assert.False(cards[1].IsTracked);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void OnlyOwnActiveMatchEndsOnceAndTheNextOpeningResumes(byte phase)
    {
        using var scanner = Scanner();
        var ended = Own(phase) with { BattleSequence = 2 };
        scanner.ApplyPassiveSnapshot(ended);
        Assert.False(scanner.RunEnded);
        scanner.ApplyPassiveSnapshot(Own());
        scanner.ApplyPassiveSnapshot(ended with { ViewOwnership = ViewOwnership.Spectating });
        Assert.False(scanner.RunEnded);
        scanner.ApplyPassiveSnapshot(Own());
        int clears = 0;
        scanner.GameStateUpdated += state => { Assert.Empty(state.ShopItems); clears++; };
        scanner.ApplyPassiveSnapshot(ended);
        Assert.True(scanner.RunEnded);
        Assert.Equal(1, scanner.RunRevision);
        scanner.ApplyPassiveSnapshot(ended);
        scanner.ApplyPassiveSnapshot(Own(8) with { RunRevision = 1, MatchGeneration = 2 });
        Assert.True(scanner.RunEnded);
        Assert.Equal(1, clears);
        var opening = Own(102) with { RunRevision = 1, MatchGeneration = 3, Mode = "规程等级12", Diy = [] };
        scanner.ApplyPassiveSnapshot(opening);
        scanner.ApplyPassiveSnapshot(ended with { RunRevision = 1 });
        Assert.False(scanner.RunEnded);
        Assert.Equal(12, scanner.RegulationLevel);
        scanner.ApplyPassiveSnapshot(ended with { RunRevision = 1, MatchGeneration = 3 });
        Assert.Equal(2, scanner.RunRevision);
        Assert.Equal(2, clears);
    }

    [Theory]
    [InlineData("loss")]
    [InlineData("reset")]
    [InlineData("older")]
    [InlineData("other-match")]
    public void OptionRefreshCannotAuthorizeAnUnrelatedSettlement(string reason)
    {
        using var scanner = Scanner();
        scanner.ApplyPassiveSnapshot(Own(4) with { BattleSequence = 2 });
        scanner.AutomaticPurchaseTracking = !scanner.AutomaticPurchaseTracking;
        Assert.Equal(9, scanner.CurrentEconomy?.Round);
        if (reason == "loss") scanner.ApplyPassiveSnapshot(null);
        if (reason == "reset") scanner.ResetEconomy();
        scanner.ApplyPassiveSnapshot(Own(7) with
        {
            RunRevision = scanner.RunRevision,
            MatchGeneration = reason == "other-match" ? 2 : 1,
            BattleSequence = reason == "older" ? 1 : 3
        });
        Assert.False(scanner.RunEnded);
    }

    [Fact]
    public void RegulationFollowsEachKnownSingleModeWithoutDuplicateEvents()
    {
        using var scanner = Scanner();
        var changes = new List<int?>();
        scanner.RegulationLevelChanged += () => changes.Add(scanner.RegulationLevel);
        for (int i = 1; i <= 20; i++)
        {
            var mode = CaptureContract.Modes.Single(m => m.Key == $"mode_single_{i}");
            var own = Own() with { Mode = mode.Name };
            scanner.ApplyPassiveSnapshot(own);
            scanner.ApplyPassiveSnapshot(own with { Events = 100 });
            Assert.Equal(i, scanner.RegulationLevel);
            Assert.Equal(i, changes.Count);
        }
        foreach (string mode in new[] { "标准模拟", "极速模拟", "规程等级0", "规程等级21", "规程等级1A" })
        {
            scanner.ApplyPassiveSnapshot(Own() with { Mode = mode });
            Assert.Null(scanner.RegulationLevel);
        }
        Assert.Equal(21, changes.Count);
    }

    [Fact]
    public async Task OpeningRoundTripDistinguishesMissingAndEmptyAndPreservesCorrections()
    {
        using var scanner = Scanner();
        var readings = new List<CustomRosterReading>();
        scanner.CustomOpeningRead += (reading, _, _) => readings.Add(reading);
        var opening = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1,
            Round: new(1, 3), Diy: [new(11, 1), new(0, 7)]);
        async Task<Envelope> Frame(CaptureEvent e, long seq) => await CaptureContract.ReadAsync(
            new MemoryStream(CaptureContract.Encode(new(1, seq, 30, e))), default);
        var snapshot = new PassiveMatchSnapshot().Apply(await Frame(opening, 1));
        scanner.ApplyPassiveSnapshot(snapshot);
        scanner.ApplyPassiveSnapshot(snapshot with { Events = 10 });
        var read = Assert.Single(readings);
        Assert.Equal(CustomRosterPage.Prepared, read.Page);
        Assert.Equal([new CustomRosterEntry("丰川祥子", 5, Slot: 0), new("Misery(卫戍协议)", 6, Slot: 5)], read.Entries);
        var run = new DeployPoolState { CarriedCustom = [new("丰川祥子", 5, "skill"), new("令", 6, "other")] };
        var merged = SidePanelWindow.MergePassiveOpening(run, read)!;
        Assert.Equal("skill", merged.Entries[0].SkillId);
        Assert.Null(merged.Entries[1].SkillId);
        scanner.ApplyPassiveSnapshot(snapshot.Invalidate(false));
        Assert.Null(scanner.PassiveCustomOpening);
        Assert.Single(readings);
        scanner.ApplyPassiveSnapshot(snapshot.Apply(await Frame(opening with { Diy = [] }, 2)));
        Assert.Equal(2, readings.Count);
        Assert.True(readings[1].ConfirmedEmpty);
        Assert.Empty(readings[1].Entries);
        run.CustomCarryEdited = true;
        Assert.Null(SidePanelWindow.MergePassiveOpening(run, readings[1]));
        Assert.Null(SidePanelWindow.MergePassiveOpening(run, read));
        Assert.Equal(2, run.CarriedCustom.Count);
    }

    private static void Observe(OcrScannerService scanner, ShopEconomy visual, int level)
    {
        for (int i = 0; i < 3; i++)
        {
            Assert.Same(visual, scanner.PublishEconomyReading(visual, null, scanner.RunRevision, 0, true));
            scanner.ObserveTerminalLevel(level);
        }
    }

    [Theory]
    [InlineData(1, false)] [InlineData(2, false)] [InlineData(3, true)] [InlineData(4, false)]
    [InlineData(5, false)] [InlineData(6, false)] [InlineData(7, false)] [InlineData(8, false)]
    [InlineData(9, false)] [InlineData(100, false)] [InlineData(101, false)] [InlineData(102, true)]
    [InlineData(103, false)] [InlineData(104, false)]
    public void CalibratedPhasesUsePassiveUpgradeExceptWhileLoading(byte phase, bool preparation)
    {
        var fusion = DualSourceFusion.Read(Own(phase, cost: phase == 1 ? (byte)0 : (byte)12), 0, 0);
        Assert.Equal(phase != 1, fusion.HasCompleteEconomy);
        Assert.Equal(Visual with { Round = 9, Money = 21, UpgradeCost = phase == 1 ? 7 : 12,
            IsPreparation = preparation }, fusion.Merge(Visual));
        var maxed = new ShopEconomy(1, 3, null, true, "规程等级1", !preparation);
        Assert.Equal(maxed with { Round = 9, Money = 21, UpgradeCost = phase == 1 ? null : 12,
            UpgradeMaxed = phase == 1, IsPreparation = preparation }, fusion.Merge(maxed));
        Assert.Equal(4, fusion.Level);
    }

    [Theory]
    [InlineData((byte)1, 1, 0, null, false)]
    [InlineData((byte)3, 1, 0, 0, false)]
    [InlineData((byte)3, 2, 8, 8, false)]
    [InlineData(null, 3, 11, 11, false)]
    [InlineData((byte)102, 5, 13, 13, false)]
    [InlineData((byte)3, 6, 13, null, true)]
    [InlineData((byte)1, 6, 0, null, true)]
    [InlineData((byte)3, 7, 12, null, true)]
    public void PassiveUpgradeDoesNotRequireVisualEvidence(byte? phase, byte level, byte cost, int? expected, bool maxed)
    {
        var snapshot = Own(phase, level, cost);
        var fusion = DualSourceFusion.Read(snapshot, 0, 0);
        var hud = fusion.Merge(null)!;
        Assert.Equal(expected, hud.UpgradeCost);
        Assert.Equal(maxed, hud.UpgradeMaxed);
        Assert.Equal(expected.HasValue || maxed, fusion.HasCompleteEconomy);
        Assert.Same(Visual, DualSourceFusion.Read(snapshot with { ViewOwnership = ViewOwnership.Spectating }, 0, 0).Merge(Visual));
    }

    [Fact]
    public void PartialSceneKeepsVisualPhaseAndIndependentMoneyFallback()
    {
        var snapshot = Own(null, 7);
        var unknown = DualSourceFusion.Read(snapshot, 0, 0);
        Assert.Null(unknown.Level);
        Assert.True(unknown.Merge(Visual)!.IsPreparation);
        Assert.False(unknown.Merge(Visual with { IsPreparation = false })!.IsPreparation);
        Assert.Equal(21, unknown.Merge(null)!.Money);
        Assert.Null(DualSourceFusion.Read(Own(3, 0), 0, 0).Level);
        Assert.Equal(6, DualSourceFusion.Read(Own(3, 6), 0, 0).Level);
        var partial = DualSourceFusion.Read(snapshot with { Economy = snapshot.Economy.Stale() }, 0, 0);
        Assert.Equal(Visual with { Round = 9 }, partial.Merge(Visual));
        Assert.Null(partial.Level);
        Assert.Same(Visual, DualSourceFusion.Read(snapshot with { Round = default }, 0, 0).Merge(Visual));
    }

    [Theory]
    [InlineData("off")] [InlineData("stale")] [InlineData("missing")] [InlineData("spectate")]
    [InlineData("run")] [InlineData("capture")] [InlineData("gap")] [InlineData("generation")]
    public void VisualTrackContinuesUnderCoverAndResumesWithoutReset(string reason)
    {
        using var scanner = Scanner();
        var updates = new List<ShopEconomy?>();
        var levels = new List<int>();
        scanner.EconomyChanged += updates.Add;
        scanner.TerminalLevelChanged += levels.Add;
        var context = scanner.OwnershipContext.Game;
        var run = scanner.RunRevision;
        Observe(scanner, Visual, 2);
        var snapshot = Own(4) with { RunRevision = run };
        scanner.ApplyPassiveSnapshot(snapshot);
        Assert.Equal(Visual with { Round = 9, Money = 21, UpgradeCost = 12, IsPreparation = false }, scanner.CurrentEconomy);
        int published = updates.Count;
        var latest = Visual with { Money = 6 };
        Observe(scanner, latest, 3);
        scanner.ApplyPassiveSnapshot(snapshot with { Events = 999 });
        Assert.Equal(published, updates.Count);
        Assert.Equal([2, 4], levels);
        Assert.Equal(latest, scanner.VisualEconomy);
        scanner.ApplyPassiveSnapshot(reason switch
        {
            "off" => null,
            "stale" => snapshot.Invalidate(false),
            "missing" => snapshot with { Round = default, Economy = default },
            "spectate" => snapshot with { ViewOwnership = ViewOwnership.Spectating },
            "run" => snapshot with { RunRevision = run + 1 },
            "capture" => snapshot with { CaptureRevision = 42 },
            "gap" => snapshot.Apply(new(2, 3, 40, new(EventKind.Scene))),
            "generation" => snapshot.Apply(new(3, 1, 40, new(EventKind.View))),
            _ => throw new InvalidOperationException()
        });
        Assert.Equal(published + 1, updates.Count);
        Assert.Same(scanner.VisualEconomy, scanner.CurrentEconomy);
        Assert.Equal(latest, updates.Last());
        Assert.Equal([2, 4, 3], levels);
        Assert.Equal(run, scanner.RunRevision);
        Assert.Equal(context, scanner.OwnershipContext.Game);
        Assert.False(scanner.RunEnded);
    }

    [Fact]
    public void DisabledHasNoEffectsAndOnlyRunResetDropsOverlayWithoutNewPackets()
    {
        using var scanner = Scanner();
        var updates = new List<ShopEconomy?>();
        var levels = new List<int>();
        scanner.EconomyChanged += updates.Add;
        scanner.TerminalLevelChanged += levels.Add;
        scanner.ApplyPassiveSnapshot(null);
        scanner.ApplyPassiveSnapshot(new());
        Assert.Empty(updates);
        Assert.Empty(levels);
        scanner.ApplyPassiveSnapshot(Own() with { RunRevision = scanner.RunRevision });
        Assert.Equal(9, scanner.CurrentEconomy?.Round);
        scanner.AutomaticPurchaseTracking = !scanner.AutomaticPurchaseTracking;
        Assert.Equal(9, scanner.CurrentEconomy?.Round);
        Assert.Equal(scanner.CurrentEconomy, Assert.Single(updates));
        Assert.Equal([4], levels);
        scanner.ResetRegulationLevel();
        Assert.Null(scanner.CurrentEconomy);
        Assert.Null(updates.Last());
        Assert.Equal([4, 0], levels);
        Observe(scanner, Visual, 2);
        Assert.Same(scanner.VisualEconomy, scanner.CurrentEconomy);
        Assert.Equal(Visual, scanner.CurrentEconomy);
        Assert.Equal([4, 0, 2], levels);
    }

    [Fact]
    public void BothSourcesVetoSpectatingAndUnknownRetainsManualFallback()
    {
        var own = DualSourceFusion.Read(Own(), 0, 0);
        Assert.Equal((true, false), own.Board(false, false));
        Assert.Equal((false, true), own.Board(true, true));
        var other = DualSourceFusion.Read(Own() with { ViewOwnership = ViewOwnership.Spectating }, 0, 0);
        Assert.Equal((false, true), other.Board(true, false));
        foreach (var fallback in new[] { DualSourceFusion.Read(null, 0, 0), DualSourceFusion.Read(Own(), 1, 0),
                     DualSourceFusion.Read(Own().Invalidate(false), 0, 0), DualSourceFusion.Read(Own(), 0, 1) })
        {
            Assert.Equal((false, false), fallback.Board(false, false));
            Assert.Equal((true, false), fallback.Board(true, false));
            Assert.Equal((false, true), fallback.Board(true, true));
        }
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData("14回合自己右战区商店展开", ViewOwnership.Spectating)]
    [InlineData("14回合队友2", ViewOwnership.Own)]
    public async Task MovingBossOwnershipConflictBlocksEvidenceAndManualSync(string file, ViewOwnership view)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_MOVING_BOSS") is not { } dir) return;
        string data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var image = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(dir, file + ".png")));
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        int synced = 0, samples = 0;
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), new ShopReader(ocr, []),
            ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), BoardRecognizer = new(maps), LiveReader = new(data, maps),
            SaveFieldReview = (_, _) => samples++
        };
        scanner.FieldOwnershipChanged += _ => synced++;
        var snapshot = Own() with { RunRevision = scanner.RunRevision, CaptureRevision = connection.CaptureRevision, ViewOwnership = view };
        scanner.ApplyPassiveSnapshot(snapshot);
        Assert.StartsWith("上场", await scanner.ReadLiveFieldAsync());
        var frame = Assert.Single(scanner.LiveRoster.Observations);
        Assert.True(frame.Spectating);
        Assert.False(frame.PersonalBoard);
        Assert.Empty(frame.Frame.Image);
        Assert.False(scanner.SyncDisplayedField(frame));
        Assert.False(scanner.SetLiveIdentity(scanner.LiveRoster.Units.First(), "夕"));
        await scanner.SavePlayerCorrectionAsync(frame, new(0, 0), "复核", [], "空格");
        Assert.Equal(0, synced);
        Assert.Equal(0, samples);
        if (view == ViewOwnership.Spectating)
        {
            scanner.ApplyPassiveSnapshot(null);
            Assert.StartsWith("上场", await scanner.ReadLiveFieldAsync());
            var personal = Assert.Single(scanner.LiveRoster.Observations);
            Assert.True(personal.PersonalBoard);
            Assert.Equal(1, synced);
            var live = snapshot with
            {
                ViewOwnership = ViewOwnership.Own,
                Round = FieldGroup<RoundState>.Complete(new(14, 3), 35),
                Roster = FieldGroup<System.Collections.Immutable.ImmutableArray<Piece>>.Complete([new(39, 0)], 35)
            };
            scanner.ApplyPassiveSnapshot(live);
            Assert.Equal(personal.Map, scanner.LiveRoster.Map);
            Assert.Equal("风絮", Assert.Single(scanner.LiveRoster.Units).Name);
            Assert.False(scanner.IsCurrentOwnership(personal));
            scanner.ApplyPassiveSnapshot(live with { Roster = live.Roster.Stale() });
            Assert.Same(personal, Assert.Single(scanner.LiveRoster.Observations));
            Assert.True(scanner.IsCurrentOwnership(personal));
            Assert.Equal(2, synced);
            scanner.ApplyPassiveSnapshot(snapshot);
            Assert.False(scanner.IsCurrentOwnership(personal));
            Assert.True(scanner.LiveRoster.Observations.Last().Spectating);
            await scanner.SavePlayerCorrectionAsync(personal, new(0, 0), "复核", [], "空格");
            Assert.Equal(0, samples);
        }
    }

    [Fact]
    public async Task StageLocksAutomaticTerrainWithoutInventingACameraOrOverridingManualChoice()
    {
        var boards = (await GarrisonBoardStore.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data")))!;
        var ocr = Mock.Of<IOcrEngine>();
        using var scanner = new OcrScannerService(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [])
        {
            BoardRecognizer = new(boards)
        };
        int changes = 0;
        scanner.BoardChanged += _ => changes++;
        var own = Own() with { MapId = "desert_crates", Roster = FieldGroup<System.Collections.Immutable.ImmutableArray<Piece>>.Complete([new(38, 0)], 1) };
        scanner.ApplyPassiveSnapshot(own with { RunRevision = 5 });
        Assert.Null(scanner.ConfirmedMap);
        scanner.ApplyPassiveSnapshot(own);
        Assert.Null(scanner.CurrentBoard);
        Assert.Equal(1, changes);
        Assert.Equal("desert_crates", scanner.ConfirmedMap!.Id);
        Assert.Equal("desert_crates", scanner.LiveRoster.Map);
        scanner.SetManualMap(boards.Find("snow"));
        scanner.ApplyPassiveSnapshot(own with { MapId = "city" });
        Assert.Equal("snow", scanner.ManualMap!.Id);
        Assert.Equal("snow", scanner.BoardRecognizer!.KnownMap!.Id);
        Assert.Equal("snow", scanner.LiveRoster.Map);
        scanner.SetManualMap(null);
        Assert.Equal("city", scanner.BoardRecognizer.KnownMap!.Id);
        Assert.Equal("city", scanner.LiveRoster.Map);
        scanner.ApplyPassiveSnapshot(null);
        Assert.Null(scanner.ConfirmedMap);
        Assert.Null(scanner.BoardRecognizer.KnownMap);
        Assert.Null(scanner.CurrentBoard);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoomOrOpeningAloneCompletesTheExpressPoolWithoutVisualInput(bool room)
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = await store.LoadOperatorsAsync();
        operators.AddRange(await store.LoadCustomOperatorsAsync());
        var (catalogue, _) = await store.LoadCovenantsAsync();
        var core = catalogue.Where(c => c.BondType == "SEASON").Select(c => c.Name).ToArray();
        var additional = catalogue.Where(c => c.BondType != "SEASON").Select(c => c.Name).ToArray();
        var ocr = Mock.Of<IOcrEngine>();
        var strategy = new GarrisonOcrStrategy();
        var analyzer = new BanScreenAnalyzer(() => Task.FromResult<byte[]?>(null), ocr, strategy,
            new EnemyRecognizer(ocr, strategy, new BossDataService()), operators, core, additional);
        var sync = new PassiveBanSync(core, additional);
        byte Mode(string key) => (byte)Array.FindIndex(CaptureContract.Modes, m => m.Key == key);
        var e = new CaptureEvent(room ? EventKind.Bans : EventKind.Opening, Bans: [0, 1, 7, 9, 11, 15],
            Mode: Mode("mode_single_funny"), Round: room ? null : new(1, 3));
        var frame = await CaptureContract.ReadAsync(new MemoryStream(CaptureContract.Encode(new(1, 1, 1, e))), default);
        var snapshot = new PassiveMatchSnapshot().Apply(frame);
        var result = sync.Take(snapshot, 0, 0)!;
        string[] missing = ["卡西米尔", "阿戈尔", "奇迹", "投资人", "灵巧", "独行", "突袭", "绝技"];
        Assert.True(result.MissingCovenants.SetEquals(missing));
        Assert.Equal(8, result.CoreCovenants.Count);
        Assert.Equal(10, result.AdditionalCovenants.Count);
        Assert.Equal(113, analyzer.ComputeAutoBans(result).Count);
        var visual = result with { MissingCovenants = new HashSet<string>() };
        Assert.Equal(62, analyzer.ComputeAutoBans(visual).Count);
        Assert.True(sync.MergeVisual(visual, snapshot, 0, 0).MissingCovenants.SetEquals(missing));
        if (room)
        {
            snapshot = snapshot.Apply(new(2, 1, 2, e with { Kind = EventKind.Opening, Mode = byte.MaxValue }));
            Assert.Null(sync.Take(snapshot, 0, 0));
            Assert.True(snapshot.MissingCovenants.SetEquals(missing));
        }
        var full = snapshot.Apply(new(3, 1, 3, e with { Kind = EventKind.Opening, Mode = Mode("mode_single_5") }));
        Assert.Empty(sync.Take(full, 0, 0)!.MissingCovenants);
        foreach (var mode in CaptureContract.Modes)
        {
            bool limited = mode.Name is "极速模拟" or "标准模拟" or "规程等级1" or "规程等级2" or "规程等级3" or "规程等级4";
            Assert.Equal(limited ? 8 : 0, PassiveBanSync.MissingForMode(Mode(mode.Key)).Count);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task ExpressRoomVisualOpeningAndBattleKeepTheFullPool(int revisionDelta, bool editBeforeVisual)
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var operators = await store.LoadOperatorsAsync();
        operators.AddRange(await store.LoadCustomOperatorsAsync());
        var (catalogue, _) = await store.LoadCovenantsAsync();
        var core = catalogue.Where(c => c.BondType == "SEASON").Select(c => c.Name).ToArray();
        var additional = catalogue.Where(c => c.BondType != "SEASON").Select(c => c.Name).ToArray();
        var ocr = Mock.Of<IOcrEngine>();
        var strategy = new GarrisonOcrStrategy();
        var analyzer = new BanScreenAnalyzer(() => Task.FromResult<byte[]?>(null), ocr, strategy,
            new EnemyRecognizer(ocr, strategy, new BossDataService()), operators, core, additional);
        var sync = new PassiveBanSync(core, additional);
        var model = new BanViewModel();
        var room = new PassiveMatchSnapshot { RunRevision = 4, CaptureRevision = 17 }
            .Apply(new(1, 1, 10, new(EventKind.Bans, Bans: [0, 1, 9, 3, 11, 15])));
        var first = sync.Take(room, 4, 17)!;
        var initial = analyzer.ComputeAutoBans(first);
        Assert.Equal(58, initial.Count);
        sync.ApplyAutomatic(model, initial);
        var missing = new HashSet<string> { "卡西米尔", "阿戈尔", "奇迹", "投资人", "灵巧", "独行", "突袭", "绝技" };
        var visual = new BanScreenResult(first.CoreCovenants.Where(c => !missing.Contains(c.Name)).ToArray(),
            first.AdditionalCovenants.Where(c => !missing.Contains(c.Name)).ToArray(), "测试敌人", missing);
        var complete = analyzer.ComputeAutoBans(visual);
        Assert.Equal(110, complete.Count);
        string manualAdd = operators.First(op => !complete.Contains(op.Name)).Name;
        string manualRemove = initial[0];
        void Edit()
        {
            model.ToggleBan(manualRemove);
            model.ToggleBan(manualAdd);
        }
        if (editBeforeVisual) Edit();
        int run = 4 + revisionDelta;
        if (revisionDelta != 0) sync.BeginOpening(run, 17);
        var merged = sync.MergeVisual(visual, room, run, 17);
        Assert.Equal(8, merged.CoreCovenants.Count);
        Assert.Equal(10, merged.AdditionalCovenants.Count);
        Assert.True(missing.SetEquals(merged.MissingCovenants));
        sync.ApplyAutomatic(model, analyzer.ComputeAutoBans(merged));
        model.SetCovenantBans(merged.CoreCovenants.Concat(merged.AdditionalCovenants)
            .Where(c => c.IsBanned).Select(c => c.Name), merged.MissingCovenants);
        Assert.Equal(110, model.BannedNames.Count);
        if (!editBeforeVisual)
        {
            Assert.True(model.BannedNames.SetEquals(complete));
            Edit();
        }
        int writes = 0;
        model.BansChanged += () => writes++;
        // Receive starts a new local generation on revision mismatch and 300 advances it again.
        var beforeBattle = revisionDelta == 0 ? room :
            new PassiveMatchSnapshot { RunRevision = run, CaptureRevision = 17, MatchGeneration = room.MatchGeneration + 1 };
        var battle = beforeBattle.Apply(new(2, 1, 20, new(EventKind.Opening, Bans: [15, 11, 3, 9, 1, 0])));
        Assert.Null(sync.Take(battle, run, 17));
        Assert.Null(sync.Take(battle with { Events = 99 }, run, 17));
        Assert.Equal(0, writes);
        Assert.Equal(110, model.BannedNames.Count);
        Assert.True(model.IsBanned(manualAdd));
        Assert.False(model.IsBanned(manualRemove));
        Assert.True(missing.SetEquals(model.MissingCovenants));

        var changed = battle with { Bans = FieldGroup<System.Collections.Immutable.ImmutableArray<string>>
            .Complete(["yanShip"], 22) };
        var correction = sync.Take(changed, run, 17)!;
        Assert.True(missing.SetEquals(correction.MissingCovenants));
        Assert.DoesNotContain(correction.CoreCovenants.Concat(correction.AdditionalCovenants), c => missing.Contains(c.Name));
        sync.ApplyAutomatic(model, analyzer.ComputeAutoBans(correction));
        Assert.True(model.IsBanned(manualAdd));
        Assert.False(model.IsBanned(manualRemove));
        var reconnected = sync.Take(battle with { BattleStreamGeneration = 3 }, run, 17)!;
        Assert.True(missing.SetEquals(reconnected.MissingCovenants));
        sync.ApplyAutomatic(model, analyzer.ComputeAutoBans(reconnected));
        Assert.True(model.IsBanned(manualAdd));
        Assert.False(model.IsBanned(manualRemove));
        model.ClearRunBans();
        Assert.Equal(manualAdd, Assert.Single(model.BannedNames));

        var standard = sync.Take(battle with { MatchGeneration = battle.MatchGeneration + 1 }, run, 17)!;
        Assert.Empty(standard.MissingCovenants);
        Assert.Equal(58, analyzer.ComputeAutoBans(standard).Count);
    }

    [Fact]
    public void CurrentRoomBansOverrideVisualFlagsWithoutLosingMissingOrLeakingToNextOpening()
    {
        var sync = new PassiveBanSync(["炎", "阿戈尔"], ["突袭", "精准"]);
        var room = new PassiveMatchSnapshot().Apply(new(1, 1, 1, new(EventKind.Bans, Bans: [0])));
        Assert.NotNull(sync.Take(room, 0, 0));
        var visual = new BanScreenResult([new("炎", false, 1)], [new("精准", true, 2)], "敌人", new HashSet<string> { "阿戈尔", "突袭" });
        var merged = sync.MergeVisual(visual, room, 0, 0);
        Assert.True(Assert.Single(merged.CoreCovenants).IsBanned);
        Assert.False(Assert.Single(merged.AdditionalCovenants).IsBanned);
        Assert.Equal(visual.EnemyFaction, merged.EnemyFaction);
        Assert.True(visual.MissingCovenants.SetEquals(merged.MissingCovenants));
        sync.BeginOpening(1, 0);
        var standard = sync.Take(room with { RunRevision = 1, Bans = FieldGroup<System.Collections.Immutable.ImmutableArray<string>>
            .Complete(["preciShip"], 2) }, 1, 0)!;
        Assert.Empty(standard.MissingCovenants);
        Assert.Equal(2, standard.CoreCovenants.Count);
        Assert.Equal(2, standard.AdditionalCovenants.Count);
    }

    [Fact]
    public void BansAreSetBasedAndPromotionFromRoomDoesNotUndoManualEdits()
    {
        Assert.Equal(CaptureContract.Bonds.Order(), PassiveBanSync.Names.Keys.Order());
        var sync = new PassiveBanSync(["炎", "萨尔贡"], ["精准"]);
        var model = new BanViewModel();
        var room = new PassiveMatchSnapshot().Apply(new(1, 1, 10, new(EventKind.Bans, Bans: [0, 10])));
        Assert.Null(sync.Take(room, 1, 0));
        Assert.Null(sync.Take(room, 0, 1));
        var result = sync.Take(room, 0, 0)!;
        Assert.Equal("炎", Assert.Single(result.CoreCovenants, c => c.IsBanned).Name);
        Assert.Equal("精准", Assert.Single(result.AdditionalCovenants, c => c.IsBanned).Name);
        model.SetBans(["初始自动禁用"]);
        model.ToggleBan("初始自动禁用");
        model.ToggleBan("手动禁用");
        var repeated = room.Apply(new(1, 2, 11, new(EventKind.Bans, Bans: [10, 0])));
        Assert.Null(sync.Take(repeated, 0, 0));
        var initial = repeated.Apply(new(2, 1, 20, new(EventKind.Opening, Bans: [0, 10])));
        Assert.Null(sync.Take(initial, 0, 0));
        Assert.Null(sync.Take(initial.Invalidate(false), 0, 0));
        Assert.Null(sync.Take(initial, 0, 0));
        Assert.Equal("手动禁用", Assert.Single(model.BannedNames));
        var changed = initial.Apply(new(1, 3, 21, new(EventKind.Bans, Bans: [1])));
        Assert.Equal("萨尔贡", Assert.Single(sync.Take(changed, 0, 0)!.CoreCovenants, c => c.IsBanned).Name);
        Assert.NotNull(sync.Take(changed with { MatchGeneration = 2 }, 0, 0));
        Assert.NotNull(sync.Take(changed with { MatchGeneration = 2, RoomStreamGeneration = 4 }, 0, 0));
        Assert.Null(sync.Take(changed with { Bans = FieldGroup<System.Collections.Immutable.ImmutableArray<string>>.Complete(["other"], 22) }, 0, 0));
    }
}
