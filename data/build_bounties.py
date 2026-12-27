"""Export the current season's bounty and tactical-training choices from ArknightsGameData."""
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


def _parse_reward(description: str) -> tuple[str, int]:
    rewards = re.findall(r"获得\s*(-?\d+)\s*资金", description)
    if "不获得资金" in description:
        if rewards:
            raise ValueError(f"奖励金额矛盾：{description}")
        return "", 0

    kill = "击倒" in description and "获得" in description
    perfect = "完美作战" in description
    if kill and perfect:
        raise ValueError(f"奖励条件矛盾：{description}")
    if not kill and not perfect:
        raise ValueError(f"未知奖励条件：{description}")
    if len(rewards) != 1 or int(rewards[0]) <= 0:
        raise ValueError(f"奖励金额缺失或无效：{description}")
    return ("击杀" if kill else "完美"), int(rewards[0])


def build(activity, handbook, enemy_db, target=None, *, expected_ids=None, disallowed_ids=None):
    if target is None:
        target = season_config.resolve_target(1)
    if target.mode != "ACTIVITY_SEASON":
        raise ValueError(f"悬赏不支持赛季模式：{target.mode}")
    season = season_config.select_activity(activity, target)
    # The visible handbook form supplies the common mechanism for names with multiple variants.
    enemies = {enemy["name"].strip(): enemy for enemy in handbook["enemyData"].values()
               if not enemy["hideInHandbook"]}
    if "护障·P" in enemies:
        enemies.setdefault("无人机护障·P", enemies["护障·P"])
    attributes = {enemy["Key"]: enemy["Value"][0]["enemyData"] for enemy in enemy_db["enemies"]}
    rows = []
    seen = set()
    for effect in season["effectInfoDataDict"].values():
        if effect["effectType"] != "ENEMY_GAIN":
            continue
        key = effect_order.check_effect_id(effect.get("effectId"), seen, "悬赏")
        seen.add(key)
        description = strip_rich_text(effect["effectDesc"])
        match = re.search(r"添加\d+[只个](.+?)(?:（|，(?:将其|若|但不|保护|使|其|每|击倒))", description)
        if not match:
            raise ValueError(f"无法识别悬赏目标：{description}")
        title = match[1]
        if title not in enemies:
            raise ValueError(f"未知悬赏目标：{title}")
        enemy = enemies[title]
        enemy_id = enemy["enemyId"]
        stats = attributes[enemy_id]
        mechanism = [strip_rich_text(item["text"]).strip() for item in enemy["abilityList"]]
        reach = {"MELEE": "近战", "RANGED": "远程"}.get(stats["applyWay"]["m_value"], "")
        damage = "、".join({"PHYSIC": "物理", "MAGIC": "法术", "TRUE": "真实"}[t] for t in (enemy["damageType"] or [])
                          if t in ("PHYSIC", "MAGIC", "TRUE"))
        if damage:
            mechanism.append(f"{reach}{damage}攻击")
        if not mechanism:
            mechanism.append(enemy["description"].strip())

        subtitle = effect["effectName"]
        tag = subtitle.removeprefix(title + "·").split(" · 假想敌")[0]
        if tag == "悬赏":
            tag = "普通悬赏"
        rounds = [n for word, n in (("下场", 1), ("两场", 2), ("每场", -1)) if word in description]
        if len(rounds) != 1:
            raise ValueError(f"场次缺失或矛盾：{description}")
        condition, amount = _parse_reward(description)
        rows.append(dict(id=key, title=title, subtitle=subtitle, text=description,
                         tag=tag, amount=amount, rounds=rounds[0], condition=condition,
                         icon=f"icons/enemies/{enemy_id}.png", mechanism="\n".join(mechanism)))
    if expected_ids is not None:
        rows = effect_order.order_effects(rows, expected_ids, label="悬赏", disallowed_ids=disallowed_ids)
    return {"source": upstream.ACTIVITY_SOURCE,
            "season": f"{target.season_code}/{target.version_id}", "entries": rows}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("activity_table", type=Path, nargs="?")
    parser.add_argument("enemy_handbook", type=Path, nargs="?")
    parser.add_argument("enemy_database", type=Path, nargs="?")
    parser.add_argument("--gamedata", type=Path)
    parser.add_argument("--version")
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parent)
    parser.add_argument("--effect-keys", type=Path, default=effect_order.DEFAULT_EFFECT_KEYS_PATH)
    parser.add_argument("--tactics", type=Path)
    args = parser.parse_args(argv)

    target = season_config.resolve_target(1, args.version)
    keys = effect_order.read_effect_order(args.effect_keys)
    tactic_ids, bounty_ids = effect_order.split_effect_keys(keys)
    inputs = (args.activity_table, args.enemy_handbook, args.enemy_database)
    if args.gamedata and not any(inputs):
        root = upstream.game_root(args.gamedata)
        inputs = (root / "excel/activity_table.json", root / "excel/enemy_handbook_table.json",
                  root / "levels/enemydata/enemy_database.json")
    elif args.gamedata or not all(inputs):
        parser.error("请指定 --gamedata 或三份本地表")
    data = build(*(json.loads(path.read_bytes()) for path in inputs), target=target,
                 expected_ids=bounty_ids, disallowed_ids=tactic_ids)
    tactics = effect_order.read_companion(args.tactics, args.output, "tactics.json")
    effect_order.verify_combined_order(tactics, data["entries"], keys)
    payload = (json.dumps(data, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    args.output.mkdir(parents=True, exist_ok=True)
    output_batch.commit_batch(args.output, {"bounties.json": payload})


if __name__ == "__main__":
    main()

