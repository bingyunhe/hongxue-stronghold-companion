using System.Text.Json;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public class InlineDiffFormatterTests
{
    [Theory]
    [InlineData("遥", 2, "(3)(200%)(+25%)")]
    [InlineData("遥", 3, "(+40%)(缩短)(1.7)(4)(70%)")]
    [InlineData("歌蕾蒂娅", 3, "(100%)(中等力度)(中等力度)")]
    [InlineData("温蒂", 3, "(320%)(较大力)(6)")]
    [InlineData("卡涅利安", 2, "(较大幅度缩短)(+15%)(0.4)")]
    [InlineData("水月", 2, "(缩短)(+20%)(1)")]
    [InlineData("深靛", 2, "(一定程度缩短)(2.5)(15%)")]
    [InlineData("溯光星源", 2, "(130%)(中等力度)")]
    [InlineData("瑰盐", 2, "(缩短)(30%)")]
    [InlineData("异客", 2, "(+20%)(缩短)")]
    [InlineData("真理", 1, "(大幅度缩短)")]
    [InlineData("诗怀雅", 1, "(大幅度扩大)")]
    [InlineData("真言", 2, "(缩短)(210%)(以短暂间隔跳跃)(3)(110%)(15%)(附带)(20%)")]
    public void CatalogueSkillsKeepNormalBodyAndHighlightEveryChange(string name, int index, string highlights)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "data", "operator_details.json"));
        var details = JsonSerializer.Deserialize<Dictionary<string, OperatorDetails>>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var skill = details[name].Skills![index - 1];
        var result = InlineDiffFormatter.FormatRich(skill.Normal.Description, skill.Elite.Description);
        Assert.NotNull(result);
        Assert.Equal(name == "遥" && index == 2 ? "治疗目标数+1，浮光泡影的目标数+1" : null, result.Addition);
        Assert.Equal(skill.Normal.Description, string.Concat(result.Body.Where(p => !p.IsElite).Select(p => p.Text)));
        Assert.Equal(highlights, string.Concat(result.Body.Where(p => p.IsElite).Select(p => p.Text)));
    }

    [Theory]
    [InlineData("生命上限+10%", "生命上限+10%，每秒回复最大生命2%的生命", "每秒回复最大生命2%的生命")]
    [InlineData("攻击速度+6", "攻击速度+6。部署时获得护盾", "部署时获得护盾")]
    [InlineData("攻击速度+6。", "攻击速度+8。部署时获得护盾", "部署时获得护盾")]
    [InlineData("自身部署费用-1", "自身部署费用-1，所有初始部署费用不超过10的单位防御力提升6%", "所有初始部署费用不超过10的单位防御力提升6%")]
    [InlineData("攻击速度+6", "攻击速度+6，攻击时有15%的概率攻击力提升至150%", "攻击时有15%的概率攻击力提升至150%")]
    [InlineData("持续5秒", "攻击力+10%\n持续6秒", "攻击力+10%")]
    public void OnlySeparateIndependentClauses(string normal, string elite, string addition)
    {
        var result = InlineDiffFormatter.FormatRich(normal, elite);
        Assert.NotNull(result);
        Assert.Equal(addition, result.Addition);
        Assert.False(result.IsUnlock);
    }

    [Fact]
    public void UnlocksAndIncompatibleChangesRemainDistinct()
    {
        var unlock = InlineDiffFormatter.FormatRich("未解锁", "攻击范围扩大");
        Assert.NotNull(unlock);
        Assert.True(unlock.IsUnlock);
        Assert.Empty(unlock.Body);
        Assert.Equal("攻击范围扩大", unlock.Addition);
        Assert.Null(InlineDiffFormatter.FormatRich("攻击+10%", "获得护盾；防御+20%"));
        Assert.Null(InlineDiffFormatter.FormatRich("缩短", "扩大"));
        Assert.Null(InlineDiffFormatter.FormatRich("小力", "2"));
    }

    [Theory]
    [InlineData("获得一件乌萨斯呼吸器", "获得两件乌萨斯呼吸器", "获得一(两)件乌萨斯呼吸器", "(两)")]
    [InlineData("一定时间", "一定时间", "一定时间", "")]
    [InlineData("一定时间内获得二件", "一定时间内获得三件", "一定时间内获得二(三)件", "(三)")]
    [InlineData("持续九秒", "持续十秒", "持续九(十)秒", "(十)")]
    [InlineData("增加2层", "增加4层", "增加2(4)层", "(4)")]
    [InlineData("每1.5秒", "每0.75秒", "每1.5(0.75)秒", "(0.75)")]
    [InlineData("攻击力+100%", "攻击力+120%", "攻击力+100%(+120%)", "(+120%)")]
    [InlineData("防御力-20%", "防御力-30%", "防御力-20%(-30%)", "(-30%)")]
    [InlineData("消耗 24 · 持续 5 秒", "消耗 22 · 持续 5 秒", "消耗 24(22) · 持续 5 秒", "(22)")]
    [InlineData("+1，-2", "+3，-4", "+1(+3)，-2(-4)", "(+3)(-4)")]
    [InlineData("每次+10%", "每次+10%", "每次+10%", "")]
    public void OnlyChangedNumbersAreHighlighted(string normal, string elite, string expected, string highlight)
    {
        var parts = InlineDiffFormatter.Format(normal, elite);
        Assert.NotNull(parts);
        Assert.Equal(expected, string.Concat(parts.Select(p => p.Text)));
        Assert.Equal(highlight, string.Concat(parts.Where(p => p.IsElite).Select(p => p.Text)));
    }

    [Theory]
    [InlineData("获得一件", "获得多件")]
    [InlineData("获得一件", "获得2件")]
    [InlineData("获得十一件", "获得十二件")]
    [InlineData("消耗1点获得一件", "消耗2点获得两件")]
    [InlineData("<获得时>获得一件维式重锤，小概率获得特殊维式重锤", "<获得时>获得一件特殊维式重锤，小概率获得终极维式重锤")]
    [InlineData("攻击+10%", "防御+10%")]
    [InlineData("持续5秒", "持续5秒，最多3次")]
    [InlineData("增加2", "增加2%")]
    [InlineData("未解锁", "可以部署在远程位")]
    public void IncompatibleSentencesRequireSeparateLines(string normal, string elite)
        => Assert.Null(InlineDiffFormatter.Format(normal, elite));
}
