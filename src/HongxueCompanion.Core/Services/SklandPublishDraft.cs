using System.Text.Json;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Core.Services;

public sealed record SklandPublishOperator(string Name, bool Elite, string Skill, string Module);
public sealed record SklandPublishStage(string Name, bool Final, int? Start, int? End,
    SklandPublishOperator[] Operators, string[] Gear, string Notes);
public sealed record SklandPublishDraft(string Title, string Scope, string[] StrategyIds, SklandPublishStage[] Tabs)
{
    public object CreateBody(JsonElement resource)
    {
        JsonElement.ArrayEnumerator Entries(string group)
        {
            if (resource.ValueKind != JsonValueKind.Object || !resource.TryGetProperty(group, out var items)
                || items.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"当前赛季资源缺失（{group}），请重新打开发布窗口。");
            return items.EnumerateArray();
        }

        string IdFor(string group, string key, string name)
        {
            var matches = Entries(group).Where(row => row.ValueKind == JsonValueKind.Object
                && row.TryGetProperty("name", out var label) && label.ToString() == name).Take(2).ToArray();
            if (matches.Length != 1 || !matches[0].TryGetProperty(key, out var id)
                || id.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(id.GetString()))
                throw new InvalidDataException("无法对应当前赛季资源：" + name);
            return id.GetString()!;
        }

        foreach (var strategy in StrategyIds)
            if (!Entries("strategies").Any(row => row.ValueKind == JsonValueKind.Object
                && row.TryGetProperty("strategyId", out var id) && id.ToString() == strategy))
                throw new InvalidDataException("此策略不属于当前赛季：" + strategy);

        return new
        {
            title = Title, applicableScope = Scope, strategyIds = StrategyIds,
            tabs = Tabs.Select(stage => new
            {
                tabType = stage.Final ? 1 : 2, startRound = stage.Start ?? 0, endRound = stage.End ?? 0,
                recChars = stage.Operators.Select(op => new
                {
                    charId = IdFor("chars", "charId", op.Name), mergeLevel = op.Elite ? 1 : 0,
                    skillId = op.Skill, moduleId = op.Module
                }).ToArray(),
                recItems = stage.Gear.Select(name => new { itemId = IdFor("items", "itemId", name) }).ToArray(),
                operationIdea = stage.Notes
            }).ToArray()
        };
    }

    public static IEnumerable<SklandGuideStage> PublishStages(Lineup lineup) =>
        TrackingViewModel.LineupStages(lineup)
            .Where(s => s.IsFinal || s.Slots.Count > 0 || s.RecommendedEquipments.Count > 0 || s.OperationIdea.Length > 0);

    public static SklandPublishDraft FromLineup(Lineup lineup)
    {
        if (lineup.SklandGuide != null || lineup.SourceUrl is { } url && SklandGuideImporter.IsOfficialGuideUrl(url))
            throw new InvalidDataException("这套阵容来自森空岛，可用「分享」转发原攻略。");
        var stages = PublishStages(lineup)
            .Select(s => new SklandPublishStage(s.Name, s.IsFinal, s.StartRound, s.EndRound,
                s.Slots.Select(op => new SklandPublishOperator(op.OperatorName, op.IsElite, op.GuideLoadout?.SkillId ?? "",
                    op.GuideLoadout?.ModuleId ?? "")).ToArray(),
                s.RecommendedEquipments.Concat(s.Slots.SelectMany(op => op.Equipments)).Distinct().ToArray(), s.OperationIdea)).ToArray();
        if (!stages.Any(s => s.Final && s.Operators.Length > 0)) throw new InvalidDataException("请先填写成型阵容的干员。");
        foreach (var stage in stages)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var op in stage.Operators)
                if (!names.Add(op.Name))
                    throw new InvalidDataException($"「{stage.Name}」包含重复干员（{op.Name}），森空岛攻略同一阶段不支持重复干员，请先去重后再发布。");
            if (stage.Notes.Length > 1000) throw new InvalidDataException($"「{stage.Name}」的攻略讲解超过官网的 1000 字上限。");
            if (!stage.Final && (!stage.Start.HasValue || !stage.End.HasValue))
                throw new InvalidDataException($"请先在阵容编辑器为「{stage.Name}」设置起止回合。");
        }
        var strategies = lineup.Strategies.OrderBy(s => s.Tags.Count == 0 ? int.MaxValue : (int)s.Tags.Min())
            .Select(s => s.StrategyId).ToArray();
        return new(lineup.Name, "", strategies, stages);
    }
}
