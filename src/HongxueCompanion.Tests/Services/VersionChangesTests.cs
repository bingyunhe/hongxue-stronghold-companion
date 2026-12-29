using System.Text.Json.Nodes;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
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
        Assert.Equal("沿用至今", rows[2].StatusText);
        Assert.Equal("后续再改 · V3.2", rows[0].StatusText);
        Assert.Equal("后续移出 · V3.2", rows[1].StatusText);
        Assert.Equal("阶位", Assert.Single(VersionSection.Compare(rows[0]), section => section.ChangedLater).Label);
        Assert.All(VersionSection.Compare(rows[1]), section => Assert.Null(section.Current));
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
    public async Task AllShippedCardsUseTheExpectedLayout()
    {
        var versions = await GameVersion.LoadAsync(DataAssetResolver.Builtin);
        var rows = GameVersion.Compare(versions, 1).ToArray();
        Assert.Equal(94, rows.Length);
        var layouts = new Dictionary<string, List<string>>();
        foreach (var row in rows)
        {
            var entry = row.Entry;
            var sections = VersionSection.Compare(row).Where(s => s.Changed).ToArray();
            Assert.NotEmpty(sections);
            Assert.DoesNotContain(sections, section => section.ChangedLater);
            foreach (var section in sections)
            {
                string before = section.Before?.Body ?? "", after = section.Selected?.Body ?? "";
                RoundTrip(before, after);
            }
            var ranks = sections.Where(s => s.Kind == VersionSectionKind.Rank).ToDictionary(s => s.Label);
            if (ranks.TryGetValue("普通", out var normal) && ranks.TryGetValue("精锐", out var elite))
            {
                var old = Merge(normal.Before, elite.Before);
                var next = Merge(normal.Selected, elite.Selected);
                if (old != null && next != null) RoundTrip(old, next);
            }
            string layout = entry.Change != "调整" ? entry.Change : entry.Category == "首领" ? "血量" :
                sections.All(s => s.Kind == VersionSectionKind.Property) ? "属性" :
                sections.Any(s => s.IsRewrite) ? "重做" : "行内";
            if (!layouts.TryGetValue(layout, out var list)) layouts[layout] = list = [];
            list.Add(entry.Name);
            if (entry.Name == "不融信念")
            {
                Assert.False(sections.Single(s => s.Label == "被动效果").IsRewrite);
                Assert.True(sections.Single(s => s.Label == "进阶").IsRewrite);
            }
            if (entry.Name == "出航时刻") Assert.Equal("技能解锁", Assert.Single(sections).Label);
            if (entry.Category == "盟约") Assert.Equal(VersionSectionKind.Party, Assert.Single(sections).Kind);
        }

        Check("新增", "截云 诗怀雅 镜匠 联合政府军犬pro 攻坚装备LVIII 攻坚装备LIX 攻坚装备LX");
        Check("移除", "乌有 矩 无畏掷弹兵 神勇的帕拉杜利斯");
        Check("属性", "维伊 海沫 余 初雪 灵知 幽灵鲨 归溟幽灵鲨 铃兰 荒芜拉普兰德 溯光星源 真理 星源 二重奏 出航时刻 " +
            "马特奥的近卫 注能魂灵法骸 粹影魂灵法骸 “左手”泰特斯·白杨 假想敌：影役 假想敌：丛生 雪原（隐匿格） 宫殿（蓝箭头）");
        Check("行内", "折光 黑键 棘刺 引星棘刺 艾丝黛尔 泡泡 森蚺 凛御银灰 复奏 奥斯塔 贝洛内 慕斯 哈洛德 霍尔海雅 深靛 " +
            "卡达 史尔特尔 承曦格雷伊 杰克 拜松 焰尾 陨星 冻河 拉普兰德 地灵 定期存折 炎 萨尔贡 卡西米尔");
        Check("重做", "艾丽妮 极光 忍冬 角峰 W 隐德来希 宴 锏 老鲤 褐果 铸铁 蕾缪安 谢拉格 叙拉古 不融信念 量体裁衣");
        Check("血量", "假想敌：胄 假想敌：铳 假想敌：管 盐风主教昆图斯 阿利斯泰尔，帝国余晖 “萨米的意志” 假想敌：胄 假想敌：铳 " +
            "假想敌：管 假想敌：械 假想敌：茧 假想敌：鳍 假想敌：械 假想敌：茧 假想敌：鳍 矩兽");

        static string? Merge(VersionValue? normal, VersionValue? elite)
        {
            if (normal == null || elite == null) return "";
            var parts = InlineDiffFormatter.Format(normal.Body, elite.Body);
            if (parts == null) return null;
            Assert.Equal(normal.Body, string.Concat(parts.Where(p => !p.IsElite).Select(p => p.Text)));
            return string.Concat(parts.Select(p => p.Text));
        }

        void Check(string layout, string expected) =>
            Assert.True(expected == string.Join(" ", layouts[layout]), $"{layout} {string.Join(" ", layouts[layout])}");
    }

    private static void RoundTrip(string before, string after)
    {
        var diff = VersionComparison.Diff(before, after);
        Assert.Equal(before, string.Concat(diff.Where(p => p.Kind != DiffKind.Insert).Select(p => p.Text)));
        Assert.Equal(after, string.Concat(diff.Where(p => p.Kind != DiffKind.Delete).Select(p => p.Text)));
        for (int i = 1; i < diff.Count; i++) Assert.NotEqual(diff[i - 1].Kind, diff[i].Kind);
    }

    [Fact]
    public async Task EveryShippedFieldRoundTripsIncludingHotfixes()
    {
        var versions = await GameVersion.LoadAsync(DataAssetResolver.Builtin);
        Assert.Equal(12, versions[2].Changes.Length);
        foreach (var row in versions.SelectMany(v => v.Changes))
            foreach (string key in row.Before.Keys.Union(row.After.Keys))
                RoundTrip(row.Before.GetValueOrDefault(key, ""), row.After.GetValueOrDefault(key, ""));
    }

    [Theory]
    [InlineData("身前一格", "自身及")]
    [InlineData("甲乙丙", "自甲乙并")]
    [InlineData("【炎】层数", "使【炎】及")]
    [InlineData("甲乙", "前甲上甲后")]
    public void RepeatedPhraseStaysWithUnchangedText(string original, string added)
    {
        Assert.Equal([new DiffPart(DiffKind.Insert, added), new(DiffKind.Equal, original)],
            VersionComparison.Diff(original, added + original));
        Assert.Equal([new DiffPart(DiffKind.Delete, added), new(DiffKind.Equal, original)],
            VersionComparison.Diff(added + original, original));
    }

    [Fact]
    public void SlidingNeverSplitsNumericTokens()
    {
        Assert.Equal([new DiffPart(DiffKind.Insert, "自"), new(DiffKind.Equal, "1"), new(DiffKind.Insert, "及11"),
            new(DiffKind.Equal, "层")], VersionComparison.Diff("1层", "自1及11层"));
    }

    [Fact]
    public void DiffKeepsCommonPhrases()
    {
        Assert.Equal([new DiffPart(DiffKind.Equal, "攻击"), new(DiffKind.Delete, "+3%"), new(DiffKind.Insert, "+4%"),
            new(DiffKind.Equal, "，持续"), new(DiffKind.Delete, "5"), new(DiffKind.Insert, "6"), new(DiffKind.Equal, "秒")],
            VersionComparison.Diff("攻击+3%，持续5秒", "攻击+4%，持续6秒"));
        Assert.Equal([new DiffPart(DiffKind.Delete, "新增")], VersionComparison.Diff("新增", ""));
        Assert.Equal([new DiffPart(DiffKind.Equal, "相同")], VersionComparison.Diff("相同", "相同"));
    }

    [Theory]
    [InlineData("945,600", "1,040,160")]
    [InlineData("3,940,000", "6,501,000")]
    [InlineData("8(16)", "14(28)")]
    [InlineData("+1(+2)", "+3(+6)")]
    [InlineData("+25%(+50%)", "+25%(+75%)")]
    [InlineData("-1,250.5(-2,501)", "-1,250.5(-2,502)")]
    [InlineData("一(两)", "一(三)")]
    [InlineData("18", "21")]
    [InlineData("-12.5%", "+12.5%")]
    [InlineData("LV18", "LV21")]
    [InlineData("3D", "3A")]
    [InlineData("(800+4×层数)", "(1200+8×层数)")]
    [InlineData("+(40+0.3×层数)%", "+(80+1.5×层数)%")]
    [InlineData("【奥术】", "【精准】")]
    public void DiffKeepsValuesWhole(string before, string after)
    {
        Assert.Equal([new DiffPart(DiffKind.Delete, before), new(DiffKind.Insert, after)], VersionComparison.Diff(before, after));
        Assert.Equal([new DiffPart(DiffKind.Delete, after), new(DiffKind.Insert, before)], VersionComparison.Diff(after, before));
    }

    [Theory]
    [InlineData("。")]
    [InlineData("的")]
    public void DiffMergesIsolatedCharactersInsideReplacements(string shared)
    {
        string old = $"获得资金{shared}额外奖励";
        string next = $"提高攻速{shared}移动单位";
        Assert.Equal([new DiffPart(DiffKind.Equal, "开局"), new(DiffKind.Delete, old), new(DiffKind.Insert, next), new(DiffKind.Equal, "生效")],
            VersionComparison.Diff("开局" + old + "生效", "开局" + next + "生效"));
    }

    public void Dispose() => _root.Delete(true);
}
