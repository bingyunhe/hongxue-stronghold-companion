"""Build the packaged data baseline. Bump DATA_VERSION when publishing new assets."""
import hashlib
import json
from pathlib import Path

DATA_VERSION = "2026.12.27.1"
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


def build(root):
    files = []
    seen = set()
    for path in sorted(root.rglob("*"), key=lambda p: p.as_posix()):
        relative = path.relative_to(root)
        if not packaged(relative) or not path.is_file():
            continue
        name = relative.as_posix()
        if path.is_symlink() or name.lower() in seen or not path.resolve().is_relative_to(root.resolve()):
            raise ValueError(name)
        seen.add(name.lower())
        data = path.read_bytes()
        files.append({"path": name, "size": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    return {"schemaVersion": 1, "dataVersion": DATA_VERSION, "minAppVersion": "1.13.3",
            "files": files, "deleted": []}


def generate(root):
    output = root / "data-manifest.json"
    if output.is_symlink():
        raise ValueError(output)
    output.write_text(json.dumps(build(root), ensure_ascii=False, indent=2) + "\n",
                      encoding="utf-8", newline="\n")


if __name__ == "__main__":
    generate(Path(__file__).resolve().parent)
