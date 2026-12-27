#!/usr/bin/env python3
# Modified for ASP Assistant Regulation on 2026-11-10; see NOTICE.
"""
SPDatabase 数据抓取工具
从 ArknightsGameData 与游戏图鉴获取卫戍协议/盟约数据，输出干员、装备、盟约、首领与特训敌人 JSON。
仅更新敌人（不下载图标）：python fetch_spdatabase.py --only-enemies --skip-icons

数据来源: Kengxxiao/ArknightsGameData
参考项目: https://github.com/Yanstory/SPDatabase
"""

from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import io
import json
import re
import sys
import zlib
import urllib.error
import urllib.parse
from pathlib import Path
from typing import Optional

# 直接执行和 importlib 按文件加载时使用相同的同级模块。
if __package__:
    from . import upstream
    from .output_batch import output_session, validate_paths
    from .season_config import SP_SEASONS, SeasonTarget, resolve_target, select_activity
else:
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    try:
        import upstream
        from output_batch import output_session, validate_paths
        from season_config import SP_SEASONS, SeasonTarget, resolve_target, select_activity
    finally:
        sys.path.pop(0)

try:
    from PIL import Image as _PilImage
    _PIL_AVAILABLE = True
except ImportError:
    _PIL_AVAILABLE = False

# ── 常量 ────────────────────────────────────────────────────────────────────

TORAPPU_ENDPOINT = upstream.TORAPPU
ARCHIVE_ENDPOINT = "https://static.prts.wiki/app/spdatabase"
MEDIA_ENDPOINT = "https://media.prts.wiki"

YUANYAN_ENEMY_BASE_URL = (
    "https://raw.githubusercontent.com/yuanyan3060/ArknightsGameResource"
    "/main/enemy"
)

PROFESSION_MAP = {
    "PIONEER": "先锋",
    "WARRIOR": "近卫",
    "SNIPER": "狙击",
    "SUPPORT": "辅助",
    "CASTER": "术师",
    "SPECIAL": "特种",
    "MEDIC": "医疗",
    "TANK": "重装",
}

SP_CHAR_REDIRECT = {
    "char_601_cguard": "预备干员-近卫(卫戍协议)",
    "char_607_cspec": "预备干员-特种(卫戍协议)",
    "char_600_cpione": "预备干员-先锋(卫戍协议)",
    "char_605_cmedic": "预备干员-医疗(卫戍协议)",
    "char_604_ccast": "预备干员-术师(卫戍协议)",
    "char_603_csnipe": "预备干员-狙击(卫戍协议)",
    "char_602_cdfend": "预备干员-重装(卫戍协议)",
    "char_606_csuppo": "预备干员-辅助(卫戍协议)",
    "char_612_accast": "Pith(卫戍协议)",
    "char_614_acsupo": "Raidian(卫戍协议)",
    "char_609_acguad": "Sharp(卫戍协议)",
    "char_610_acfend": "Mechanist(卫戍协议)",
    "char_611_acnipe": "Stormeye(卫戍协议)",
    "char_615_acspec": "Misery(卫戍协议)",
    "char_608_acpion": "郁金香(卫戍协议)",
    "char_613_acmedc": "Touch(卫戍协议)",
}

# 「绝技」(bondId = suntShip) 是 noSelect / isActiveInDeck=false 的战斗专属盟约，没有任何
# 棋子归属；早期抓取时被整表排除过。但它会出现在「确认本局信息」界面的附加盟约列表里，
# 缺了名字，ban 位识别就无法给该图标配上盟约，因此不再排除。
# 若将来确实需要排除某个盟约，把名字加进 BOND_BAN 即可。
BOND_BAN: set[str] = set()

# 预备干员/协议特供棋子，不会出现在 ban 选角色界面
BAN_SCREEN_EXCLUDE_PREFIXES = ("预备干员-",)
BAN_SCREEN_EXCLUDE_SUFFIXES = ("(卫戍协议)",)

# ── 工具函数 ──────────────────────────────────────────────────────────────────

def _unique_object(pairs: list[tuple]) -> dict:
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"重复 JSON 键: {key}")
        result[key] = value
    return result


def _parse_json(data: bytes, source: str) -> dict:
    try:
        value = json.loads(data, object_pairs_hook=_unique_object)
    except ValueError as exc:
        raise ValueError(f"{source}: {exc}") from exc
    if not isinstance(value, dict):
        raise ValueError(f"{source}: 顶层必须是对象")
    return value


def _existing(path: Path) -> dict:
    try:
        data = path.read_bytes()
    except FileNotFoundError:
        return {}
    return _parse_json(data, path.name)


def fetch_json(url: str) -> dict:
    print(f"  正在获取: {url}")
    return _parse_json(upstream.fetch(url), url)


def game_json(root, name):
    if isinstance(root, Path):
        return _parse_json((root / name).read_bytes(), name)
    return fetch_json(f"{root}/{name}")


def strip_rich_text(text: str) -> str:
    return re.sub(r'<[@$][^>]*>|</>', '', text).replace('\\n', '\n')


def get_prts_media_url(filename: str) -> str:
    """构造 PRTS Media Wiki 图片 URL（MD5 路径）"""
    md5 = hashlib.md5(filename.encode("utf-8")).hexdigest()
    encoded = urllib.parse.quote(filename)
    return f"{MEDIA_ENDPOINT}/{md5[0]}/{md5[:2]}/{encoded}"


def _check_png(data: bytes, name: str) -> None:
    """检查签名、尺寸、块边界及校验和，拒绝截断的响应。"""
    offset = 8
    has_data = False
    if data.startswith(b"\x89PNG\r\n\x1a\n"):
        while offset + 12 <= len(data):
            length = int.from_bytes(data[offset:offset + 4], "big")
            kind = data[offset + 4:offset + 8]
            end = offset + 8 + length
            if end + 4 > len(data) or zlib.crc32(data[offset + 4:end]) != int.from_bytes(data[end:end + 4], "big"):
                break
            if offset == 8 and (kind != b"IHDR" or length != 13 or not all(
                    int.from_bytes(data[i:i + 4], "big") for i in (16, 20))):
                break
            if kind == b"IDAT" and length:
                has_data = True
            if kind == b"IEND" and length == 0 and has_data and end + 4 == len(data):
                return
            offset = end + 4
    raise ValueError(f"PNG 损坏或格式错误: {name}")


def primary_asset(name, fallback):
    if name.startswith(("icons/operators/", "icons/skin_avatars/")):
        avatar = urllib.parse.unquote(fallback.rsplit("/", 1)[1]).replace("#", "_")
        return f"avatar/ASSISTANT/{avatar}"
    if name.startswith(("icons/enemies/", "icons/bosses/")):
        return "enemy/" + Path(name).name
    return None


def fetch_asset(name, fallback, destination, commit, tree=None, assets=None):
    asset = primary_asset(name, fallback)
    if asset and tree and asset in tree["files"]:
        data = upstream.asset_bytes(tree, asset, assets)
        _check_png(data, name)
        return data
    if asset and not tree:
        try:
            return download_image(upstream.art_url(commit, asset), destination)
        except urllib.error.HTTPError as exc:
            if exc.code != 404:
                raise
    if assets:
        raise FileNotFoundError(f"本地资源缺图: {name}")
    print(f"图标兜底 {name} → {fallback}")
    return download_image(fallback, destination)


def download_image(url: str, save_path: Path) -> bytes | None:
    """已存在返回 None，新下载返回经校验的内容，失败抛出异常。"""
    if save_path.is_file():
        return None
    data = upstream.fetch(url)
    _check_png(data, save_path.name)
    return data


# ── 干员处理 ──────────────────────────────────────────────────────────────────

def build_traits(chess_entry: dict, garrison_dict: dict) -> list[dict]:
    """从棋子条目构建特质列表（只保留第一条）"""
    for gar_id in chess_entry.get("garrisonIds", []):
        gar = garrison_dict.get(gar_id)
        if gar:
            return [{
                "traitType": gar["eventTypeDesc"],
                "traitDescription": strip_rich_text(chess_entry["desc"]
                    if "{showtag_" in gar["garrisonDesc"] else gar["garrisonDesc"]),
            }]
    return []


def classify_bonds(chess_entry: dict, bond_info_dict: dict) -> tuple[list[str], list[str]]:
    """分类盟约为核心盟约列表和附加盟约列表"""
    core_covenants = []
    additional_covenants = []

    for bond_id in chess_entry.get("bondIds", []):
        bond = bond_info_dict[bond_id]
        bond_name = bond["name"]
        bond_type = bond["bondType"]

        if bond_type == "SEASON":
            core_covenants.append(bond_name)
        elif bond_type == "REGULAR" and bond_name not in BOND_BAN:
            additional_covenants.append(bond_name)

    return core_covenants, additional_covenants


def process_operators(
    char_table: dict,
    season_data: dict,
    bond_info_dict: dict,
) -> list[dict]:
    """处理干员数据，返回匹配 C# 模型的列表"""
    char_chess_dict = season_data["charChessDataDict"]
    char_shop_dict = season_data["charShopChessDatas"]
    garrison_dict = season_data["garrisonDataDict"]

    operators = []

    for chess_id, chess in char_chess_dict.items():
        # 只处理有升级路径的非 diy 棋子（即基础版本）
        if "diy" in chess_id or not chess.get("upgradeChessId"):
            continue

        shop_entry = char_shop_dict.get(chess_id)
        if not shop_entry:
            continue
        strategy_id = {"char_618_acrbot": "band_mech", "char_616_pithst": "band_pith"}.get(shop_entry["charId"], "")
        if shop_entry["isHidden"] and not strategy_id:
            continue

        char_id = shop_entry["charId"]
        tier = shop_entry["chessLevel"]

        # 获取干员名称
        if char_id in SP_CHAR_REDIRECT:
            name = SP_CHAR_REDIRECT[char_id]
        else:
            name = char_table[char_id]["name"]

        # 盟约分类
        core_covenants, additional_covenants = classify_bonds(chess, bond_info_dict)

        # 普通版本特质
        normal_traits = build_traits(chess, garrison_dict)

        # 精锐版本特质
        upgrade_id = chess["upgradeChessId"]
        elite_traits = build_traits(char_chess_dict[upgrade_id], garrison_dict)

        operator = {
            "name": name,
            "iconPath": f"icons/operators/{name}.png",
            "_charId": char_id,
            "_identity": shop_entry.get("tmplId") or char_id,
            "tier": tier,
            "coreCovenants": core_covenants,
            "additionalCovenants": additional_covenants,
            "normal": {
                "traits": normal_traits,
            },
            "elite": {
                "traits": elite_traits,
            },
        }
        if strategy_id:
            operator["requiredStrategyId"] = strategy_id
        operators.append(operator)

    return operators


def _operator_index(rows: list[dict]) -> dict[str, dict]:
    """只折叠同一身份、同一头像来源且两种形态都一致的重复候选。"""
    by_name = {}
    by_identity = {}
    for row in rows:
        name, identity = row["name"], row["_identity"]
        if by_name.setdefault(name, row) != row or by_identity.setdefault(identity, name) != name:
            raise ValueError(f"operators.json: {name} 身份或字段冲突 ({identity})")
    return by_name


def merge_operators(current: list[dict], legacy: list[dict], previous: list[dict],
                    target: SeasonTarget) -> list[dict]:
    if not current:
        raise ValueError("operators.json: 在役目录为空")
    rows = _operator_index(current)
    changes = target.changes
    if not changes.rotated:
        return [rows[name] for name in sorted(rows)]

    # 已发布的名单没有内部 ID，只能按唯一名称衔接，不能从名单差集推断轮换。
    prior = _index(previous, "operators.json") if previous else {}
    history = _operator_index(legacy)
    active_ids = {row["_identity"] for row in current}
    for identity, (name, tier) in changes.rotated.items():
        if name in rows or identity in active_ids:
            raise ValueError(f"operators.json: 轮换干员 {name} 仍在活跃池 ({identity})")
        source = prior.get(name, history.get(name))
        if source is None:
            raise ValueError(f"operators.json: 缺少轮换干员 {name} 的底稿或 {target.legacy_version} 记录")
        if source.get("_identity", identity) != identity or source.get("tier") != tier:
            raise ValueError(f"operators.json: 轮换干员 {name} 身份或阶级不符，应为 {identity}、{tier} 阶")
        if (source.get("iconPath") != f"icons/operators/{name}.png"
                or not all(isinstance(source.get(k), list) for k in ("coreCovenants", "additionalCovenants"))
                or not all(isinstance(source.get(k, {}).get("traits"), list) for k in ("normal", "elite"))):
            raise ValueError(f"operators.json: 轮换干员 {name} 历史记录不完整")
        rows[name] = {**source, "_charId": source.get("_charId", identity), "isRotatedOut": True}

    result = []
    for name, old in prior.items():
        if name in rows:
            result.append(rows.pop(name))
        elif not old.get("isRotatedOut"):
            raise ValueError(f"operators.json: 未登记轮换的干员 {name} 意外消失")
    result.extend(rows[name] for name in sorted(rows.keys() - set(changes.additions)))
    result.extend(rows[name] for name in changes.additions if name in rows)
    return result


# ── 装备处理 ──────────────────────────────────────────────────────────────────

def equipment_description(season, effect):
    text = strip_rich_text(effect["effectDesc"])
    # 定期存折显示随回合增长的金额，图鉴取 blackboard 中的初始值。
    if "{showtag_value_1}" in text and effect["showTag"] == "single":
        buff, = season["effectBuffInfoDataDict"][effect["effectId"]]
        initial, = [item["value"] for item in buff["blackboard"] if item["key"] == "value"]
        text = text.replace("{showtag_value_1}", f"{initial:g}")
    if "{" in text or "}" in text:
        raise ValueError(f"未解析的装备效果: {text}")
    return text


def process_equipment(season_data: dict) -> list[dict]:
    """处理装备数据，返回匹配 C# 模型的列表"""
    trap_chess_dict = season_data["trapChessDataDict"]
    trap_shop_dict = season_data["trapShopChessDatas"]
    effect_info_dict = season_data["effectInfoDataDict"]

    equipment_list = []

    shop = [(item_id, row) for item_id, row in trap_shop_dict.items() if row["itemType"] == "EQUIP"]
    for item_id, shop_entry in sorted(shop, key=lambda item: (item[1]["itemLevel"], item[1]["shopLevelSortId"], item[0])):
        tier = shop_entry["itemLevel"]
        golden_item_id = shop_entry.get("goldenItemId")

        # 普通版本
        normal_chess = trap_chess_dict[item_id]
        normal_effect = effect_info_dict[normal_chess["effectId"]]
        name = normal_effect["effectName"]
        normal_desc = equipment_description(season_data, normal_effect)

        # 精锐（金色）版本
        elite_desc = ""
        if golden_item_id:
            golden_chess = trap_chess_dict[golden_item_id]
            golden_effect = effect_info_dict[golden_chess["effectId"]]
            elite_desc = equipment_description(season_data, golden_effect)

        equip = {
            "name": name,
            "iconPath": f"icons/equipment/{name}.png",
            "tier": tier,
            "price": normal_chess["purchasePrice"],
            "normal": {
                "effectDescription": normal_desc,
            },
            "elite": {
                "effectDescription": elite_desc,
            },
        }
        equipment_list.append(equip)

    return equipment_list


# ── 盟约（激活阈值 + 转职装备映射）────────────────────────────────────────────

def process_covenants(
    season_bond_dict: dict,
    global_bond_dict: dict,
) -> list[dict]:
    """
    输出每个盟约的：name、bondType（SEASON/REGULAR）、activateCount。
    数据源：
      - 激活阈值来自当前赛季的 bondInfoDict（含 activeCount/activeParamList 等字段）
      - bondType 通过 bondId 跨表查 global bondInfoDict（autoChessData.bondInfoDict）
    阈值缺失时写入 null，便于在 covenants.user.json 中手动补齐。
    """
    covenants: list[dict] = []

    for bond_id, season_bond in season_bond_dict.items():
        name = (season_bond.get("name") or "").strip()
        if not name:
            raise ValueError(f"covenants.json: 盟约 {bond_id} 名称为空")
        if name in BOND_BAN:
            continue

        active_count: Optional[int] = None
        if isinstance(season_bond.get("activeCount"), int):
            active_count = season_bond["activeCount"]
        elif season_bond.get("activeParamList"):
            try:
                active_count = int(season_bond["activeParamList"][0])
            except (ValueError, TypeError, IndexError):
                active_count = None

        if active_count is None:
            print(f"  [WARN] 盟约 {name} ({bond_id}) 无法解析 activeCount，"
                  f"请在 covenants.user.json 中手动补齐")

        bond_type = global_bond_dict[bond_id]["bondType"]

        covenants.append({
            "name":          name,
            "bondType":      bond_type,
            "activateCount": active_count,
        })

    # 以 SEASON 在前、REGULAR 在后；同类内按 name 排序，保证 diff 稳定
    covenants.sort(key=lambda c: (0 if c["bondType"] == "SEASON" else 1, c["name"]))
    return covenants


def build_job_change_equipment_map(
    season_data: dict,
    bond_info_dict: dict,
) -> dict[str, str]:
    """从棋子的 giveBondId 构建装备 → 核心或附加盟约映射。"""
    result: dict[str, str] = {}
    for item_id, shop_entry in sorted(season_data["trapShopChessDatas"].items()):
        if shop_entry["itemType"] != "EQUIP":
            continue
        chess = season_data["trapChessDataDict"][item_id]
        if not chess["giveBondId"]:
            continue
        bond = bond_info_dict[chess["giveBondId"]]
        effect = season_data["effectInfoDataDict"][chess["effectId"]]
        result[effect["effectName"]] = bond["name"]

    return result


# ── 图片后处理 ────────────────────────────────────────────────────────────────

def apply_white_background(img: "_PilImage.Image") -> "_PilImage.Image":
    """将透明背景合成为白色，返回完全不透明的 RGBA 图像。"""
    img = img.convert("RGBA")
    white_bg = _PilImage.new("RGBA", img.size, (255, 255, 255, 255))
    return _PilImage.alpha_composite(white_bg, img)


def _white_png(data: bytes) -> bytes:
    with _PilImage.open(io.BytesIO(data)) as image, io.BytesIO() as output:
        apply_white_background(image).save(output, format="PNG")
        return output.getvalue()


def plan_skin_avatars(avatars: dict[str, str], skin_table: dict, existing: dict,
                      custom: dict) -> tuple[dict, dict[str, str]]:
    """只为当前默认池增加皮肤，保留自选和历史映射，包括仅有映射的条目。"""
    skins = skin_table["charSkins"]
    if not isinstance(skins, dict) or not skins:
        raise ValueError("skin_table.json: charSkins 为空或格式错误")
    identities = {op["sourceCharId"]: op["name"] for op in custom.get("operators", [])}
    identities.update(avatars)
    result = existing.copy()
    owners = {}
    plans = {}
    for skin_id, skin in skins.items():
        if not isinstance(skin, dict) or not skin.get("charId"):
            raise ValueError(f"skin_table.json: {skin_id} 缺少 charId")
        char_id = skin["charId"]
        if char_id not in identities:
            continue
        name = identities[char_id]
        avatar_id = skin.get("avatarId")
        if not isinstance(avatar_id, str) or not avatar_id.strip():
            raise ValueError(f"skin_table.json: {skin_id} 缺少 avatarId")
        filename = avatar_id.replace("#", "_") + ".png"
        owner = owners.setdefault(filename, char_id)
        if owner != char_id:
            raise ValueError(f"skin_avatar_map.json: {filename} 身份冲突: {owner} / {char_id}")
        if filename in result and result[filename] != name:
            raise ValueError(f"skin_avatar_map.json: {filename} 身份冲突: {result[filename]} / {name}")
        if (char_id not in avatars or name.startswith(BAN_SCREEN_EXCLUDE_PREFIXES)
                or name.endswith(BAN_SCREEN_EXCLUDE_SUFFIXES)):
            continue
        result[filename] = name
        url_avatar = urllib.parse.quote(avatar_id, safe="")
        plans[f"icons/skin_avatars/{filename}"] = f"{TORAPPU_ENDPOINT}/assets/char_avatar/{url_avatar}.png"
    return result, plans


# ── 特训敌人类型处理 ──────────────────────────────────────────────────────────

def process_enemy_types(season_data: dict, type_metadata: dict, enemy_name_map: dict[str, str]) -> dict:
    """
    从赛季数据的 specialEnemyInfoDict 中提取特训敌人类型信息。

    返回 dict keyed by typeCode，每条记录包含：
      - typeCode / typeName
      - firstHalfVariants: isInFirstHalf=True 的代表敌人列表（iconPath 已填充）
      - secondHalfVariants: isInFirstHalf=False 的代表敌人列表
    """
    spec_dict: dict = season_data["specialEnemyInfoDict"]
    if not spec_dict:
        raise ValueError("赛季特训敌人列表为空，停止更新")

    types: dict[str, dict] = {}

    def pick_enemy_name(enemy_id: str, e: dict) -> str:
        mapped_name = enemy_name_map.get(enemy_id)
        if mapped_name:
            return mapped_name

        # The upstream schema is not fully stable. Try common name fields first.
        for key in ("enemyName", "name", "displayName", "enemyDisplayName"):
            value = e.get(key)
            if isinstance(value, str) and value.strip():
                return value.strip()

        # Some payloads may nest enemy metadata in a sub-object.
        for node_key in ("enemyData", "enemy", "enemyInfo"):
            node = e.get(node_key)
            if not isinstance(node, dict):
                continue
            for key in ("enemyName", "name", "displayName"):
                value = node.get(key)
                if isinstance(value, str) and value.strip():
                    return value.strip()

        return ""

    for enemy_id, entry in spec_dict.items():
        type_code: str = entry["type"]
        if type_code not in type_metadata:
            raise ValueError(f"未知特训类型 {type_code}：enemyTypeDatas 中缺少类型资料，停止更新")
        full_name = type_metadata[type_code]["name"]
        type_name = full_name.removeprefix("特训敌人·").strip()
        if not full_name.startswith("特训敌人·") or not type_name:
            raise ValueError(f"特训类型 {type_code} 的中文名称无效：{full_name!r}")
        is_first_half: bool = entry["isInFirstHalf"]
        weight: int = entry["randomWeight"]
        if weight <= 0:  # 与路线池一致，退场变体没有在役图鉴和图标。
            continue

        if type_code not in types:
            types[type_code] = {
                "typeCode":     type_code,
                "typeName":     type_name,
                "typeIconPath": f"icons/enemy_types/{type_code}.png",
                "firstHalfVariants":  [],
                "secondHalfVariants": [],
            }

        variant = {
            "specialEnemyId": enemy_id,
            "enemyName":       pick_enemy_name(enemy_id, entry),
            "iconPath":        f"icons/enemies/{enemy_id}.png",
            "weight":          weight,
        }

        if is_first_half:
            types[type_code]["firstHalfVariants"].append(variant)
        else:
            types[type_code]["secondHalfVariants"].append(variant)

    if not types:
        raise ValueError("赛季特训敌人列表为空，停止更新")
    # 按 weight 降序排列，最常见的放前面
    for t in types.values():
        t["firstHalfVariants"].sort(key=lambda v: -v["weight"])
        t["secondHalfVariants"].sort(key=lambda v: -v["weight"])

    return dict(sorted(types.items(), key=lambda item: type_metadata[item[0]]["sortId"]))


# ── Boss（卫戍协议「领袖」池）处理 ────────────────────────────────────────────

# 在 handbook 名称之外补充 OCR 常见简称（enemyId -> 额外 aliases）
BOSS_EXTRA_ALIASES: dict[str, list[str]] = {
    "enemy_9032_aclionk": ["帝国余晖"],
}


def boss_hp_levels(season_data: dict, boss: dict) -> list[dict]:
    """按模式排序的各难度血量：单人（极速模拟、规程等级 1–20）与多人（标准 / 险境 / 绝境 / 终极模拟）。"""
    blood = boss.get("bloodDataDict") or {}
    levels = []
    modes = sorted(season_data.get("modeDataDict", {}).values(), key=lambda m: m["sortId"])
    for mode in modes:
        if mode.get("modeType") not in ("SINGLE", "MULTI") or mode["modeId"] not in blood:
            continue
        levels.append({
            "mode": mode["modeId"],
            "name": mode["name"],
            "group": "single" if mode["modeType"] == "SINGLE" else "multi",
            "hp": blood[mode["modeId"]],
        })
    return levels


def process_bosses(handbook_data: dict, season_data: dict, boss_metadata: dict) -> list[dict]:
    """
    按赛季首领池和 sortId 选取图鉴资料，同名强化形态只保留一条。
    enemyId 用于战斗头像，handbookEnemyId 用于图鉴；两者可能不同。
    """
    enemy_data: dict = handbook_data["enemyData"]
    pool = season_data["bossInfoDict"]
    if not pool:
        raise ValueError("赛季首领池为空，停止更新")
    bosses = []
    seen_names: set[str] = set()

    for boss in sorted(pool.values(), key=lambda entry: entry["sortId"]):
        boss_id = boss["bossId"]
        if boss_id not in boss_metadata:
            raise ValueError(f"首领 {boss_id} 缺少全局映射，停止更新")
        metadata = boss_metadata[boss_id]
        enemy_id = metadata["enemyId"]
        handbook_id = metadata["handbookEnemyId"]
        if handbook_id not in enemy_data:
            raise ValueError(f"首领 {boss_id} 的图鉴 {handbook_id} 未收录，停止更新")
        entry = enemy_data[handbook_id]
        name: str = entry["name"].strip()
        if not name:
            raise ValueError(f"首领 {boss_id} 的图鉴名称为空，停止更新")
        if name in seen_names:
            # 隐藏首领（isHidingBoss，enemyId 带 _2）与普通形态同名，合并各难度血量。
            if boss.get("isHidingBoss"):
                row = next(r for r in bosses if r["name"] == name)
                for level in row["hp"]:
                    hidden = (boss.get("bloodDataDict") or {}).get(level["mode"])
                    if hidden is not None:
                        level["hiddenHp"] = hidden
            continue
        seen_names.add(name)

        ability_list = [
            a["text"]
            for a in (entry.get("abilityList") or [])
            if a.get("text")
        ]
        damage_types = entry.get("damageType") or []
        description = entry.get("description")

        row = {
            "enemyId": enemy_id,
            "enemyIndex": entry.get("enemyIndex") or "",
            "name": name,
            "aliases": [],
            "description": description.replace("\r\n", "\n") if description else description,
            "attackType": entry.get("attackType"),
            "damageTypes": damage_types,
            "abilityList": ability_list,
            "iconPath": f"icons/bosses/{enemy_id}.png",
            "hp": boss_hp_levels(season_data, boss),
        }
        extras = BOSS_EXTRA_ALIASES.get(enemy_id)
        if extras:
            for a in extras:
                if a not in row["aliases"]:
                    row["aliases"].append(a)
        bosses.append(row)

    return bosses


BOSS_CONTROLS = {
    "silence": "沉默", "stun": "眩晕", "frozen": "冻结", "levitate": "浮空", "sleep": "睡眠",
    "disarmedCombat": "惊吓", "feared": "恐惧", "palsy": "麻痹", "attract": "吸引",
}


def boss_stats(enemy: dict) -> dict:
    attrs = enemy["attributes"]
    stats = {key: attrs[key]["m_value"] for key in (
        "atk", "def", "magicResistance", "baseAttackTime", "moveSpeed", "massLevel", "hpRecoveryPerSec")}
    stats["rangeRadius"] = max(0, enemy["rangeRadius"]["m_value"])
    stats["elementalResistance"] = attrs["epResistance"]["m_value"]
    stats["elementalDamageResistance"] = attrs["epDamageResistance"]["m_value"]
    for key, value in stats.items():
        if isinstance(value, float) and value.is_integer():
            stats[key] = int(value)
    stats["effectiveControls"] = [label for key, label in BOSS_CONTROLS.items()
                                  if not attrs[key + "Immune"]["m_value"]]
    return stats


def build_enemy_name_map(handbook_data: dict) -> dict[str, str]:
    """从 enemy_handbook_table.json 构建 enemyId -> 中文名 映射。"""
    enemy_data: dict = handbook_data.get("enemyData", {})
    name_map: dict[str, str] = {}
    for enemy_id, entry in enemy_data.items():
        if not enemy_id or not entry:
            continue
        name = (entry.get("name") or "").strip()
        if name:
            name_map[enemy_id] = name
    return name_map


# ── 候选目录与下载计划 ────────────────────────────────────────────────────────

def build_regular_outputs(char_table: dict, season_data: dict, activity: dict,
                          existing: dict, target: SeasonTarget) -> tuple[dict, dict[str, str], dict[str, str]]:
    bonds = activity["autoChessData"]["bondInfoDict"]
    current = process_operators(char_table, season_data, bonds)
    previous = existing["operators.json"].get("operators", [])
    names = {row["name"] for row in previous}
    legacy = []
    if target.legacy_version and any(name not in names for name, _ in target.changes.rotated.values()):
        old_season = select_activity(activity, target, version_override=target.legacy_version)
        legacy = process_operators(char_table, old_season, bonds)
    merged = merge_operators(current, legacy, previous, target)
    avatars = {op["_charId"]: op["name"] for op in merged if not op.get("isRotatedOut")}
    plans = {f"icons/operators/{op['name']}.png": f"{TORAPPU_ENDPOINT}/assets/char_avatar/{op['_charId']}.png"
             for op in merged}
    operators = [{key: value for key, value in op.items() if not key.startswith("_")} for op in merged]

    equipment = process_equipment(season_data)
    covenants = process_covenants(season_data["bondInfoDict"], bonds)
    mapping = build_job_change_equipment_map(season_data, bonds)
    manual = existing["equipment.json"].get("manualJobChangeEquipments", list(mapping))
    outputs = {
        "operators.json": {"operators": operators},
        "equipment.json": {"manualJobChangeEquipments": manual, "equipment": equipment},
        "covenants.json": {"covenants": covenants, "jobChangeEquipmentToCovenant": mapping},
    }
    for filename, payload in outputs.items():
        if "_modificationNotice" in existing[filename]:
            outputs[filename] = {"_modificationNotice": existing[filename]["_modificationNotice"], **payload}
    return outputs, avatars, plans


def build_enemy_outputs(season_data: dict, auto_chess_data: dict, handbook_data: dict,
                        enemy_db: dict | None = None, *, skip_bosses: bool, skip_enemies: bool
                        ) -> tuple[dict, dict[str, str]]:
    outputs = {}
    plans = {}
    if not skip_enemies:
        types = process_enemy_types(
            season_data, auto_chess_data["enemyTypeDatas"], build_enemy_name_map(handbook_data))
        outputs["enemy_types.json"] = {"types": types}
        for group in types.values():
            plans[group["typeIconPath"]] = get_prts_media_url(f"特训敌人_{group['typeName']}.png")
            for row in group["firstHalfVariants"] + group["secondHalfVariants"]:
                plans[row["iconPath"]] = f"{YUANYAN_ENEMY_BASE_URL}/{row['specialEnemyId']}.png"

    if not skip_bosses:
        metadata = auto_chess_data["bossInfoDict"]
        bosses = process_bosses(handbook_data, season_data, metadata)
        if enemy_db is None:
            raise ValueError("bosses.json: 缺少 enemy_database.json")
        enemies = {key: row["Value"][0]["enemyData"]
                   for key, row in _index(enemy_db["enemies"], "enemy_database.json", "Key").items()
                   if row["Value"]}
        hidden_ids = {metadata[entry["bossId"]]["enemyId"]
                      for entry in season_data["bossInfoDict"].values() if entry.get("isHidingBoss")}
        for enemy_id in hidden_ids | {b["enemyId"] for b in bosses}:
            if enemy_id not in enemies:
                raise ValueError(f"bosses.json: enemy_database.json 缺少 {enemy_id}")
        for boss in bosses:
            enemy_id = boss["enemyId"]
            enemy = enemies[enemy_id]
            if not boss["attackType"] and enemy["applyWay"]["m_defined"]:
                boss["attackType"] = {"RANGED": "远程", "MELEE": "近战", "NONE": "无"}[enemy["applyWay"]["m_value"]]
            boss["stats"] = boss_stats(enemy)
            hidden_id = enemy_id + "_2"
            boss["hiddenStats"] = boss_stats(enemies[hidden_id]) if hidden_id in hidden_ids else None
            plans[boss["iconPath"]] = f"{YUANYAN_ENEMY_BASE_URL}/{enemy_id}.png"
        outputs["bosses.json"] = {"bosses": bosses}
    return outputs, plans


def _fetch_enemies(root, season_data: dict, auto_chess_data: dict, skip_bosses: bool, skip_enemies: bool):
    if skip_bosses and skip_enemies:
        return {}, {}
    handbook = game_json(root, "excel/enemy_handbook_table.json")
    db = None
    if not skip_bosses:
        db = game_json(root, "levels/enemydata/enemy_database.json")
    return build_enemy_outputs(season_data, auto_chess_data, handbook, db,
                               skip_bosses=skip_bosses, skip_enemies=skip_enemies)


def _index(rows: list, filename: str, key: str = "name") -> dict:
    if not isinstance(rows, list) or not rows:
        raise ValueError(f"{filename}: 目录为空或格式错误")
    index = {}
    for row in rows:
        value = row[key]
        if not isinstance(value, str) or not value.strip() or value in index:
            raise ValueError(f"{filename}: {key} 为空或重复: {value!r}")
        index[value] = row
    return index


def validate_catalogues(candidate: dict, data_dir: Path, plans: dict, skip_icons: bool) -> dict[str, str]:
    """只检查本次输出涉及的目录及其引用。"""
    if "operators.json" in candidate:
        operators = _index(candidate["operators.json"]["operators"], "operators.json")
        equipment = _index(candidate["equipment.json"]["equipment"], "equipment.json")
        bonds = _index(candidate["covenants.json"]["covenants"], "covenants.json")
        for name, bond in bonds.items():
            if bond["bondType"] not in ("SEASON", "REGULAR"):
                raise ValueError(f"covenants.json: {name} 盟约类型无效")
        for name, op in operators.items():
            for field, kind in (("coreCovenants", "SEASON"), ("additionalCovenants", "REGULAR")):
                for bond in op.get(field, []):
                    if bond not in bonds or bonds[bond]["bondType"] != kind:
                        raise ValueError(f"operators.json: {name} 引用无效盟约 {bond}")
        mapping = candidate["covenants.json"]["jobChangeEquipmentToCovenant"]
        for item, bond in mapping.items():
            if item not in equipment or bond not in bonds:
                raise ValueError(f"covenants.json: 无效转职映射 {item} → {bond}")
        manual = candidate["equipment.json"]["manualJobChangeEquipments"]
        if not isinstance(manual, list):
            raise ValueError("equipment.json: manualJobChangeEquipments 必须是列表")
        for item in manual:
            if not isinstance(item, str) or item not in mapping:
                raise ValueError(f"equipment.json: manualJobChangeEquipments 无效项 {item!r}")

    if "bosses.json" in candidate:
        _index(candidate["bosses.json"]["bosses"], "bosses.json", "enemyId")
    if "enemy_types.json" in candidate:
        roster = _existing(data_dir / "enemies.json")
        enemies = _index(roster["enemies"], "enemies.json", "enemyId") if roster else None
        for group in candidate["enemy_types.json"]["types"].values():
            for row in group["firstHalfVariants"] + group["secondHalfVariants"]:
                enemy_id = row["specialEnemyId"]
                if not row["enemyName"]:
                    raise ValueError(f"enemy_types.json: {enemy_id} 缺少名称")
                if enemies is not None:
                    enemy = enemies.get(enemy_id)
                    if (not enemy or enemy["training"] != group["typeName"]
                            or enemy["name"] != row["enemyName"] or enemy["iconPath"] != row["iconPath"]):
                        raise ValueError(f"enemy_types.json: {enemy_id} 与 enemies.json 不符")

    skins = candidate.get("skin_avatar_map.json")
    if skins is not None:
        if not skins:
            raise ValueError("skin_avatar_map.json: 空映射")
        for filename, name in skins.items():
            if (not filename.endswith(".png") or "/" in filename or "\\" in filename
                    or not isinstance(name, str) or not name.strip()):
                raise ValueError(f"skin_avatar_map.json: 无效映射 {filename!r}")
        validate_paths(data_dir, (f"icons/skin_avatars/{name}" for name in skins))
    validate_paths(data_dir, [*candidate, *plans])
    missing = {}
    for name, url in plans.items():
        path = data_dir / name
        if len(Path(name).parts) != 3 or not name.endswith(".png"):
            raise ValueError(f"无效图标路径: {name}")
        if path.is_file():
            with path.open("rb") as stream:
                if stream.read(8) != b"\x89PNG\r\n\x1a\n":
                    raise ValueError(f"已有图标不是 PNG: {name}")
        elif skip_icons and not name.startswith("icons/skin_avatars/"):
            raise ValueError(f"--skip-icons 缺少必需图标: {name}")
        else:
            missing[name] = url
    return missing


def _serialize(value: dict) -> bytes:
    return json.dumps(value, ensure_ascii=False, indent=2, allow_nan=False).encode("utf-8")


def _publish(commit, data_dir: Path, outputs: dict, plans: dict, skip_icons: bool,
             art_commit="HEAD", tree=None, assets=None) -> None:
    downloads = validate_catalogues(outputs, data_dir, plans, skip_icons)
    files = {name: _serialize(value) for name, value in outputs.items()}
    templates = {}
    missing = [{"name": c["name"], "activateCount": None}
               for c in outputs.get("covenants.json", {}).get("covenants", []) if c["activateCount"] is None]
    if missing and not (data_dir / "covenants.user.json").exists():
        templates["covenants.user.json"] = _serialize({
            "_comment": "手动覆盖 covenants.json 中无法自动解析的字段；本文件应用启动时会与 covenants.json 合并（user 优先）。",
            "covenants": missing,
        })
    if any(primary_asset(name, url) for name, url in downloads.items()):
        art_commit = tree["commit"] if tree else upstream.revision(upstream.ART, art_commit)

    def download(name):
        return fetch_asset(name, downloads[name], data_dir / name, art_commit, tree, assets)

    with ThreadPoolExecutor(max_workers=6) as pool:
        for name, data in zip(downloads, pool.map(download, downloads)):
            if data is not None:
                skin = name.startswith("icons/skin_avatars/")
                files[name] = _white_png(data) if skin and _PIL_AVAILABLE else data
    commit(files, create_only_files=templates)
    print(f"完成：{len(outputs)} 个目录，新增 {len(files) - len(outputs)} 张图片")


def update_enemy_data(season_data: dict, auto_chess_data: dict, data_dir: Path, *,
                      skip_icons: bool, skip_bosses: bool, skip_enemies: bool) -> None:
    with output_session(data_dir) as commit:
        root = upstream.game_url(upstream.revision(upstream.GAME))
        outputs, plans = _fetch_enemies(root, season_data, auto_chess_data, skip_bosses, skip_enemies)
        _publish(commit, data_dir, outputs, plans, skip_icons)


def main(argv: list[str] | None = None) -> None:
    parser = argparse.ArgumentParser(description="SPDatabase 数据抓取工具")
    parser.add_argument(
        "--season",
        type=int,
        default=1,
        choices=SP_SEASONS.keys(),
        help="赛季编号 (默认: 1 = 最新赛季)",
    )
    upstream.add_source(parser)
    upstream.add_art(parser)
    parser.add_argument("--version", help="指定活动版本，如 V3_1_1 或 V3_1")
    parser.add_argument("--output", type=Path, default=Path(__file__).parent, metavar="DIR",
                        help="输出目录（默认使用脚本所在目录）")
    parser.add_argument("--skip-icons", action="store_true", help="跳过图标下载")
    parser.add_argument("--skip-bosses",   action="store_true", help="跳过 Boss 数据获取")
    parser.add_argument("--skip-enemies", action="store_true", help="跳过特训敌人类型数据获取")
    parser.add_argument("--only-enemies", action="store_true", help="仅更新首领和特训敌人，不处理干员、装备、盟约或皮肤")
    parser.add_argument("--download-skins", action="store_true", help="下载皮肤头像并生成映射文件")
    parser.add_argument("--apply-mask", action="store_true",
                        help="对 skin_avatars/ 目录内所有现有 PNG 原地补白色背景（需要 Pillow）")
    args = parser.parse_args(argv)
    if args.only_enemies and (args.download_skins or args.apply_mask):
        parser.error("--only-enemies 不能与 --download-skins 或 --apply-mask 同时使用")
    if args.only_enemies and args.skip_bosses and args.skip_enemies:
        parser.error("--only-enemies 不能同时跳过首领和特训敌人")

    try:
        target = resolve_target(args.season, args.version)
    except ValueError as exc:
        parser.error(str(exc))
    print(f"活动: {target.season_code} 版本: {target.version_id or '无'} "
          f"模式: {target.mode} 历史来源: {target.legacy_version or '无'}")
    args.output.mkdir(parents=True, exist_ok=True)
    run(args, target)


def run(args: argparse.Namespace, target: SeasonTarget) -> None:
    data_dir = args.output
    if args.apply_mask:
        if not _PIL_AVAILABLE:
            raise RuntimeError("需要 Pillow 库才能应用白色背景")
        with output_session(data_dir) as commit:
            paths = sorted((data_dir / "icons/skin_avatars").glob("*.png"))
            files = {path.relative_to(data_dir): _white_png(path.read_bytes()) for path in paths}
            commit(files)
            print(f"白色背景已应用: {len(files)} 张图片")
        return

    cfg = SP_SEASONS[args.season]
    try:
        with output_session(data_dir) as commit:
            root = upstream.source(args)
            if target.mode == "ACTIVITY_SEASON_ARC" and not args.gamedata:
                activity = fetch_json(f"{ARCHIVE_ENDPOINT}/archive/{cfg['archiveFile']}")
            else:
                activity = game_json(root, "excel/activity_table.json")
            season = select_activity(activity, target)
            metadata = activity["autoChessData"]
            outputs, plans = {}, {}
            if not args.only_enemies:
                chars = game_json(root, "excel/character_table.json")
                existing = {name: _existing(data_dir / name)
                            for name in ("operators.json", "equipment.json", "covenants.json")}
                outputs, avatars, plans = build_regular_outputs(chars, season, activity, existing, target)
                for item in outputs["equipment.json"]["equipment"]:
                    name = item["name"]
                    icon = cfg["equipIconMap"].get(name, name)
                    plans[f"icons/equipment/{name}.png"] = get_prts_media_url(f"卫戍协议_道具_{icon}.png")

            enemies, icons = _fetch_enemies(root, season, metadata, args.skip_bosses, args.skip_enemies)
            outputs.update(enemies)
            plans.update(icons)
            if args.download_skins:
                skins = game_json(root, "excel/skin_table.json")
                outputs["skin_avatar_map.json"], icons = plan_skin_avatars(
                    avatars, skins, _existing(data_dir / "skin_avatar_map.json"),
                    _existing(data_dir / "custom_operators.json"))
                plans.update(icons)
            tree = upstream.load_tree(args.art_index, args.art_commit) if args.art_index else None
            _publish(commit, data_dir, outputs, plans, args.skip_icons, args.art_commit, tree, args.assets)
    except (KeyError, TypeError, AttributeError, IndexError, ValueError) as exc:
        raise ValueError(f"{target.version_id or target.season_code} 数据错误: {exc}") from exc


if __name__ == "__main__":
    main()
