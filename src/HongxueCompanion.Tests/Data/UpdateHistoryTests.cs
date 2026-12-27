using HongxueCompanion.Core.Data;
using FluentAssertions;
using System.Text.Json;

namespace HongxueCompanion.Tests.Data;

public sealed class UpdateHistoryTests
{
    [Fact]
    public void BundledHistoryLooksUpTheRunningVersionInsteadOfAssumingTheFirstRow()
    {
        var entries = UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json"));
        var release = UpdateHistory.FindCurrent(entries, new Version(1, 13, 3, 0));
        Assert.Equal(new[] { "tracking:checklist", "tab:lineups", "history:matches" },
            release!.Highlights!.Select(item => item.TargetKey));
        Assert.Null(UpdateHistory.FindCurrent(entries, new Version(1, 0, 0))!.Highlights);
        Assert.Null(UpdateHistory.FindCurrent(entries, new Version(0, 0, 0)));
    }

    [Fact]
    public void SupportsEveryRouteAndInformationalItems()
    {
        var items = UpdateHighlightTargets.All.Select(key => new UpdateHighlight(key, key, "摘要", key, "路径"))
            .Append(new("info", "说明", "不可直达")).ToArray();
        Assert.Equal(items, LoadHighlights(items).Highlights);
    }

    [Theory]
    [InlineData(" ", "标题", "摘要", null)]
    [InlineData("valid", "", "摘要", null)]
    [InlineData("valid", "标题", null, null)]
    [InlineData("valid", "标题", "摘要", "settings:unknown")]
    [InlineData("valid", "标题", "摘要", " ")]
    [InlineData("duplicate", "标题", "摘要", "tab:tracking")]
    public void InvalidHighlightsAreRejected(string id, string title, string? summary, string? key)
    {
        Assert.Throws<InvalidDataException>(() => LoadHighlights(
            [new("duplicate", "标题", "摘要"), new(id, title, summary!, key)]));
    }

    private static UpdateHistoryEntry LoadHighlights(UpdateHighlight[] items)
    {
        var path = Path.GetTempFileName();
        try
        {
            var entry = new UpdateHistoryEntry("v2.0.0", new DateOnly(2026, 12, 27), "标题", "正文", items);
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { entry, entry with { Version = "v1.0.0" } }));
            return UpdateHistory.Load(path)[0];
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"Version\":\"bad\",\"PublishedDate\":\"2026-11-18\",\"Title\":\"x\",\"Content\":\"x\"}]")]
    public void InvalidHistoryCannotAppearAsAnEmptySuccess(string json)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            Action load = () => UpdateHistory.Load(path);
            load.Should().Throw<InvalidDataException>();
        }
        finally { File.Delete(path); }
    }
}
