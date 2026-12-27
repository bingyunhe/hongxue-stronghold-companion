"""Build an isolated data-channel tree. Supply --previous-manifest from the channel if it exists."""
import argparse
from datetime import datetime, timedelta, timezone
from hashlib import sha256
import json
from pathlib import Path, PurePosixPath
import re
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

import build_manifest
from output_batch import validate_paths
from sync_upstream import OUTPUTS, read
from upstream import DATA, write_json

MANIFEST = "data-manifest.json"
BUNDLE = "bundles/data-json.zip"


def version(value):
    if not re.fullmatch(r"[0-9]+(?:\.[0-9]+){1,3}", value):
        raise ValueError(f"非法版本号: {value}")
    parts = tuple(map(int, value.split(".")))
    if max(parts) > 2147483647:
        raise ValueError(f"版本号越界: {value}")
    return parts + (0,) * (4 - len(parts))


def next_version(today, *versions):
    latest = max(map(version, versions))
    year, month, day, revision = max(latest, (today.year, today.month, today.day, 0))
    result = f"{year:04}.{month:02}.{day:02}.{revision + 1}"
    version(result)
    return result


def validate_manifest(root, manifest):
    if (manifest["schemaVersion"] != 1 or not isinstance(manifest["files"], list)
            or not isinstance(manifest["deleted"], list)):
        raise ValueError("清单格式错误")
    version(manifest["dataVersion"])
    minimum = version(manifest["minAppVersion"])
    if manifest.get("maxAppVersion") is not None and minimum > version(manifest["maxAppVersion"]):
        raise ValueError("客户端版本范围错误")
    names = []
    for entry in manifest["files"]:
        if (not re.fullmatch("[0-9a-f]{64}", entry["sha256"])
                or type(entry["size"]) is not int or entry["size"] < 0):
            raise ValueError("清单文件信息错误")
        names.append(entry["path"])
    names.extend(manifest["deleted"])
    for name in names:
        if (not build_manifest.packaged(PurePosixPath(name)) or PurePosixPath(name).as_posix() != name
                or "\\" in name or ".git" in name.casefold().split("/")):
            raise ValueError(f"非法清单路径: {name}")
    validate_paths(root, names)


def candidate_files(candidate):
    # sync_upstream generates only OUTPUTS and icons. Its other JSON files are inputs or reports.
    names = set(build_manifest.managed_files(candidate))
    required = {name + ".json" for name in OUTPUTS}
    if not required <= names or not (candidate / "icons").is_dir():
        raise ValueError(f"同步候选不完整: {sorted(required - names)}")
    report = read(candidate / "sync-report.json")
    if (report["classification"] not in {"auto_publish", "needs_review"}
            or not isinstance(report["reasons"], list)
            or (report["classification"] == "auto_publish" and report["reasons"])):
        raise ValueError("同步分级无效")
    lock = read(candidate / "upstream-lock.json")
    if not re.fullmatch("[0-9a-f]{64}", lock["sha256"]["official.json"]):
        raise ValueError("快照锁无效")
    return required | {name for name in names if name.startswith("icons/")}, report, lock


def channel_readme(manifest, file_count):
    versions = [f"- `dataVersion` — `{manifest['dataVersion']}`",
                f"- `minAppVersion` — `{manifest['minAppVersion']}`"]
    if manifest.get("maxAppVersion") is not None:
        versions.append(f"- `maxAppVersion` — `{manifest['maxAppVersion']}`")
    metadata = "\n".join(versions)
    return f"""# Hongxue Stronghold Companion · 游戏数据热更新 / Game data updates

**请勿手动编辑本分支或向此分支提交 PR。** 查看源码、反馈问题或参与贡献，请前往 [main](https://github.com/bingyunhe/hongxue-stronghold-companion/tree/main)。

**Do not edit this branch manually or open pull requests against it.** Visit [main](https://github.com/bingyunhe/hongxue-stronghold-companion/tree/main) for source code, issues and contributions.

`data-channel` 是滚动孤儿分支，由 `.github/workflows/data-hot-update.yml` 自动维护和推送。每次更新都会替换上一份快照。

`data-channel` is a rolling orphan branch. The `.github/workflows/data-hot-update.yml` workflow automatically builds and pushes a new snapshot to replace the previous one.

## 当前版本 / Current version

{metadata}
- 受管文件数 / Managed files — {file_count}

## 目录 / Contents

| 路径 / Path | 说明 | Description |
| --- | --- | --- |
| `{MANIFEST}` | 版本、文件校验值与删除清单 | Versions, file checksums and deletions |
| `{BUNDLE}` | JSON 数据包 | Bundled JSON data |
| `files/` | 全部受管文件 | All managed files |
| `sync-summary.json` | 本次同步的变更摘要 | Summary of changes in this update |
"""


def build_channel(output, *, candidate=None, previous_manifest=None, min_app_version=None, dry_run=False):
    now = datetime.now(timezone(timedelta(hours=8)))
    for root in (DATA, candidate, previous_manifest, output):
        if root is None:
            continue
        for path in (root.absolute(), *root.absolute().parents):
            if path.exists() or path.is_symlink():
                build_manifest.reject_link(path)
    for root in (DATA, candidate):
        if root and (output.resolve().is_relative_to(root.resolve()) or root.resolve().is_relative_to(output.resolve())):
            raise ValueError("输出目录必须与数据源隔离")
    if output.exists() and any(output.iterdir()):
        raise ValueError("输出目录必须为空")
    build_manifest.reject_link(DATA / MANIFEST)
    baseline = read(DATA / MANIFEST)
    validate_manifest(DATA, baseline)
    previous = read(previous_manifest) if previous_manifest else None
    if previous is not None:
        validate_manifest(DATA, previous)
    old = {row["path"]: row["sha256"] for row in (previous or baseline)["files"]}
    manifest = build_manifest.build(
        DATA, data_version=next_version(now, baseline["dataVersion"], (previous or baseline)["dataVersion"]),
        min_app_version=min_app_version or baseline["minAppVersion"])
    if baseline.get("maxAppVersion") is not None:
        manifest["maxAppVersion"] = baseline["maxAppVersion"]
    entries = {entry["path"]: entry for entry in manifest["files"]}
    current = {name: DATA / name for name in entries}
    report = {"classification": "auto_publish", "reasons": []}
    lock = None
    if candidate:
        names, report, lock = candidate_files(candidate)
        for name in names:
            current[name] = candidate / name
            raw = current[name].read_bytes()
            entries[name] = {"path": name, "size": len(raw), "sha256": sha256(raw).hexdigest()}
        manifest["files"] = [entries[name] for name in sorted(entries)]
    deleted = (set(baseline["deleted"]) | set((previous or baseline)["deleted"]) | old.keys()) - current.keys()
    manifest["deleted"] = sorted(deleted)
    validate_manifest(DATA, manifest)

    changes = {"added": sorted(current.keys() - old.keys()), "deleted": sorted(old.keys() - current.keys()),
               "modified": sorted(name for name in old.keys() & current.keys() if old[name] != entries[name]["sha256"])}
    unchanged = previous is not None and not any(changes.values()) and deleted == set(previous["deleted"])
    summary = {"status": "unchanged" if unchanged else "changed", "publishedAt": now.isoformat(),
               "mode": "dry-run" if dry_run else "sync-upstream" if candidate else "publish-from-main",
               "dataVersion": previous["dataVersion"] if unchanged else manifest["dataVersion"],
               "fileCount": len(current), "changes": changes,
               "counts": {key: len(paths) for key, paths in changes.items()},
               "classification": report["classification"], "reasons": report["reasons"]}
    output.mkdir(parents=True, exist_ok=True)
    if not unchanged:
        bundle = output / BUNDLE
        bundle.parent.mkdir()
        with ZipFile(bundle, "x") as archive:
            for name, entry in sorted(entries.items()):
                raw = current[name].read_bytes()
                if sha256(raw).hexdigest() != entry["sha256"]:
                    raise ValueError(f"构建期间文件发生变化: {name}")
                target = output / "files" / name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(raw)
                if name.lower().endswith(".json"):
                    info = ZipInfo(name)  # DOS epoch 1980-01-01, independent of source mtime.
                    info.create_system = 3
                    info.external_attr = 0o100644 << 16
                    archive.writestr(info, raw, compress_type=ZIP_DEFLATED, compresslevel=9)
        summary["bundle"] = {"path": BUNDLE, "size": bundle.stat().st_size,
                             "sha256": sha256(bundle.read_bytes()).hexdigest()}
        if lock:
            write_json(output / "upstream-lock.json", lock)
        write_json(output / MANIFEST, manifest)
        (output / "README.md").write_text(channel_readme(manifest, len(current)), encoding="utf-8", newline="\n")
    write_json(output / "sync-summary.json", summary)
    return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--candidate-dir", type=Path)
    parser.add_argument("--previous-manifest", type=Path)
    parser.add_argument("--min-app-version")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()
    print(json.dumps(build_channel(args.output_dir, candidate=args.candidate_dir,
                                   previous_manifest=args.previous_manifest,
                                   min_app_version=args.min_app_version, dry_run=args.dry_run)))


if __name__ == "__main__":
    main()
