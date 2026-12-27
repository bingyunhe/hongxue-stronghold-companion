# Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
"""Pinyin initials for search (冻河 → dh, 集结指示 → jjzs).

Run after updating the operator, equipment, strategy, covenant, boss or bounty catalogues:
    # Only --rebuild-han requires pypinyin
    python data/build_search_keys.py
Writes the name index and character initials used for player-written lineup names.
"""
import argparse
import json
from pathlib import Path

DATA = Path(__file__).resolve().parent
# 多音词读音按已发布的词组保留。常规更新复用随包单字表，无需安装分词依赖。
OVERRIDES = {"以己之长": "yjzc", "不屈弹射器": "bqtsq", "二重奏": "ecz", "宝藏探机": "bztj",
             "桑葚": "ss", "流动乐章": "ldyz", "纠缠藤蔓": "jctw", "节日爵士乐手": "jrjsys", "调和": "th"}


def initials(text, han):
    if text in OVERRIDES:
        return OVERRIDES[text]
    return "".join(han[ord(ch) - 0x3400].strip(".") if 0x3400 <= ord(ch) < 0xA000
                   else ch.lower() if ch.isascii() and ch.isalnum() else "" for ch in text)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=DATA)
    parser.add_argument("--rebuild-han", action="store_true")
    args = parser.parse_args()
    if args.rebuild_han:
        from pypinyin import Style, lazy_pinyin
        han = "".join(lazy_pinyin(chr(code), style=Style.FIRST_LETTER, errors=lambda _: ["."])[0]
                      for code in range(0x3400, 0xA000))
    else:
        han = json.loads((DATA / "search_keys.json").read_bytes())["hanInitials"]
    if len(han) != 0xA000 - 0x3400:
        raise ValueError("单字拼音表长度错误")
    names: set[str] = set()
    for file in ("operators.json", "custom_operators.json"):
        names |= {o["name"] for o in json.loads((args.output / file).read_text(encoding="utf-8"))["operators"]}
    names |= {e["name"] for e in json.loads((args.output / "equipment.json").read_text(encoding="utf-8"))["equipment"]}
    strategies = json.loads((args.output / "strategies.json").read_text(encoding="utf-8"))
    strategies = strategies["strategies"] if isinstance(strategies, dict) else strategies
    names |= {s["name"] for s in strategies} | {s["initiator"] for s in strategies if s.get("initiator")}
    names |= {c["name"] for c in json.loads((args.output / "covenants.json").read_text(encoding="utf-8"))["covenants"]}
    for boss in json.loads((args.output / "bosses.json").read_text(encoding="utf-8"))["bosses"]:
        names.update([boss["name"], *boss["aliases"]])
    names |= {b["title"] for b in json.loads((args.output / "bounties.json").read_text(encoding="utf-8"))["entries"]}
    keys = {n: initials(n, han) for n in sorted(names)}
    out = {"_modificationNotice": "Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.", "initials": keys, "hanInitials": han}
    (args.output / "search_keys.json").write_text(json.dumps(out, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print(f"{len(keys)} names")


if __name__ == "__main__":
    main()
