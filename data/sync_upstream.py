"""Generate a candidate in a new directory. Never write into the released data directory.

Online: python data/sync_upstream.py --output-dir OUT --snapshot-dir SNAP
Replay: python data/sync_upstream.py --snapshot-dir SNAP --dry-run
Probe: python data/sync_upstream.py --check-upstream-lock PREVIOUS/upstream-lock.json
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

import season_config
import upstream
from fetch_spdatabase import SP_CHAR_REDIRECT, _check_png
from output_batch import validate_paths
from upstream import DATA, write_json

TABLES = ("activity", "character", "char_patch", "skill", "uniequip", "range", "skin",
          "enemy_handbook", "battle_equip")
OUTPUTS = ("operators", "custom_operators", "equipment", "covenants", "strategies", "bounties",
           "tactics", "bosses", "enemy_types", "operator_profiles", "custom_operator_profiles",
           "operator_details", "search_keys", "loadout_icons", "custom_skills", "skin_avatar_map",
           "garrison_round_routes", "version_changes")


def read(path):
    return json.loads(path.read_bytes())


def check_upstream_lock(path):
    lock = read(path)
    game = upstream.revision(upstream.GAME)
    art = upstream.revision(upstream.ART)
    official = sha256(upstream.fetch(upstream.OFFICIAL)).hexdigest()
    unchanged = (game == lock["gameCommit"] and art == lock["artCommit"]
                 and official == lock["sha256"]["official.json"])
    return {"status": "unchanged" if unchanged else "changed", "gameCommit": game,
            "artCommit": art, "officialSha256": official}


def level_files(season):
    paths = {entry["levelId"].lower() for battles in season["battleDataDict"].values()
             for entries in battles.values() for entry in entries}
    paths.update(f"activities/{season_config.resolve_target().season_code}/level_{key}"
                 for key in season["stageDatasDict"])
    return sorted(f"levels/{name}.json" for name in paths)


def snapshot(args, folder):
    """Freeze inputs before any generators run. A partial download has no lock and cannot be replayed."""
    lock_path = folder / "upstream-lock.json"
    game = folder / "gamedata"
    official = folder / "official.json"
    index = folder / "art-index.json"
    assets = folder / "assets"
    if lock_path.is_file():
        lock = read(lock_path)
        if any((args.gamedata, args.torappu, args.official_resource, args.art_index, args.assets)) or (
                args.game_commit != "HEAD" and args.game_commit != lock["gameCommit"]) or (
                args.art_commit != "HEAD" and args.art_commit != lock["artCommit"]):
            raise ValueError("已有快照不可混入其他输入，请指定新的 --snapshot-dir")
        validate_paths(folder, lock["sha256"])
        for name, digest in lock["sha256"].items():
            if sha256((folder / name).read_bytes()).hexdigest() != digest:
                raise ValueError(f"快照校验失败: {name}")
        return lock

    if any(folder.iterdir()):
        raise ValueError("非空快照目录缺少 upstream-lock.json")
    game.mkdir()
    if args.gamedata or args.torappu:
        root = upstream.source(args)
        commit = "local" if args.gamedata else "torappu"
    else:
        commit = upstream.revision(upstream.GAME, args.game_commit)
        root = upstream.game_url(commit)
    official.write_bytes(args.official_resource.read_bytes() if args.official_resource
                         else upstream.fetch(upstream.OFFICIAL))
    resource = read(official)

    def download(name):
        raw = (root / name).read_bytes() if args.gamedata else upstream.fetch(f"{root}/{name}")
        path = game / name
        path.parent.mkdir(exist_ok=True, parents=True)
        path.write_bytes(raw)

    download("excel/activity_table.json")
    table = read(game / "excel/activity_table.json")
    reasons = season_config.detect_changes(table, resource)
    if reasons:
        raise ValueError(", ".join(reasons))
    season = season_config.select_activity(table, season_config.resolve_target())
    paths = [f"excel/{name}_table.json" for name in TABLES if name != "activity"]
    paths += ["levels/enemydata/enemy_database.json", *level_files(season)]
    validate_paths(game, paths)
    with ThreadPoolExecutor(max_workers=6) as pool:
        list(pool.map(download, paths))

    tree = upstream.load_tree(args.art_index, args.art_commit)
    write_json(index, tree)
    chars = upstream.table(game, "character_table")
    skills = upstream.table(game, "skill_table")
    ids = {entry["skillId"] for row in resource["data"]["chars"] if row["isDiyChar"]
           for entry in chars[row["charId"]]["skills"]}
    files = sorted({f"skills/skill_icon_{skills[key]['iconId'] or key}.png" for key in ids})
    assets.mkdir()
    validate_paths(assets, files)
    (assets / "skills").mkdir()

    def skill_icon(name):
        (assets / name).write_bytes(upstream.asset_bytes(tree, name, args.assets))

    with ThreadPoolExecutor(max_workers=6) as pool:
        list(pool.map(skill_icon, files))
    lock = {"gameCommit": commit, "artCommit": tree["commit"],
            "observedDate": datetime.now(timezone(timedelta(hours=8))).date().isoformat(),
            "sha256": {p.relative_to(folder).as_posix(): sha256(p.read_bytes()).hexdigest()
                       for p in sorted(folder.rglob("*")) if p.is_file()}}
    return lock


def version_source(published):
    baseline = DATA / "version_changes.json"
    if not published:
        return baseline
    # The channel can have more hotfixes than main. Older channels have no snapshot.
    previous = read(published)
    current = read(baseline)
    if "snapshot" not in previous or previous["season"] != current["season"]:
        return baseline
    ids = [v["id"] for v in current["versions"]]
    history = [v["id"] for v in previous["versions"]]
    if len(history) <= len(ids):
        return baseline
    if history[:len(ids)] != ids:
        raise ValueError("频道版本记录与仓库归档不一致")
    return published


def generate(folder, out, lock, assets, version_archive=None):
    # Preserve hand-curated fields, retired operators, and existing PNGs without touching the baseline.
    for name in (*OUTPUTS, "garrison_maps", "enemies", "equipment_categories", "covenant_effects"):
        shutil.copyfile(DATA / f"{name}.json", out / f"{name}.json")
    if (DATA / "version_notes.json").is_file():
        shutil.copyfile(DATA / "version_notes.json", out / "version_notes.json")
    shutil.copytree(DATA / "icons", out / "icons")
    # Additional PNGs are pinned with the snapshot after the first successful run.
    for name in lock["sha256"]:
        if name.startswith("icons/") and not (out / name).exists():
            (out / name).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(folder / name, out / name)
    game = folder / "gamedata"
    common = ["--gamedata", game, "--output", out]
    art = ["--art-commit", lock["artCommit"], "--art-index", folder / "art-index.json"]
    if assets:
        art.extend(["--assets", assets])

    def run(script, *flags):
        subprocess.run([sys.executable, "-B", DATA / script, *flags], check=True)

    run("fetch_spdatabase.py", *common, *art, "--download-skins")
    run("build_custom_operators.py", *common, *art, "--official-resource", folder / "official.json")
    run("fetch_strategies.py", *common, *(["--skip-icons"] if assets else []))
    run("build_bounties.py", *common)
    run("build_tactics.py", *common)
    run("build_operator_profiles.py", *common)
    run("build_operator_details.py", *common)
    run("build_round_routes.py", *common, "--revision", lock["gameCommit"])
    run("../tools/fetch_skill_module_icons.py", *common, *art)
    run("build_custom_skills.py", "--gamedata", game, folder / "assets/skills", "--data", out)
    run("build_search_keys.py", "--output", out)
    version_args = ["--archive", version_source(version_archive)]
    if "observedDate" in lock:
        version_args.extend(["--as-of", lock["observedDate"]])
    run("build_version_changes.py", *common, *version_args)
    # Keep Windows-generated JSON identical to Git's LF checkout and the reviewed manifest.
    for name in OUTPUTS:
        path = out / (name + ".json")
        raw = path.read_bytes()
        if b"\r\n" in raw:
            path.write_bytes(raw.replace(b"\r\n", b"\n"))


def differences(before, after, path=""):
    if type(before) != type(after):
        yield {"path": path, "before": before, "after": after}
    elif isinstance(before, dict):
        for key in sorted(before.keys() | after.keys()):
            subpath = path + "/" + key.replace("~", "~0").replace("/", "~1")
            if key not in before:
                yield {"path": subpath, "after": after[key]}
            elif key not in after:
                yield {"path": subpath, "before": before[key]}
            else:
                yield from differences(before[key], after[key], subpath)
    elif isinstance(before, list):
        for i in range(max(len(before), len(after))):
            subpath = f"{path}/{i}"
            if i >= len(before):
                yield {"path": subpath, "after": after[i]}
            elif i >= len(after):
                yield {"path": subpath, "before": before[i]}
            else:
                yield from differences(before[i], after[i], subpath)
    elif before != after:
        yield {"path": path, "before": before, "after": after}


def compare(out):
    changes = {}
    for name in OUTPUTS:
        filename = name + ".json"
        changes[filename] = list(differences(read(DATA / filename), read(out / filename)))
    write_json(out / "data-diff.json", changes)
    routes = read(out / "garrison_round_routes.json")
    route_changes = changes["garrison_round_routes.json"]
    content = [x for x in route_changes if not x["path"].startswith("/source/")]
    levels = routes["levels"]
    report = {"modes": {key: len(mode["rounds"]) for key, mode in routes["modes"].items()},
              "levels": {key: {"groups": len(level["groups"]),
                               "routes": sum(len(board["routes"]) for board in level["maps"].values())}
                         for key, level in levels.items()},
              "paths": len(routes["paths"]), "grids": len(routes["grids"]),
              "differences": content, "source": routes["source"]}
    write_json(out / "routes-diff.json", report)
    return changes, content


def coverage(folder, out):
    tree = read(folder / "art-index.json")
    chars = upstream.table(folder / "gamedata", "character_table")
    char_ids = {SP_CHAR_REDIRECT.get(key, row["name"]): key
                for key, row in chars.items() if key.startswith("char_")}
    char_ids.update({row["name"]: row["sourceCharId"]
                     for row in read(out / "custom_operators.json")["operators"]})
    result, fallback, missing = {}, [], []
    folders = {"operators": "avatar/ASSISTANT", "skin_avatars": "avatar/ASSISTANT",
               "enemies": "enemy", "bosses": "enemy", "skills": "skills", "modules": "equip"}
    for kind, remote in folders.items():
        files = sorted((out / "icons" / kind).glob("*.png"))
        covered = existing = existing_covered = 0
        for file in files:
            local = file.relative_to(out).as_posix()
            _check_png(file.read_bytes(), local)
            existed = (DATA / local).is_file()
            existing += existed
            filename = char_ids.get(file.stem, file.stem) + ".png" if kind == "operators" else file.name
            resource = f"{remote}/{filename}"
            if resource in tree["files"]:
                covered += 1
                existing_covered += existed
            else:
                source = "repository" if (DATA / local).exists() else (
                    "yuanyan3060/ArknightsGameResource" if remote == "enemy" else "torappu.prts.wiki")
                fallback.append({"path": local, "missing": resource, "source": source})
        result[kind] = {"covered": covered, "total": len(files),
                        "existingCovered": existing_covered, "existing": existing, "added": len(files) - existing}
    for kind, rows in read(out / "loadout_icons.json").items():
        for key, row in rows.items():
            if not row.get("iconPath"):
                missing.append({"kind": kind, "id": key, "name": row["name"], "source": None})
            elif not (out / row["iconPath"]).is_file():
                raise ValueError(f"图标缺失: {key}")
    for kind in ("strategies", "equipment", "covenants", "enemy_types"):
        for file in sorted((out / "icons" / kind).glob("*.png")):
            local = file.relative_to(out).as_posix()
            fallback.append({"path": local, "source": "repository" if (DATA / local).is_file()
                             else "media.prts.wiki", "reason": "garrison"})
    write_json(out / "icon-coverage.json", {"coverage": result, "fallback": fallback, "missing": missing})
    return result, missing


def sync(args, folder, out):
    lock = snapshot(args, folder)
    replay = (folder / "upstream-lock.json").is_file()
    generate(folder, out, lock, folder / "assets" if replay else args.assets, args.version_archive)
    if lock["gameCommit"] == "torappu":
        for name in ("bounties", "strategies", "custom_operators", "custom_operator_profiles", "garrison_round_routes"):
            path = out / f"{name}.json"
            payload = read(path)
            if name == "garrison_round_routes":
                payload["source"]["spawns"] = upstream.TORAPPU
            else:
                payload["source"] = upstream.TORAPPU
            write_json(path, payload)
    if not replay:
        for path in sorted((out / "icons").rglob("*.png")):
            name = path.relative_to(out).as_posix()
            if not (DATA / name).exists():
                (folder / name).parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(path, folder / name)
                lock["sha256"][name] = sha256(path.read_bytes()).hexdigest()
        write_json(folder / "upstream-lock.json", lock)
    write_json(out / "upstream-lock.json", lock)
    changes, routes = compare(out)
    icons, missing = coverage(folder, out)
    errors = []
    if lock["gameCommit"] == "torappu":
        errors.append("unversioned_backup_source")
    if routes:
        errors.append("route_changes")
    previous = read(DATA / "loadout_icons.json")
    for row in missing:
        if previous[row["kind"]].get(row["id"], {}).get("iconPath") or row["id"] not in previous[row["kind"]]:
            errors.append("missing_art:" + row["id"])
    # A whole added/removed operator or skill has no leaf diff ending in /signature.
    def signatures(root):
        return {name: [(skill["id"], skill["signature"]) for skill in skills]
                for name, skills in read(root / "custom_skills.json").items()}

    if signatures(DATA) != signatures(out):
        errors.append("recognition_signature_changes")
    decision = season_config.classify_changes(
        upstream.table(folder / "gamedata", "activity_table"), read(folder / "official.json"),
        read(DATA / "equipment_categories.json")["categories"],
        {row["name"] for row in read(DATA / "covenants.json")["covenants"]}, validation_errors=errors)
    return {**decision, "changes": {name: len(diff) for name, diff in changes.items()}, "icons": icons}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    upstream.add_source(parser)
    parser.add_argument("--official-resource", type=Path)
    upstream.add_art(parser)
    parser.add_argument("--snapshot-dir", type=Path)
    parser.add_argument("--version-archive", type=Path, help="上次已发布的 version_changes.json")
    parser.add_argument("--output-dir", type=Path)
    parser.add_argument("--check-upstream-lock", type=Path, help="仅查询两个 HEAD 和官方响应哈希")
    parser.add_argument("--dry-run", action="store_true", help="临时生成，指定 --output-dir 时仅保留报告")
    args = parser.parse_args(argv)
    if args.check_upstream_lock:
        print(json.dumps(check_upstream_lock(args.check_upstream_lock)))
        return
    if not args.output_dir and not args.dry_run:
        parser.error("指定 --output-dir 或 --dry-run")
    with TemporaryDirectory() as tmp:
        folder = (args.snapshot_dir or Path(tmp) / "snapshot").resolve()
        out = (args.output_dir or Path(tmp) / "output").resolve()
        if any(p.is_relative_to(DATA) for p in (out, folder)) or (
                out.is_relative_to(folder) or folder.is_relative_to(out)):
            parser.error("输出、快照和发布目录必须相互隔离")
        if out.exists() and any(out.iterdir()):
            parser.error("输出目录必须为空")
        out.mkdir(parents=True, exist_ok=True)
        candidate = Path(tmp) / "candidate" if args.dry_run else out
        candidate.mkdir(exist_ok=True)
        folder.mkdir(parents=True, exist_ok=True)
        try:
            report = sync(args, folder, candidate)
            if args.dry_run and args.output_dir:
                for name in ("upstream-lock.json", "routes-diff.json", "data-diff.json", "icon-coverage.json"):
                    shutil.copyfile(candidate / name, out / name)
        except (OSError, subprocess.CalledProcessError, KeyError, AttributeError, ValueError, TypeError) as exc:
            report = {"classification": "needs_review", "reasons": [str(exc)]}
            write_json(out / "sync-report.json", report)
            print(json.dumps(report, ensure_ascii=False))
            raise
        write_json(out / "sync-report.json", report)
        print(json.dumps(report, ensure_ascii=False))


if __name__ == "__main__":
    main()
