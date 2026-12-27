"""Build the current season's selectable operator catalogue from ArknightsGameData.

The catalogue has one entry per operator; tiers V/VI are not split. Tier 5 is
the earliest shop level at which these operators can appear. Selected skills
and modules belong to the player's in-game deck and are not guessed here.
"""
from __future__ import annotations

import argparse
import json
import upstream
from output_batch import validate_paths
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from fetch_spdatabase import TORAPPU_ENDPOINT, SP_CHAR_REDIRECT, fetch_asset
from build_operator_profiles import PROFESSION, HEALER_SUBPROFESSIONS


def build_catalogue(chars: dict, official_chars: list, subprofessions: dict, ranges: dict) -> tuple[list, dict]:
    selected = {entry["charId"]: entry for entry in official_chars if entry["isDiyChar"]}
    missing = selected.keys() - chars.keys()
    if missing:
        raise ValueError(f"The character table is missing official custom operators: {sorted(missing)}")
    operators, profiles, used_ranges = [], {}, set()
    for char_id, char in chars.items():
        if char_id not in selected:
            continue
        entry = selected[char_id]
        name = SP_CHAR_REDIRECT.get(char_id, char["name"])
        operators.append({"name": name, "sourceCharId": char_id, "isCustom": True, "tier": 5,
                          "iconPath": f"icons/operators/{name}.png",
                          "coreCovenants": [b["name"] for b in entry["bonds"] if b["bondType"] == 1],
                          "additionalCovenants": [b["name"] for b in entry["bonds"] if b["bondType"] == 2],
                          "normal": {"traits": []}, "elite": {"traits": []}})
        phase = char["phases"][2]
        range_id = phase["rangeId"]
        if range_id is not None:
            used_ranges.add(range_id)
        profession = PROFESSION[char["profession"]]
        sub = subprofessions[char["subProfessionId"]]["subProfessionName"]
        roles = ["盾位"] if profession == "重装" else []
        if profession == "医疗" or sub in HEALER_SUBPROFESSIONS:
            roles.append("奶位")
        profiles[name] = {"profession": profession, "subProfession": sub,
                          "position": "近战" if char["position"] == "MELEE" else "远程",
                          "blockCount": phase["attributesKeyFrames"][-1]["data"]["blockCnt"],
                          "normalSkill": None, "eliteSkill": None,
                          "normalRange": {"base": range_id, "skill": None},
                          "eliteRange": {"base": range_id, "skill": None},
                          "roles": roles, "stack": None, "consumes": []}
    operators.sort(key=lambda op: op["name"])
    return operators, {"operators": profiles, "ranges": {
        rid: sorted([cell["col"], cell["row"]] for cell in ranges[rid]["grids"]) for rid in sorted(used_ranges)}}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    upstream.add_source(parser)
    upstream.add_art(parser)
    parser.add_argument("--official-resource", type=Path,
                        help="Saved response from the official garrison/guide/resource endpoint")
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parent)
    parser.add_argument("--skip-icons", action="store_true")
    args = parser.parse_args()
    root = upstream.source(args)
    tables = {name: upstream.table(root, name)
              for name in ("character_table", "uniequip_table", "range_table")}
    resource = json.loads(args.official_resource.read_bytes() if args.official_resource
                          else upstream.fetch(upstream.OFFICIAL))
    if resource["code"] != 0:
        raise ValueError("Official resource request was unsuccessful")
    version = resource["data"]["versionInfo"]
    if version["seasonId"] != "act3autochess" or version["versionId"] not in ("V3_1", "V3_1_1"):
        raise ValueError("Official resource must describe act3autochess/V3_1 or act3autochess/V3_1_1")
    operators, profiles = build_catalogue(tables["character_table"], resource["data"]["chars"],
                                         tables["uniequip_table"]["subProfDict"], tables["range_table"])
    args.output.mkdir(parents=True, exist_ok=True)
    if not args.skip_icons:
        icons = args.output / "icons" / "operators"
        icons.mkdir(parents=True, exist_ok=True)
        missing = [op for op in operators if not (args.output / op["iconPath"]).is_file()]
        validate_paths(args.output, [op["iconPath"] for op in missing])
        tree = upstream.load_tree(args.art_index, args.art_commit) if args.art_index else None
        if missing:
            commit = tree["commit"] if tree else upstream.revision(upstream.ART, args.art_commit)

        def download(op: dict) -> None:
            url = f"{TORAPPU_ENDPOINT}/assets/char_avatar/{op['sourceCharId']}.png"
            path = args.output / op["iconPath"]
            content = fetch_asset(op["iconPath"], url, path, commit, tree, args.assets)
            if content is not None:
                path.write_bytes(content)

        with ThreadPoolExecutor(max_workers=4) as pool:
            list(pool.map(download, missing))
    notice = {"source": upstream.TORAPPU if args.torappu else upstream.GAME,
              "covenantSource": upstream.OFFICIAL,
              "season": f"{version['seasonId']}/{version['versionId']}",
              "notice": "游戏解包数据；自选干员无特质，技能和模组由游戏内配置决定；Ⅴ/Ⅵ阶合并为一个候选。"}
    (args.output / "custom_operators.json").write_text(
        json.dumps({**notice, "operators": operators}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    (args.output / "custom_operator_profiles.json").write_text(
        json.dumps({**notice, **profiles}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Generated {len(operators)} selectable operators")


if __name__ == "__main__":
    main()
