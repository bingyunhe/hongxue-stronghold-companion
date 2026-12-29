"""Build the current season's chronological catalogue changes from local game tables."""
import argparse
import json
from pathlib import Path
import re

from build_round_routes import MAP_IDS
from fetch_spdatabase import (build_enemy_name_map, process_equipment, process_operators,
                              strip_rich_text)
from output_batch import commit_batch, validate_paths
import upstream

SEASON = "act3autochess"
CATEGORIES = ("干员", "装备", "盟约", "策略", "首领", "敌人", "机变")
# Map weights and global modifiers have no individual portrait. Use the special enemy category.
SPECIAL_ICON = "icons/enemy_types/SPECIAL.png"


def read(path):
    return json.loads(path.read_bytes())


def bond_text(season, bond):
    key = bond["effectId"]
    effect = season["effectInfoDataDict"].get(key)
    if not effect:
        return strip_rich_text(bond["desc"])
    values = {x["key"]: x["value"] for buff in season["effectBuffInfoDataDict"][key]
              for x in buff["blackboard"]}

    def formula(match):
        param = season["effectDescParamDataDict"][key]["descParamInfos"][int(match[1])]
        scale = 100 if match[2] else 1
        base = values[param["descParamBase"]] * scale
        step = values[param["descParamPerStack"]] * scale
        return f"({base:g}{step:+g}×层数)" + ("%" if match[2] else "")

    return re.sub(r"\{(\d+):[0.]+(%?)\}", formula, strip_rich_text(effect["effectDesc"]))


def catalogue(season, meta, chars, enemies, data):
    rows = {}

    def add(category, key, name, icon, fields, kind=None):
        identity = (category, key)
        if identity in rows:
            raise ValueError(f"重复版本词条 {identity}")
        def translate(text):
            return re.sub(r"enemy_[A-Za-z0-9_]+", lambda match: enemies[match[0]], str(text))

        rows[identity] = dict(category=category, key=key, name=translate(name), iconPath=icon,
                              kind=kind or category, fields={k: translate(v) for k, v in fields.items()})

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
            {"激活人数": bond["activeCount"], "说明": strip_rich_text(bond["desc"]),
             "效果": bond_text(season, bond)}, kind)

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
        add("首领", key, name, icon, boss["bloodDataDict"], "强化首领" if boss["isHidingBoss"] else "首领")

    bounties = {v["id"]: v["icon"] for v in read(data / "bounties.json")["entries"]}
    tactics = {v["id"]: v["iconPath"] for v in read(data / "tactics.json")}
    for key, effect in season["effectInfoDataDict"].items():
        kind = {"ENEMY": "机变", "ENEMY_GAIN": "悬赏", "BUFF_GAIN": "战术"}.get(effect["effectType"])
        if not kind:
            continue
        icon = bounties.get(key) or tactics.get(key) or SPECIAL_ICON
        fields = {"效果": strip_rich_text(effect["effectDesc"])}
        if kind == "悬赏":
            fields["资金"] = effect["enemyPrice"]
        add("敌人" if kind == "悬赏" else "机变", key.removeprefix("aceffect_enemy_"),
            effect["effectName"], icon, fields, kind)

    def companions(keys):
        return "、".join(enemies[i] for i in keys or []) or "无"

    for key, enemy in season["specialEnemyInfoDict"].items():
        add("敌人", key.removeprefix("enemy_"), enemies[key], f"icons/enemies/{key}.png",
            {"类型": meta["enemyTypeDatas"][enemy["type"]]["name"], "权重": enemy["randomWeight"],
             "出场": "前半程" if enemy["isInFirstHalf"] else "后半程",
             "普通随行": companions(enemy["attachedNormalEnemyKeys"]),
             "精英随行": companions(enemy["attachedEliteEnemyKeys"])}, "特殊敌人")

    maps = {v["id"]: v["name"] for v in read(data / "garrison_maps.json")["maps"]}
    for key, stage in season["stageDatasDict"].items():
        name = maps[MAP_IDS[key.rsplit("_", 1)[1]]]
        add("机变", key, name, SPECIAL_ICON, {"抽取权重": stage["weight"]}, "地图")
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
        result.append(row)
    return sorted(result, key=lambda v: (CATEGORIES.index(v["category"]), ("新增", "移除", "调整").index(v["change"])))


def timeline(schedule, catalogues, archive, notes):
    if archive and archive["season"] != SEASON:
        raise ValueError("不能混合不同赛季的版本记录")
    records = {v["id"]: v for v in archive.get("versions", [])}
    starts = {key: row["startTime"] for key, row in schedule.items()
              if row["activityId"] == SEASON and key in catalogues}
    if not starts:
        raise ValueError("没有可用的本赛季版本")
    ordered = sorted({**{key: v["startTime"] for key, v in records.items()}, **starts}.items(),
                     key=lambda item: item[1])
    if len({time for _, time in ordered}) != len(ordered):
        raise ValueError("版本开始时间重复")
    previous = None
    for key, start in ordered:
        if key in starts and (previous is None or previous in catalogues):
            rows = catalogues[key]
            counts = {category: sum(c == category and row["kind"] not in ("战术", "悬赏", "地图")
                                    for (c, _), row in rows.items()) for category in CATEGORIES}
            delta = changes(catalogues[previous], rows) if previous else []
            records[key] = dict(id=key, startTime=start, baseline=previous is None, counts=counts,
                                changes=delta, summary="赛季初始阵容" if not previous else f"{len(delta)} 条变动",
                                notes=[])
        # Keep the complete archived record at the boundary when its predecessor expires.
        elif key not in records:
            raise ValueError(f"无法对比已缺失的前版 {previous} 与 {key}")
        if key in notes:
            note = notes[key]
            records[key]["summary"] = note.get("summary", records[key]["summary"])
            records[key]["notes"] = note.get("notes", [])
        previous = key
    return {"season": SEASON, "versions": [records[key] for key, _ in ordered]}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--gamedata", required=True, type=Path)
    parser.add_argument("--output", type=Path, default=upstream.DATA)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args(argv)
    table = upstream.table(args.gamedata, "activity_table")
    meta = table["autoChessData"]
    chars = upstream.table(args.gamedata, "character_table")
    enemies = build_enemy_name_map(upstream.table(args.gamedata, "enemy_handbook_table"))
    data = args.output if (args.output / "loadout_icons.json").is_file() else upstream.DATA
    rows = {key: catalogue(season, meta, chars, enemies, data)
            for key, season in table["activity"]["AUTOCHESS"][SEASON].items()}
    target = args.output / "version_changes.json"
    archive = read(args.archive or target) if args.archive or target.exists() else {}
    notes = args.output / "version_notes.json"
    raw = notes.read_text(encoding="utf-8-sig").strip() if notes.exists() else ""
    report = timeline(meta["versionInfoDict"], rows, archive, json.loads(raw) if raw else {})
    icons = {row["iconPath"] for v in report["versions"] for row in v["changes"]}
    for icon in validate_paths(data, icons):
        if not (data / icon).is_file():
            raise ValueError(f"缺少版本图标 {icon}")
    args.output.mkdir(exist_ok=True, parents=True)
    content = json.dumps(report, ensure_ascii=False, indent=2, allow_nan=False) + "\n"
    commit_batch(args.output, {target.name: content.encode("utf-8")})


if __name__ == "__main__":
    main()
