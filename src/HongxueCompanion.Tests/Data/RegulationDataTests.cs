using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;

namespace HongxueCompanion.Tests.Data;

public class RegulationDataTests
{
    private static readonly string[] NewPresets = ["镜匠", "截云", "诗怀雅"];
    private readonly JsonDataStore _store = new(Path.Combine(
        AppContext.BaseDirectory, "TestData", "Regulation"));

    private static string RepositoryRoot([CallerFilePath] string testFile = "") =>
        Path.GetFullPath("../../..", Path.GetDirectoryName(testFile)!);

    [Fact]
    public async Task ActiveOperatorsHaveLocalPortraitsAndCompleteNewSkinMappings()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(data);
        var operators = (await store.LoadOperatorsAsync()).Where(op => !op.IsRotatedOut).ToArray();
        Assert.Equal(144, operators.Length);
        Assert.All(operators, op =>
        {
            Assert.False(string.IsNullOrWhiteSpace(op.IconPath), op.Name);
            Assert.True(File.Exists(Path.Combine(data, op.IconPath)), $"{op.Name}: {op.IconPath}");
        });
        var avatars = await store.LoadSkinAvatarMapAsync();
        Assert.Equal("镜匠", avatars["char_4169_caledo.png"]);
        Assert.Equal("镜匠", avatars["char_4169_caledo_2.png"]);
        Assert.Equal("截云", avatars["char_4078_bdhkgt.png"]);
        Assert.Equal("截云", avatars["char_4078_bdhkgt_2.png"]);
        Assert.Equal("截云", avatars["char_4078_bdhkgt_yun_2.png"]);
    }

    [Fact]
    public async Task MorphsHasCustomProfileSkillFeaturesAndLocalAvatars()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(data);
        var custom = await store.LoadCustomOperatorsAsync();
        Assert.Equal(76, custom.Count);
        var morphs = Assert.Single(custom, op => op.Name == "莫菲丝");
        Assert.True(morphs.IsCustom);
        using var catalogue = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(data, "custom_operators.json")));
        var record = Assert.Single(catalogue.RootElement.GetProperty("operators").EnumerateArray(),
            op => op.GetProperty("name").GetString() == morphs.Name);
        Assert.Equal("char_4152_morphs", record.GetProperty("sourceCharId").GetString());
        Assert.Equal(new[] { "维多利亚" }, morphs.CoreCovenants);
        Assert.Equal("塑灵术师", morphs.Profile!.SubProfession);
        Assert.Equal(new[] { "skchr_morphs_1", "skchr_morphs_2", "skchr_morphs_3" }, morphs.SkillOptions.Select(skill => skill.Id));
        Assert.All(morphs.SkillOptions, skill =>
        {
            Assert.Equal(12 * 12 * 3, skill.Signature.Length);
            Assert.False(string.IsNullOrWhiteSpace(skill.Normal.Description));
            Assert.False(string.IsNullOrWhiteSpace(skill.Elite.Description));
        });
        Assert.Equal(3, morphs.SkillOptions.Select(skill => Convert.ToBase64String(skill.Signature)).Distinct().Count());

        using var portrait = new System.Drawing.Bitmap(Path.Combine(data, morphs.IconPath));
        Assert.Equal((180, 180, System.Drawing.Imaging.PixelFormat.Format32bppArgb), (portrait.Width, portrait.Height, portrait.PixelFormat));
        var avatars = await store.LoadSkinAvatarMapAsync();
        foreach (string file in new[] { "char_4152_morphs.png", "char_4152_morphs_2.png" })
        {
            Assert.Equal(morphs.Name, avatars[file]);
            Assert.True(File.Exists(Path.Combine(RepositoryRoot(), "data", "icons", "skin_avatars", file)), file);
        }
    }

    [Fact]
    public void AppContentExcludesUnusedPortraitDirectories()
    {
        var start = new ProcessStartInfo("dotnet",
            "msbuild HongxueCompanion.App.csproj -nologo -p:Configuration=Release -p:RuntimeIdentifier=win-x64 -getItem:Content")
        {
            WorkingDirectory = Path.Combine(RepositoryRoot(), "src", "HongxueCompanion.App"),
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);

        using var items = JsonDocument.Parse(output);
        var paths = items.RootElement.GetProperty("Items").GetProperty("Content").EnumerateArray()
            .Select(item => item.TryGetProperty("TargetPath", out var target) ? target
                : item.TryGetProperty("Link", out var link) ? link : item.GetProperty("Identity"))
            .Select(path => path.GetString()!.Replace('\\', '/')).ToArray();
        Assert.Contains("data/skin_avatar_map.json", paths);
        foreach (var directory in new[] { "data/maa_resource/image/operators/", "data/maa_resource/image/skin_avatars/", "data/icons/skin_avatars/" })
            Assert.DoesNotContain(paths, path => path.StartsWith(directory, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("field-shapes.bin", "FSH1", true)]
    [InlineData("field-sprites.bin", "HSF1", false)]
    public async Task FieldTemplatesCoverTheActiveAndCustomRosters(string filename, string magic, bool shape)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(data);
        var roster = (await store.LoadOperatorsAsync()).Concat(await store.LoadCustomOperatorsAsync())
            .Where(op => !op.IsRotatedOut).ToDictionary(op => op.Name, op => op.Tier);
        using var reader = new BinaryReader(File.OpenRead(Path.Combine(data, "template", filename)));
        Assert.Equal(magic, new string(reader.ReadChars(4)));
        int poses = reader.ReadUInt16();
        var names = new HashSet<string>();
        for (int i = 0; i < poses; i++)
        {
            string name = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadByte()));
            if (shape) reader.ReadBytes(reader.ReadByte());
            Assert.True(roster.TryGetValue(name, out int tier), name);
            Assert.Equal(tier, reader.ReadByte());
            int count = shape ? reader.ReadUInt16() : reader.ReadByte();
            Assert.InRange(count, shape ? 32 : 8, shape ? 33 * 39 : byte.MaxValue);
            Assert.Equal(count * 5, reader.ReadBytes(count * 5).Length);
            names.Add(name);
        }
        Assert.Equal(220, names.Count);
        Assert.Contains("莫菲丝", names);
        Assert.True(names.SetEquals(roster.Keys), string.Join("、", roster.Keys.Except(names)));
        Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
    }

    [Fact]
    public async Task Operators_LoadRegulationCovenantsAndTraits()
    {
        var operators = await _store.LoadOperatorsAsync();

        operators.Should().HaveCount(146);
        operators.Count(o => o.IsAvailableForSelection && o.RequiredStrategyId.Length == 0).Should().Be(142);
        operators.Single(o => o.Name == "“暴躁铁皮”").RequiredStrategyId.Should().Be("band_mech");
        operators.Single(o => o.Name == "盟约·辅助干员").RequiredStrategyId.Should().Be("band_pith");
        operators.Should().OnlyHaveUniqueItems(o => o.Name);
        operators.Single(o => o.Name == "塔露拉").CoreCovenants.Should().Contain("乌萨斯");
        operators.Single(o => o.Name == "车尔尼").CoreCovenants.Should().Contain("莱塔尼亚");
        operators.Single(o => o.Name == "艾丽妮").CoreCovenants.Should().Contain("伊比利亚");
        operators.Should().OnlyContain(o => o.Normal.Traits.Count > 0 && o.Elite.Traits.Count > 0);
    }

    [Fact]
    public async Task DecemberRotationKeepsHistoricalIdentitiesOutsideTheActivePresetPool()
    {
        var operators = await _store.LoadOperatorsAsync();
        var byName = operators.ToDictionary(operatorData => operatorData.Name);
        Assert.Equal(2, byName["矩"].Tier);
        Assert.Equal(3, byName["乌有"].Tier);
        Assert.All(new[] { byName["矩"], byName["乌有"] }, op =>
        {
            Assert.True(op.IsRotatedOut);
            Assert.False(op.IsAvailableForSelection);
            Assert.False(op.IsAvailableForPlanning);
        });
        var browse = new OperatorBrowseViewModel { SelectedOperatorSource = OperatorSourceFilter.Default };
        browse.LoadOperators(operators);
        Assert.DoesNotContain(browse.FilteredOperators, op => op.IsRotatedOut);
        using var search = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "data", "search_keys.json")));
        var initials = search.RootElement.GetProperty("initials");
        foreach (var (name, tier, core, other, key) in new (string, int, string[], string[], string)[]
        {
            ("镜匠", 1, [], ["协防干员"], "jj"),
            ("截云", 2, ["炎"], ["精准"], "jy"),
            ("诗怀雅", 3, ["炎"], [], "shy")
        })
        {
            var op = Assert.Single(browse.FilteredOperators, op => op.Name == name);
            Assert.Equal(tier, op.Tier);
            Assert.Equal(core, op.CoreCovenants);
            Assert.Equal(other, op.AdditionalCovenants);
            Assert.Equal(key, initials.GetProperty(name).GetString());
        }
        Assert.Equal("<休整期结束时>使已激活的附加盟约层数+1", byName["镜匠"].Normal.Traits[0].TraitDescription);
        Assert.Contains("+1（此干员在整备区也生效）", byName["镜匠"].Elite.Traits[0].TraitDescription);
        Assert.Contains("等级两倍", byName["截云"].Elite.Traits[0].TraitDescription);
        Assert.Contains("两枚“盟约之币”", byName["诗怀雅"].Elite.Traits[0].TraitDescription);
        Assert.Contains("灵巧", byName["海沫"].AdditionalCovenants);
        Assert.DoesNotContain("不屈", byName["海沫"].AdditionalCovenants);
        Assert.Contains("奥术", byName["荒芜拉普兰德"].AdditionalCovenants);
        Assert.DoesNotContain("精准", byName["黑键"].AdditionalCovenants);
    }

    [Fact]
    public async Task FirstTierHasFrontAndBackIdlePosesForEveryOperator()
    {
        var names=(await _store.LoadOperatorsAsync()).Where(o=>o.Tier==1 && !NewPresets.Contains(o.Name)).Select(o=>o.Name).ToHashSet();
        using var file=File.OpenRead(Path.Combine(AppContext.BaseDirectory,"data","template","field-purchase-poses.json"));
        using var library=System.Text.Json.JsonDocument.Parse(file);
        var covered=new HashSet<string>();
        foreach(var entry in library.RootElement.EnumerateArray())
        {
            var frames=entry.GetProperty("poses").EnumerateObject().ToArray();
            foreach(string side in new[]{"Front","Back"})
            {
                Assert.Contains(frames,p=>p.Name==side+"/Default");
                Assert.True(frames.Count(p=>p.Name.StartsWith(side+"/Idle"))>=2);
            }
            covered.Add(entry.GetProperty("operator").GetString()!);
        }
        Assert.True(names.IsSubsetOf(covered));
    }

    [Fact]
    public async Task Operators_LoadProfilesWithSkillsAndRoles()
    {
        // Shop-pool assertions exclude strategy-only pieces.
        var operators = (await _store.LoadOperatorsAsync()).Where(o => o.RequiredStrategyId.Length == 0).ToList();

        operators.Should().OnlyContain(o => o.Profile != null && o.Normal.Skill != null && o.Elite.Skill != null);
        var by = operators.ToDictionary(o => o.Name);
        by["折桠"].Profile!.IsTank.Should().BeTrue();
        by["折桠"].Profile!.Profession.Should().Be("重装");
        by["乌啾"].Profile!.IsHealer.Should().BeTrue();
        by["空弦"].Profile!.Stack!.Kind.Should().Be("adjacent");
        by["折光"].Profile!.Stack!.Covenants.Should().Equal("莱塔尼亚", "精准");
        by["黑键"].Profile!.Stack!.Covenants.Should().Equal("莱塔尼亚");
        by["蕾缪安"].Profile!.Consumes.Should().Equal("精准", "迅捷");
        by["维伊"].Profile!.Consumes.Should().Contain("乌萨斯");
        by["镜匠"].Profile!.Stack!.Amount.Should().Be(1);
        by["引星棘刺"].Profile!.Stack!.Amount.Should().Be(16);
        by["锏"].Profile!.Stack!.Cap.Should().Be(24);
        by["冻河"].Profile!.Stack!.CovenantRates["乌萨斯"].Cap.Should().Be(16);
        by["冻河"].Profile!.Stack!.CovenantRates["迅捷"].Cap.Should().Be(8);
        by["焰尾"].Profile!.Stack!.CovenantRates["卡西米尔"].Amount.Should().Be(2);
        by["焰尾"].Profile!.Stack!.CovenantRates["迅捷"].Amount.Should().Be(1);
        by["折桠"].Elite.Skill!.Description.Should().Contain("攻击力+120%");
        operators.Count(o => o.Profile!.IsTank).Should().BeGreaterThan(10);
        operators.Count(o => o.Profile!.IsHealer).Should().BeGreaterThan(10);
    }

    [Theory]
    [InlineData(false, 28, 5)]
    [InlineData(true, 25, 10)]
    public async Task AmiyaUsesHerMedicForm(bool elite, int spCost, int initSp)
    {
        var amiya = (await _store.LoadOperatorsAsync()).Single(o => o.Name == "阿米娅");
        var profile = amiya.Profile!;
        Assert.Equal(("医疗", "咒愈师"), (profile.Profession, profile.SubProfession));
        Assert.True(profile.IsHealer);
        var skill = (elite ? amiya.Elite : amiya.Normal).Skill!;
        Assert.Equal(("慈悲愿景", spCost, initSp), (skill.Name, skill.SpCost, skill.InitSp));
        var range = profile.RangeFor(elite)!;
        Assert.Equal("3-3", range.Id);
        Assert.Equal(12, range.Cells.Count);
        Assert.Same(range, profile.RangeFor(elite, duringSkill: true));
        var amplify = profile.Stack!.Amplify!;
        Assert.Equal(("amplifier", "perEvent", "front", 1d), (profile.Stack.Kind, amplify.Type, amplify.Scope, amplify.Value));
    }

    [Fact]
    public async Task Covenants_LoadHandMaintainedEffects()
    {
        var (covenants, _) = await _store.LoadCovenantsAsync();

        covenants.Should().HaveCount(26);
        covenants.Should().OnlyContain(c => c.Effects.Count > 0);
        var fire = covenants.Single(c => c.Name == "炎");
        fire.Effects[0].HasCondition.Should().BeFalse();
        fire.Effects[0].Text.Should().StartWith("【炎】干员攻击力");
        fire.Effects.Should().Contain(e => e.Condition == "在场6名不同的【炎】干员"
            && e.Text.Contains("攻击力20%") && e.Text.Contains("(80+1.5×层数)%"));
        covenants.Single(c => c.Name == "萨尔贡").Effects.Should().Contain(e => e.HasCondition && e.Text.Contains("(1200+8×层数)"));
        covenants.Single(c => c.Name == "卡西米尔").Effects.Should().Contain(e => e.HasCondition && e.Text.Contains("攻击力55%"));
        covenants.Single(c => c.Name == "叙拉古").Effects.Should().Contain(e => e.HasCondition
            && e.Text.Contains("有3%概率") && e.Text.Contains("(5000+50×层数)") && e.Text.Contains("恐惧目标3秒"));
        covenants.Single(c => c.Name == "谢拉格").Effects.Should().Contain(e => e.HasCondition
            && e.Text.Contains("每25秒") && e.Text.Contains("敌人寒冷(20+0.1×层数)秒"));
        covenants.Single(c => c.Name == "远见").Effects.Should().Contain(e => e.Text.Contains("整备区"));
    }

    [Fact]
    public async Task Equipment_HasIndividualShopPrices()
    {
        var (equipment, _) = await _store.LoadEquipmentAsync();
        equipment.Should().HaveCount(70);
        equipment.Should().OnlyContain(e => e.Price > 0);
        equipment.Single(e => e.Name == "奥术法阵").Price.Should().Be(1);
        equipment.Single(e => e.Name == "定期存折").Price.Should().Be(2);
        equipment.Single(e => e.Name == "驮兽储蓄罐").Price.Should().Be(3);
    }

    [Fact]
    public async Task Equipment_NewHammerCanBeFoundByJobChangeFilter()
    {
        var operators = await _store.LoadOperatorsAsync();
        var (equipment, jobChangeNames) = await _store.LoadEquipmentAsync();
        var (_, mappings) = await _store.LoadCovenantsAsync();
        var viewModel = new EquipmentBrowseViewModel();
        viewModel.LoadEquipment(equipment,
            operators.SelectMany(o => o.CoreCovenants.Concat(o.AdditionalCovenants)), jobChangeNames, mappings);
        viewModel.SelectedTypeFilter = "转职";
        viewModel.SearchText = "电流维式重锤";

        equipment.Should().HaveCount(70);
        equipment.Single(e => e.Name == "定期存折").Normal.EffectDescription.Should().Be("装备时销毁，获得1资金（持有时每回合+1）");
        viewModel.FilteredEquipment.Should().ContainSingle(e => e.Name == "电流维式重锤");
        viewModel.FilteredEquipment.Single().Type.Should().Be(EquipmentType.JobChange);
        viewModel.FilteredEquipment.Single().JobChangeCovenant.Should().Be("维多利亚");
        equipment.Where(e => e.Type == EquipmentType.JobChange).Should().HaveCount(24)
            .And.OnlyContain(e => e.JobChangeCovenant.Length > 0);
        equipment.Single(e => e.Name == "坚守盾牌").JobChangeCovenant.Should().Be("坚守");
        EquipmentBrowseViewModel.AvailableTypes.Should().Equal("", "普通", "转职");
        viewModel.SearchText = "";
        viewModel.SelectedTypeFilter = "普通";
        viewModel.FilteredEquipment.Should().HaveCount(46);
        viewModel.SelectedTypeFilter = "转职";
        viewModel.FilteredEquipment.Should().HaveCount(24);
        viewModel.SelectedTypeFilter = "";
        viewModel.FilteredEquipment.Should().HaveCount(70);
        equipment.Should().OnlyContain(e => !e.Normal.EffectDescription.Contains("<$")
            && !e.Normal.EffectDescription.Contains("\\n"));
    }

    [Fact]
    public async Task Covenants_LoadAggregationThresholdAndEquipmentMappings()
    {
        var (covenants, equipmentMappings) = await _store.LoadCovenantsAsync();

        covenants.Should().HaveCount(26);
        covenants.Single(c => c.Name == "聚合").ActivateCount.Should().Be(2);
        covenants.Single(c => c.Name == "莱塔尼亚").BondType.Should().Be("SEASON");
        // 绝技 (bondId suntShip) has no operator but is listed on the ban screen.
        covenants.Single(c => c.Name == "绝技").BondType.Should().Be("REGULAR");
        equipmentMappings["电流维式重锤"].Should().Be("维多利亚");
        equipmentMappings["终极维式重锤"].Should().Be("维多利亚");
        equipmentMappings["炎国短刀"].Should().Be("炎");
    }
}
