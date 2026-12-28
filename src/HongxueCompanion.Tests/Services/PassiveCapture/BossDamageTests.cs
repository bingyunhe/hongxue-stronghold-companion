using System.Text.Json;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Tests.Services.PassiveCapture;

public class BossDamageTests
{
    private static readonly BossCombat Sample = new(14, 10000, 3000, false,
        [new(1999, 2001, 20, false), new(null, 3100, 0, false), new(null, 0, 20, false), default],
        [new(42, 1000), new(65535, 90), new(300, 710)],
        [new(2, 42, 2200), new(1, 43, 1200), new(3, 10, 800)]);

    [Fact]
    public void SeatsStaySeparateAndServerMilestonesAndFloatRoundingArePreserved()
    {
        var report = BossDamageReport.Create(Sample, 1, "标准模拟", "首领", [new(0, 1)],
            [new(22, 0x20004), new(13, -1)], null)!;
        Assert.False(report.Solo);
        Assert.Equal(19, BossDamageReport.Percent(1999, 10000));
        Assert.Equal(29, BossDamageReport.Percent(29, 100));
        Assert.Equal(1999, report.Own.Damage);
        Assert.Equal("20%", report.OwnShare);
        Assert.Equal(3100, report.Seats[1].Damage);
        Assert.Equal(2000, report.Seats[2].Damage);
        Assert.Null(report.Seats[3].Damage);
        Assert.Equal(7000, report.Dealt);
        Assert.Equal("余 30%", report.Remaining);
        var same = report.Units.Where(u => u.Name == "黍").ToArray();
        Assert.Equal([2, 1], same.Select(u => (int)u.Seat));
        Assert.Equal([2200, 1200], same.Select(u => u.Damage));
        Assert.Equal(2, same[1].TopRank);
        Assert.True(same[1].IsElite);
        Assert.Contains(report.Units, u => u.IsEnvironment && u.Name == "场地/策略");
        Assert.Contains(report.Units, u => u.Name == "Misery(卫戍协议)" && u.IsElite);
        Assert.Equal(0, report.Units[^1].Damage);
        Assert.Equal("Top2 · R14 黍 12% · 我方 20% · 余 30%", report.Highlight());
        Assert.Null((report with { Units = [same[0]] }).Highlight());
        Assert.True(report.Valid(14));
        Assert.False((report with { Units = [same[0] with { IsSelf = true }] }).Valid(14));
        Assert.False((report with { Seats = [] }).Valid(14));
        Assert.False(report.Valid(15));
    }

    [Theory]
    [InlineData(14, false, "R14 余 30% · 黍 12% · Misery(卫戍协议) 7%")]
    [InlineData(14, true, "R14 · 黍 12% · Misery(卫戍协议) 7%")]
    [InlineData(15, false, "隐秘 余 30% · 黍 12% · Misery(卫戍协议) 7%")]
    [InlineData(15, true, "隐秘 · 黍 12% · Misery(卫戍协议) 7%")]
    public void SoloHighlight(byte round, bool kill, string expected)
    {
        var c = Sample with { Round = round, Defeated = kill, BossRemainHp = kill ? 0 : 3000 };
        var report = BossDamageReport.Create(c, 1, "规程等级3", null, [new(0, 1)], [], null)!;
        Assert.True(report.Solo);
        Assert.Single(report.Seats);
        Assert.All(report.Units, u => Assert.True(u.IsSelf));
        Assert.Equal(expected, report.Highlight());
        if (kill) Assert.Equal(10000, report.Dealt);
    }

    [Fact]
    public void HighlightsPreferTheLatestEligibleRoundAndHideEmptyRuns()
    {
        var r14 = new RunRound { Round = 14 };
        var r15 = new RunRound { Round = 15 };
        var run = new RunTimeline(Guid.NewGuid(), default, default, "", "", "", [r14, r15]);
        Assert.Null(BossDamageReport.HighlightFor(run));
        foreach (string mode in new[] { "标准模拟", "规程等级3" })
        {
            r15.BossDamage = null;
            r14.BossDamage = BossDamageReport.Create(Sample, 1, mode, "首领", [], [], null)!;
            Assert.StartsWith(r14.BossDamage.Solo ? "R14 余" : "Top2 · R14", BossDamageReport.HighlightFor(run));
            r14.BossDamage = r14.BossDamage.Killed();
            r15.BossDamage = r14.BossDamage with { Round = 15, RemainHp = 3000, Defeated = false };
            Assert.Contains("余 30%", BossDamageReport.HighlightFor(run));
            r15.BossDamage = r15.BossDamage.Killed();
            Assert.StartsWith(r14.BossDamage.Solo ? "隐秘 · " : "Top2 · R15", BossDamageReport.HighlightFor(run));
            if (r14.BossDamage.Solo) continue;
            r15.BossDamage = r15.BossDamage with { Units = [.. r15.BossDamage.Units.Where(u => !u.IsSelf)] };
            Assert.StartsWith("Top2 · R14", BossDamageReport.HighlightFor(run));
            r14.BossDamage = null;
            Assert.Null(BossDamageReport.HighlightFor(run));
        }
    }

    [Fact]
    public void OrdinaryCombatCannotStartAReportFromUplinkAlone()
    {
        var open = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1, Mode: 5,
            Round: new(8, 4), Diy: [], Bans: []);
        var state = new PassiveMatchSnapshot().Apply(new(1, 1, 1, open));
        var hit = new CaptureEvent(EventKind.BossCombat, Seat: 1, View: ViewOwnership.Own,
            Combat: Sample with { Round = 8, BossMaxHp = null, BossRemainHp = null });
        Assert.Empty(state.Apply(new(1, 2, 2, hit)).BossDamage);
    }

    [Theory]
    [InlineData(FieldSide.Left)]
    [InlineData(FieldSide.Right)]
    [InlineData(null)]
    public void BossSideLocksWithThePersonalFormation(FieldSide? known)
    {
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()))
        {
            ReadBossSide = _ => BoardSide.Right
        };
        var frame = new Envelope(1, 1, 1000, new(EventKind.Opening, Seat: 1, View: ViewOwnership.Own,
            Mode: 2, Stage: 0, Round: new(14, 6, known), Bans: [], Diy: []));
        var state = new PassiveMatchSnapshot().Apply(frame);
        var now = DateTimeOffset.Now;
        recorder.Observe(frame, state, now);
        var draft = recorder.Draft(now)!;
        Assert.True(draft.Valid());
        var row = JsonSerializer.Deserialize<RunRound>(JsonSerializer.Serialize(draft.Rounds[^1]))!;
        Assert.Equal(known == FieldSide.Left ? BoardSide.Left :
            BoardSide.Right, row.BossSide);
        Assert.True(LocalRunTimelineStore.ValidDetails(row));
        row.BossSide = (BoardSide)9;
        Assert.False(LocalRunTimelineStore.ValidDetails(row));
        var legacy = JsonSerializer.Serialize(draft.Rounds[0]);
        Assert.DoesNotContain("BossSide", legacy);
        Assert.Null(JsonSerializer.Deserialize<RunRound>(legacy)!.BossSide);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void TimelinePreservesBothRoundsIncludingAnUnfinishedHiddenBoss(byte ending)
    {
        var state = new PassiveMatchSnapshot();
        var recorder = new PassiveRunTimelineRecorder(new(new Dictionary<string, RunEffect>()));
        var now = DateTimeOffset.Now;
        RunTimeline? Step(CaptureEvent e)
        {
            long n = state.BattleSequence + 1;
            var frame = new Envelope(1, n, n * 1000, e);
            state = state.Apply(frame);
            return recorder.Observe(frame, state, now.AddSeconds(n));
        }
        var initial = new CaptureEvent(EventKind.Opening, View: ViewOwnership.Own, Seat: 1, Round: new(13, 4),
            Bans: [], Mode: 2, Boss: 3, HiddenBoss: 4, Diy: [new(0, 1)]);
        Step(initial);
        Assert.Empty(state.BossDamage);
        var scene = new CaptureEvent(EventKind.Scene, View: ViewOwnership.Own, Seat: 1, Round: new(14, 6));
        Step(scene);
        Step(new(EventKind.BossCombat, View: ViewOwnership.Own, Seat: 1, Combat: Sample));
        Assert.True(recorder.Checkpoint);
        Assert.False(state.BossDamage[14].Defeated);
        Step(scene with { Round = new(15, 3), DefeatedMask = 1 });
        Assert.True(state.BossDamage[14].Defeated);
        Assert.False(state.BossDamage.ContainsKey(15));
        Step(scene with { Round = new(15, 104), Combat = Sample with { Round = 15 } });
        var run = Step(scene with { Round = new(15, ending), DefeatedMask = 1,
            Combat = Sample with { Round = 15, BossRemainHp = 1900 } })!;
        var json = JsonSerializer.Serialize(run);
        var copy = JsonSerializer.Deserialize<RunTimeline>(json)!;
        Assert.All(copy.Rounds, r => Assert.True(LocalRunTimelineStore.ValidDetails(r)));
        Assert.Equal("盐风主教昆图斯", copy.Rounds[13].BossDamage!.BossName);
        Assert.Equal(0, copy.Rounds[13].BossDamage!.RemainHp);
        Assert.Equal(1900, copy.Rounds[14].BossDamage!.RemainHp);
        Assert.False(copy.Rounds[14].BossDamage!.Defeated);
        var old = JsonSerializer.Serialize(copy.Rounds[12]);
        Assert.DoesNotContain("BossDamage", old);
        Assert.True(LocalRunTimelineStore.ValidDetails(JsonSerializer.Deserialize<RunRound>(old)!));
        Step(initial);
        Assert.Empty(state.BossDamage);
    }
}
