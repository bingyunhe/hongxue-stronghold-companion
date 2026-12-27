"""Build the codex from one ArknightsGameData snapshot."""
import argparse
import json
import re
from collections import defaultdict
from pathlib import Path

import upstream
from build_operator_profiles import DATA_DIR, SEASON, render, skill_of


ATTRIBUTES = {"atk": "攻击力", "def": "防御力", "max_hp": "生命上限", "attack_speed": "攻击速度",
              "cost": "部署费用", "magic_resistance": "法术抗性", "respawn_time": "再部署时间", "block_cnt": "阻挡数"}


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def describe(text, candidate):
    text = render(text, candidate["blackboard"])
    if re.search(r"[{}]|<[^>]+>", text):
        raise ValueError(f"Unresolved description: {text}")
    return text


def talent_at(candidates, status):
    available = [x for x in candidates if not x["isHideTalent"] and x["name"] and x["description"]
                 and x["requiredPotentialRank"] == 0
                 and (x["unlockCondition"]["phase"], x["unlockCondition"]["level"])
                 <= (status["evolvePhase"], status["charLevel"])]
    return available[-1] if available else None


def talents(char, normal, elite):
    result = []
    for group in char["talents"] or []:
        candidates = group["candidates"] or []
        base, upgraded = (talent_at(candidates, status) for status in (normal, elite))
        if not (base or upgraded):
            continue
        result.append({"name": (upgraded or base)["name"],
                       "normal": describe(base["description"], base) if base else "未解锁",
                       "elite": describe(upgraded["description"], upgraded) if upgraded else "未解锁"})
    return result


def module_text(phases, level):
    if level == 0:
        return "未装备模组"
    phase = phases[min(level, len(phases)) - 1]
    attributes = [f'{ATTRIBUTES[x["key"]]}{x["value"]:+g}' for x in phase["attributeBlackboard"]]
    lines = [f'Lv.{phase["equipLevel"]}  ' + " · ".join(attributes)]
    for part in phase["parts"]:
        for bundle, fields in (("overrideTraitDataBundle", ("overrideDescripton", "additionalDescription")),
                               ("addOrOverrideTalentDataBundle", ("upgradeDescription", "description"))):
            for candidate in part[bundle]["candidates"] or []:
                if candidate["requiredPotentialRank"] or candidate.get("isHideTalent"):
                    continue
                for field in fields:
                    if not candidate.get(field):
                        continue
                    text = describe(candidate[field], candidate)
                    if text and text not in lines:
                        lines.append(text)
                    if bundle == "addOrOverrideTalentDataBundle":
                        break
    return "\n".join(lines)


def build(folder, data_dir=DATA_DIR):
    def table(name):
        return upstream.table(folder, f"{name}_table")

    seasons = table("activity")["activity"]["AUTOCHESS"][SEASON[0]]
    season = seasons[SEASON[1]]
    characters = table("character") | table("char_patch")["patchChars"]
    skills = table("skill")
    battle = table("battle_equip")
    modules = defaultdict(list)
    for item in table("uniequip")["equipDict"].values():
        if item["type"] != "INITIAL":
            modules[item["tmplId"] or item["charId"]].append(item)

    presets = {}
    for version in (seasons["V3_1"], season):
        for entry in version["charShopChessDatas"].values():
            if entry["charId"]:
                char_id = entry["tmplId"] or entry["charId"]
                presets[characters[char_id]["name"]] = (char_id, entry)

    def status(tier, golden):
        return next(x for x in season["shopCharChessInfoData"][str(tier)] if x["isGolden"] == golden)

    operators = read(data_dir / "operators.json")["operators"]
    custom = read(data_dir / "custom_operators.json")["operators"]
    result = {}
    for op in operators + custom:
        name, tier = op["name"], op["tier"]
        is_custom = op.get("isCustom", False)
        if is_custom:
            char_id, skill_id = op["sourceCharId"], None
        else:
            char_id, entry = presets[name]
            if entry["chessLevel"] != tier:
                raise ValueError(f"Shop tier mismatch: {name}")
            skill_id = characters[char_id]["skills"][entry["defaultSkillIndex"]]["skillId"]
        normal, elite = status(tier, False), status(tier, True)
        details = {"price": normal["purchasePrice"], "skillId": skill_id,
                   "talents": talents(characters[char_id], normal, elite), "modules": []}
        if is_custom:
            details["priceByTier"] = {k: status(k, False)["purchasePrice"] for k in season["constData"]["diyCharLimitForLevels"]}
        else:
            char = characters[char_id]
            details["skills"] = []
            for index, skill in enumerate(char["skills"]):
                option = {"id": skill["skillId"]}
                for key, state in (("normal", normal), ("elite", elite)):
                    value = skill_of(char, index, state["skillLevel"], skills)
                    if not value or not value["description"] or re.search(r"[{}]|<[^>]+>", value["description"]):
                        raise ValueError(f"Invalid skill description: {name} {index} {key}")
                    option[key] = value
                details["skills"].append(option)
        for item in modules[char_id]:
            module_id = item["uniEquipId"]
            phases = battle[module_id]["phases"]
            label = "-".join(filter(None, (item["typeName1"], item["typeName2"])))
            if item["isSpecialEquip"]:
                label += " · " + item["specialEquipDesc"]
            module = {"id": module_id, "name": item["uniEquipName"], "typeName": label,
                      "normal": module_text(phases, normal["equipLevel"]),
                      "elite": module_text(phases, elite["equipLevel"])}
            if is_custom:
                module["eliteByTier"] = {k: module_text(phases, status(k, True)["equipLevel"])
                                         for k in details["priceByTier"]}
            details["modules"].append(module)
        if name in result:
            raise ValueError(f"Duplicate operator: {name}")
        result[name] = details
    print(f"Default {len(operators)}, skills {sum(len(x.get('skills', [])) for x in result.values())}, "
          f"custom {len(custom)}, talents {sum(len(x['talents']) for x in result.values())}, "
          f"modules {sum(len(x['modules']) for x in result.values())}, unresolved 0")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    upstream.add_source(parser)
    parser.add_argument("--output", type=Path, default=DATA_DIR)
    args = parser.parse_args()
    data = build(upstream.source(args), args.output)
    (args.output / "operator_details.json").write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
