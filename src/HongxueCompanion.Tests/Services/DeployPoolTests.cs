using FluentAssertions;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Tests.Services;

public class DeployPoolTests
{
    [Fact]
    public void ExtensionFiltersBansUntilOwnedAndDropsThemOnSale()
    {
        var operators = new[] { "折光", "艾雅法拉", "薇薇安娜", "纯烬艾雅法拉" }
            .ToDictionary(name => name, name => new Operator { Name = name, Tier = 5, CoreCovenants = ["莱塔尼亚"] });
        TrackingEntry[] tracked = [new() { Type = TrackingType.Operator, Name = "折光" }];
        var state = new DeployPoolState { Owned = ["纯烬艾雅法拉"] };
        HashSet<string> banned = ["折光", "薇薇安娜", "纯烬艾雅法拉"];
        var groups = DeployPoolBuilder.Build(tracked, operators, state, banned);
        groups.Single(g => g.Kind == DeployPoolGroupKind.Final).Items.Single().Name.Should().Be("折光");
        var extension = groups.Single(g => g.Kind == DeployPoolGroupKind.Extension);
        extension.Items.Select(i => i.Name).Should().BeEquivalentTo("艾雅法拉", "纯烬艾雅法拉");
        extension.Items.Single(i => i.Owned).Name.Should().Be("纯烬艾雅法拉");
        state.SetCount("纯烬艾雅法拉", 0);
        DeployPoolBuilder.Build(tracked, operators, state, banned).Single(g => g.Kind == DeployPoolGroupKind.Extension)
            .Items.Single().Name.Should().Be("艾雅法拉");
        DeployPoolBuilder.Build(tracked, operators, state).Single(g => g.Kind == DeployPoolGroupKind.Extension)
            .Items.Should().HaveCount(3);
    }
}
