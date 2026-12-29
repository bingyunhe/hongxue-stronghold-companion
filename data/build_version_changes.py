"""Build the current season's chronological catalogue changes from local game tables."""
import argparse
from datetime import date, datetime, time, timedelta, timezone
import json
from pathlib import Path
import re

from build_round_routes import MAP_IDS
from fetch_spdatabase import (build_enemy_name_map, process_equipment, process_operators,
                              strip_rich_text)
from output_batch import commit_batch, validate_paths
import upstream

SEASON = "act3autochess"
CATEGORIES = ("干员", "装备", "盟约", "策略", "首领", "敌人", "机变", "其他")
CHINA = timezone(timedelta(hours=8))
# Map weights and global modifiers have no individual portrait. Use the special enemy category.
SPECIAL_ICON = "icons/enemy_types/SPECIAL.png"


def read(path):
    return json.loads(path.read_bytes())


def normalize_field(text):
    # Only discard layout padding after a game tag, never spaces within the body.
    return re.sub(r"(<[^<>\r\n]+>)[ \t]+", r"\1", text)


def bond_text(season, bond):
    key = bond.get("effectId")
    effect = season["effectInfoDataDict"].get(key)
    if not effect or not effect["effectDesc"]:
        return {"说明": strip_rich_text(bond["desc"])}
    values = {x["key"]: x["value"] for buff in season["effectBuffInfoDataDict"][key]
              for x in buff["blackboard"]}

    def formula(match):
        param = season["effectDescParamDataDict"][key]["descParamInfos"][int(match[1])]
        scale = 100 if match[2] else 1
        base = values[param["descParamBase"]] * scale
        step = values[param["descParamPerStack"]] * scale
        return f"({base:g}{step:+g}×层数)" + ("%" if match[2] else "")

    return {"效果": re.sub(r"\{(\d+):[0.]+(%?)\}", formula, strip_rich_text(effect["effectDesc"]))}


def catalogue(season, meta, chars, enemies, data):
    rows = {}

    def add(category, key, name, icon, fields, kind=None):
        identity = (category, key)
        if identity in rows:
            raise ValueError(f"重复版本词条 {identity}")
        def translate(text):
            return re.sub(r"enemy_[A-Za-z0-9_]+", lambda match: enemies[match[0]], str(text))

        rows[identity] = dict(category=category, key=key, name=translate(name), iconPath=icon,
                              kind=kind or category, fields={k: normalize_field(translate(v)) for k, v in fields.items()})

    shops = {v.get("tmplId") or v["charId"]: v for v in season["charShopChessDatas"].values()}
    modules = read(data / "loadout_icons.json")["modules"]
    for op in process_operators(chars, season, meta["bondInfoDict"]):
        shop = shops[op["_identity"]]
        module = shop["defaultUniEquipId"]
        fields = {"阶位": op["tier"], "核心盟约": "、".join(op["coreCovenants"]) or "无",
                  "附加盟约": "、".join(op["additionalCovenants"]) or "无"}
        for phase, label in (("normal", "普通特质"), ("elite", "精锐特质")):
            fields[label] = "\n".join(f'{t["traitType"]} · {t["traitDescription"]}'
                                      for t in op[phase]["traits"]) or "无"
        fields["默认技能"] = f'技能 {shop["defaultSkillIndex"] + 1}'
        fields["默认模组"] = modules[module]["name"] if module else "无"
        add("干员", op["_identity"], op["name"], op["iconPath"], fields)

    for item in process_equipment(season):
        add("装备", item["name"], item["name"], item["iconPath"],
            {"阶位": item["tier"], "价格": item["price"], "普通效果": item["normal"]["effectDescription"],
             "精锐效果": item["elite"]["effectDescription"] or "无"})

    for key, bond in season["bondInfoDict"].items():
        name = bond["name"]
        kind = "核心盟约" if meta["bondInfoDict"][key]["bondType"] == "SEASON" else "附加盟约"
        add("盟约", key, name, f"icons/covenants/{name}.png",
            {"激活人数": bond["activeCount"], **bond_text(season, bond)}, kind)

    for key, band in season["bandDataListDict"].items():
        title, description = strip_rich_text(band["bandDesc"]).split("\n", 1)
        skill = season["skillInfoDataDict"].get(band["effectId"], {})
        params = skill.get("unlockParam") or []
        unlock = "直接解锁"
        if params:
            if skill["unlockType"] == "band_skill_load_by_bond_act_count":
                unlock = f'【{meta["bondInfoDict"][params[0]]["name"]}】激活人数达到 {params[1]}'
            else:
                template = {"band_skill_load_by_shop_lv": "调度中心达到 {} 级",
                            "band_skill_load_by_round": "第 {} 回合",
                            "band_skill_load_by_coin_cost": "累计消耗 {} 资金"}[skill["unlockType"]]
                unlock = template.format(*params)
        add("策略", key, title.strip("【】"), f"icons/strategies/{key}.png",
            {"初始生命": band["totalHp"], "效果": description, "技能解锁": unlock})

    bosses = {b["name"]: b["iconPath"] for b in read(data / "bosses.json")["bosses"]}
    for key, boss in season["bossInfoDict"].items():
        info = meta["bossInfoDict"][key]
        name = enemies[info["handbookEnemyId"]]
        icon = bosses.get(name, f'icons/bosses/{info["enemyId"]}.png')
        add("首领", key, name, icon, boss["bloodDataDict"], "隐秘核心" if boss["isHidingBoss"] else "首领")

    bounties = {v["id"]: v["icon"] for v in read(data / "bounties.json")["entries"]}
    tactics = {v["id"]: v["iconPath"] for v in read(data / "tactics.json")}
    for key, effect in season["effectInfoDataDict"].items():
        kind = {"ENEMY": "敌方强化", "ENEMY_GAIN": "悬赏", "BUFF_GAIN": "战术"}.get(effect["effectType"])
        if not kind:
            continue
        icon = bounties.get(key) or tactics.get(key) or SPECIAL_ICON
        fields = {"效果": strip_rich_text(effect["effectDesc"])}
        if kind == "悬赏":
            fields["资金"] = effect["enemyPrice"]
        add("其他" if kind == "敌方强化" else "机变", key.removeprefix("aceffect_enemy_"),
            effect["effectName"], icon, fields, kind)

    def companions(keys):
        return "、".join(enemies[i] for i in keys or []) or "无"

    for key, enemy in season["specialEnemyInfoDict"].items():
        add("敌人", key.removeprefix("enemy_"), enemies[key], f"icons/enemies/{key}.png",
            {"类型": meta["enemyTypeDatas"][enemy["type"]]["name"], "权重": enemy["randomWeight"],
             "出场": "前半程" if enemy["isInFirstHalf"] else "后半程",
             "普通随行": companions(enemy["attachedNormalEnemyKeys"]),
             "精英随行": companions(enemy["attachedEliteEnemyKeys"])}, "特殊敌人")

    # Pool membership and special encounters are independent, even for the same enemy.
    for pool, keys in season["enemyInfoDict"].items():
        for key in keys:
            add("敌人", pool + ":" + key.removeprefix("enemy_"), enemies[key], f"icons/enemies/{key}.png",
                {"所属敌人池": meta["enemyTypeDatas"][pool]["name"]}, "敌人池")

    maps = {v["id"]: v["name"] for v in read(data / "garrison_maps.json")["maps"]}
    for key, stage in season["stageDatasDict"].items():
        name = maps[MAP_IDS[key.rsplit("_", 1)[1]]]
        add("其他", key, name, SPECIAL_ICON, {"抽取权重": stage["weight"]}, "地图")
    return rows


def changes(before, after):
    result = []
    for identity in dict.fromkeys([*after, *before]):
        old, new = before.get(identity), after.get(identity)
        if old == new:
            continue
        row = (new or old).copy()
        row.pop("fields")
        previous = old["fields"] if old else {}
        current = new["fields"] if new else {}
        if previous == current:
            continue
        row.update(change="新增" if not old else "移除" if not new else "调整",
                   before=previous, after=current)
        if row["category"] == "首领":
            row["percent"] = {k: round(100 * (int(v) / int(previous[k]) - 1), 3)
                              for k, v in current.items() if int(previous.get(k, 0))}
            for mode, field in (("mode_single_20", "multiplier"), ("mode_multi_abyss", "abyssMultiplier")):
                if mode in row["percent"]:
                    row[field] = round(int(current[mode]) / int(previous[mode]), 3)
        result.append(row)
    return sorted(result, key=lambda v: (CATEGORIES.index(v["category"]), ("新增", "移除", "调整").index(v["change"])))


def timeline(schedule, catalogues, archive, notes, as_of=None):
    if archive and archive["season"] != SEASON:
        raise ValueError("不能混合不同赛季的版本记录")
    starts = {key: row["startTime"] for key, row in schedule.items()
              if row["activityId"] == SEASON and key in catalogues}
    if not starts:
        raise ValueError("没有可用的本赛季版本")
    if len(set(starts.values())) != len(starts):
        raise ValueError("版本开始时间重复")

    # Only the latest full catalogue is needed, even after older upstream buckets expire.
    records = [dict(v) for v in archive.get("versions", [])]
    snapshot = archive.get("snapshot")
    previous = {(r["category"], r["key"]): r for r in snapshot} if snapshot is not None else None
    if records and previous is None:
        raise ValueError("旧归档缺少快照，请用原版数据重新生成")
    latest = records[-1]["id"].split("@")[0] if records else None
    for key in sorted(starts, key=starts.get):
        start = starts[key]
        if key != latest and records and start <= records[-1]["startTime"]:
            if any(v["id"] == key for v in records):
                continue
            raise ValueError(f"无法在归档中插入版本 {key}")
        rows = catalogues[key]
        delta = changes(previous, rows) if previous is not None else []
        node = key
        if key == latest:
            if not delta:
                continue
            day = as_of or datetime.now(CHINA).date()
            node = f"{key}@{day}"
            # The upstream gives no patch time. Keep multiple observations on one day ordered.
            start = max(int(datetime.combine(day, time(), CHINA).timestamp()), records[-1]["startTime"] + 1)
            if datetime.fromtimestamp(start, CHINA).date() != day:
                raise ValueError("热修日期早于已归档节点")
            count = sum(v["id"].split("#")[0] == node for v in records)
            if count:
                node += f"#{count + 1}"
        counts = {category: len({k.split(":")[-1] if category == "敌人" else k
                                 for c, k in rows if c == category}) for category in CATEGORIES}
        records.append(dict(id=node, startTime=start, baseline=previous is None, counts=counts,
                            changes=delta, summary="赛季初始阵容" if previous is None else f"{len(delta)} 条变动",
                            notes=[]))
        previous = rows
    for record in records:
        if record["id"] in notes:
            note = notes[record["id"]]
            record["summary"] = note.get("summary", record["summary"])
            record["notes"] = note.get("notes", [])
    return {"season": SEASON, "versions": records, "snapshot": list(previous.values())}


def add_missing_profiles(report, data, game, handbook):
    # Removed pool members may have no entry in the current recognition roster.
    current = {e["enemyId"] for e in read(data / "enemies.json")["enemies"]}
    missing = [r for v in report["versions"] for r in v["changes"]
               if r["kind"] == "敌人池" and "profile" not in r and Path(r["iconPath"]).stem not in current]
    if not missing:
        return
    database = read(game / "levels/enemydata/enemy_database.json")
    stats = {e["Key"]: e["Value"][0]["enemyData"] for e in database["enemies"]}
    for row in missing:
        key = Path(row["iconPath"]).stem
        enemy = stats[key]
        profile = {k: enemy["attributes"][k]["m_value"] for k in (
            "maxHp", "atk", "def", "magicResistance", "attackSpeed", "baseAttackTime", "moveSpeed", "massLevel")}
        profile.update(enemyId=key, name=row["name"], iconPath=row["iconPath"],
                       motion={"WALK": "地面", "FLY": "飞行"}[enemy["motion"]["m_value"]],
                       attackType={"MELEE": "近战", "RANGED": "远程", "NONE": "不攻击"}[enemy["applyWay"]["m_value"]],
                       lifePointReduce=enemy["lifePointReduce"]["m_value"],
                       abilities=[strip_rich_text(a["text"]) for a in handbook["enemyData"][key]["abilityList"]])
        row["profile"] = profile


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--gamedata", required=True, type=Path)
    parser.add_argument("--output", type=Path, default=upstream.DATA)
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--archive", type=Path)
    source.add_argument("--original-buckets", type=Path, help="首次拆分时使用的热修前赛季分桶")
    parser.add_argument("--as-of", type=date.fromisoformat, help="原地热修日期，默认为北京时间检测日")
    args = parser.parse_args(argv)
    table = upstream.table(args.gamedata, "activity_table")
    meta = table["autoChessData"]
    chars = upstream.table(args.gamedata, "character_table")
    handbook = upstream.table(args.gamedata, "enemy_handbook_table")
    enemies = build_enemy_name_map(handbook)
    data = args.output if (args.output / "loadout_icons.json").is_file() else upstream.DATA

    def build(buckets):
        return {key: catalogue(season, meta, chars, enemies, data) for key, season in buckets.items()}

    target = args.output / "version_changes.json"
    if args.original_buckets:
        archive = timeline(meta["versionInfoDict"], build(read(args.original_buckets)), {}, {})
    else:
        archive = read(args.archive or target) if args.archive or target.exists() else {}
    notes = args.output / "version_notes.json"
    raw = notes.read_text(encoding="utf-8-sig").strip() if notes.exists() else ""
    rows = build(table["activity"]["AUTOCHESS"][SEASON])
    report = timeline(meta["versionInfoDict"], rows, archive, json.loads(raw) if raw else {}, args.as_of)
    add_missing_profiles(report, data, args.gamedata, handbook)
    icons = {row["iconPath"] for v in report["versions"] for row in v["changes"]}
    icons.update(row["iconPath"] for row in report["snapshot"])
    for icon in validate_paths(data, icons):
        if not (data / icon).is_file():
            raise ValueError(f"缺少版本图标 {icon}")
    args.output.mkdir(exist_ok=True, parents=True)
    content = json.dumps(report, ensure_ascii=False, indent=2, allow_nan=False) + "\n"
    commit_batch(args.output, {target.name: content.encode("utf-8")})


if __name__ == "__main__":
    main()
