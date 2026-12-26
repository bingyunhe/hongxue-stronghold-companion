"""Build the two field recognizer packs from versioned battle Spine assets."""

import argparse
from collections.abc import Sequence
from concurrent.futures import ThreadPoolExecutor
from hashlib import md5, sha1, sha256
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
from urllib.parse import quote
from zipfile import ZipFile


ASSET_REVISION = "0a03f239bfc3494137a7a6627c306e03a1775e19"
TABLE_REVISION = "9a71210244df6a1db918b9637a43418c4727a5fd"
RESOURCE_VERSION = "26-11-27-15-06-12-14016618"
MANIFEST_SHA256 = "90b057306537d43bfbda48d8616a071e04453ca00412c9e63d6110065bb416bb"
TABLE_SHA256 = {
    "character_table.json": "f33a2c26f49ae2267088d32074dc018a9ec93cb2159dc90617a3ae601ba2e8e5",
    "skin_table.json": "b48f123dd94676cc4cec5f102865383042b57d91a213f4b53b3c81f953a7e0af",
}
ASSET_REPO = "https://github.com/ArknightsAssets/ArknightsAssets2.git"
RAW_ASSETS = f"https://raw.githubusercontent.com/ArknightsAssets/ArknightsAssets2/{ASSET_REVISION}/"
RAW_TABLES = f"https://raw.githubusercontent.com/Kengxxiao/ArknightsGameData/{TABLE_REVISION}/zh_CN/gamedata/excel/"
CDN = f"https://ak.hycdn.cn/assetbundle/official/Android/assets/{RESOURCE_VERSION}/"
PROXY = "http://127.0.0.1:7897"
BATTLE = "assets/dyn/battle/prefabs/"
SUPPORT_CHARACTERS = {
    "Mechanist": "char_610_acfend", "Misery": "char_615_acspec",
    "Pith": "char_612_accast", "Raidian": "char_614_acsupo",
    "Sharp": "char_609_acguad", "Stormeye": "char_611_acnipe",
    "Touch": "char_613_acmedc", "郁金香": "char_608_acpion",
}
OFFICIAL_SKIN_MODELS = {
    "char_188_helage_snow#9": "skinpack/char_188_helage.ab",
    "char_4203_kichi_epoque#61": "skinpack/char_4203_kichi.ab",
}


def json_read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def json_write(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def download(url, path):
    if path.is_file():
        return path
    pending = path.with_suffix(path.suffix + ".part")
    subprocess.run([
        "curl", "--fail", "--silent", "--show-error", "--location", "--retry", "2",
        "--connect-timeout", "15", "--max-time", "180", "--proxy", PROXY,
        "--noproxy", "", "--output", str(pending), url,
    ], check=True)
    pending.replace(path)
    return path


def source_tree(cache):
    repo = cache / "asset2-cn.git"
    if not repo.is_dir():
        subprocess.run(["git", "init", "--bare", str(repo)], check=True)
    git = ["git", "-C", str(repo), "-c", f"http.proxy={PROXY}", "-c", "remote.origin.promisor=true"]
    tree = subprocess.run([*git, "ls-tree", "-rz", ASSET_REVISION, "--", BATTLE], capture_output=True)
    if tree.returncode:
        subprocess.run([*git, "fetch", "--depth=1", "--filter=blob:none", ASSET_REPO, ASSET_REVISION],
                       check=True, env={**os.environ, "NO_PROXY": "", "no_proxy": ""})
        tree = subprocess.run([*git, "ls-tree", "-rz", ASSET_REVISION, "--", BATTLE], capture_output=True, check=True)
    hashes = {}
    for record in tree.stdout.decode().split("\0")[:-1]:
        info, path = record.split("\t", 1)
        hashes.setdefault(info.split()[2], []).append(path)
    return hashes


def compression_block(data, size):
    """Convert the CN Unity bundle's LZ4 token and match offset ordering."""
    import lz4.block

    block = bytearray(data)
    source = expanded = 0

    def length(value):
        nonlocal source
        if value != 15:
            return value
        while block[source] == 255:
            value += 255
            source += 1
        value += block[source]
        source += 1
        return value

    while expanded < size:
        token = block[source]
        block[source] = ((token & 15) << 4) | (token >> 4)
        source += 1
        literals = length(token & 15)
        source += literals
        expanded += literals
        if expanded == size:
            break
        block[source:source + 2] = block[source:source + 2][::-1]
        source += 2
        expanded += 4 + length(token >> 4)
    if expanded != size or source != len(block):
        raise ValueError("Invalid CN Unity compressed block")
    return lz4.block.decompress(block, uncompressed_size=size)


def roster(data, characters, skins, selected):
    by_name = {c["name"]: key for key, c in characters.items() if key.startswith("char_")}
    by_character = {}
    for row in skins["charSkins"].values():
        battle_skin = row["battleSkin"]
        if battle_skin and battle_skin["skinOrPrefabId"] != "DefaultSkin":
            by_character.setdefault(row["charId"], {})[battle_skin["skinOrPrefabId"]] = row["skinId"]

    result = {}
    for file in ("operators.json", "custom_operators.json"):
        for op in json_read(data / file)["operators"]:
            name = op["name"]
            if op.get("isRotatedOut", False) or selected and name not in selected:
                continue
            if name.endswith("(卫戍协议)"):
                ids = [SUPPORT_CHARACTERS[name.split("(")[0]]]
            elif name == "阿米娅":
                ids = [by_name[name], "char_1001_amiya2", "char_1037_amiya3"]
            else:
                ids = [by_name[name]]
            for char in ids:
                skin_ids = {char: "default", **by_character.get(char, {})}
                result[char] = {"name": name, "tier": op["tier"], "skins": skin_ids,
                                "summons": list(characters[char if char in characters else by_name[name]]["displayTokenDict"] or {})}
    if selected - {entry["name"] for entry in result.values()}:
        raise ValueError(f"Unknown template selection: {selected - {entry['name'] for entry in result.values()}}")
    return result


def embedded_text(obj):
    return obj.parse_as_object().m_Script.encode("utf-8", "surrogateescape")


def git_blob(data):
    return sha1(f"blob {len(data)}\0".encode() + data).hexdigest()


def unpack_models(package, cache, source, assets):
    import UnityPy
    from PIL import Image, ImageChops

    name = package["name"]
    remote = name[:-3].replace("/", "_") + ".dat"
    path = download(CDN + quote(remote), cache / "official-bundles" / f'{package["md5"]}-{remote}')
    with ZipFile(path) as archive:
        bundle = archive.read(name)
    if md5(bundle).hexdigest() != package["md5"]:
        raise ValueError(f"Official bundle digest disagrees with the manifest: {name}")
    env = UnityPy.load(bundle)
    objects = {object.path_id: object for object in env.objects}
    directions = {}
    for obj in env.objects:
        if obj.type.name != "GameObject" or obj.peek_name() not in {"Front", "Back"}:
            continue
        model = obj.parse_as_dict()
        for part in model["m_Component"]:
            reference = part["component"]
            if reference["m_FileID"] or not reference["m_PathID"]:
                continue
            component = objects[reference["m_PathID"]]
            if component.type.name == "MonoBehaviour":
                data = component.parse_as_dict()
                if "skeletonDataAsset" in data:
                    directions[data["skeletonDataAsset"]["m_PathID"]] = model["m_Name"] == "Front"
    models = []
    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        model_name = obj.peek_name() or ""
        if not model_name.endswith("_SkeletonData"):
            continue
        base = model_name.removesuffix("_SkeletonData")
        from_bundle = OFFICIAL_SKIN_MODELS.get(base) == name
        skeleton = obj.parse_as_dict()
        if "skeletonJSON" not in skeleton:
            continue
        skel_bytes = embedded_text(objects[skeleton["skeletonJSON"]["m_PathID"]])
        skel_hash = git_blob(skel_bytes)
        if skel_hash not in source and not from_bundle:
            continue
        for atlas_ref in skeleton["atlasAssets"]:
            atlas_data = objects[atlas_ref["m_PathID"]].parse_as_dict()
            atlas_bytes = embedded_text(objects[atlas_data["atlasFile"]["m_PathID"]])
            atlas_hash = git_blob(atlas_bytes)
            if atlas_hash not in source and not from_bundle:
                continue
            atlas_text = atlas_bytes.decode("utf-8-sig")
            page_sizes = re.findall(r"(?m)^([^\r\n]+\.png)\r?\nsize:\s*(\d+),\s*(\d+)", atlas_text)
            materials = atlas_data["materials"]
            if len(page_sizes) != len(materials) or not page_sizes:
                raise ValueError(f"Atlas page and material list disagree: {name} / {base}")
            pages = {}
            key = skel_hash[:16] + "-" + atlas_hash[:16]
            for index, ((page, width, height), material) in enumerate(zip(page_sizes, materials)):
                properties = objects[material["m_PathID"]].parse_as_dict()["m_SavedProperties"]["m_TexEnvs"]
                textures = {slot: value["m_Texture"]["m_PathID"] for slot, value in properties}
                image = objects[textures["_MainTex"]].parse_as_object().image.convert("RGBA")
                if textures.get("_AlphaTex"):
                    channel = objects[textures["_AlphaTex"]].parse_as_object().image.convert("L")
                    image.putalpha(channel.resize(image.size, Image.Resampling.BILINEAR))
                else:
                    red, green, blue, alpha = image.split()
                    image = Image.merge("RGBA", (*[ImageChops.multiply(channel, alpha) for channel in (red, green, blue)], alpha))
                image = image.resize((int(width), int(height)), Image.Resampling.BILINEAR)
                file = f"{key}-{index}.png"
                image.save(assets / file)
                pages[page] = file
            for suffix, content, digest in (("atlas", atlas_bytes, atlas_hash), ("skel", skel_bytes, skel_hash)):
                local = assets / f"{key}.{suffix}"
                if digest in source:
                    upstream = source[digest][0]
                    raw = download(RAW_ASSETS + quote(upstream), local)
                    if git_blob(raw.read_bytes()) != digest:
                        raise ValueError(f"Pinned Spine revision disagrees with the Unity prefab: {upstream}")
                else:
                    local.write_bytes(content)
            text = atlas_text.lower()
            skel_source = source[skel_hash][0] if skel_hash in source else f"{name}:{base}"
            model_id = re.sub(r"\.skel(?:_#\d+)?$", "", Path(skel_source).name) if skel_hash in source else base
            models.append({"key": key, "base": model_id, "atlas": f"{key}.atlas", "skel": f"{key}.skel", "pages": pages,
                           "front": directions.get(obj.path_id, text.count("\nf_") + text.count("\nc_") >= text.count("\nb_")),
                           "unityScale": skeleton["scale"], "source": skel_source,
                           "bundle": name})
    return {"name": name, "md5": package["md5"], "sha256": sha256(path.read_bytes()).hexdigest(), "models": models}


def prepare(args, run):
    from UnityPy.enums.BundleFile import CompressionFlags
    from UnityPy.helpers import CompressionHelper

    CompressionHelper.DECOMPRESSION_MAP[CompressionFlags.LZHAM] = compression_block
    cache = args.cache
    assets = run / "assets"
    assets.mkdir(parents=True, exist_ok=True)
    (cache / "official-bundles").mkdir(exist_ok=True)
    tables = {}
    for file, digest in TABLE_SHA256.items():
        path = download(RAW_TABLES + file, cache / f"{TABLE_REVISION}-{file}")
        contents = path.read_bytes()
        if sha256(contents).hexdigest() != digest:
            raise ValueError(f"Unexpected game table digest: {file}")
        tables[file] = json.loads(contents)
    roster_entries = roster(args.data, tables["character_table.json"], tables["skin_table.json"], set(args.names))
    manifest = download(CDN + "hot_update_list.json", cache / f"{RESOURCE_VERSION}-android-hot-update-list.json")
    if sha256(manifest.read_bytes()).hexdigest() != MANIFEST_SHA256:
        raise ValueError("Unexpected official client bundle manifest digest")
    official = json_read(manifest)
    source = source_tree(cache)
    if official["versionId"] != RESOURCE_VERSION:
        raise ValueError("Unexpected official client resource version")
    packages = []
    for entry in official["abInfos"]:
        group, _, file = entry["name"].partition("/")
        char = file.split(".")[0]
        if char in roster_entries and (group in {"chararts", "skinpack"} or (group, char) == ("charpack", "char_616_pithst")):
            packages.append(entry)
    print(f"Reading {len(packages)} official bundles for {len(roster_entries)} character IDs", flush=True)
    with ThreadPoolExecutor(max_workers=12) as pool:
        inventory = []
        for package in pool.map(lambda entry: unpack_models(entry, cache, source, assets), packages):
            inventory.append(package)
            if len(inventory) % 25 == 0:
                print(f"Read {len(inventory)}/{len(packages)} bundles", flush=True)
    json_write(run / "bundles.json", inventory)

    models = {}
    for package in inventory:
        for model in package["models"]:
            models.setdefault(model["base"].casefold(), {})[model["key"]] = model
    output, gaps = [], []
    for character, entry in roster_entries.items():
        for prefab, skin in entry["skins"].items():
            variants = sorted(models.get(prefab.casefold(), {}).values(), key=lambda model: (not model["front"], model["source"]))
            if not variants:
                gaps.append({"operator": entry["name"], "skin": skin, "prefab": prefab})
                continue
            for variant in variants:
                output.append({**variant, "name": entry["name"], "tier": entry["tier"], "skin": skin,
                               "phaseCount": 4 if skin == "default" else 1})
    json_write(run / "missing-models.json", gaps)
    json_write(run / "roster.json", roster_entries)
    token_skins = {skin["skinId"]: skin["tokenSkinMap"] for skin in tables["skin_table.json"]["charSkins"].values()
                   if skin["charId"] in roster_entries and skin["tokenSkinMap"]}
    json_write(run / "summon-skins.json", token_skins)
    json_write(run / "manifest.json", output)
    return output, gaps


def validate_subset_output(names: Sequence[str], output: Path, data_dir: Path, *,
                           repo_template_dir: Path | None = None) -> None:
    if not names:
        return
    repo_template = repo_template_dir or Path(__file__).resolve().parents[1] / "data" / "template"
    if output.resolve() in ((data_dir / "template").resolve(), repo_template.resolve()):
        raise ValueError("write calibration sets to a separate --output directory")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--data", type=Path, default=Path(__file__).resolve().parents[1] / "data")
    parser.add_argument("--names", nargs="*", default=[])
    parser.add_argument("--prepare-only", action="store_true")
    args = parser.parse_args()
    args.cache, args.output = (path.resolve() for path in (args.cache, args.output))
    if args.cache.is_relative_to(Path(__file__).resolve().parents[1]):
        parser.error("--cache must be outside the source repository")
    try:
        validate_subset_output(args.names, args.output, args.data)
    except ValueError as exc:
        parser.error(str(exc))
    sys.path.insert(0, str(args.cache / "python-deps"))
    sys.dont_write_bytecode = True
    run = args.cache / ("full" if not args.names else "calibration")
    run.mkdir(parents=True, exist_ok=True)
    models, gaps = prepare(args, run)
    print(f"{len(models)} Spine models ready. {len(gaps)} unresolved model mappings.", flush=True)
    if args.prepare_only:
        return
    if gaps:
        raise ValueError(f"Resolve asset inventory gaps listed in {run / 'missing-models.json'} before compiling")
    subprocess.run(["node", str(Path(__file__).with_name("render_field_spine.cjs")), str(args.cache),
                    str(run / "manifest.json")], check=True)
    from compile_field_poses import pack

    pack(run, args.output, data_dir=args.data)


if __name__ == "__main__":
    main()
