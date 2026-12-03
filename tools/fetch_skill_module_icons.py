"""Refresh the bundled 64 px loadout icons from pinned upstream revisions (requires Pillow)."""

from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
from io import BytesIO
import json
import os
from pathlib import Path
from urllib.parse import quote
from urllib.request import ProxyHandler, build_opener

from PIL import Image


DATA = Path(__file__).resolve().parents[1] / "data"
GAME = "https://raw.githubusercontent.com/Kengxxiao/ArknightsGameData/9a71210244df6a1db918b9637a43418c4727a5fd/zh_CN/gamedata/excel"
REVISION = "344f8aea8fe5054168352c5b41032df73a2bb736"
ART = f"https://raw.githubusercontent.com/fexli/ArknightsResource/{REVISION}"
TREE = f"https://api.github.com/repos/fexli/ArknightsResource/git/trees/{REVISION}"
PROXY = "http://127.0.0.1:7897"


def fetch(url):
    with build_opener(ProxyHandler({"http": PROXY, "https": PROXY})).open(url, timeout=60) as response:
        return response.read()


def table(name):
    return json.loads(fetch(f"{GAME}/{name}_table.json"))


def thumbnail(url):
    with Image.open(BytesIO(fetch(url))) as source:
        image = source.convert("RGBA").resize((64, 64), Image.Resampling.LANCZOS)
    png = BytesIO()
    image.save(png, format="PNG", optimize=True)
    return png.getvalue()


def export(kind, folder, entries, tree):
    files = {item["path"] for item in json.loads(fetch(tree))["tree"]}
    available = sorted({file for _, file in entries.values()} & files)
    paths = {}
    hashes = {}
    dest = DATA / "icons" / kind
    dest.mkdir(parents=True, exist_ok=True)
    with ThreadPoolExecutor(max_workers=8) as pool:
        images = pool.map(thumbnail, (f"{ART}/{folder}/{quote(file)}" for file in available))
        for file, image in zip(available, images, strict=True):
            digest = sha256(image).digest()
            if digest not in hashes:
                (dest / file).write_bytes(image)
                hashes[digest] = f"icons/{kind}/{file}"
            paths[file] = hashes[digest]
    index = {id_: {"name": name, **({"iconPath": paths[file]} if file in paths else {})}
             for id_, (name, file) in sorted(entries.items())}
    print(f"{kind}: {len(hashes)} PNGs, {len(index)} IDs, {len(entries) - sum(file in paths for _, file in entries.values())} without upstream art")
    return index


def main():
    os.environ["NO_PROXY"] = ""
    with ThreadPoolExecutor(max_workers=5) as pool:
        chars, patches, skills, modules = pool.map(table, ("character", "char_patch", "skill", "uniequip"))
    by_name = {char["name"]: id_ for id_, char in chars.items() if id_.startswith("char_")}
    roster = [op for filename in ("operators", "custom_operators")
              for op in json.loads((DATA / f"{filename}.json").read_text(encoding="utf-8-sig"))["operators"]]
    ids = {op["sourceCharId"] if "sourceCharId" in op else by_name[op["name"]] for op in roster}
    for id_ in sorted(ids & patches["infos"].keys()):
        ids.update(patches["infos"][id_]["tmplIds"])
    chars.update(patches["patchChars"])
    skill_ids = {skill["skillId"] for id_ in ids for skill in chars[id_]["skills"]}
    skill_entries = {id_: (skills[id_]["levels"][0]["name"], f"skill_icon_{skills[id_]['iconId'] or id_}.png")
                     for id_ in skill_ids}
    module_entries = {id_: (item["uniEquipName"], f"{id_}.png") for id_, item in modules["equipDict"].items()
                      if item["charId"] in ids and item["type"] != "INITIAL"}
    trees = {item["path"]: item["url"] for item in json.loads(fetch(TREE))["tree"]}
    index = {"skills": export("skills", "skills", skill_entries, trees["skills"]),
             "modules": export("modules", "equip", module_entries, trees["equip"])}
    (DATA / "loadout_icons.json").write_text(json.dumps(index, indent=2, ensure_ascii=False) + "\n",
                                             encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
