using System.Text.Json.Nodes;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Tests.Data;

namespace HongxueCompanion.Tests.Services;

[Collection("Application logging")]
public sealed class VersionChangesTests : IDisposable
{
    private const string FileName = "version_changes.json";
    private const string App = "1.13.3";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("hxc-version-");
    private string Stage => Path.Combine(_root.FullName, "stage");
    private HotDataStore Store => new(DataAssetResolver.Builtin.BuiltinDirectory, _root.FullName);

    [Theory]
    [InlineData("V3_1", "协议开放")]
    [InlineData("V3_1_1", "1.0.1")]
    [InlineData("V3_1_1@2026-12-23", "1.0.1（12-23 热修）")]
    [InlineData("V3_1_2", "1.0.2")]
    [InlineData("V3_2", "V3.2")]
    [InlineData("V3_2_1", "V3.2.1")]
    [InlineData("V3_2_1@2026-12-23#2", "V3.2.1（12-23 热修#2）")]
    public void DisplayNamePreservesArchiveKey(string id, string expected)
    {
        var start = DateTimeOffset.Parse("2026-12-23T00:00:00+08:00").ToUnixTimeSeconds();
        var version = new GameVersion(id, start, false, new Dictionary<string, int>(), [], "", []);
        Assert.Equal(expected, version.DisplayName);
        Assert.DoesNotContain('_', version.DisplayName);
        Assert.Equal(id, version.Id);
    }

    private DataManifest Delta(Action<JsonArray> edit)
    {
        var json = JsonNode.Parse(File.ReadAllBytes(DataAssetResolver.Builtin.RequirePath(FileName)))!;
        edit(json["versions"]!.AsArray());
        Directory.CreateDirectory(Stage);
        File.WriteAllText(Path.Combine(Stage, FileName), json.ToJsonString());
        return new(1, "2099.1.1.1", App, [HotDataAndSnapshotTests.Asset(Stage, FileName)], []);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("order")]
    [InlineData("duplicate")]
    [InlineData("baseline")]
    [InlineData("category")]
    [InlineData("path")]
    [InlineData("icon")]
    [InlineData("enemy")]
    [InlineData("state")]
    [InlineData("percent")]
    [InlineData("multiplier")]
    [InlineData("abyssMultiplier")]
    [InlineData("hotfix")]
    public async Task RejectsBadTimeline(string defect)
    {
        var manifest = Delta(versions =>
        {
            var patch = versions[1]!;
            var row = patch["changes"]![0]!;
            switch (defect)
            {
                case "empty": versions.Clear(); break;
                case "order": patch["startTime"] = 1; break;
                case "duplicate": patch["id"] = "V3_1"; break;
                case "baseline": patch["baseline"] = true; break;
                case "category": row["category"] = "未知"; break;
                case "path": row["iconPath"] = "icons/../icon.png"; break;
                case "icon": row["iconPath"] = "icons/missing.png"; break;
                case "enemy": row["name"] = "enemy_unknown"; break;
                case "state": row["change"] = "移除"; break;
                case "hotfix": versions[2]!["id"] = "V3_1_1@2026-12-24"; break;
                case "multiplier":
                case "abyssMultiplier": patch["changes"]!.AsArray().First(r => r!["category"]!.ToString() == "首领")![defect] = 9; break;
                case "percent": patch["changes"]!.AsArray().First(r => r!["category"]!.ToString() == "首领")!["percent"]!["mode_single_8"] = -999; break;
            }
        });
        var store = Store;
        await Assert.ThrowsAsync<InvalidDataException>(() => store.StageAndActivate(Stage, manifest, App,
            r => GameDataSnapshot.LoadAsync(r)));
        Assert.True(store.IsBadVersion(manifest.DataVersion));
    }

    [Fact]
    public async Task InvalidActivePackageFallsBackToBaseline()
    {
        var store = Store;
        var delta = Delta(versions => versions.Clear());
        await store.StageAndActivate(Stage, delta, App, Task.FromResult);
        var snapshot = await store.LoadAtStartupAsync(App, r => GameDataSnapshot.LoadAsync(r));
        Assert.True(store.FellBackAtStartup);
        Assert.False(snapshot.IsHotDataActive);
        Assert.True(snapshot.VersionChanges[0].Baseline);
    }

    [Fact]
    public async Task ValidHotTimelineReplacesOnlyNewSnapshot()
    {
        var original = await GameDataSnapshot.LoadAsync(DataAssetResolver.Builtin);
        var delta = Delta(versions => versions[1]!["summary"] = "热更新摘要");
        var hot = await Store.StageAndActivate(Stage, delta, App, r => GameDataSnapshot.LoadAsync(r));
        Assert.Equal("热更新摘要", hot.VersionChanges[1].Summary);
        Assert.NotEqual(hot.VersionChanges[1].Summary, original.VersionChanges[1].Summary);
    }

    internal static GameVersion Third(GameVersion patch)
    {
        var first = patch.Changes[0];
        var second = patch.Changes[1];
        var duet = patch.Changes.Single(v => v.Name == "二重奏");
        return patch with { Id = "V3_2", StartTime = patch.StartTime + 86400,
            Changes = [first with { Change = "调整", Before = first.After,
                After = new Dictionary<string, string>(first.After) { ["阶位"] = "5" } },
                second with { Change = "移除", Before = second.After, After = new Dictionary<string, string>() },
                duet with { Before = duet.After, After = new Dictionary<string, string>(duet.After) { ["初始生命"] = "21" } }] };
    }

    [Fact]
    public async Task TwoAndThreeWayComparison()
    {
        var versions = await GameVersion.LoadAsync(DataAssetResolver.Builtin);
        Assert.Empty(GameVersion.Compare(versions, 0));
        Assert.Equal("1.0.1（12-23 热修）", versions[2].DisplayName);
        Assert.All(GameVersion.Compare(versions, 2), c => Assert.Empty(c.Status));
        Assert.All(GameVersion.Compare(versions, 1), c => Assert.Equal("沿用至今", c.Status));
        var rows = GameVersion.Compare([versions[0], versions[1], Third(versions[1])], 1).ToArray();
        Assert.Equal("后续再改", rows[0].Status);
        Assert.Equal("5", rows[0].Current["阶位"]);
        Assert.Equal("后续移出", rows[1].Status);
        Assert.Empty(rows[1].Current);
        Assert.Equal("沿用至今", rows[2].Status);
        Assert.Equal(rows[2].Entry.After, rows[2].Current);
        Assert.Equal(["mode_single_20", "mode_multi_abyss", "mode_single_5"],
            rows.First(c => c.Entry.Category == "首领").Fields("mode_single_5"));
        var boss = rows.First(c => c.Entry.Category == "首领");
        Assert.Equal(["mode_single_20", "mode_multi_abyss"], boss.Fields(null));
        Assert.Equal(1.1, boss.Entry.Multiplier);
        Assert.Equal(1.65, boss.Entry.AbyssMultiplier);
        Assert.Equal("945600", boss.Entry.Before["mode_single_8"]);
        Assert.Equal("1040160", boss.Entry.After["mode_single_8"]);
    }

    [Fact]
    public void DiffKeepsCommonPhrases()
    {
        Assert.Equal([("攻击", false), ("+3%", true), ("，持续", false), ("5", true), ("秒", false)],
            VersionComparison.Diff("攻击+3%，持续5秒", "攻击+4%，持续6秒"));
        Assert.Equal([("新增", true)], VersionComparison.Diff("新增", ""));
        Assert.Equal([("相同", false)], VersionComparison.Diff("相同", "相同"));
    }

    [Theory]
    [InlineData("945,600", "1,040,160")]
    [InlineData("3,940,000", "6,501,000")]
    [InlineData("18", "21")]
    [InlineData("-12.5%", "+12.5%")]
    [InlineData("LV18", "LV21")]
    [InlineData("3D", "3A")]
    public void DiffKeepsValuesWhole(string before, string after)
    {
        Assert.Equal([(before, true)], VersionComparison.Diff(before, after));
        Assert.Equal([(after, true)], VersionComparison.Diff(after, before));
    }

    [Theory]
    [InlineData("。")]
    [InlineData("的")]
    public void DiffMergesIsolatedCharactersInsideReplacements(string shared)
    {
        string old = $"获得资金{shared}额外奖励";
        string next = $"提高攻速{shared}移动单位";
        Assert.Equal([("开局", false), (old, true), ("生效", false)],
            VersionComparison.Diff("开局" + old + "生效", "开局" + next + "生效"));
    }

    public void Dispose() => _root.Delete(true);
}
