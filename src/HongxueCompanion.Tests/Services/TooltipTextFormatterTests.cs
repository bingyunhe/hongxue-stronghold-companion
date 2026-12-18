using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public class TooltipTextFormatterTests
{
    [Theory]
    [InlineData("，")]
    [InlineData("；")]
    public void ExtractsOnlyCompleteRecipeSuffix(string separator)
    {
        var text = $"阻挡数+2{separator}若与“不退者之盾”同时持有则组合为“不退者卫护系统”";
        Assert.Equal(("阻挡数+2", "不退者之盾", "不退者卫护系统"), TooltipTextFormatter.ExtractRecipe(text));
        var other = text + "，此后仍可使用";
        Assert.Equal((other, null, null), TooltipTextFormatter.ExtractRecipe(other));
    }

    [Fact]
    public void StrategyPreservesFollowingConditionsAndItemDefinitions()
    {
        var blocks = TooltipTextFormatter.SplitStrategy("被动效果：购买3名\r\n<在场6名> 效果替换\n<在场9名> 额外效果");
        Assert.Equal(new StrategyEffect("被动效果", null, "购买3名", null), Assert.Single(blocks.Effects));
        Assert.Equal("在场6名", blocks.UpgradeCondition);
        Assert.Equal("效果替换\n<在场9名> 额外效果", blocks.UpgradeBody);
        const string item = "获得<信标>\n<信标>：装备时销毁";
        Assert.Equal(new StrategyEffect(null, null, item, null), Assert.Single(TooltipTextFormatter.SplitStrategy(item).Effects));
    }

    [Theory]
    [InlineData("若与“材料”同时持有则组合为“未完成")]
    [InlineData("第4回合解锁\n点击使用（消耗未知）：完整正文（每场限若干次）")]
    [InlineData("拖拽使用（消耗2）：")]
    [InlineData("效果未结束\n<在场3名>")]
    [InlineData("  原文（其它说明）\n<获得时>  ")]
    public void UnmatchedTextIsNeverTruncated(string text)
    {
        Assert.Equal(text, TooltipTextFormatter.ExtractRecipe(text).BodyText);
        Assert.Equal(text, Assert.Single(TooltipTextFormatter.SplitStrategy(text).Effects).Text);
        Assert.Equal(text, string.Concat(TooltipTextFormatter.Split(text).Select(s => s.Text)));
    }

    [Theory]
    [InlineData("法术大师A2")]
    [InlineData("S1")]
    [InlineData("S12")]
    public void CodesStayPlainAlongsideNumbers(string code)
    {
        var parts = TooltipTextFormatter.Split($"{code}获得2资金", bounty: true).ToArray();
        Assert.Equal(new TooltipSegment($"{code}获得", TooltipHighlight.None), parts[0]);
        Assert.Equal(new TooltipSegment("2资金", TooltipHighlight.Condition), parts[1]);
    }

    [Fact]
    public async Task AllStrategyDescriptionsRoundTripThroughTheirHeadings()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var strategies = await store.LoadStrategiesAsync();
        Assert.Equal(61, strategies.Count);
        var parsed = strategies.ToDictionary(s => s.Name, s => TooltipTextFormatter.SplitStrategy(s.Description));
        Assert.Equal("第4回合解锁", parsed["条文修正"].RunUnlock);
        Assert.Equal("调度中心等级达到4级解锁", parsed["猎人战法"].RunUnlock);
        Assert.Equal("消耗资金达到60时解锁", parsed["最佳品味"].RunUnlock);
        Assert.Equal(["被动效果", "点击使用"], parsed["精巧设计"].Effects.Select(e => e.Heading));
        Assert.Equal("1", parsed["猎人战法"].Effects.Single().Cost);
        var painting = Assert.Single(parsed["幻画为真"].Effects);
        Assert.Equal(("拖拽使用", "0", "每场模拟限1次"), (painting.Heading, painting.Cost, painting.Limit));
        Assert.Equal("每回合限1次", parsed["溃心领域"].Effects.Single().Limit);

        foreach (var strategy in strategies)
        {
            var blocks = parsed[strategy.Name];
            var lines = new List<string>();
            if (blocks.RunUnlock != null) lines.Add(blocks.RunUnlock);
            foreach (var effect in blocks.Effects)
            {
                Assert.True(effect.Heading is "被动效果" or "点击使用" or "拖拽使用", strategy.Name);
                var cost = effect.Cost == null ? "" : $"（消耗{effect.Cost}）";
                var text = effect.Text.ReplaceLineEndings("\n");
                if (effect.Limit != null)
                    text = text.Insert(text.Split('\n')[0].Length, $"（{effect.Limit}）");
                lines.Add($"{effect.Heading}{cost}：{text}");
            }
            if (blocks.UpgradeCondition != null)
                lines.Add($"<{blocks.UpgradeCondition}> {blocks.UpgradeBody}");
            Assert.Equal(strategy.Description.ReplaceLineEndings("\n"), string.Join("\n", lines).ReplaceLineEndings("\n"));
        }
    }

    [Fact]
    public void RewardPrefersAmountAndNeverUsesEnemyCount()
    {
        Assert.Equal(2, TooltipTextFormatter.BountyReward(2, "添加3只敌人"));
        Assert.Equal(12, TooltipTextFormatter.BountyReward(0, "添加3只敌人，获得12资金"));
        Assert.Null(TooltipTextFormatter.BountyReward(0, "添加1只源石虫，但不获得资金"));
    }

    [Fact]
    public void CovenantClausesKeepFormulasAndNotesIntact()
    {
        var clauses = TooltipTextFormatter.SplitClauses("【萨尔贡】+12（至多+300），持续(5+0.22×层数)秒；迟钝(20+0.025×层数)%（至多60%）；变为2倍，束缚1秒");
        Assert.Equal(3, clauses.Length);
        var parts = clauses.SelectMany(c => TooltipTextFormatter.Split(c)).ToArray();
        Assert.Equal(["(5+0.22×层数)", "(20+0.025×层数)%"], parts.Where(s => s.Highlight == TooltipHighlight.Formula).Select(s => s.Text));
        Assert.Equal(["（至多+300）", "（至多60%）"], parts.Where(s => s.Highlight == TooltipHighlight.Note).Select(s => s.Text));
        Assert.Equal(["【萨尔贡】", "+12", "2倍", "1秒"], parts.Where(s => s.Highlight == TooltipHighlight.Accent).Select(s => s.Text));
    }

    [Fact]
    public void TriggerTagsAreDistinctFromItemNames()
    {
        var parts = TooltipTextFormatter.Split("<获得时>获得<信标>，<进入休整期时>与<战斗开始时>、<战斗中>生效");
        Assert.Equal(["<获得时>", "<进入休整期时>", "<战斗开始时>", "<战斗中>"], parts.Where(s => s.IsTrigger).Select(s => s.Text));
    }

    [Fact]
    public void HighlightsRetainOriginalTextAndNoteScope()
    {
        const string text = "<获得时>【炎】+2，20%，+5%，1资金，2倍，装备时销毁（最高3次）";
        var segments = TooltipTextFormatter.Split(text).ToArray();
        Assert.Equal(text, string.Concat(segments.Select(s => s.Text)));
        Assert.Equal(7, segments.Count(s => s.Highlight == TooltipHighlight.Accent));
        Assert.Equal("装备时销毁", Assert.Single(segments, s => s.Highlight == TooltipHighlight.Danger).Text);
        Assert.Equal("（最高3次）", Assert.Single(segments, s => s.Highlight == TooltipHighlight.Note).Text);
    }
}
