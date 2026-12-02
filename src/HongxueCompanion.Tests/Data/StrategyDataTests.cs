// Modified for ASP Assistant Arknights on 2026-11-10; see NOTICE.
using HongxueCompanion.Core.Data;
using FluentAssertions;

namespace HongxueCompanion.Tests.Data;

public class StrategyDataTests
{
    [Fact]
    public async Task CurrentSeason_LoadsStrategiesUnlockRequirementsAndPortraits()
    {
        var strategies = await new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation"))
            .LoadStrategiesAsync();
        strategies.Should().HaveCount(61).And.OnlyHaveUniqueItems(s => s.Id);
        strategies.Count(s => s.UnlockRequirement.Length == 0).Should().Be(16);
        var amiya = strategies.Single(s => s.Id == "band_amiya");
        amiya.Name.Should().Be("众志合一");
        amiya.Initiator.Should().Be("阿米娅");
        amiya.InitialHp.Should().Be(25);
        amiya.Description.Should().Contain("20%/30%/40%");
        amiya.UnlockRequirement.Should().BeEmpty();
        strategies.Single(s => s.Id == "band_upgrade").UnlockRequirement.Should().Be("通关任意模拟8次解锁");
        strategies.Single(s => s.Id == "band_pith").UnlockRequirement.Should().Contain("调和");
        strategies.Single(s => s.Id == "band_protect").InactiveModes.Should().Contain("mode_single_20");
        var encore = strategies.Single(s => s.Id == "band_bonus");
        encore.InitialHp.Should().Be(18);
        encore.Description.Should().Contain("获得1次额外的晋升奖励");
        strategies.Single(s => s.Id == "band_iberia").Description.Should()
            .StartWith("拖拽使用（消耗1）").And.EndWith("（每回合限2次）");
        strategies.Single(s => s.Id == "band_siracusa").Description.Should()
            .Contain("65%").And.Contain("(1.5+0.003×层数)秒").And.Contain("(1400+12×层数)点真实伤害");
        strategies.Single(s => s.Id == "band_kjerag2").Description.Should()
            .Contain("第4、7、10、13回合").And.Contain("<耶拉>").And.Contain("不眠雪山");
        strategies.Should().OnlyContain(s => !s.Description.Contains("<@") && !s.Description.Contains("\\n"));
        foreach (var strategy in strategies)
        {
            var portrait = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "data", strategy.IconPath));
            portrait.Take(8).Should().Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        }
    }
}
