using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class PassiveShopPolicyTests
{
    private const GameShopTheme Theme = GameShopTheme.Terminal;
    private static readonly ShopLayout Layout = new(1920, 1080, Theme, 1430, 243);
    private static readonly DualSourceFusion Shelf = new(ViewOwnership.Own, new(6, 3),
        new(30, 1, 0, 5, [new(0, 1, 38, false)]), MatchGeneration: 1);

    private static DualSourceFusion WithSlots(params ShopSlot[] slots) =>
        Shelf with { Economy = Shelf.Economy! with { Slots = [.. slots] } };

    [Theory]
    [InlineData("new", true)]
    [InlineData("match", true)]
    [InlineData("round", true)]
    [InlineData("size", true)]
    [InlineData("slot", true)]
    [InlineData("recovered", true)]
    [InlineData("money", false)]
    [InlineData("unchanged", false)]
    [InlineData("paused", false)]
    [InlineData("off", false)]
    [InlineData("incomplete", false)]
    public void SnapshotWakesOnlyForNewUsableShelf(string change, bool wake)
    {
        var before = change switch
        {
            "new" or "paused" or "off" => default,
            "match" => Shelf with { MatchGeneration = 0 },
            "round" => Shelf with { Round = new(5, 3) },
            "size" => Shelf with { Economy = Shelf.Economy! with { Level = 2 } },
            "slot" => WithSlots(),
            "recovered" => WithSlots(new(0, 1, 38, false), new(0, 2, 38, false)),
            "money" => Shelf with { Economy = Shelf.Economy! with { Money = 1 } },
            _ => Shelf
        };
        var next = change == "incomplete" ? Shelf with { Economy = null } : Shelf;
        var result = PassiveShopPolicy.OnPassiveSnapshot(before, next, null, change == "paused", Theme,
            new RecognitionArbitration(next, Enabled: change != "off").Shop);
        Assert.Equal(SnapshotAction.Keep, result.Action);
        Assert.Equal(wake, result.ShouldWake);
    }

    [Theory]
    [InlineData("loss", false)]
    [InlineData("battle", false)]
    [InlineData("spectating", false)]
    [InlineData("paused", false)]
    [InlineData("theme", false)]
    [InlineData("missing", false)]
    [InlineData("round", true)]
    [InlineData("match", true)]
    [InlineData("too-wide", true)]
    public void SnapshotDropsInvalidLayoutBeforeDecidingToWake(string change, bool wake)
    {
        var next = change switch
        {
            "loss" => default,
            "battle" => Shelf with { Round = new(6, 4) },
            "spectating" => new DualSourceFusion(ViewOwnership.Spectating, null, null),
            "missing" => Shelf with { Economy = null },
            "round" => Shelf with { Round = new(7, 3) },
            "match" => Shelf with { MatchGeneration = 2 },
            "too-wide" => Shelf with { Economy = Shelf.Economy! with { Level = 6 } },
            _ => Shelf
        };
        var result = PassiveShopPolicy.OnPassiveSnapshot(Shelf, next, Layout with { RightmostLeft = 1000 },
            change == "paused", change == "theme" ? GameShopTheme.Closure : Theme, new RecognitionArbitration(next).Shop);
        Assert.Equal(SnapshotAction.Close, result.Action);
        Assert.Equal(wake, result.ShouldWake);
    }

    [Fact]
    public void SnapshotReusesLayoutAndOnlyRebuildsChangedCards()
    {
        var money = Shelf with { Economy = Shelf.Economy! with { Money = 0 } };
        Assert.Equal(SnapshotAction.Keep, PassiveShopPolicy.OnPassiveSnapshot(Shelf, money, Layout, false, Theme,
            new RecognitionArbitration(money).Shop).Action);
        var next = WithSlots(new ShopSlot(0, 2, 162, false));
        var result = PassiveShopPolicy.OnPassiveSnapshot(money, next, Layout, false, Theme, new RecognitionArbitration(next).Shop);
        Assert.Equal(SnapshotAction.Takeover, result.Action);
        Assert.Same(Layout, result.Layout);
        Assert.False(result.ShouldWake);
        var item = Assert.Single(result.Items!);
        Assert.Equal("卡达", item.Name);
        Assert.Equal(2, item.Price);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(102)]
    public void LocateUsesLatestCardsOrClosesImmediately(byte phase)
    {
        var next = WithSlots(new ShopSlot(0, 2, 162, false)) with { Round = new(6, phase) };
        var view = new RecognitionArbitration(next);
        var open = PassiveShopPolicy.OnLocateCompleted(Shelf, view, Layout, null, Theme, Theme, true, false);
        Assert.Equal(LocateAction.Takeover, open.Action);
        Assert.Same(Layout, open.Layout);
        Assert.Equal("卡达", Assert.Single(open.Items!).Name);
        Assert.Equal(view.Shop, open.ShopDecision);
        Assert.False(open.ClearExisting);
        var closed = PassiveShopPolicy.OnLocateCompleted(Shelf, view, null, Layout, Theme, Theme, true, false);
        Assert.Equal(LocateAction.Close, closed.Action);
        Assert.Null(closed.Layout);
        Assert.Empty(closed.Items!);
        Assert.True(closed.ClearExisting);
        Assert.Equal(view.Shop, closed.ShopDecision);
    }

    [Theory]
    [InlineData("disconnected", false)]
    [InlineData("disconnected", true)]
    [InlineData("missing-economy", true)]
    [InlineData("economy-stale", true)]
    [InlineData("missing-diy", false)]
    [InlineData("duplicate-slot", true)]
    [InlineData("invalid-slot", true)]
    [InlineData("layout-mismatch", true)]
    public void LocateFallsBackOnlyForIncompleteEvidence(string reason, bool existing)
    {
        var current = reason switch
        {
            "disconnected" => default,
            "missing-economy" => Shelf with { Economy = null },
            "economy-stale" => Shelf with { Economy = null, EconomyStale = true },
            "missing-diy" => WithSlots(new ShopSlot(0, 1, 311, false)),
            "duplicate-slot" => WithSlots(new(0, 1, 38, false), new(0, 2, 38, false)),
            "invalid-slot" => WithSlots(new ShopSlot(6, 1, 38, false)),
            "layout-mismatch" => Shelf,
            _ => throw new ArgumentException(reason)
        };
        var located = reason == "layout-mismatch" ? Layout with { RightmostLeft = 100 } : Layout;
        var result = PassiveShopPolicy.OnLocateCompleted(Shelf, new(current), located, existing ? Layout : null,
            Theme, Theme, true, false);
        Assert.Equal(LocateAction.Fallback, result.Action);
        Assert.Equal(existing, result.ClearExisting);
        Assert.Null(result.Items);
        Assert.False(result.Rewake);
        if (reason != "disconnected") Assert.Equal(reason, result.ShopDecision?.Reason);
    }

    [Theory]
    [InlineData("lifecycle")]
    [InlineData("off")]
    [InlineData("ended")]
    [InlineData("match")]
    [InlineData("round")]
    [InlineData("missing-round")]
    [InlineData("battle")]
    [InlineData("settlement")]
    [InlineData("spectating")]
    [InlineData("visual-spectating")]
    public void DiscardTakesPriorityOverCloseAndVisualFallback(string change)
    {
        var current = change switch
        {
            "match" => Shelf with { MatchGeneration = 2 },
            "round" => Shelf with { Round = new(7, 3) },
            "missing-round" => Shelf with { Round = null },
            "battle" => Shelf with { Round = new(6, 4) },
            "settlement" => Shelf with { Round = new(6, 8) },
            "spectating" => new DualSourceFusion(ViewOwnership.Spectating, null, null),
            _ => Shelf
        };
        var view = new RecognitionArbitration(current, Enabled: change != "off", RunEnded: change == "ended",
            VisualSpectating: change == "visual-spectating");
        var result = PassiveShopPolicy.OnLocateCompleted(Shelf, view, null, Layout, Theme, Theme, change != "lifecycle", false);
        Assert.Equal(LocateAction.Discard, result.Action);
        Assert.True(result.ClearExisting);
        Assert.Null(result.Items);
        Assert.False(result.Rewake);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ChangedThemeRewakesOnlyWhileWatching(bool watching, bool existing)
    {
        var result = PassiveShopPolicy.OnLocateCompleted(Shelf, new(Shelf), Layout, existing ? Layout : null,
            Theme, GameShopTheme.Closure, true, watching);
        Assert.Equal(LocateAction.Discard, result.Action);
        Assert.True(result.ThemeChanged);
        Assert.Equal(watching, result.Rewake);
        Assert.Equal(existing, result.ClearExisting);
        Assert.Equal("theme-changed", PassiveShopPolicy.ThemeChange.Reason);
    }

    [Fact]
    public void NewThemeAlreadyLocatedReplacesOldLayoutWithoutAnotherWake()
    {
        var old = Layout with { Theme = GameShopTheme.Closure };
        var result = PassiveShopPolicy.OnLocateCompleted(Shelf, new(Shelf), Layout, old, Theme, Theme, true, true);
        Assert.Equal(LocateAction.Takeover, result.Action);
        Assert.Same(Layout, result.Layout);
        Assert.True(result.ThemeChanged);
        Assert.False(result.Rewake);
        Assert.Equal("passive-ready", result.ShopDecision?.Reason);
    }

    [Fact]
    public void ConfirmedClosureDoesNotReadNamesWhenEconomyWasLost()
    {
        var result = PassiveShopPolicy.OnLocateCompleted(Shelf, new(Shelf with { Economy = null }), null, Layout,
            Theme, Theme, true, false);
        Assert.Equal(LocateAction.Close, result.Action);
        Assert.Empty(result.Items!);
        Assert.True(result.ClearExisting);
    }

    [Theory]
    [InlineData("ready", true, true)]
    [InlineData("off", false, false)]
    [InlineData("capturing", false, true)]
    [InlineData("scanning", false, false)]
    [InlineData("manual", false, false)]
    [InlineData("no-layout", false, false)]
    [InlineData("mismatch", false, false)]
    [InlineData("expired", true, false)]
    [InlineData("new-button", true, false)]
    [InlineData("visible", true, false)]
    [InlineData("unknown", true, false)]
    public void ProbeChecksBeforeAndAfterCapture(string change, bool probe, bool close)
    {
        bool watch = change != "off", scanning = change == "scanning", manual = change == "manual";
        var layout = change == "no-layout" ? null : change == "mismatch" ? Layout with { Width = 1280 } : Layout;
        Assert.Equal(probe, PassiveShopPolicy.CanProbeClose(watch, change == "capturing", scanning, manual, layout, Layout));
        bool? visible = change == "unknown" ? null : change == "visible";
        var state = new PassiveShopPolicy.CloseProbe();
        var button = Button();
        CloseProbeAction Observe() => state.Observe(watch, scanning, manual, layout, button, change != "expired",
            change != "new-button", visible, 100);
        Assert.Equal(CloseProbeAction.Keep, Observe());
        Assert.Equal(close ? CloseProbeAction.Close : CloseProbeAction.Keep, Observe());
    }

    private static ShopReader.ShopButton Button()
    {
        using var image = new System.Drawing.Bitmap(10, 10);
        return new(Layout, new(0, 0, 10, 10), BmpPixels.TryRead(ImageBytes.Encode(image))!);
    }

    [Theory]
    [InlineData("visible")]
    [InlineData("unknown")]
    [InlineData("relocated")]
    [InlineData("new-button")]
    public void MissesMustBeConsecutiveForOneButton(string interruption)
    {
        var state = new PassiveShopPolicy.CloseProbe();
        var button = Button();
        CloseProbeAction Observe(bool? visible) => state.Observe(true, false, false, Layout, button, true, true, visible, 100);
        Assert.Equal(CloseProbeAction.Keep, Observe(false));
        if (interruption == "new-button") button = Button();
        else if (interruption == "relocated") Assert.False(state.OnLocated(Layout, 120));
        else Assert.Equal(CloseProbeAction.Keep, Observe(interruption == "visible" ? true : null));
        Assert.Equal(CloseProbeAction.Keep, Observe(false));
        Assert.Equal(CloseProbeAction.Close, Observe(false));
    }

    [Theory]
    [InlineData(2000, true, true)]
    [InlineData(2001, true, false)]
    [InlineData(200, false, false)]
    public void OnlyPromptContradictionSuspendsUntilCloseOrLayoutChange(int delay, bool same, bool suspend)
    {
        var state = new PassiveShopPolicy.CloseProbe();
        var button = Button();
        var resized = Layout with { Width = 1280 };
        CloseProbeAction Miss() => state.Observe(true, false, false, Layout, button, true, true, false, 300);
        Assert.Equal(CloseProbeAction.Keep, Miss());
        Assert.Equal(CloseProbeAction.Close, Miss());
        Assert.Equal(suspend, state.OnLocated(same ? Layout with { } : resized, 300 + delay));
        Assert.False(state.OnLocated(Layout, 4000));
        Assert.Equal(suspend, state.Suspended);
        Assert.Equal(CloseProbeAction.Keep, Miss());
        Assert.Equal(suspend ? CloseProbeAction.Keep : CloseProbeAction.Close, Miss());
        Assert.False(state.OnLocated(resized, 5000));
        Assert.False(state.Suspended);
    }

    [Theory]
    [InlineData("off", true)]
    [InlineData("ended", false)]
    [InlineData("expired", true)]
    [InlineData("battle", true)]
    [InlineData("settlement", false)]
    [InlineData("prepare", true)]
    [InlineData("prepare", false)]
    [InlineData("disconnected", false)]
    public void VisualPublishHonorsRunAndBypassesGraceForPassiveLayout(string state, bool existing)
    {
        var source = state switch
        {
            "battle" => Shelf with { Round = new(6, 4) },
            "settlement" => Shelf with { Round = new(6, 7) },
            "disconnected" => default,
            _ => Shelf
        };
        var view = new RecognitionArbitration(source, Enabled: state != "off", RunEnded: state == "ended");
        var expected = state is not ("prepare" or "disconnected") ? VisualPublishAction.Discard :
            existing ? VisualPublishAction.ClearPassiveAndPublish : VisualPublishAction.Stabilize;
        Assert.Equal(expected, PassiveShopPolicy.OnVisualPublish(view, state == "expired" ? 1 : 2, 2, existing ? Layout : null));
    }
}
