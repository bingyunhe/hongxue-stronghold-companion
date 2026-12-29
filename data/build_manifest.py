"""Build the packaged data baseline. Bump DATA_VERSION when publishing new assets."""
import hashlib
import json
from pathlib import Path
from stat import FILE_ATTRIBUTE_REPARSE_POINT

from output_batch import validate_paths

DATA_VERSION = "2026.12.29.2"
EXCLUDED = {"maa_resource", "model", "tests", "icons/skin_avatars"}


def packaged(path):
    key = path.as_posix().lower()
    if key in {"update-history.json", "data-manifest.json", "covenants.user.json"}:
        return False
    if any(key.startswith(folder + "/") for folder in EXCLUDED):
        return False
    return (key.endswith(".json")
            or key.startswith("icons/") and key.endswith((".png", ".jpg"))
            or path.parent.as_posix() == "template" and key.endswith(".png")
            or key in {"template/field-sprites.bin", "template/field-shapes.bin"})


def reject_link(path):
    if path.is_symlink() or getattr(path.lstat(), "st_file_attributes", 0) & FILE_ATTRIBUTE_REPARSE_POINT:
        raise ValueError(f"不允许链接: {path}")


def _walk(directory):
    for path in directory.iterdir():
        reject_link(path)
        if path.is_dir():
            yield from _walk(path)
        elif path.is_file():
            yield path


def managed_files(root):
    reject_link(root)
    names = []
    for path in _walk(root):
        relative = path.relative_to(root)
        if not packaged(relative):
            continue
        name = relative.as_posix()
        if "\\" in name:
            raise ValueError(name)
        names.append(name)
    return validate_paths(root, sorted(names))


def build(root, *, data_version=DATA_VERSION, min_app_version="1.13.3", deleted=()):
    files = []
    for name in managed_files(root):
        data = (root / name).read_bytes()
        files.append({"path": name, "size": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    return {"schemaVersion": 1, "dataVersion": data_version, "minAppVersion": min_app_version,
            "files": files, "deleted": list(deleted)}


def generate(root, *, data_version=DATA_VERSION, min_app_version="1.13.3", deleted=()):
    output = root / "data-manifest.json"
    if output.is_symlink():
        raise ValueError(output)
    manifest = build(root, data_version=data_version, min_app_version=min_app_version, deleted=deleted)
    output.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n",
                      encoding="utf-8", newline="\n")


if __name__ == "__main__":
    generate(Path(__file__).resolve().parent)
