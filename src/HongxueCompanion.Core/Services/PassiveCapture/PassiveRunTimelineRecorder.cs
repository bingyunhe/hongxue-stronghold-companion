using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services.PassiveCapture;

public sealed record RunEffect(string Name, string Description, bool Bounty, int BountyCount = 0, int BountyRounds = 0)
{
    public static RunEffect FromBounty(string name, string description, int rounds)
    {
        if (rounds is not (1 or 2 or -1))
            throw new InvalidDataException($"悬赏「{name}」的生效回合数无效：{rounds}");
        var match = Regex.Match(description, @"添加(\d+)[只个名]");
        if (!int.TryParse(match.Groups[1].Value, out int count) || count <= 0)
            throw new InvalidDataException($"无法解析悬赏「{name}」的敌人数量。");
        return new(name, description, true, count, rounds);
    }
}
public sealed class RunEffectCatalog(IReadOnlyDictionary<string, RunEffect> entries)
{
    private static readonly RunEffect Unknown = new("未知局内增益", "暂未收录效果说明", false);
    public RunEffect Resolve(MatchEffect effect) => effect.Index < CaptureContract.EffectKeys.Length
        ? entries.GetValueOrDefault(CaptureContract.EffectKeys[effect.Index], Unknown) : Unknown;
}

public sealed record RunUnit(string Name, bool Elite, int Col, int Row)
{
    public Facing? Facing { get; init; }
    public ushort[] Equipment { get; init; } = [];
}
public sealed record RunEquipmentChange(string Kind, ushort EquipId, string? Operator = null);
public sealed record RunEnemy(string Name, string Kind, int Count)
{
    internal static RunEnemy[] FromPreview(RoundEnemyInfo preview) =>
        [.. preview.EnumerateEnemies().Select(e => new RunEnemy(e.Name,
            e.Bounty ? "悬赏" : preview.Leaders.Contains(e.Name) ? "领袖" : "常规", e.Count))];

    internal static RoundEnemyInfo ToPreview(int round, RunEnemy[] enemies)
    {
        string[] Names(string kind) => [.. enemies.Where(e => e.Kind == kind).Select(e => e.Name)];
        Dictionary<string, int> Counts(bool bounty) => enemies.Where(e => (e.Kind == "悬赏") == bounty)
            .GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.First().Count);
        return new RoundEnemyInfo(round, Names("常规"))
        {
            Leaders = Names("领袖"), Counts = Counts(false), FromPreview = true
        }.WithBounties(Counts(true));
    }
}
public sealed record RunBond(string Name, bool Active, int Count, int Layers, int Delta, bool WasActive);
public sealed record RunAction(string Kind, string Name, int Money);
public sealed class RunRound
{
    public int Round { get; init; }
    public string Category { get; init; } = "";
    public string MapId { get; init; } = "";
    public bool Locked { get; set; }
    public bool Boss { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BossDamageReport? BossDamage { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BoardSide? BossSide { get; set; }
    public RunUnit[] Units { get; set; } = [];
    public ushort[]? Stored { get; set; }
    public List<RunEquipmentChange> GearChanges { get; init; } = [];
    public int? Level { get; set; }
    public bool Upgraded { get; set; }
    public int? Balance { get; set; }
    public int? PaidRefreshes { get; set; }
    public int? FreeRefreshes { get; set; }
    public int? StartHp { get; set; }
    public int? Hp { get; set; }
    public int? HpCost { get; set; }
    public RunEnemy[] Escaped { get; set; } = [];
    [JsonIgnore] public int? HpDelta => Round == 1 && Hp > StartHp ? -HpCost : Hp - StartHp ?? -HpCost;
    [JsonIgnore] public int Damage => HpCost is > 0 ? HpCost.Value : Math.Max(0, -HpDelta ?? 0);
    public RunEnemy[] Enemies { get; set; } = [];
    public RunBond[] Bonds { get; set; } = [];
    public List<RunEffect> Effects { get; init; } = [];
    public List<RunAction> Actions { get; init; } = [];
    public int Operations { get; set; }
    public long ActiveMs { get; set; }
    [JsonIgnore] public int Gain => Actions.Sum(a => Math.Max(a.Money, 0));
    [JsonIgnore] public int Spend => Actions.Sum(a => Math.Max(-a.Money, 0));
    [JsonIgnore] public bool Turnover => Gain >= 20 && Spend >= 20;
    [JsonIgnore] public double Apm => ActiveMs > 0 ? Operations * 60000d / ActiveMs : 0;
}

public sealed record RunTimeline(Guid Id, DateTimeOffset Start, DateTimeOffset End, string Mode,
    string Boss, string HiddenBoss, RunRound[] Rounds)
{
    public string[]? Bans { get; init; }
    public string[]? Diy { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EndEstimated { get; init; }
    [JsonIgnore] public int? FinalHp => Rounds.LastOrDefault(r => r.Hp.HasValue)?.Hp;
    [JsonIgnore] public int TotalDamage => Rounds.Sum(r => r.Damage);
    [JsonIgnore] public int? FinalLevel => Rounds.LastOrDefault(r => r.Level.HasValue)?.Level;
    [JsonIgnore] public int? PeakRound => Rounds.Where(r => r.Level.HasValue).MaxBy(r => r.Level)?.Round;
    [JsonIgnore] public int Gain => Rounds.Sum(r => r.Gain);
    [JsonIgnore] public int Spend => Rounds.Sum(r => r.Spend);
    [JsonIgnore] public int Operations => Rounds.Sum(r => r.Operations);
    [JsonIgnore] public double Apm => Rounds.Sum(r => r.ActiveMs) is > 0 and var ms ? Operations * 60000d / ms : 0;
}

// Consume accepted envelopes in stream order, before dispatcher coalescing.
public sealed class PassiveRunTimelineRecorder(RunEffectCatalog catalog)
{
    private readonly List<RunRound> rounds = [];
    private readonly HashSet<MatchEffect> seenEffects = [];
    // Keep the draft's instance IDs in the same order as the first appearances in RunRound.Effects.
    private readonly List<MatchEffect> effects = [];
    private RunTimelineDraft? context;
    private EconomyState? economy;
    private ImmutableArray<Piece> roster;
    private List<(ushort Id, string? Owner)>? gear;
    private long? lastAction;
    private long burstStart;
    private long? lastCombatSave;
    private long generation;
    public Func<PassiveMatchSnapshot, BoardSide?>? ReadBossSide { get; init; }
    internal bool Checkpoint { get; private set; }
    internal bool IsAttached => context != null;
    internal RunEffectCatalog Catalog { get; set; } = catalog;

    internal RunTimelineDraft? Draft(DateTimeOffset now) => context is null ? null :
        context with { UpdatedAt = now, Rounds = [.. rounds], Effects = [.. effects] };

    internal void Restore(RunTimelineDraft draft, long matchGeneration)
    {
        context = draft;
        generation = matchGeneration;
        lastCombatSave = null;
        rounds.Clear();
        rounds.AddRange(draft.Rounds);
        effects.Clear();
        effects.AddRange(draft.Effects);
        seenEffects.Clear();
        seenEffects.UnionWith(draft.Effects);
        // No economy, roster or action-time delta can be inferred across a disconnect.
        economy = null;
        roster = default;
        gear = null;
        lastAction = null;
    }

    internal void Detach() => context = null;

    internal RunTimeline? Observe(Envelope frame, PassiveMatchSnapshot snapshot, DateTimeOffset now)
    {
        var e = frame.Event;
        Checkpoint = false;
        if (e.Kind == EventKind.Opening)
        {
            if (snapshot.ViewOwnership != ViewOwnership.Own)
            {
                Detach();
                return null;
            }
            // A matching re-entry has already restored this generation before Observe.
            if (context == null || generation != snapshot.MatchGeneration)
            {
                var opening = snapshot.OpeningEnemies;
                Restore(new(now, now, snapshot.Mode ?? "", snapshot.MapId ?? "", opening?.BossName ?? "",
                    opening?.HiddenBossName ?? "", [.. opening?.EnemyTypes ?? []], [.. snapshot.Bans.Value.AsSpan()],
                    snapshot.BanMode, [.. snapshot.Diy.AsSpan()], [.. snapshot.Waves], [], []), snapshot.MatchGeneration);
                gear = [];
            }
            Checkpoint = true;
        }
        if (context == null || e.Room || snapshot.MatchGeneration != generation) return null;
        if (e.Kind == EventKind.Plan)
        {
            if (snapshot.Round.Freshness != DataFreshness.Complete || snapshot.Round.Value?.Phase is 7 or 8) return null;
            context = context with
            {
                PlannedRounds = [.. snapshot.PlannedRounds.Values.OrderBy(p => p.Round)
                    .Select(p => new PlannedRoundDraft(p.Round, RunEnemy.FromPreview(p)))]
            };
            Checkpoint = true;
            return null;
        }
        foreach (var (number, report) in snapshot.BossDamage)
        {
            EnsureRounds(number, snapshot);
            var target = rounds[number - 1];
            if (ReferenceEquals(target.BossDamage, report)) continue;
            target.BossDamage = report;
            target.Boss = true;
            if (e.Round?.Phase is 7 or 8 || number < e.Round?.Round) target.Locked = true;
            if (e.Kind != EventKind.BossCombat || lastCombatSave == null || frame.Timestamp - lastCombatSave >= 2000 || report.Defeated)
            {
                Checkpoint = true;
                lastCombatSave = frame.Timestamp;
            }
        }
        if (e.Kind == EventKind.BossCombat)
        {
            if (rounds.Count > 0 && rounds.Count == snapshot.Round.Value?.Round) RecordHealth(rounds[^1], e);
            return null;
        }
        if (e.Round?.Phase is 7 or 8)
        {
            if (e.View == ViewOwnership.Own && rounds.LastOrDefault(r => r.Locked) is { } last)
                RecordHealth(last, e);
            var completed = Draft(now)!.Complete(now);
            Detach();
            return completed;
        }
        if (snapshot.ViewOwnership != ViewOwnership.Own || snapshot.Round is not
            { Freshness: DataFreshness.Complete, Value: { Round: > 0 } stage })
        {
            roster = default;
            gear = null;
            economy = null;
            lastAction = null;
            return null;
        }
        EnsureRounds(stage.Round, snapshot);
        var row = rounds[^1];
        if (row.Round != stage.Round) return null;
        // Settlement often first arrives with the next preparation, after the board was locked.
        var prior = rounds.Count > 1 ? rounds[^2] : null;
        bool previousResult = prior?.Locked == true && !row.Locked && stage.Phase is not (4 or 6 or 104)
            && (e.HpCost is > 0 || !e.Escaped.IsDefaultOrEmpty || row.Hp == null && e.Hp.HasValue);
        if (previousResult)
        {
            RecordHealth(prior!, e);
            row.StartHp = prior!.Hp;
        }
        if (row.Locked)
        {
            RecordHealth(row, e);
            if (stage.Phase is 4 or 6 or 104)
            {
                if (!e.Effects.IsDefaultOrEmpty) Checkpoint |= RecordEffects(row, e.Effects);
                if (snapshot.Preview is { BountyCounts.Count: > 0 } late && late.Round == row.Round)
                    RecordNewBounties(row, late);
            }
            return null;
        }
        // 开局准备前的 0 是占位值，不能用作首回合生命基线。
        if (row.Round == 1 && row.StartHp is null or 0)
            row.StartHp = e.Hp is > 0 ? e.Hp : null;
        else row.StartHp ??= prior?.Hp ?? e.Hp;
        if (previousResult) row.Hp = e.Hp ?? row.StartHp;
        else RecordHealth(row, e);
        if (e.Economy is { } current)
        {
            if (current.Level is >= 1 and <= 6)
            {
                row.Upgraded |= current.Level > (row.Level ?? prior?.Level ?? current.Level);
                row.Level = current.Level;
            }
            row.Balance = current.Money;
            row.FreeRefreshes ??= 0;
            row.PaidRefreshes ??= 0;
        }
        if (!e.Pieces.IsDefault && !e.Equips.IsDefault) RecordGear(row, e, snapshot.Diy);
        if (snapshot.Preview is { } preview && preview.Round == row.Round)
        {
            if (e.Kind is EventKind.Scene or EventKind.Opening)
                row.Enemies = RunEnemy.FromPreview(preview);
            else if (e.Kind is EventKind.Preparation or EventKind.Purchase && stage.Phase is null or 3 or 102)
                RecordNewBounties(row, preview);
        }
        RecordEffects(row, snapshot.Effects);

        bool rest = stage.Phase is 3 or 102;
        if (!rest) lastAction = null;
        int money = e.Economy != null && economy != null ? e.Economy.Money - economy.Money : 0;
        int before = row.Actions.Count;
        if (rest && e.Kind is EventKind.Purchase or EventKind.Preparation or EventKind.Movement)
        {
            bool trade = !roster.IsDefault && !e.Pieces.IsDefault && Trades(row, roster, e.Pieces, snapshot.Diy);
            string? action = null;
            if (e.Kind == EventKind.Movement && !roster.IsDefault && !e.Pieces.IsDefault &&
                e.Pieces.Any(piece => PassiveChessCatalog.Slot(piece) != null &&
                    !roster.Any(old => old.ChessId == piece.ChessId && old.Position == piece.Position))) action = "换位";
            else if (!trade && e.Kind == EventKind.Purchase) action = "买入";
            else if (!trade && e.Economy is { } shop && economy != null)
            {
                if (shop.Level > economy.Level || shop.UpgradeCost < economy.UpgradeCost && money < 0) action = "升级";
                else if (shop.FreeRefresh < economy.FreeRefresh ||
                    !shop.Slots.Select(s => s.ChessId).SequenceEqual(economy.Slots.Select(s => s.ChessId)))
                {
                    action = "刷新";
                    if (shop.FreeRefresh < economy.FreeRefresh || money >= 0) row.FreeRefreshes++;
                    else row.PaidRefreshes++;
                }
            }
            if (action != null) row.Actions.Add(new(action, "", 0));
            if (trade || action != null)
            {
                row.Operations++;
                // Time between consecutive actions only. Long idle intervals start a new burst.
                if (lastAction == null || frame.Timestamp - lastAction > 10000)
                {
                    burstStart = frame.Timestamp;
                    row.ActiveMs += 1000;
                }
                else
                {
                    row.ActiveMs += Math.Max(1000, frame.Timestamp - burstStart) - Math.Max(1000, lastAction.Value - burstStart);
                }
                lastAction = frame.Timestamp;
            }
        }
        if (money != 0)
        {
            if (row.Actions.Count == before) row.Actions.Add(new(money > 0 ? "获取" : "消费", "", money));
            else row.Actions[before] = row.Actions[before] with { Money = money };
        }
        if (e.Economy != null) economy = e.Economy;
        if (!e.Pieces.IsDefault) roster = e.Pieces;
        else if (e.Economy != null) roster = default;
        if (stage.Phase is not (4 or 6 or 104)) return null;
        row.Locked = true;
        Checkpoint = true;
        row.Boss = row.BossDamage != null || stage.Phase is 6 or 104;
        if (row.Boss && !context.Solo)
            row.BossSide = stage.Side switch
            {
                FieldSide.Left => BoardSide.Left,
                FieldSide.Right => BoardSide.Right,
                _ => ReadBossSide?.Invoke(snapshot)
            };
        var previous = rounds.Count > 1 ? rounds[^2].Bonds.ToDictionary(b => b.Name) : [];
        row.Bonds = [.. snapshot.Bonds.Select(b =>
        {
            var old = previous.GetValueOrDefault(b.Name);
            return new RunBond(b.Name, b.Active, b.Count, b.Layers, b.Layers - (old?.Layers ?? 0), old?.Active == true);
        })];
        List<RunUnit> units = [];
        foreach (var piece in roster.AsSpan())
        {
            if (PassiveChessCatalog.Slot(piece) is not { } slot) continue;
            var unit = PassiveChessCatalog.Resolve(piece.ChessId, snapshot.Diy);
            units.Add(new(unit?.OperatorName ?? "未知干员", unit?.IsElite ?? false, slot.Col, slot.Row)
            {
                Equipment = piece.Equipment.AsSpan().ToArray(),
                Facing = slot.Row < 0 ? null : piece.Direction switch
                {
                    0 => Facing.Up,
                    1 => Facing.Right,
                    2 => Facing.Down,
                    3 => Facing.Left,
                    _ => null
                }
            });
        }
        row.Units = [.. units];
        return null;
    }

    private void EnsureRounds(int count, PassiveMatchSnapshot snapshot)
    {
        while (rounds.Count < count)
        {
            int number = rounds.Count + 1;
            rounds.Add(new() { Round = number, MapId = context!.MapId,
                Category = snapshot.Waves.FirstOrDefault(w => w.Round == number).Category });
            lastAction = null;
        }
    }

    private bool RecordEffects(RunRound row, ImmutableArray<MatchEffect> incoming)
    {
        int before = effects.Count;
        foreach (var effect in incoming)
        {
            if (!seenEffects.Add(effect)) continue;
            effects.Add(effect);
            row.Effects.Add(Catalog.Resolve(effect));
        }
        return effects.Count != before;
    }

    private void RecordNewBounties(RunRound row, RoundEnemyInfo preview)
    {
        foreach (var (name, count) in preview.BountyCounts)
        {
            if (row.Enemies.Any(enemy => enemy.Kind == "悬赏" && enemy.Name == name && enemy.Count == count)) continue;
            row.Enemies = RunEnemy.FromPreview(preview);
            Checkpoint = true;
            return;
        }
    }

    private static void RecordHealth(RunRound row, CaptureEvent e)
    {
        if (e.HpCost is > 0 || row.HpCost == null) row.HpCost = e.HpCost;
        if (e.Hp.HasValue) row.Hp = e.Hp;
        else if (e.HpCost is > 0 && row.StartHp.HasValue) row.Hp = row.StartHp - e.HpCost;
        if (e.Escaped.IsDefaultOrEmpty) return;
        row.Escaped = [.. e.Escaped.Select(item =>
        {
            var entry = CaptureContract.Enemies[item.Enemy];
            return new RunEnemy(entry.Normal ?? entry.Bounty!, "漏怪", item.Count);
        })];
    }

    private void RecordGear(RunRound row, CaptureEvent e, ImmutableArray<DiySlot> diy)
    {
        // Compare multisets, not positions. Moving a unit or sorting the rack is not a trade.
        List<(ushort Id, string? Owner)> current = [];
        foreach (var item in e.Equips) current.Add((item.EquipId, null));
        foreach (var piece in e.Pieces)
        {
            if (piece.Equipment.IsDefaultOrEmpty) continue;
            var owner = PassiveChessCatalog.Resolve(piece.ChessId, diy)?.OperatorName ?? "未知干员";
            foreach (var id in piece.Equipment) current.Add((id, owner));
        }
        row.Stored = [.. e.Equips.Select(i => i.EquipId)];
        var removed = gear;
        gear = current;
        if (removed == null) return;
        var added = current.Where(item => !removed.Remove(item)).ToList();
        foreach (var item in added)
        {
            int index = removed.FindIndex(old => old.Id == item.Id);
            if (index >= 0)
            {
                if (removed[index].Owner is { } from) row.GearChanges.Add(new("拆下", item.Id, from));
                removed.RemoveAt(index);
            }
            else
            {
                var spec = PassiveEquipmentCatalog.Resolve(item.Id);
                bool merged = false;
                if (spec.Elite)
                {
                    // A purchase may directly complete a pair, so only one component may have been visible.
                    var recipe = PassiveEquipmentCatalog.Fusion(item.Id);
                    for (int i = 0; i < 2; i++)
                    {
                        int material = removed.FindIndex(old => recipe is { } pair
                            ? old.Id == (i == 0 ? pair.First : pair.Second)
                            : PassiveEquipmentCatalog.Resolve(old.Id) == (spec.Name, false));
                        if (material < 0) continue;
                        removed.RemoveAt(material);
                        merged = true;
                    }
                }
                row.GearChanges.Add(new(merged ? "合成精锐" : "获得", item.Id));
            }
            if (item.Owner != null) row.GearChanges.Add(new("穿戴", item.Id, item.Owner));
        }
        foreach (var item in removed) row.GearChanges.Add(new("消耗", item.Id, item.Owner));
    }

    private static bool Trades(RunRound row, ImmutableArray<Piece> old, ImmutableArray<Piece> current, ImmutableArray<DiySlot> diy)
    {
        Dictionary<string, (int Copies, int Elite)> Inventory(ImmutableArray<Piece> pieces)
        {
            Dictionary<string, (int Copies, int Elite)> counts = [];
            foreach (var piece in pieces)
            {
                if (PassiveChessCatalog.Resolve(piece.ChessId, diy) is not { } unit) continue;
                var (copies, elite) = counts.GetValueOrDefault(unit.OperatorName);
                counts[unit.OperatorName] = (copies + (unit.IsElite ? 3 : 1), elite + (unit.IsElite ? 1 : 0));
            }
            return counts;
        }
        var a = Inventory(old);
        var b = Inventory(current);
        int before = row.Actions.Count;
        foreach (string name in a.Keys.Union(b.Keys))
        {
            var from = a.GetValueOrDefault(name);
            var to = b.GetValueOrDefault(name);
            int delta = to.Copies - from.Copies;
            int lost = Math.Max(0, from.Elite - to.Elite);
            for (int i = 0; i < lost; i++) row.Actions.Add(new("卖出", name + "（精锐）", 0));
            delta += lost * 3;
            for (int i = 0; i < Math.Abs(delta); i++) row.Actions.Add(new(delta > 0 ? "买入" : "卖出", name, 0));
            for (int i = from.Elite; i < to.Elite; i++) row.Actions.Add(new("精锐合成", name, 0));
        }
        return before != row.Actions.Count;
    }
}
