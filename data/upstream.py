"""Pinned upstreams and the shared zh_CN/gamedata layout."""
from hashlib import sha1
import json
import os
from pathlib import Path
import re
import urllib.request
from urllib.parse import quote

GAME = "Kengxxiao/ArknightsGameData"
ART = "fexli/ArknightsResource"
OFFICIAL = "https://zonai.skland.com/web/v1/game/garrison/guide/resource"
TORAPPU = "https://torappu.prts.wiki"
ACTIVITY_SOURCE = f"https://github.com/{GAME}/blob/HEAD/zh_CN/gamedata/excel/activity_table.json"
DATA = Path(__file__).resolve().parent

# urllib honours HTTP(S)_PROXY and NO_PROXY but does not use ALL_PROXY by itself.
for scheme in ("http", "https"):
    proxy = os.getenv("all_proxy") or os.getenv("ALL_PROXY")
    if proxy and not os.getenv(scheme + "_proxy"):
        os.environ.setdefault(scheme.upper() + "_PROXY", proxy)


def fetch(url):
    req = urllib.request.Request(url, headers={"User-Agent": "HongxueCompanion-Data/1.0"})
    with urllib.request.urlopen(req, timeout=180) as response:
        return response.read()


def revision(repo, ref="HEAD"):
    if not re.fullmatch("[0-9a-f]{40}", ref):
        url = f"https://api.github.com/repos/{repo}/commits/{quote(ref, safe='')}"
        ref = json.loads(fetch(url))["sha"]
    if not re.fullmatch("[0-9a-f]{40}", ref):
        raise ValueError(f"Invalid {repo} commit: {ref}")
    return ref


def game_url(commit):
    return f"https://raw.githubusercontent.com/{GAME}/{commit}/zh_CN/gamedata"


def game_root(path):
    if path.name == "excel":
        return path.parent
    if (path / "zh_CN/gamedata").is_dir():
        return path / "zh_CN/gamedata"
    return path


def excel(path):
    root = game_root(path)
    return root / "excel" if (root / "excel").is_dir() else path


def add_source(parser):
    sources = parser.add_mutually_exclusive_group()
    sources.add_argument("--gamedata", type=Path, help="zh_CN/gamedata 或 ArknightsGameData 根目录")
    sources.add_argument("--game-commit", default="HEAD")
    sources.add_argument("--torappu", action="store_true", help="显式改用 torappu 最新表，不混用 GitHub 数据")


def source(args):
    if args.gamedata:
        return game_root(args.gamedata)
    if args.torappu:
        return TORAPPU + "/gamedata/latest"
    return game_url(revision(GAME, args.game_commit))


def table(root, name):
    if isinstance(root, Path):
        return json.loads((excel(root) / f"{name}.json").read_bytes())
    return json.loads(fetch(f"{root}/excel/{name}.json"))


def add_art(parser):
    parser.add_argument("--art-commit", default="HEAD")
    parser.add_argument("--art-index", type=Path, help="art-index.json，含 commit 和路径对应的 Git blob SHA")
    parser.add_argument("--assets", type=Path, help="本地 ArknightsResource 根目录")


def art_url(commit, path):
    return f"https://raw.githubusercontent.com/{ART}/{commit}/{quote(path)}"


def art_tree(commit):
    """Only enumerate the four relevant folders. The full repo tree can be truncated."""
    def tree(ref):
        payload = json.loads(fetch(f"https://api.github.com/repos/{ART}/git/trees/{ref}"))
        if payload["truncated"]:
            raise ValueError(f"资源树不完整: {ref}")
        return {i["path"]: i["sha"] for i in payload["tree"]}

    root = tree(commit)
    folders = {"avatar/ASSISTANT": tree(root["avatar"])["ASSISTANT"],
               **{folder: root[folder] for folder in ("enemy", "skills", "equip")}}
    return {"commit": commit, "files": {f"{folder}/{name}": sha for folder, ref in folders.items()
                                        for name, sha in tree(ref).items() if name.endswith(".png")}}


def write_json(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2, allow_nan=False) + "\n",
                    encoding="utf-8", newline="\n")


def load_tree(index, ref):
    if not index:
        return art_tree(revision(ART, ref))
    tree = json.loads(index.read_bytes())
    if not re.fullmatch("[0-9a-f]{40}", tree["commit"]) or (ref != "HEAD" and tree["commit"] != ref):
        raise ValueError("资源树与指定提交不一致")
    return tree


def asset_bytes(tree, resource, assets):
    if assets:
        data = (assets / resource).read_bytes()
    else:
        data = fetch(art_url(tree["commit"], resource))
    digest = sha1(f"blob {len(data)}\0".encode() + data).hexdigest()
    if digest != tree["files"][resource]:
        raise ValueError(f"图片与资源树不符: {resource}")
    return data
