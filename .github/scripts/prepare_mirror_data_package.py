"""Package the published data-channel commit for MirrorChyan."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import sys
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "data"))
try:
    import build_manifest
    from publish_hotdata import MANIFEST, validate_manifest
finally:
    sys.path.pop(0)


def prepare(channel, output):
    files = channel / "files"
    for path in (*channel.absolute().parents, channel, channel / MANIFEST, files):
        build_manifest.reject_link(path)
    raw = (channel / MANIFEST).read_bytes()
    manifest = json.loads(raw)
    validate_manifest(files, manifest)
    entries = {entry["path"]: entry for entry in manifest["files"]}
    if not entries or sorted(entries) != build_manifest.managed_files(files):
        raise ValueError("受管文件与清单不一致")
    for name in entries:
        if Path(name).name.casefold() in {"changes.json", "mirror-files.json"}:
            raise ValueError(f"MirrorChyan 保留文件名: {name}")

    with ZipFile(output, "x") as archive:
        for name in sorted([MANIFEST, *entries]):
            content = raw
            if name != MANIFEST:
                content = (files / name).read_bytes()
                entry = entries[name]
                if len(content) != entry["size"] or sha256(content).hexdigest() != entry["sha256"]:
                    raise ValueError(f"文件与清单不符: {name}")
            info = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            archive.writestr(info, content, compress_type=ZIP_DEFLATED, compresslevel=9)
    return {"dataVersion": manifest["dataVersion"], "fileCount": len(entries) + 1,
            "size": output.stat().st_size, "sha256": sha256(output.read_bytes()).hexdigest()}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("channel", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print(json.dumps(prepare(args.channel, args.output)))
