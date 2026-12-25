using System.Collections.Immutable;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services.PassiveCapture;

internal static class PassiveEnemyCatalog
{
    internal static string? Mode(CaptureEvent e) => e.Mode == byte.MaxValue ? null : CaptureContract.Modes[e.Mode].Name;

    internal static string? MapId(CaptureEvent e) => e.Stage == byte.MaxValue ? null : CaptureContract.Stages[e.Stage].MapId;

    internal static EnemyResult? Opening(CaptureEvent e)
    {
        if (e.Boss == byte.MaxValue && e.HiddenBoss == byte.MaxValue && e.Training.IsDefaultOrEmpty) return null;
        return new(e.Boss == byte.MaxValue ? "" : CaptureContract.Bosses[e.Boss].Name,
            e.Training.IsDefaultOrEmpty ? [] : [.. e.Training.Select(index => "特训敌人·" + CaptureContract.Training[index].Name)], [])
        {
            HiddenBossName = e.HiddenBoss == byte.MaxValue ? "" : CaptureContract.Bosses[e.HiddenBoss].Name
        };
    }

    internal static ImmutableDictionary<int, RoundEnemyInfo> Plan(CaptureEvent e, PassiveMatchSnapshot snapshot,
        GarrisonRoundRouteStore? routes)
    {
        var result = ImmutableDictionary.CreateBuilder<int, RoundEnemyInfo>();
        foreach (var group in e.Preview.GroupBy(row => row.Number))
        {
            int round = group.Key;
            if ((e.IncompleteRounds & (1 << round)) != 0) continue;
            result.Add(round, Build(round, [.. group], snapshot.PlannedRounds.GetValueOrDefault(round),
                routes?.PossibleEnemies(snapshot.Mode, round)));
        }
        return result.Count == snapshot.PlannedRounds.Count &&
            result.All(pair => ReferenceEquals(pair.Value, snapshot.PlannedRounds.GetValueOrDefault(pair.Key)))
            ? snapshot.PlannedRounds : result.ToImmutable();
    }

    internal static RoundEnemyInfo? Preview(CaptureEvent e, RoundEnemyInfo? previous, IReadOnlySet<string>? possible)
    {
        if (e.UnknownEnemy || e.Preview.IsDefaultOrEmpty || e.Round is not { Round: > 0 } stage) return null;
        return Build(stage.Round, e.Preview, previous, possible);
    }

    private static RoundEnemyInfo Build(int round, ImmutableArray<SpawnPreview> rows,
        RoundEnemyInfo? previous, IReadOnlySet<string>? possible)
    {
        List<string> normal = [], leaders = [], bounties = [];
        Dictionary<string, int> counts = [];
        foreach (var row in rows)
        {
            var entry = CaptureContract.Enemies[row.Enemy];
            // A reward may reuse a normal ID. The seasonal roster also disambiguates
            // single-type waves, e.g. a lone 源石虫 in the tutorial.
            if (entry.Bounty != null && (entry.Normal == null || IsReward(row, entry.Normal)))
            {
                counts[entry.Bounty] = counts.GetValueOrDefault(entry.Bounty) + row.Count;
                if (!bounties.Contains(entry.Bounty)) bounties.Add(entry.Bounty);
                continue;
            }
            var name = entry.Normal!;
            counts[name] = counts.GetValueOrDefault(name) + row.Count;
            var list = CaptureContract.Bosses.Any(b => b.Name == name) ? leaders : normal;
            if (!list.Contains(name)) list.Add(name);
        }
        if (previous?.Round == round && previous.Names.SequenceEqual(normal) &&
            previous.Leaders.SequenceEqual(leaders) && previous.Bounties.SequenceEqual(bounties) &&
            counts.All(pair => previous.Counts.GetValueOrDefault(pair.Key) == pair.Value)) return previous;
        return new(round, normal.AsReadOnly())
        {
            Counts = counts, Bounties = bounties.AsReadOnly(), Leaders = leaders.AsReadOnly(), FromPreview = true
        };

        bool IsReward(SpawnPreview row, string name)
        {
            if (possible != null && !possible.Contains(name)) return true;
            foreach (var other in rows)
            {
                if (other.Type != row.Type) continue;
                var known = CaptureContract.Enemies[other.Enemy];
                if (known.Bounty == null) return false;
                if (known.Normal == null) return true;
            }
            if (possible != null && rows.All(p => p.Type == row.Type)) return false;
            return row.Type == 1;
        }
    }
}
