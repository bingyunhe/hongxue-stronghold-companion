"""Build current-round routes from the season tables and level SPAWN actions."""

import argparse
from collections import defaultdict, deque
from itertools import product
import json
from pathlib import Path
from functools import cache

import upstream
from season_config import resolve_target, select_activity


MAP_IDS = {
    "m01": "desert_crates", "m02": "desert_cactus", "m03": "desert_steel",
    "m04": "desert_laser", "m05": "city", "m06": "desert_camo", "m09": "snow",
    "m10": "palace", "m11": "snow_ice", "m12": "palace_arrows",
}


def shortest(start, end, walkable):
    # Equal-length routes follow the direction order checked in StrongholdAssistant.
    steps = ((0, 1), (-1, 0), (0, -1), (1, 0))
    if start not in walkable or end not in walkable:
        raise ValueError(f"地面路线端点不可通行: {start}, {end}")
    distances = {end: 0}
    queue = deque([end])
    while queue:
        r, c = cell = queue.popleft()
        for dr, dc in steps:
            nxt = (r + dr, c + dc)
            if nxt in walkable and nxt not in distances:
                distances[nxt] = distances[cell] + 1
                queue.append(nxt)
    if start not in distances:
        raise ValueError(f"地面路线无法到达终点: {start}, {end}")
    path = [start]
    while path[-1] != end:
        r, c = path[-1]
        path.append(next((r + dr, c + dc) for dr, dc in steps
                         if distances.get((r + dr, c + dc)) == distances[r, c] - 1))
    return path


def spawn_actions(level):
    for wave in level["waves"]:
        for fragment in wave["fragments"]:
            for action in fragment["actions"]:
                if action["actionType"] == "SPAWN":
                    yield "routes", action
    for phase in level["branches"].get("boss_battle_multi_player", {}).get("phases", []):
        for action in phase["actions"]:
            if action["actionType"] == "SPAWN":
                yield "extraRoutes", action


def terrain(layout, top, left, height, width):
    data = layout["mapData"]
    grid = data["map"]
    blocked = {(len(grid) - 1 - t["position"]["row"], t["position"]["col"])
               for preset in ("predefines", "hardPredefines") for t in (layout[preset] or {}).get("tokenInsts", [])
               if not t["hidden"] and t["inst"]["characterKey"] in {"trap_1105_accrate", "trap_1106_achplat"}}
    return {(r, c) for r in range(height) for c in range(width)
            if data["tiles"][grid[top+r][left+c]]["passableMask"] == "ALL" and (top+r, left+c) not in blocked}


def deployment(layout, top, left, width, normal_cells):
    data = layout["mapData"]
    grid = data["map"]
    tokens = {(len(grid) - 1 - t["position"]["row"], t["position"]["col"]): t["inst"]["characterKey"]
              for preset in ("predefines", "hardPredefines") for t in (layout[preset] or {}).get("tokenInsts", [])
              if not t["hidden"]}
    rows = []
    for r in range(4):
        cells = []
        for c in range(width):
            position = top + r, left + c
            tile = data["tiles"][grid[position[0]][position[1]]]
            token = tokens.get(position)
            if tile["tileKey"] == "tile_end":
                cell = "D"
            elif tile["buildableType"] == "NONE" or token == "trap_1105_accrate":
                cell = "X"
            elif tile["heightType"] == "HIGHLAND" or token == "trap_1106_achplat":
                cell = "H"
            elif tile["tileKey"] == "tile_mire" or (normal_cells and normal_cells[r][c+1] == "T"):
                cell = "T"
            else:
                cell = "G"
            cells.append(cell)
        rows.append("".join(cells))
    return rows


def geometry(route, walkable, height, separate):
    flying = route["motionMode"] == "FLY"
    if route["motionMode"] not in {"WALK", "FLY"}:
        raise ValueError(route["motionMode"])
    approx = False

    def cell(pos):
        nonlocal approx
        r, c = height - 1 - pos["row"], pos["col"]
        if flying or (r, c) in walkable:
            return r, c
        approx = True
        return min(walkable, key=lambda q: (abs(q[0]-r)+abs(q[1]-c), q[0] != r, *q))

    part = [cell(route["startPosition"])]
    parts = []
    patrol = None
    for cp in route["checkpoints"]:
        kind = cp["type"]
        if kind.startswith("WAIT"):
            continue
        if kind in {"DISAPPEAR", "APPEAR_AT_POS"}:
            if part:
                parts.append(part)
            part = [] if kind == "DISAPPEAR" else [cell(cp["position"])]
        elif kind in {"MOVE", "PATROL_MOVE"}:
            dest = cell(cp["position"])
            if kind == "PATROL_MOVE" and patrol is None:
                patrol = dest
            part.extend([dest] if flying else shortest(part[-1], dest, walkable)[1:])
        else:
            raise ValueError(kind)
    if part:
        dest = patrol if patrol is not None else cell(route["endPosition"])
        part.extend([dest] if flying else shortest(part[-1], dest, walkable)[1:])
        parts.append(part)
    offset = 0 if separate else 1
    segments = [[{"col": c-offset, "row": r-offset} for r, c in segment] for segment in parts]
    lane = "stage" if separate else "lower" if route["startPosition"]["row"] == 0 else "upper"
    return {"lane": lane, "flying": flying, "approx": approx, "segments": segments}


def season_groups(activity, attributes, first_half):
    # 直接按本期权重选人。V3_1_1 的 lrmzrd_2 已退场（权重 0），
    # 普通 lrmzrd 在后半场有独立条目，不再需要按旧版名单替换。
    groups = []
    for key, entry in activity["specialEnemyInfoDict"].items():
        if entry["randomWeight"] <= 0 or entry["isInFirstHalf"] != first_half:
            continue
        normal, = entry["attachedNormalEnemyKeys"]
        elite, = entry["attachedEliteEnemyKeys"]
        groups.append((key, attributes[key]["isFlyEnemy"],
                       {"Normal": normal, "Elite": elite, "Special": key}))
    if not groups:
        raise ValueError("没有可用的特训敌人")
    return groups


# 已发布的序列 I 常规关数量沿用 V3_1 权重。仅保留 V3_1_1 调整过的 15 项。
# 值为（本期系数，历史系数），历史值核自 Kengxxiao/ArknightsGameData
# 6f63c14e27b847ef74b53b00fe51fc322b3cd7ff 的 randomEnemyAttributeDict。
# 再次调整须显式复核，不能把历史系数自动套到未知平衡版本。
V3_1_1_FACTORS = {
    "enemy_1005_yokai_2": (0.47, 0.7),
    "enemy_1017_defdrn": (0.55, 0.9),
    "enemy_1118_lidbox_2": (0.8, 1.0),
    "enemy_1166_dusbr_2": (0.86, 0.9),
    "enemy_1168_dumage": (0.7, 1.0),
    "enemy_1169_duphlx": (0.7, 1.0),
    "enemy_1170_dushld": (1.0, 1.1),
    "enemy_1170_dushld_2": (0.95, 1.1),
    "enemy_1174_duholy": (0.6, 1.0),
    "enemy_1175_dushdo_2": (0.5, 0.6),
    "enemy_1195_sfyin_2": (0.55, 0.47),
    "enemy_1197_sfshu_2": (0.45, 0.3),
    "enemy_1199_sfjin": (0.3, 0.2),
    "enemy_2021_syfish": (0.7, 0.4),
    "enemy_9011_acrefr": (0.75, 0.8),
}


def replacement_counter(constants, attributes, enemy_data):
    @cache
    def budget(key):
        meta = attributes[key]
        levels = {item["level"]: item["enemyData"]["attributes"] for item in enemy_data[key]}
        stats = levels[meta["level"]]
        score = sum(stats[field]["m_value"] * constants["enemy" + field[0].upper() + field[1:] + "Factor"]
                    for field in ("maxHp", "atk", "def", "magicResistance"))
        factor = meta["enemyBattleEffectivenessFactor"]
        if key in V3_1_1_FACTORS:
            expected, historical = V3_1_1_FACTORS[key]
            if factor != expected:
                raise ValueError(f"{key} 战斗力系数已变更: {expected} → {factor}")
            factor = historical
        return round(score / factor)

    def count(template, enemy, quantity):
        scaled = round(quantity * budget(template) / budget(enemy))
        return max(constants["minReplacedEnemyCount"], min(constants["maxReplacedEnemyCount"], scaled))

    return count


def generate(gamedata, revision, data_dir=Path(__file__).parent):
    gamedata = upstream.game_root(gamedata)
    activity_table = json.loads((gamedata/"excel/activity_table.json").read_bytes())
    activity = select_activity(activity_table, resolve_target())
    metadata = activity_table["autoChessData"]
    constants = metadata["constData"]
    attributes = metadata["randomEnemyAttributeDict"]
    enemy_db = json.loads((gamedata/"levels/enemydata/enemy_database.json").read_bytes())
    enemy_data = {enemy["Key"]: enemy["Value"] for enemy in enemy_db["enemies"]}
    count_for = replacement_counter(constants, attributes, enemy_data)
    names = {key: variants[0]["enemyData"]["name"]["m_value"] for key, variants in enemy_data.items()}
    slots = {constants["templateEnemy" + tier + suffix]: (tier, bool(suffix))
             for tier in ("Normal", "Elite", "Special") for suffix in ("", "Fly")}
    maps = {}
    for key in activity["stageDatasDict"]:
        map_id = MAP_IDS[key.split("_")[-1]]
        maps[map_id] = json.loads((gamedata/f"levels/activities/act3autochess/level_{key}.json").read_bytes())

    # The normal map marks environmental hazards such as blizzards and laser lanes.
    normal_boards = {m["id"]: m["cells"] for m in
                     json.loads((data_dir / "garrison_maps.json").read_bytes())["maps"]}
    boss_boards = {map_id: deployment(layout, 15, 2, 8, normal_boards[map_id])
                   for map_id, layout in maps.items()}
    modes, levels, shapes, shape_ids = {}, {}, [], {}
    grids, grid_ids = [], {}
    for mode, battles in activity["battleDataDict"].items():
        definition = activity["modeDataDict"][mode]
        valid_maps = [MAP_IDS[k.split("_")[-1]] for k, stage in activity["stageDatasDict"].items() if mode in stage["mode"]]
        rounds = {}
        for number, entries in battles.items():
            rounds[number] = []
            for battle in entries:
                level_id = battle["levelId"].split("/")[-1].lower()
                rounds[number].append(level_id)
                if level_id in levels:
                    continue
                level = json.loads((gamedata/"levels"/(battle["levelId"].lower()+".json")).read_bytes())
                actions = list(spawn_actions(level))
                boss = activity["bossInfoDict"][battle["bossId"]] if battle["bossId"] and mode != "mode_training_2" else None
                training = level_id.startswith("level_act1autochess")
                if level_id == "level_act1autochess_tr04":
                    boss_boards["tutorial"] = deployment(level, 13, 2, 8, None)
                separate = bool(boss or training)
                h, w = len(level["mapData"]["map"]), len(level["mapData"]["map"][0])
                board_data = {}
                for map_id, layout in maps.items():
                    if training and map_id not in valid_maps:
                        continue
                    walkable = terrain(level if training else layout, 0 if training else 14 if boss else 29,
                                       0 if training else 2, h, w)
                    grid_id = None
                    if separate:
                        grid = tuple("".join("." if (r,c) in walkable else "#" for c in range(w)) for r in range(h))
                        grid_id = grid_ids.setdefault(grid, len(grids))
                        if grid_id == len(grids):
                            grids.append(grid)
                    ids = {}
                    for table, act in actions:
                        ref = f"{table}/{act['routeIndex']}"
                        if ref in ids:
                            continue
                        path = geometry(level[table][act["routeIndex"]], walkable, h, separate)
                        signature = json.dumps(path, separators=(",", ":"))
                        shape = shape_ids.setdefault(signature, len(shapes))
                        if shape == len(shapes):
                            shapes.append(path)
                        ids[ref] = shape
                    board_data[map_id] = {"grid": grid_id, "routes": ids}

                groups = []
                pool = [("", False, {})] if training else season_groups(activity, attributes, int(number) <= 7)
                for special, flying, units in pool:
                    fixed, packs, extra = [], defaultdict(lambda: defaultdict(list)), []
                    for table, act in actions:
                        key, count = act["key"], act["count"]
                        if not training and key in slots:
                            tier, slot_flying = slots[key]
                            if flying != slot_flying:
                                continue
                            # 首领关沿用关卡动作原数，常规关按战斗力换算并限幅。
                            if not boss:
                                count = count_for(key, units[tier], count)
                            key = units[tier]
                        assignment = (names[key], f"{table}/{act['routeIndex']}", count)
                        if table == "extraRoutes":
                            extra.append(assignment)
                        elif act["randomSpawnGroupKey"]:
                            packs[act["randomSpawnGroupKey"]][act["randomSpawnGroupPackKey"]].append(assignment)
                        else:
                            fixed.append(assignment)
                    for selected in product(*(list(v.values()) + [[]] for v in packs.values())):
                        for side in ([[], extra] if extra else [[]]):
                            groups.append(group_record(special, fixed + sum(selected, []) + side))
                levels[level_id] = {"maps": board_data, "groups": groups}
        boss_rounds = [int(number) for number, entries in battles.items() if any(b["bossId"] for b in entries)]
        modes[definition["name"]] = {"maps": valid_maps, "inactive": definition["inactiveEnemyKey"] or [],
                                     "rounds": rounds, "bossRounds": boss_rounds}
    motion = {e["Key"]: e["Value"][0]["enemyData"]["motion"]["m_value"] for e in enemy_db["enemies"]}
    bounties = json.loads((data_dir / "bounties.json").read_bytes())["entries"]
    bounty_motion = {b["title"]: motion[Path(b["icon"]).stem] for b in bounties}
    return {"bountyMotion": bounty_motion, "source": {"spawns": "Kengxxiao/ArknightsGameData",
                                                     "gameDataRevision": revision},
            "modes": modes, "levels": levels, "paths": shapes, "grids": grids, "bossBoards": boss_boards}


def group_record(key, assignments):
    units = defaultdict(lambda: defaultdict(int))
    for name, ref, count in assignments:
        units[name][ref] += count
    return {"key": key, "units": units}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--gamedata", type=Path, required=True)
    parser.add_argument("--revision", default="local")
    parser.add_argument("--output", type=Path, default=Path(__file__).parent)
    args = parser.parse_args()
    output = args.output / "garrison_round_routes.json"
    output.write_text(json.dumps(generate(args.gamedata, args.revision, args.output), ensure_ascii=False,
                                 separators=(",", ":")) + "\n", encoding="utf-8", newline="\n")
