using System.Text.Json;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed class SklandPublishDraftTests
{
    [Theory]
    [InlineData(true, "成型阵容")]
    [InlineData(false, "开局")]
    public void RejectsSameNameOnlyWithinThePublishedStage(bool final, string stage)
    {
        var lineup = new Lineup
        {
            EditorStages = [new() { Id = "early", Name = "开局", StartRound = 1, EndRound = 4 },
                new() { Id = "final", Name = "成型阵容", IsFinal = true }],
            EarlySlots = [new() { OperatorName = "慕斯" }],
            Slots = [new() { OperatorName = "慕斯" }]
        };
        Assert.Equal(2, SklandPublishDraft.FromLineup(lineup).Tabs.Length);
        var slots = final ? lineup.Slots : lineup.EarlySlots;
        slots.Add(new() { OperatorName = "慕斯", IsElite = true });
        var error = Assert.Throws<InvalidDataException>(() => SklandPublishDraft.FromLineup(lineup));
        Assert.Contains($"「{stage}」包含重复干员（慕斯）", error.Message);
        Assert.Contains("去重", error.Message);
        Assert.Equal(2, slots.Count);
    }

    [Fact]
    public void ExportsEditedSlotsRoundBoundariesEquipmentAndStrategyOrder()
    {
        var lineup = new Lineup
        {
            Name = "回合攻略",
            Strategies = [new() { StrategyId = "default" }, new() { StrategyId = "second", Tags = [StrategyTag.次选] },
                new() { StrategyId = "primary", Tags = [StrategyTag.阵容核心] }],
            EditorStages = [new() { Id = "early", Name = "开局", StartRound = 1, EndRound = 4, OperationIdea = "先存钱" },
                new() { Id = "final", Name = "成型阵容", IsFinal = true, RecommendedEquipments = ["装备甲"] }],
            EarlySlots = [new() { OperatorName = "角峰" }],
            Slots = [new() { OperatorName = "迷迭香", IsElite = true, Equipments = ["装备甲", "装备乙"] }]
        };
        var draft = SklandPublishDraft.FromLineup(lineup);
        Assert.Equal(new[] { "primary", "second", "default" }, draft.StrategyIds);
        Assert.Equal("先存钱", draft.Tabs[0].Notes);
        Assert.Equal(4, draft.Tabs[0].End);
        Assert.Equal("角峰", Assert.Single(draft.Tabs[0].Operators).Name);
        Assert.True(Assert.Single(draft.Tabs[1].Operators).Elite);
        Assert.Equal(new[] { "装备甲", "装备乙" }, draft.Tabs[1].Gear);
    }

    [Fact]
    public void MapsEveryStageAndRejectsUnknownOrAmbiguousSeasonResources()
    {
        var draft = new SklandPublishDraft("阵容", "单人", ["st"], [
            new("开局", false, 1, 4, [new("角峰", false, "", "")], [], "先存钱"),
            new("成型", true, null, null, [new("角峰", true, "skill", "mod")], ["装备"], "完成")]);
        const string json = """
            {"strategies":[{"strategyId":"st"}],"chars":[{"name":"角峰","charId":"op"}],"items":[{"name":"装备","itemId":"gear"}]}
            """;
        var body = JsonSerializer.SerializeToElement(draft.CreateBody(JsonSerializer.Deserialize<JsonElement>(json)));
        Assert.Equal("单人", body.GetProperty("applicableScope").GetString());
        Assert.Equal("st", body.GetProperty("strategyIds")[0].GetString());
        var tabs = body.GetProperty("tabs");
        Assert.Equal(2, tabs[0].GetProperty("tabType").GetInt32());
        Assert.Equal(1, tabs[0].GetProperty("startRound").GetInt32());
        Assert.Equal(4, tabs[0].GetProperty("endRound").GetInt32());
        Assert.Equal("先存钱", tabs[0].GetProperty("operationIdea").GetString());
        Assert.Equal(0, tabs[0].GetProperty("recChars")[0].GetProperty("mergeLevel").GetInt32());
        Assert.Equal(1, tabs[1].GetProperty("tabType").GetInt32());
        Assert.Equal("gear", tabs[1].GetProperty("recItems")[0].GetProperty("itemId").GetString());
        Assert.Equal("""{"charId":"op","mergeLevel":1,"skillId":"skill","moduleId":"mod"}""", tabs[1].GetProperty("recChars")[0].GetRawText());
        foreach (var invalid in new[] { "{}", json.Replace("st\"", "old\""), json.Replace("角峰", "旧名"), json.Replace("装备", "旧名"),
            json.Replace("\"chars\":[", "\"chars\":[{\"name\":\"角峰\",\"charId\":\"other\"},") })
            Assert.Contains("当前赛季", Assert.Throws<InvalidDataException>(() =>
                draft.CreateBody(JsonSerializer.Deserialize<JsonElement>(invalid))).Message);
    }

    [Fact]
    public void PreventsRepostingImportedGuidesAndPublishingUndatedRoundStages()
    {
        var lineup = new Lineup { Slots = [new() { OperatorName = "角峰" }], SklandGuide = new() };
        Assert.Throws<InvalidDataException>(() => SklandPublishDraft.FromLineup(lineup));
        lineup.SklandGuide = null;
        lineup.EarlySlots.Add(new() { OperatorName = "迷迭香" });
        Assert.Throws<InvalidDataException>(() => SklandPublishDraft.FromLineup(lineup));
    }
}
