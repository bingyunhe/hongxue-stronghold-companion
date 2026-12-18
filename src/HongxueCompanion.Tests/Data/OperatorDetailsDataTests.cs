using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Tests.Data;

public class OperatorDetailsDataTests
{
    [Fact]
    public async Task AllOperatorsHaveSeasonPricesResolvedEffectsAndLocalSkillIcons()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "data");
        var store = new JsonDataStore(directory);
        var icons = await LoadoutIconIndex.LoadAsync(directory);
        var defaults = await store.LoadOperatorsAsync();
        var customs = await store.LoadCustomOperatorsAsync();
        Assert.Equal(146, defaults.Count);
        Assert.Equal(76, customs.Count);
        int[] prices = [0, 2, 3, 3, 3, 4, 4];
        var all = defaults.Concat(customs).ToList();
        foreach (var op in all)
        {
            var details = Assert.IsType<OperatorDetails>(op.Details);
            Assert.Equal(prices[op.Tier], op.RecruitmentPrice);
            Assert.NotEmpty(details.Talents);
            Assert.All(details.Talents, t => Check(t.Name, t.Normal, t.Elite));
            Assert.All(details.Modules, m =>
            {
                Assert.DoesNotContain("uniequip_001_", m.Id);
                Check(m.Name, m.TypeName, m.Normal, m.Elite);
                if (m.EliteByTier != null) Check(m.EliteByTier.Values.ToArray());
            });
            if (op.IsCustom)
            {
                Assert.Null(details.Skills);
                Assert.NotEmpty(op.SkillOptions);
                foreach (var option in op.SkillOptions) CheckIcon(option.Id, option.Normal.Name);
                op.SetRosterEntry(new(op.Name, 6));
                Assert.Equal(4, op.RecruitmentPrice);
            }
            else
            {
                var skills = Assert.IsType<List<OperatorSkillOption>>(details.Skills);
                Assert.InRange(skills.Count, 1, 3);
                Assert.Equal(skills.Count, skills.Select(s => s.Id).Distinct().Count());
                foreach (var option in skills)
                {
                    CheckIcon(option.Id, option.Normal.Name);
                    Check(option.Normal.Name, option.Normal.Description, option.Elite.Name, option.Elite.Description);
                }
                var initial = Assert.Single(skills, s => s.Id == details.SkillId);
                Assert.Equivalent(op.Normal.Skill, initial.Normal);
                Assert.Equivalent(op.Elite.Skill, initial.Elite);
            }
        }
        Assert.Equal(365, defaults.Sum(op => op.Details!.Skills!.Count));
        Assert.Equal(75, defaults.Count(op => op.Details!.Skills!.Count == 3));
        Assert.Equal(69, defaults.Count(op => op.Details!.Skills!.Count == 2));
        Assert.Equal(378, all.Sum(op => op.Details!.Talents.Count));
        Assert.Equal(335, all.Sum(op => op.Details!.Modules.Count));
        var amiya = defaults.Single(op => op.Name == "阿米娅").Details!;
        Assert.Equal("skchr_amiya3_2", amiya.SkillId);
        Assert.Equal("uniequip_002_amiya3", Assert.Single(amiya.Modules).Id);

        void CheckIcon(string id, string name)
        {
            var skill = icons.Skills[id];
            Assert.Equal(name, skill.Name);
            Assert.True(File.Exists(Path.Combine(directory, skill.IconPath!)), id);
        }

        static void Check(params string[] values) => Assert.All(values, value =>
        {
            Assert.False(string.IsNullOrWhiteSpace(value));
            Assert.DoesNotMatch(@"[{}]|<[^>]+>", value);
        });
    }

    [Fact]
    public void DefaultOperatorSkillsRoundTripAndOlderSettingsStartEmpty()
    {
        var settings = JsonSerializer.Deserialize<SidebarAppearance>("{}")!;
        Assert.Empty(settings.DefaultOperatorSkills);
        settings.DefaultOperatorSkills["假日威龙陈"] = "skchr_chen2_3";
        string json = JsonSerializer.Serialize(settings);
        Assert.Contains("defaultOperatorSkills", json);
        Assert.Equal("skchr_chen2_3", JsonSerializer.Deserialize<SidebarAppearance>(json)!.DefaultOperatorSkills["假日威龙陈"]);
    }
}
