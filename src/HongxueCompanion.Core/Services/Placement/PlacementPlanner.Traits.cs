using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class PlacementPlanner
{
    private sealed partial class Job
    {
        private double ScoreTraits(Dictionary<string, (BoardCell Cell, Facing Facing)> pl, CovenantContext cov, double[] contactWeights,
            Dictionary<string, List<string>>? notes, ref double combat)
        {
            double stack = 0;
            bool agile = cov.Active.Contains("灵巧");
            foreach (var (n, pos) in pl)
            {
                var unit = Info[n];
                var (cell, facing) = pos;
                var (fx, fy) = PlacementCells.Vector(facing);
                var front = _occupants[Board.Slot(new(cell.Col + fx, cell.Row + fy))];
                var back = _occupants[Board.Slot(new(cell.Col - fx, cell.Row - fy))];
                var log = notes?[n];
                double before = combat;
                double positional = 0;
                if (unit.Around4 || agile && unit.Covenants.Contains("灵巧"))
                {
                    List<string>? targets = log is null ? null : [];
                    foreach (var (m, other) in pl)
                    {
                        if (Manhattan(cell, other.Cell) != 1) continue;
                        var ally = Info[m];
                        if (unit.Around4 && ally.Role != PlacementRole.Damage) continue;
                        combat += 3 * ally.Power * (unit.Around4 ? unit.AuraScale : Affinity(Stat.Aspd, ally.Role));
                        targets?.Add(m);
                    }
                    if (targets is { Count: > 0 })
                        log!.Add((unit.Around4 ? "周围四格增益 " : "灵巧光环（周围四格攻速）：") + string.Join("、", targets));
                }
                if (unit.SelfFront > 0 || unit.SelfBack > 0)
                {
                    bool forward = unit.SelfFront > 0;
                    var target = forward ? front : back;
                    double amount = forward ? unit.SelfFront : unit.SelfBack;
                    string condition = unit.Name switch
                    {
                        "旅骨" => "售价按3估算",
                        "佩佩" => "周围八格控制按3次估算",
                        _ => forward ? "自身及身前" : "自身及身后"
                    };
                    if (unit.Name == "佩佩") amount = Math.Min(unit.Cap, 3 * amount);
                    stack += Add(cov, n, unit.Covenants, amount, condition);
                    if (target is not null)
                    {
                        positional += Add(cov, n, Info[target].Covenants, amount, condition);
                        log?.Add($"{(forward ? "身前" : "身后")} {target}：自身和目标的已激活盟约各 +{amount:0.#} 层/回合");
                    }
                }
                else if (unit.RoundEnd)
                {
                    double value = RoundEndValue(unit, n, cell, front, pl, cov);
                    if (unit.Name == "罗比菈塔")
                    {
                        int count = 0;
                        foreach (var other in pl.Values) if (other.Cell.Row == cell.Row) count++;
                        if (count > 1) positional += value;
                        else stack += value;
                        log?.Add($"同一行 {count} 人");
                    }
                    else stack += value;
                }
                if (unit.NeedsRow)
                {
                    int count = 0;
                    foreach (var other in pl.Values) if (other.Cell.Row == cell.Row) count++;
                    if (count >= 3) { positional += 12; log?.Add($"同一行 {count} 人，触发"); }
                    else log?.Add($"同一行只有 {count} 人，未触发");
                }
                else if (unit.Name is "机械师" or "歌蕾蒂娅")
                {
                    stack += 12;
                    log?.Add("进入休整期时直接获得干员，无同排要求");
                }
                switch (unit.Name)
                {
                    case "涤火杰西卡":
                        log?.Add($"携带装备的干员每人贡献 {unit.StackAmount} 层，未知装备按已装备估算");
                        break;
                    case "帕拉斯" when front != null && Info[front].Melee:
                        combat += 6 + (_blockers[Board.Slot(pl[front].Cell)] ? 4 : 0);
                        log?.Add($"技能：身前 {front} 阻挡 +1、攻击 / 防御提升");
                        break;
                    case "莎草" when front != null && Info[front].SkillCasts > 0:
                        combat += unit.Trait.Contains("回复4点") ? 4 : 2;
                        log?.Add($"为身前 {front} 回复技力");
                        break;
                    case "凛御银灰":
                        // Includes the holder. A cap increase alone generates no layers.
                        stack += Amplify(cov, unit, unit);
                        log?.Add($"自身及身前一格谢拉格 / 灵巧干员叠层上限 +{unit.Boost:0}%");
                        if (front != null && (Info[front].Covenants.Contains("谢拉格") || Info[front].Covenants.Contains("灵巧")))
                        {
                            positional += Amplify(cov, unit, Info[front]);
                            log?.Add($"身前 {front} 叠层上限 +{unit.Boost:0}%");
                        }
                        break;
                    case "Mon3tr":
                    case "薇薇安娜":
                    case "归溟幽灵鲨":
                        List<string>? affected = log is null ? null : [];
                        foreach (var (m, other) in pl)
                        {
                            if (m == n) continue;
                            var ally = Info[m];
                            if (unit.Name == "薇薇安娜")
                            {
                                if (ally.Battle && ally.Cap > 0 && SharesCovenant(unit, ally))
                                    stack += Amplify(cov, unit, ally);
                                continue;
                            }
                            if (Chebyshev(cell, other.Cell) != 1) continue;
                            if (unit.Name == "归溟幽灵鲨")
                            {
                                if (ally.Covenants.Contains("阿戈尔") && ally.SkillCasts > 0)
                                    combat += unit.Trait.Contains("回复10点") ? 2 : 1;
                                continue;
                            }
                            if (!ally.Battle || ally.Cap <= 0) continue;
                            positional += Amplify(cov, unit, ally);
                            affected?.Add(m);
                        }
                        if (affected is { Count: > 0 }) log!.Add($"周围八格 {string.Join("、", affected)} 叠层上限 +{unit.Boost:0}%");
                        break;
                    case "阿米娅" when front != null && Info[front].StacksLayers:
                        var recipient = Info[front];
                        double extra = recipient.TriggersPerRound * unit.ExtraPerEvent * 0.8;
                        if (recipient.Rates.Length > 0)
                            foreach (var rate in recipient.Rates)
                                positional += Add(cov, n, rate.Name, (rate.Cap > 0 ? rate.Cap / rate.Amount * 0.8 : 1)
                                    * unit.ExtraPerEvent, "身前战斗叠层额外收益估算");
                        else positional += Add(cov, n, recipient.Covenants, extra, "身前战斗叠层额外收益估算");
                        log?.Add($"身前 {front} 每次叠层额外 +{unit.ExtraPerEvent}");
                        break;
                    case "华法琳" when front != null:
                        int casts = Info[front].SkillCasts;
                        positional += Add(cov, n, Info[front].Covenants, Math.Min(unit.Cap, casts * unit.StackAmount), "身前开技能估算");
                        log?.Add($"身前 {front} 开技能叠层（约 {casts} 次/回合）");
                        break;
                    case "铃兰":
                        for (int d = 1; d <= unit.FrontDistance; d++)
                        {
                            string? key = _occupants[Board.Slot(new(cell.Col + d * fx, cell.Row + d * fy))];
                            if (key is null || !Info[key].Trait.Contains("<获得时>")) continue;
                            var source = Info[key];
                            if (source.OnceRates.Length == 0)
                                positional += Add(cov, n, source.Covenants, source.OnceAmount, "重复获得时");
                            else foreach (var rate in source.OnceRates)
                                positional += Add(cov, n, rate.Name, rate.Amount, "重复获得时");
                            log?.Add($"身前第 {d} 格 {key} 每回合重复触发“获得时”");
                        }
                        break;
                    case "塞雷娅" when front != null && Info[front].RoundEnd:
                        double copied = RoundEndValue(Info[front], n, cell, front, pl, cov);
                        positional += copied;
                        log?.Add($"复制身前 {front} 的休整期结束时特质（叠层价值约 {copied:0.#}）");
                        break;
                    case "浊心斯卡蒂":
                        int allies = 0;
                        foreach (var (dx, dy) in unit.Offsets[(int)facing])
                            if ((dx != 0 || dy != 0) && _occupants[Board.Slot(new(cell.Col + dx, cell.Row + dy))] != null) allies++;
                        positional += Add(cov, n, unit.StackCovenants, Math.Min(unit.Cap, allies * unit.StackAmount), "范围内友方各部署一次");
                        log?.Add($"范围内 {allies} 名友方（每人 +{unit.StackAmount} 阿戈尔）");
                        break;
                }
                if (_idle[unit.Index] && combat == before && positional == 0) combat -= 12;
                stack += positional;
                if (unit.RoundEnd || unit.SelfFront > 0 || unit.SelfBack > 0 || unit.Name is "浊心斯卡蒂" or "华法琳") continue;
                if (unit.KillRange || unit.Name == "余")
                {
                    double contact = 0;
                    foreach (var (dx, dy) in unit.Name == "余" ? AroundEight : unit.Offsets[(int)facing])
                        contact += contactWeights[Board.Slot(new(cell.Col + dx, cell.Row + dy))];
                    if (unit.KillRange) stack += 1.8 * contact * unit.RangeScale;
                    else if (contact > 0) stack += Add(cov, n, unit.Covenants, unit.StackPerRound, "", record: false);
                    log?.Add($"范围内击倒 / 控制叠层：罩住拦截点及前方 1~2 格（{contact:0.0}）");
                    if (_ledger is null || contact == 0) continue;
                    if (unit.Rates.Length == 0)
                        Add(cov, n, unit.Covenants, unit.StackPerRound, "接敌时按上限75%估算");
                    foreach (var rate in unit.Rates) Add(cov, n, rate.Name, rate.PerRound, "接敌时按上限75%估算");
                    continue;
                }
                if (unit.Name == "乌啾")
                {
                    int count = 0;
                    foreach (var key in pl.Keys) if (Info[key].Covenants.Contains("乌萨斯")) count++;
                    stack += Add(cov, n, "乌萨斯", count * unit.StackAmount, "临时层数充足时转固定");
                }
                else if (unit.Name is "夜莺" or "流明")
                    stack += Add(cov, n, unit.Name == "夜莺" ? unit.Covenants : unit.StackCovenants,
                        unit.StackAmount * pl.Count, "按全员存活估算");
                else if (unit.Name == "折桠")
                    stack += Add(cov, n, "乌萨斯", unit.StackAmount, "临时层数充足时转固定");
                else if (unit.StackAmount > 0 && (unit.StacksSelf || unit.StackCovenants.Length > 0))
                {
                    if (unit.Rates.Length > 0)
                        foreach (var rate in unit.Rates)
                            stack += Add(cov, n, rate.Name, rate.PerRound, rate.Cap > 0 ? "战斗按上限75%估算" : "满足触发条件", !unit.Temporary);
                    else stack += Add(cov, n, unit.StacksSelf ? unit.Covenants : unit.StackCovenants,
                        unit.StackPerRound, unit.Cap > 0 ? "战斗按上限75%估算" : "满足触发条件", !unit.Temporary);
                }
            }
            foreach (var n in _pool)
            {
                var unit = Info[n];
                if (!unit.BenchOk || pl.ContainsKey(n)) continue;
                stack += 6 * cov.BestValue;
                if (_ledger is null) continue;
                if (unit.RoundEnd) RoundEndValue(unit, n, default, null, pl, cov);
                else Add(cov, n, unit.StackCovenants, unit.StackAmount, "整备区 · 首次主动刷新");
            }
            return stack;
        }

        private static readonly (int, int)[] AroundEight =
            [(-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];

        private static bool SharesCovenant(OpInfo first, OpInfo second)
        {
            foreach (var c in first.Covenants) if (second.Covenants.Contains(c)) return true;
            return false;
        }

        private double Amplify(CovenantContext cov, OpInfo amplifier, OpInfo target)
        {
            if (!target.Battle || target.Cap <= 0) return 0;
            double value = 0;
            if (target.Rates.Length > 0)
                foreach (var rate in target.Rates)
                    value += cov.LayerValue.GetValueOrDefault(rate.Name)
                        * (amplifier.Name == "薇薇安娜" ? amplifier.Boost : rate.Cap * amplifier.Boost / 100);
            else
                foreach (var name in target.Covenants)
                    value += cov.LayerValue.GetValueOrDefault(name)
                        * (amplifier.Name == "薇薇安娜" ? amplifier.Boost : target.Cap * amplifier.Boost / 100);
            return 0.8 * value;
        }
    }
}
