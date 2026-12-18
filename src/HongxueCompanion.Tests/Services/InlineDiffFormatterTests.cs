using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public class InlineDiffFormatterTests
{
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
