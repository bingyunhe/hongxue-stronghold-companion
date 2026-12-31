using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record ReportStrategy(string Name, string? IconPath, int Games, int WinRate, bool IsMaster, bool HasSpecialBadge);
public sealed record ReportCovenant(string Name, int Layer, int Games);
public sealed record ReportOperator(string Name, string? IconPath, int Games = 0, bool IsElite = false);
public sealed record ReportBoss(string Name, string? IconPath, bool IsHidden);
public sealed record ReportHighlight(bool Success, string Difficulty, int? Round, string Strategy,
    ReportCovenant? Peak, ReportBoss[] Bosses, ReportOperator[] Squad, DateTime? Date, int? Coins, int? Kills, int? SyncCount);

public sealed record SklandReport(HistoryTotals Totals, int? Trophies, int? Likes, string Progress,
    ReportStrategy? Strategy, ReportStrategy? Alternate, ReportCovenant? Peak, ReportCovenant[] Common,
    ReportOperator[] TopOperators, ReportHighlight? Highlight)
{
    public static SklandReport Create(SklandHistoryRecord[] records, SklandCareerSummary? career,
        SklandHistoryService catalogue, IReadOnlyList<BossInfo> bosses)
    {
        string StrategyName(SklandHistoryRecord row) => catalogue.FindStrategy(row.StrategyId)?.Name
            ?? row.Names?.Strategies.GetValueOrDefault(row.StrategyId)
            ?? (row.StrategyId.Length > 0 ? row.StrategyId : "策略未记录");

        ReportStrategy? StrategyFor(HistoryPreference? item) => item == null ? null :
            new(StrategyName(item.Best), catalogue.FindStrategy(item.Id)?.IconPath, item.Games,
                (int)Math.Round(100d * item.Completed / item.Games, MidpointRounding.AwayFromZero),
                career?.IsMaster(item.Id) == true, career?.HasSpecialBadge(item.Id) == true);

        ReportCovenant Bond(HistoryPreference item) =>
            new(catalogue.CovenantName(item.Best, item.Id), item.Layer, item.Games);

        var totals = SklandSeasonStatistics.Totals(records);
        var main = SklandSeasonStatistics.Strategies(records).FirstOrDefault();
        var alternate = SklandSeasonStatistics.Strategies(records, true).FirstOrDefault(s => s.Id != main?.Id);
        var peak = SklandSeasonStatistics.Covenants(records, true).FirstOrDefault();
        var common = SklandSeasonStatistics.Covenants(records).Where(b => b.Id != peak?.Id).Take(2).Select(Bond).ToArray();
        var top = SklandSeasonStatistics.Operators(records).Select(item =>
        {
            var op = catalogue.FindOperator(item.Record, item.Id);
            return new ReportOperator(op?.Name ?? item.Name, op?.IconPath, item.Games);
        }).ToArray();

        var best = records.Select(row => (Row: row, Bond: row.Covenants.Where(c => c.IsStacking).MaxBy(c => c.Layer)))
            .OrderByDescending(x => x.Row.Success).ThenByDescending(x => x.Bond?.Layer ?? 0)
            .ThenByDescending(x => x.Row.PlayedAt).ThenBy(x => x.Row.Id, StringComparer.Ordinal).FirstOrDefault();
        ReportHighlight? highlight = null;
        if (best.Row is { } row)
        {
            var squad = catalogue.SortOperators(row).Take(8).Select(pair =>
                new ReportOperator(pair.Operator?.Name ?? row.Names?.Operators.GetValueOrDefault(pair.Member.CharId)
                    ?? pair.Member.CharId, pair.Operator?.IconPath, IsElite: pair.Member.IsElite)).ToArray();
            var killed = row.Bosses.Where(b => b.IsKilled).Select(b =>
            {
                var model = SklandHistoryService.FindBoss(b.Id, bosses);
                return new ReportBoss(model?.Name ?? row.Names?.Bosses.GetValueOrDefault(b.Id) ?? b.Id,
                    model?.IconPath, SklandSeasonStatistics.IsHiddenBoss(b));
            }).OrderBy(b => b.IsHidden).ToArray();
            highlight = new(row.Success, row.DifficultyLabel, row.PassRound, StrategyName(row),
                best.Bond == null ? null : new(catalogue.CovenantName(row, best.Bond.Id), best.Bond.Layer, 1),
                killed, squad, row.PlayedAt?.LocalDateTime, row.CoinSpent, row.Kills, row.SyncCnt);
        }

        static string ProgressText(SklandProgress? progress) =>
            progress is { Current: int current, Count: int count } ? $"{current}/{count}" : "—";
        var bp = career?.Bp.Percent >= 100 ? "已满级" : ProgressText(career?.Bp);
        var progress = $"累计时长 {SklandSeasonStatistics.FormatDuration(totals.Duration)} · 蚀刻章 {ProgressText(career?.Medals)} · BP {bp}";
        return new(totals, career?.TotalTrophyCnt, career?.TotalBeLikeCnt, progress, StrategyFor(main),
            StrategyFor(alternate), peak == null ? null : Bond(peak), common, top, highlight);
    }
}
