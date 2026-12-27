"""Export BUFF_GAIN choices from activity_table or local effects and choices."""
import argparse
import json
import re
import sys
from pathlib import Path

if __package__:
    from . import effect_order, output_batch, season_config, upstream
    from .fetch_spdatabase import strip_rich_text
else:
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    try:
        import effect_order
        import output_batch
        import season_config
        import upstream
        from fetch_spdatabase import strip_rich_text
    finally:
        sys.path.pop(0)


COMBAT = {
    "自愈": "每次受伤回复{}生命",
    "火力": "整备区≥{}单位，无视{}法抗",
    "征召": "同排≥{}名干员，再部署{}",
    "无瑕": "满血时攻防{}",
    "锐利": "整备区为空，无视{}防御",
}
SUPPLY = {
    "列装": "获得{}件随机{}阶装备",
    "财富": "获得{}资金",
    "补给": "接下来{}次刷新免费（可叠加）",
    "整备": "下次购买的{}件装备变为进阶品质",
    "升华": "下次购买的{}名干员变为精锐状态",
}


def build(source: Path, *, expected_ids=None, disallowed_ids=None):
    effects = json.loads((source / "effects.json").read_bytes())
    cards = json.loads((source / "choices.json").read_bytes())["cards"]["tactic"]
    return build_cards(effects, cards, expected_ids, disallowed_ids)


def build_activity(activity, expected_ids, disallowed_ids):
    season = season_config.select_activity(activity, season_config.resolve_target())
    effects = {k: {"effectType": e["effectType"], "name": e["effectName"],
                   "desc": strip_rich_text(e["effectDesc"])}
               for k, e in season["effectInfoDataDict"].items() if e["effectType"] == "BUFF_GAIN"}
    sharing = {"icon_team_buff": True, "icon_player_buff": False}
    cards = [{"effectId": e["effectId"], "name": e["effectName"], "desc": strip_rich_text(e["effectDesc"]),
              "team": sharing[e["effectDecoIconId"]]}
             for e in season["effectInfoDataDict"].values() if e["effectType"] == "BUFF_GAIN"]
    return build_cards(effects, cards, expected_ids, disallowed_ids)


def build_cards(effects, cards, expected_ids, disallowed_ids):
    buffs = {key: value for key, value in effects.items() if value["effectType"] == "BUFF_GAIN"}
    rows = []
    seen = set()
    for card in cards:
        key = effect_order.check_effect_id(card.get("effectId"), seen, "战术")
        seen.add(key)
        if key not in buffs:
            raise ValueError(f"战术缺少对应的联合增益：{key}")
        effect = buffs.pop(key)
        name, desc = effect["name"], effect["desc"]
        shared = "若存在其他队友则他们也获得" in desc
        if (name, desc, shared) != (card["name"], card["desc"], card["team"]):
            raise ValueError(f"战术决策数据不一致：{key}")
        covenants = re.findall(r"【([^】]+)】", desc)
        icon = aid = ""
        if name.endswith("的盟誓"):
            category = "盟誓"
            icon = f"icons/operators/{name.removesuffix('的盟誓')}.png"
            summary = "、".join(covenants) + " {}"
        elif name.endswith("驰援"):
            category = "驰援"
            aid, = covenants
            icon = f"icons/covenants/{aid}.png"
            summary = f"随机{{}}名{aid}干员（≤本级）"
        elif name in COMBAT:
            category, summary = "战斗", COMBAT[name]
        elif name in SUPPLY:
            category, summary = "补给", SUPPLY[name]
        else:
            raise ValueError(f"未知战术决策：{name}")
        values = re.findall(r"[+-]?\d+%?", desc)
        if len(values) != summary.count("{}"):
            raise ValueError(f"效果数值与摘要不匹配：{name}")
        rows.append(dict(id=key, name=name, desc=desc, category=category, isTeamShared=shared,
                         covenants=covenants, aidCovenant=aid, iconPath=icon, summary=summary.format(*values)))
    if buffs:
        raise ValueError(f"未收录的联合增益：{list(buffs)}")
    if expected_ids is not None:
        return effect_order.order_effects(rows, expected_ids, label="战术", disallowed_ids=disallowed_ids)
    return sorted(rows, key=lambda row: ("盟誓", "驰援", "战斗", "补给").index(row["category"]))


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, nargs="?")
    parser.add_argument("--gamedata", type=Path)
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parent)
    parser.add_argument("--effect-keys", type=Path, default=effect_order.DEFAULT_EFFECT_KEYS_PATH)
    parser.add_argument("--bounties", type=Path)
    args = parser.parse_args(argv)

    keys = effect_order.read_effect_order(args.effect_keys)
    tactic_ids, bounty_ids = effect_order.split_effect_keys(keys)
    if bool(args.gamedata) == bool(args.source):
        parser.error("请指定 --gamedata 或本地战术目录")
    if args.gamedata:
        rows = build_activity(upstream.table(args.gamedata, "activity_table"), tactic_ids, bounty_ids)
    else:
        rows = build(args.source, expected_ids=tactic_ids, disallowed_ids=bounty_ids)
    bounties = effect_order.read_companion(args.bounties, args.output, "bounties.json")
    effect_order.verify_combined_order(rows, bounties["entries"], keys)
    payload = (json.dumps(rows, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    args.output.mkdir(parents=True, exist_ok=True)
    output_batch.commit_batch(args.output, {"tactics.json": payload})


if __name__ == "__main__":
    main()
