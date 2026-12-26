"""Read the capture contract and validate exported effects in wire order."""
import json
import re
from collections.abc import Collection, Sequence
from itertools import zip_longest
from pathlib import Path


DEFAULT_EFFECT_KEYS_PATH = (Path(__file__).resolve().parents[1]
                            / "src/HongxueCompanion.Core/Services/PassiveCapture/Shared/EffectKeys.cs")
TACTIC_COUNT = 31
BOUNTY_COUNT = 135


def read_effect_order(path: Path = DEFAULT_EFFECT_KEYS_PATH) -> tuple[str, ...]:
    source = path.read_text(encoding="utf-8")
    source = re.sub(r"//[^\n]*|/\*.*?\*/", " ", source, flags=re.DOTALL)
    assignments = list(re.finditer(r"\bEffectKeys\s*=", source))
    if len(assignments) != 1:
        raise ValueError("需要唯一的 EffectKeys 赋值区段")
    section = re.match(r"\s*\[([^\[\]]*)\]\s*;", source[assignments[0].end():])
    if not section:
        raise ValueError("EffectKeys 区段边界损坏")
    body = section[1].strip().removesuffix(",")
    if not body:
        raise ValueError("EffectKeys 区段为空")
    keys = []
    for item in body.split(","):
        match = re.fullmatch(r'"([A-Za-z0-9_]+)"', item.strip())
        if not match:
            raise ValueError(f"无法解析 EffectKeys[{len(keys)}]：{item!r}")
        keys.append(match[1])
    split_effect_keys(keys)
    return tuple(keys)


def split_effect_keys(expected_keys: Sequence[str]) -> tuple[tuple[str, ...], tuple[str, ...]]:
    seen = set()
    for key in expected_keys:
        if key in seen:
            raise ValueError(f"EffectKeys 重复键：{key}")
        seen.add(key)
    if len(expected_keys) != TACTIC_COUNT + BOUNTY_COUNT:
        raise ValueError(f"EffectKeys 应有 {TACTIC_COUNT} 项战术和 {BOUNTY_COUNT} 项悬赏，实际 {len(expected_keys)} 项")
    for index, key in enumerate(expected_keys):
        prefixes = ("allybuff_select_",) if index < TACTIC_COUNT else ("enemyeffect_", "enemyInitial_")
        if not key.startswith(prefixes):
            raise ValueError(f"EffectKeys[{index}] 分段错误：{key}")
    return tuple(expected_keys[:TACTIC_COUNT]), tuple(expected_keys[TACTIC_COUNT:])


def check_effect_id(key: object, seen: Collection[str], label: str) -> str:
    if not isinstance(key, str) or not key.strip():
        raise ValueError(f"{label} 需要非空字符串 ID：{key!r}")
    if key in seen:
        raise ValueError(f"{label} 重复 ID：{key}")
    return key


def order_effects(rows: Sequence[dict], expected_ids: Sequence[str], *, label: str = "effects",
                  disallowed_ids: Collection[str] | None = None) -> list[dict]:
    by_id = {}
    for row in rows:
        key = check_effect_id(row.get("id"), by_id, label)
        by_id[key] = row
    if disallowed_ids is not None:
        misplaced = by_id.keys() & disallowed_ids
        if misplaced:
            raise ValueError(f"{label} 类别串位：{sorted(misplaced)}")
    expected = set(expected_ids)
    if len(expected) != len(expected_ids):
        raise ValueError(f"{label} 预期 ID 重复")
    missing = expected - by_id.keys()
    extra = by_id.keys() - expected
    if missing or extra:
        raise ValueError(f"{label} 缺失：{sorted(missing)}，多余：{sorted(extra)}")
    return [by_id[key] for key in expected_ids]


def verify_combined_order(tactic_rows: Sequence[dict], bounty_rows: Sequence[dict],
                          expected_keys: Sequence[str]) -> None:
    actual = [row.get("id") for row in tactic_rows] + [row.get("id") for row in bounty_rows]
    for index, (expected, key) in enumerate(zip_longest(expected_keys, actual)):
        if expected != key or index >= len(expected_keys):
            raise ValueError(f"EffectKeys[{index}] 期望 {expected}，实际 {key}")


def read_companion(path: Path | None, output: Path, name: str) -> list | dict:
    if path is not None:
        return json.loads(path.read_bytes())
    try:
        return json.loads((output / name).read_bytes())
    except FileNotFoundError:
        return json.loads(Path(__file__).with_name(name).read_bytes())
