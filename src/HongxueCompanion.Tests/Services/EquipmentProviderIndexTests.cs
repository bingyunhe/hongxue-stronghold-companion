using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public class EquipmentProviderIndexTests
{
    [Fact]
    public async Task LoadedTraitsIdentifyAllProvidersOnce()
    {
        var store = new JsonDataStore(Path.Combine(AppContext.BaseDirectory, "data"));
        var ops = await store.LoadOperatorsAsync();
        ops.AddRange(await store.LoadCustomOperatorsAsync());
        var (items, _) = await store.LoadEquipmentAsync();
        var index = new EquipmentProviderIndex(ops, items);
        string[] expected =
        [
            "车尔尼-莱塔尼亚小鼓", "卡涅利安-迅捷作战粮", "耶拉-谢拉格不融冰", "承曦格雷伊-随身身份牌",
            "承曦格雷伊-灵巧涡轮手套", "承曦格雷伊-精准狙击镜", "乌有-盟约之币", "凯瑟琳-维式重锤",
            "凯瑟琳-终极维式重锤", "异客-盟约之币", "异客-萨尔贡浓茶", "异客-拟态物质",
            "奥尔佳-乌萨斯呼吸器", "缪尔赛思-变形同构体", "诗怀雅-盟约之币"
        ];
        var actual = items.SelectMany(item => index[item.Name].Select(p => $"{p.OperatorName}-{item.Name}"));
        Assert.Equal(expected.Order(), actual.Order());
        var hammer = Assert.Single(index["终极维式重锤"]);
        Assert.True(hammer.IsEliteOnly);
        Assert.Equal(ops.Single(op => op.Name == "凯瑟琳").IconPath, hammer.IconPath);
        Assert.False(Assert.Single(index["维式重锤"]).IsEliteOnly);
    }

    [Theory]
    [InlineData("“短名”")]
    [InlineData("<短名>")]
    [InlineData("「短名」")]
    [InlineData("【短名】")]
    public void ShortNamesRequireQuotes(string text)
    {
        var op = new Operator { Name = "自选", IsCustom = true };
        op.Normal.Traits.Add(new() { TraitDescription = "短名字" });
        op.Elite.Traits.Add(new() { TraitDescription = text });
        var index = new EquipmentProviderIndex([op], [new() { Name = "短名" }]);
        Assert.True(Assert.Single(index["短名"]).IsEliteOnly);
    }
}
