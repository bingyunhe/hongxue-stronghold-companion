"""Build 64 px loadout icons using a commit-pinned resource tree (requires Pillow)."""
import argparse
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import sys

from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "data"))
import upstream
from output_batch import validate_paths


def thumbnail(raw):
    with Image.open(BytesIO(raw)) as source:
        image = source.convert("RGBA").resize((64, 64), Image.Resampling.LANCZOS)
    png = BytesIO()
    image.save(png, format="PNG", optimize=True)
    return png.getvalue()


def export(data, kind, folder, entries, tree, existing, assets):
    dest = data / "icons" / kind
    dest.mkdir(parents=True, exist_ok=True)
    hashes = {}
    index = {}
    for key, (name, filename) in sorted(entries.items()):
        row = index[key] = {"name": name}
        resource = f"{folder}/{filename}"
        path = existing.get(key, {}).get("iconPath", f"icons/{kind}/{filename}")
        validate_paths(data, [path])
        target = data / path
        if target.is_file():
            hashes[sha256(target.read_bytes()).digest()] = path
            row["iconPath"] = path
            continue
        if resource not in tree["files"]:
            print(f"无独立图标 {resource} ({name})")
            continue
        raw = upstream.asset_bytes(tree, resource, assets)
        image = thumbnail(raw)
        digest = sha256(image).digest()
        if digest not in hashes:
            target.write_bytes(image)
            hashes[digest] = path
        row["iconPath"] = hashes[digest]
    print(f"{kind}: {len(hashes)} PNGs, {len(index)} IDs")
    return index


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    upstream.add_source(parser)
    parser.add_argument("--output", type=Path, default=upstream.DATA)
    upstream.add_art(parser)
    args = parser.parse_args()
    data = args.output
    tree = upstream.load_tree(args.art_index, args.art_commit)
    root = upstream.source(args)
    chars, patches, skills, modules = (upstream.table(root, f"{name}_table")
                                       for name in ("character", "char_patch", "skill", "uniequip"))
    by_name = {char["name"]: id_ for id_, char in chars.items() if id_.startswith("char_")}
    roster = [op for filename in ("operators", "custom_operators")
              for op in json.loads((data / f"{filename}.json").read_text(encoding="utf-8-sig"))["operators"]]
    ids = {op["sourceCharId"] if "sourceCharId" in op else by_name[op["name"]] for op in roster}
    for id_ in sorted(ids & patches["infos"].keys()):
        ids.update(patches["infos"][id_]["tmplIds"])
    chars.update(patches["patchChars"])
    skill_ids = {skill["skillId"] for id_ in ids for skill in chars[id_]["skills"]}
    skill_entries = {id_: (skills[id_]["levels"][0]["name"], f"skill_icon_{skills[id_]['iconId'] or id_}.png")
                     for id_ in skill_ids}
    module_entries = {id_: (item["uniEquipName"], f"{id_}.png") for id_, item in modules["equipDict"].items()
                      if item["charId"] in ids and item["type"] != "INITIAL"}
    path = data / "loadout_icons.json"
    existing = json.loads(path.read_bytes()) if path.is_file() else {}
    index = {kind: export(data, kind, folder, entries, tree, existing.get(kind, {}), args.assets)
             for kind, folder, entries in (("skills", "skills", skill_entries), ("modules", "equip", module_entries))}
    upstream.write_json(path, index)


if __name__ == "__main__":
    main()
