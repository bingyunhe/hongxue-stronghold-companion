using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;
using FluentAssertions;

namespace HongxueCompanion.Tests.ViewModels;

public class BossHpTests
{
    [Theory]
    [InlineData("标准模拟", 1)]
    [InlineData("险境模拟", 1)]
    [InlineData("绝境模拟", 1)]
    [InlineData("终极模拟", 1)]
    [InlineData("极速模拟", 1)]
    [InlineData("规程等级 7", 1)]
    [InlineData("规程等级 1-4", 4)]
    [InlineData("规程等级 5-8", 4)]
    [InlineData("规程等级 9-14", 6)]
    [InlineData("规程等级 15-20", 6)]
    public void HistoryStartsWithOnlyTheMatchingHealthCells(string difficulty, int count)
    {
        var health = new BossHealthViewModel();
        health.SetHealthLevels([.. Enumerable.Range(1, 20).Select(i => new BossHpLevel { Name = $"规程等级{i}", Group = "single" }),
            new() { Name = "极速模拟", Group = "single" },
            .. SklandSeasonStatistics.Multi.Select(name => new BossHpLevel { Name = name, Group = "multi" })]);
        health.SelectHistoryDifficulty(difficulty);
        Assert.False(health.OtherBossHpExpanded);
        Assert.Equal(count, health.HistoryBossHp.Count);
        var expected = difficulty.Replace(" ", "").Split('-');
        Assert.Equal(expected[0], health.HistoryBossHp[0].Name);
        Assert.Equal(expected.Length == 1 ? expected[0] : "规程等级" + expected[1], health.HistoryBossHp[^1].Name);
        Assert.Equal(25 - count, health.OtherBossHpSingle.Concat(health.OtherBossHpMulti).Count());
    }

    [Fact]
    public void ShopModeAndOpeningDifficultyUseTheSameHpSelection()
    {
        var vm = new EnemyViewModel();
        var boss = new BossInfo
        {
            Hp = [new() { Name = "规程等级7", Group = "single", Hp = 400000 },
                  new() { Name = "极速模拟", Group = "single", Hp = 100000 },
                  new() { Name = "标准模拟", Group = "multi", Hp = 200000 }]
        };
        vm.Update(new("假想敌：胄", [], []), boss, []);
        vm.CurrentMode = "规程等级7";
        vm.RegulationLevel.Should().Be(7);
        vm.HasCurrentBossHp.Should().BeTrue();
        vm.OtherBossHpSingle.Select(cell => cell.Name).Should().Equal("极速模拟");
        vm.OtherBossHpExpanded = true;
        vm.CurrentMode = "规程等级7";
        vm.OtherBossHpExpanded.Should().BeTrue();
        vm.CurrentMode = "标准模拟";
        vm.RegulationLevel.Should().BeNull();
        vm.CurrentBossHp!.Hp.Should().Be("20 万");
        vm.OtherBossHpExpanded.Should().BeFalse();
        vm.OtherBossHpMulti.Should().BeEmpty();
        vm.BossHpMulti.Single().IsCurrent.Should().BeTrue();
        vm.Update(new("假想敌：胄", [], []), boss, []);
        vm.CurrentMode.Should().Be("标准模拟");
        vm.BossHpMulti.Single().IsCurrent.Should().BeTrue();
        vm.CurrentMode = "极速模拟";
        vm.CurrentBossHp!.Hp.Should().Be("10 万");
        vm.OtherBossHpExpanded.Should().BeFalse();
        vm.RegulationLevel = 7;
        vm.CurrentMode.Should().Be("规程等级7");
        vm.CurrentBossHp!.Hp.Should().Be("40 万");
        vm.RegulationLevel = null;
        vm.CurrentMode.Should().BeNull();
        vm.BossHpMulti.Single().IsCurrent.Should().BeFalse();
    }

    [Fact]
    public void RecognizedDifficultyShowsItsHpAndCollapsesOnlyTheOtherLevels()
    {
        var vm = new EnemyViewModel { RegulationLevel = 7 };
        var boss = new BossInfo
        {
            Hp = [new() { Name = "规程等级7", Group = "single", Hp = 400000, HiddenHp = 800000 },
                  new() { Name = "规程等级8", Group = "single", Hp = 500000 }]
        };
        vm.Update(new("假想敌：胄", ["特训敌人·元素"], []), boss, [new()]);
        vm.CurrentBossHp.Should().Be(new BossHpCell("7", "规程等级7", "40 万", "80 万", true));
        vm.OtherBossHpExpanded.Should().BeFalse();
        vm.OtherBossHpSingle.Select(cell => cell.Label).Should().Equal("8");
        vm.OtherBossHpExpanded = true;
        vm.RegulationLevel = 8;
        vm.CurrentBossHp!.Hp.Should().Be("50 万");
        vm.OtherBossHpExpanded.Should().BeFalse();
        vm.OtherBossHpSingle.Select(cell => cell.Label).Should().Equal("7");
        vm.RegulationLevel = null;
        vm.HasCurrentBossHp.Should().BeFalse();
        vm.OtherBossHpExpanded.Should().BeTrue();
        vm.OtherBossHpSingle.Should().HaveCount(2);
    }

    [Fact]
    public void ManualDifficultyReplacesTheCurrentLevelAndIncompleteEnemyRetryKeepsIt()
    {
        var vm = new EnemyViewModel { RegulationLevel = 8 };
        var boss = new BossInfo { Hp = [new() { Name = "规程等级7", Group = "single", Hp = 400000 }] };
        vm.Update(new("假想敌：胄", ["特训敌人·元素"], []) { RegulationLevel = 7 }, boss, [new()]);
        vm.RegulationLevel.Should().Be(7);
        vm.HasCurrentBossHp.Should().BeTrue();
        vm.Update(new("", [], []), null, []);
        vm.CurrentBossHp!.Hp.Should().Be("40 万");
        vm.RegulationLevel.Should().Be(7);
        vm.Update(new("假想敌：胄", ["特训敌人·元素"], []), boss, [new()]);
        vm.HasCurrentBossHp.Should().BeTrue("a missed difficulty label must keep this run's confirmed level");
    }

    [Fact]
    public void MissingHpForTheDetectedLevelKeepsTheFullTableOpen()
    {
        var vm = new EnemyViewModel();
        vm.Update(new("假想敌：胄", [], []) { RegulationLevel = 7 },
            new() { Hp = [new() { Name = "规程等级1", Group = "single", Hp = 100000 }] }, []);
        vm.HasCurrentBossHp.Should().BeFalse();
        vm.OtherBossHpExpanded.Should().BeTrue();
        vm.OtherBossHpSingle.Should().ContainSingle();
    }

    [Theory]
    [InlineData(283680, "28.4 万")]
    [InlineData(1182000, "118 万")]
    [InlineData(100000, "10 万")]
    [InlineData(9500, "9500")]
    public void HpIsShownInTenThousands(long hp, string text) => BossHpCell.FormatHp(hp).Should().Be(text);

    [Theory]
    [InlineData("规程等级12", "12")]
    [InlineData("极速模拟", "极速")]
    [InlineData("绝境模拟", "绝境")]
    public void LabelsAreShortened(string name, string label) => BossHpCell.ShortLabel(name).Should().Be(label);

    [Fact]
    public async Task EveryBossHasEachDifficulty_AndHiddenFormsCarryTheirOwnHp()
    {
        var bosses = new BossDataService();
        await bosses.LoadAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"));
        var stmk = bosses.Lookup("假想敌：胄")!;
        stmk.Hp.Should().HaveCount(25);
        stmk.Hp.Count(l => l.Group == "single").Should().Be(21);
        stmk.Hp.Should().Contain(l => l.Mode == "mode_single_1" && l.Hp == 312048 && l.HiddenHp == 517104);
        stmk.Hp.Select(l => l.Name).Should().StartWith(["极速模拟", "规程等级1"]);
        stmk.Hp.TakeLast(4).Select(l => l.Name).Should().Equal("标准模拟", "险境模拟", "绝境模拟", "终极模拟");
    }

    [Fact]
    public async Task AllBossFormsAndDifficultiesHaveConsistentPanels()
    {
        var catalogue = new BossDataService();
        await catalogue.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data"));
        Assert.Equal(10, catalogue.Bosses.Count);
        Assert.Equal(6, catalogue.Bosses.Count(b => b.HiddenStats != null));
        foreach (var boss in catalogue.Bosses)
        {
            var panel = new BossPanel(boss);
            Assert.NotNull(boss.Stats);
            Assert.Equal(boss.Name.StartsWith("假想敌："), boss.HiddenStats != null);
            Assert.Equal(boss.HiddenStats != null, panel.HiddenAbilities.Count > 0);
            Assert.Equal(6, panel.Cells.Count);
            Assert.Equal(25, boss.Hp.Count);
            foreach (var stats in new[] { boss.Stats, boss.HiddenStats }.OfType<BossStats>())
            {
                Assert.True(stats.Atk > 0 && stats.Def > 0 && stats.BaseAttackTime > 0 && stats.MassLevel > 0);
                Assert.Equal(stats.EffectiveControls.Distinct(), stats.EffectiveControls);
                Assert.All(stats.EffectiveControls, name => Assert.Contains(name,
                    new[] { "沉默", "眩晕", "冻结", "浮空", "睡眠", "惊吓", "恐惧", "麻痹", "吸引" }));
            }
            var health = new BossHealthViewModel();
            health.SetBoss(boss);
            foreach (var level in boss.Hp)
            {
                health.CurrentMode = level.Name;
                Assert.Equal(BossHpCell.From(level) with { IsCurrent = true }, health.CurrentBossHp);
                Assert.False(health.OtherBossHpExpanded);
                var others = health.OtherBossHpSingle.Concat(health.OtherBossHpMulti).ToList();
                Assert.Equal(24, others.Count);
                Assert.DoesNotContain(others, cell => cell.Name == level.Name || cell.IsCurrent);
            }
        }
        var armor = catalogue.Lookup("假想敌：胄")!;
        Assert.Equal(new BossStats(650, 1000, 25, 4, .1, 8, 10, 0, 0, 0, armor.Stats!.EffectiveControls), armor.Stats);
        Assert.Equal(new[] { "惊吓", "麻痹" }, armor.Stats.EffectiveControls);
        Assert.Equal(armor.Stats.EffectiveControls, armor.HiddenStats!.EffectiveControls);
        Assert.Equal((750, 1200, 30d), (armor.HiddenStats.Atk, armor.HiddenStats.Def, armor.HiddenStats.MagicResistance));
        var blocks = new BossPanel(armor);
        Assert.Equal(new BossStatCell("攻击力", "650", " (750)"), blocks.Cells[0]);
        Assert.Null(blocks.Cells[3].Comparison);
        Assert.Equal(4, blocks.NormalAbilities.Count);
        Assert.Equal("【灭顶之灾】", blocks.NormalAbilities[1].SkillName);
        Assert.Contains("<晕眩>", blocks.NormalAbilities[1].Body);
        Assert.Equal(3, blocks.HiddenAbilities.Count);
        Assert.Equal("【旧日的剑与锤】", blocks.HiddenAbilities[0].SkillName);
        Assert.Null(blocks.HiddenAbilities[1].SkillName);
        Assert.Empty(new BossPanel(new BossInfo()).Cells);
        armor.HiddenStats = armor.HiddenStats with { HpRecoveryPerSec = 5, ElementalResistance = 7, ElementalDamageResistance = 9 };
        Assert.Equal(new[] { " (7)", " (9)", " (5/秒)" }, new BossPanel(armor).Cells.Skip(6).Select(cell => cell.Comparison));
    }

    [Fact]
    public void UpdateSplitsSingleAndMultiAndClearResets()
    {
        var boss = new BossInfo
        {
            Name = "假想敌：胄",
            Hp =
            [
                new() { Mode = "mode_single_1", Name = "规程等级1", Group = "single", Hp = 283680, HiddenHp = 492480 },
                new() { Mode = "mode_multi_funny", Name = "标准模拟", Group = "multi", Hp = 283680 },
            ],
        };
        var vm = new EnemyViewModel();
        vm.Update(new("假想敌：胄", [], []), boss, []);
        vm.BossHpSingle.Should().ContainSingle().Which.Should().Be(new BossHpCell("1", "规程等级1", "28.4 万", "49.2 万"));
        vm.BossHpMulti.Should().ContainSingle().Which.Label.Should().Be("标准");
        vm.BossHasHiddenForm.Should().BeTrue();
        vm.CurrentMode = "规程等级1";
        vm.BossHpSingle.Single().IsCurrent.Should().BeTrue();
        vm.BossHpMulti.Single().IsCurrent.Should().BeFalse();
        vm.Clear();
        vm.BossHpSingle.Should().BeEmpty();
        vm.BossHasHiddenForm.Should().BeFalse();
    }
}
