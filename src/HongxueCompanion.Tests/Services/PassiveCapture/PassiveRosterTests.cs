using System.Collections.Immutable;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using Moq;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class PassiveRosterTests
{
    private static PassiveMatchSnapshot Own(params Piece[] pieces) => new()
    {
        ViewOwnership = ViewOwnership.Own, MatchGeneration = 1, OwnSeat = 1,
        Round = FieldGroup<RoundState>.Complete(new(6, 3), 10),
        Roster = FieldGroup<ImmutableArray<Piece>>.Complete([.. pieces], 10)
    };

    private static OcrScannerService Scanner()
    {
        var ocr = Mock.Of<IOcrEngine>();
        return new(() => null, new GarrisonOcrStrategy(), new ShopReader(ocr, []), ocr, new(), [])
        {
            FieldTiers = new Dictionary<string, int> { ["风絮"] = 3, ["拜松"] = 1 }
        };
    }

    [Fact]
    public async Task EquipmentTableAndLiveInventoryUseOnlyActivePersonalSnapshot()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var (items, _) = await store.LoadEquipmentAsync();
        var names = items.ToDictionary(i => i.Name);
        for (ushort id = 312; id <= 427; id++)
        {
            var (name, _) = PassiveEquipmentCatalog.Resolve(id);
            var item = names[name];
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "data", item.IconPath)));
            Assert.NotEmpty(PassiveEquipmentCatalog.Effect(id, item));
        }
        Assert.Equal(("维式重锤", false), PassiveEquipmentCatalog.Resolve(313));
        Assert.Equal(("维式重锤", true), PassiveEquipmentCatalog.Resolve(352));
        using var scanner = Scanner();
        var state = Own(new Piece(38, 0, [352, 313])) with { Equips = [new(321, 0)] };
        scanner.ApplyPassiveSnapshot(state);
        Assert.Equal(new ushort[] { 352, 313 }, Assert.Single(scanner.LiveRoster.Units).Equipment);
        Assert.Equal(321, Assert.Single(scanner.LiveRoster.Equips).EquipId);
        scanner.ApplyPassiveSnapshot(state with { Equips = [new(313, -1)] });
        Assert.Equal(313, Assert.Single(scanner.LiveRoster.Equips).EquipId);
        scanner.ApplyPassiveSnapshot(state with { ViewOwnership = ViewOwnership.Spectating });
        Assert.Empty(scanner.LiveRoster.Equips);
        Assert.Empty(scanner.LiveRoster.Units);
    }

    [Fact]
    public void DeploymentDirectionSurvivesLiveUpdatesAndUnknownStaysUnknown()
    {
        using var scanner = Scanner();
        foreach (var (direction, facing) in new (byte Direction, Facing? Facing)[]
                 { (0, Facing.Up), (1, Facing.Right), (2, Facing.Down), (3, Facing.Left), (255, null) })
        {
            scanner.ApplyPassiveSnapshot(Own(new Piece(38, 0x50003, Direction: direction)));
            Assert.Equal(facing, Assert.Single(scanner.LiveRoster.Units).Facing);
        }
    }

    [Fact]
    public void TenBenchSeatsAndAllDeploymentCells()
    {
        for (int i = 0; i < 10; i++)
        {
            var piece = new Piece(38, -i);
            Assert.True(piece.Bench);
            Assert.Equal(i, piece.BenchIndex);
            Assert.Null(piece.Row);
            Assert.Equal(new FieldSlot(9 - i, -1), PassiveChessCatalog.Slot(piece));
            Assert.Equal($"整备区右起第{i + 1}席", PassiveChessCatalog.Slot(piece).ToString());
        }
        for (int r = 2; r <= 5; r++)
            for (int c = 3; c <= 9; c++)
            {
                var piece = new Piece(38, (r << 16) | c);
                Assert.False(piece.Bench);
                Assert.Null(piece.BenchIndex);
                Assert.Equal(new FieldSlot(c - 3, 5 - r), PassiveChessCatalog.Slot(piece));
                Assert.Equal($"{(char)('A' + 5 - r)}{c}", PassiveChessCatalog.Slot(piece).ToString());
            }
        foreach (int invalid in new[] { int.MinValue, -10, 1, 0x10003, 0x60003, 0x20002, 0x5000A })
            Assert.Null(PassiveChessCatalog.Slot(new(38, invalid)));
    }

    [Fact]
    public async Task CatalogMatchesAllActiveOperatorsAndDiyKeys()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var active = (await store.LoadOperatorsAsync()).Where(op => !op.IsRotatedOut).Select(op => op.Name);
        var found = new HashSet<string>();
        for (ushort i = 0; i < 288; i += 2)
        {
            var (name, elite) = PassiveChessCatalog.Resolve(i)!.Value;
            Assert.False(elite);
            Assert.True(found.Add(name));
            Assert.Equal((name, true), PassiveChessCatalog.Resolve((ushort)(i + 1)));
        }
        Assert.Equal(144, found.Count);
        Assert.Equal(active.Order(), found.Order());
        var custom = await store.LoadCustomOperatorsAsync();
        Assert.Equal(custom.Select(op => (op.SourceCharId, op.Name)).Order(), DiyOperators.Entries.Order());
        for (byte i = 0; i < 12; i++)
        {
            var name = DiyOperators.Entries[i].Name;
            Assert.Equal((name, false), PassiveChessCatalog.Resolve((ushort)(288 + i), [new(i, i)]));
            Assert.Equal((name, true), PassiveChessCatalog.Resolve((ushort)(300 + i), [new(i, i)]));
            Assert.Null(PassiveChessCatalog.Resolve((ushort)(288 + i)));
        }
        Assert.Null(PassiveChessCatalog.Resolve(312, [new(0, 1)]));
        Assert.Null(PassiveChessCatalog.Resolve(ushort.MaxValue));
    }

    [Theory]
    [InlineData(38, "风絮")]
    [InlineData(220, "拜松")]
    public void PurchaseDragTripleAndSaleUpdateWithoutVisualReads(ushort id, string name)
    {
        using var scanner = Scanner();
        var pool = new DeployPoolState();
        var owner = new DeployOwnership(pool);
        int updates = 0;
        scanner.LiveFieldChanged += () => updates++;
        scanner.FieldOwnershipChanged += e =>
        {
            Assert.True(scanner.IsCurrentOwnership(e.Frame));
            owner.Observe(e);
        };
        scanner.ApplyPassiveSnapshot(Own(new Piece(id, 0)));
        Assert.Equal(1, pool.CountOf(name));
        scanner.ApplyPassiveSnapshot(Own(new(id, 0), new(id, -1), new(id, -9)));
        Assert.Equal(3, pool.CountOf(name));
        Assert.False(pool.IsElite(name));
        scanner.ApplyPassiveSnapshot(Own(new Piece((ushort)(id + 1), 0x50003)));
        Assert.Equal(1, pool.CountOf(name));
        Assert.True(pool.IsElite(name));
        var unit = Assert.Single(scanner.LiveRoster.Units);
        Assert.True(unit.IsElite);
        Assert.Equal(new FieldSlot(0, 0), unit.Mark.Slot);
        scanner.ApplyPassiveSnapshot(Own(new Piece((ushort)(id + 1), -9)));
        Assert.Equal(new FieldSlot(0, -1), Assert.Single(scanner.LiveRoster.Units).Mark.Slot);
        scanner.ApplyPassiveSnapshot(Own());
        Assert.Empty(scanner.LiveRoster.Units);
        Assert.False(pool.IsOwned(name));
        Assert.False(pool.IsElite(name));
        Assert.Equal(5, updates);
    }

    [Fact]
    public void UnknownPiecesAreSkippedAndManualCorrectionsSurviveUnrelatedMovement()
    {
        using var scanner = Scanner();
        var pool = new DeployPoolState();
        var owner = new DeployOwnership(pool);
        scanner.FieldOwnershipChanged += e => owner.Observe(e);
        scanner.ApplyPassiveSnapshot(Own(new(38, 0), new(288, -1), new(400, -2), new(220, -11)));
        var original = scanner.LiveRoster;
        Assert.Single(original.Units);
        Assert.True(scanner.PlaceMissedUnit(original, new(8, -1), "拜松"));
        Assert.Equal(1, pool.CountOf("拜松"));
        Assert.False(scanner.PlaceMissedUnit(original, new(7, -1), "拜松"));
        owner.SetManualCount("风絮", 2);
        pool.SetElite("风絮", true);
        scanner.ApplyPassiveSnapshot(Own(new(38, 0x20009), new(288, -1)));
        Assert.Equal(2, pool.CountOf("风絮"));
        Assert.True(pool.IsElite("风絮"));
        Assert.Contains(scanner.LiveRoster.Units, u => u.Name == "拜松" && u.Manual);
        Assert.False(scanner.SetLiveIdentity(original.Units[0], "拜松"));
        var unit = scanner.LiveRoster.Units.Single(u => u.Name == "风絮");
        Assert.True(scanner.SetLiveIdentity(unit, "拜松"));
        Assert.Equal(2, pool.CountOf("拜松"));
        var now = scanner.LiveRoster;
        Assert.True(scanner.MarkLiveSlotEmpty(now.Observations[0], now.Units[0]));
        Assert.Single(scanner.LiveRoster.Units);
        Assert.Equal(1, pool.CountOf("拜松"));
    }

    [Theory]
    [InlineData("closed")] [InlineData("stale")] [InlineData("missing")] [InlineData("spectating")]
    [InlineData("gap")] [InlineData("run")] [InlineData("capture")]
    public void SuppressionEndsWithoutResetAndEquipmentStillPasses(string cause)
    {
        using var scanner = Scanner();
        var game = scanner.OwnershipContext.Game;
        int run = scanner.RunRevision;
        var own = Own(new Piece(38, 0));
        scanner.ApplyPassiveSnapshot(own);
        var observed = Assert.Single(scanner.LiveRoster.Observations);
        Assert.True(scanner.HasPassiveRoster);
        var card = new ShopPurchase(Guid.NewGuid(), 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var equipment = card with { Slot = 2 };
        Assert.Empty(scanner.RecordVisualPurchases(["风絮"], [card], 6));
        Assert.Equal(["装备"], scanner.RecordVisualPurchases(["风絮", "装备"], [card, equipment], 6));
        Assert.Equal(equipment, Assert.Single(scanner.LastPurchase.Cards));
        scanner.ApplyPassiveSnapshot(cause switch
        {
            "closed" => null,
            "stale" => own with { Roster = own.Roster.Stale() },
            "missing" => own with { Roster = default },
            "spectating" => own with { ViewOwnership = ViewOwnership.Spectating },
            "gap" => own.Apply(new(1, 3, 42, new(EventKind.Movement, View: ViewOwnership.Own, Seat: 1))),
            "run" => own with { RunRevision = run + 1 },
            _ => own with { CaptureRevision = 1 }
        });
        Assert.False(scanner.HasPassiveRoster);
        Assert.False(scanner.IsCurrentOwnership(observed));
        Assert.Empty(scanner.LiveRoster.Units);
        Assert.Equal(["风絮"], scanner.RecordVisualPurchases(["风絮"], [card], 6));
        Assert.Equal(game, scanner.OwnershipContext.Game);
        Assert.Equal(run, scanner.RunRevision);
    }
}
