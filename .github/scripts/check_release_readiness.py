"""Check workflow pins and signing credits, plus release files with --version X.Y.Z."""

import argparse
import json
import re
import xml.etree.ElementTree as ET
from pathlib import Path


CREDIT = "Free code signing provided by SignPath.io, certificate by SignPath Foundation"
APP = Path("src/HongxueCompanion.App/HongxueCompanion.App.csproj")
# Match step and job keys, including quoted keys and inline mappings.
USES = re.compile(r"""(?:^\s*(?:-\s+)?|[{,]\s*)['"]?uses['"]?\s*:\s*([^,}\]]*)""", re.I)
PIN = re.compile(r"[^@\s]+@[0-9a-fA-F]{40}")


def check_static(root):
    errors = []
    workflows = sorted((root / ".github/workflows").glob("*.yml"))
    if not workflows:
        errors.append("No .github/workflows/*.yml files found")
    for path in workflows:
        for number, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
            for match in USES.finditer(re.split(r"(?:^|\s)#", line, 1)[0]):
                ref = match[1].strip().strip("'\"")
                if not ref.startswith("./") and not PIN.fullmatch(ref):
                    errors.append(f"{path.name}:{number}: pin uses: {ref} to a 40-digit commit SHA")
    for name in ("CODE_SIGNING_POLICY.md", "README.md", "README.en.md"):
        if CREDIT not in (root / name).read_text(encoding="utf-8-sig"):
            errors.append(f"{name}: missing SignPath credit")
    return errors


def check_history(path, tag):
    history = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(history, list) or not all(isinstance(item, dict) for item in history):
        return [f"{path.name}: expected a list of release records"]
    record = next((item for item in history if item.get("Version") == tag), None)
    if record is None:
        return [f"{path.name}: missing {tag}"]
    highlights = record.get("Highlights")
    if not isinstance(highlights, list) or not highlights:
        return [f"{path.name}: {tag} needs non-empty Highlights"]
    errors = []
    for index, highlight in enumerate(highlights, 1):
        for field in ("Title", "Summary"):
            value = highlight.get(field) if isinstance(highlight, dict) else None
            if not isinstance(value, str) or not value.strip():
                errors.append(f"{path.name}: {tag} highlight {index} needs a non-empty {field}")
    return errors


def check_release(root, version):
    errors = []
    for project in sorted(set(root.rglob("*.csproj")) | {root / APP}):
        versions = ET.parse(project).findall(".//{*}PropertyGroup/{*}Version")
        if project == root / APP and not versions:
            errors.append(f"{APP}: missing <Version>")
        for element in versions:
            actual = (element.text or "").strip()
            if actual != version:
                errors.append(f"{project.relative_to(root)}: expected {version}, found {actual!r}")

    tag = f"v{version}"
    changelog = (root / "CHANGELOG.md").read_text(encoding="utf-8-sig")
    if not re.search(rf"^##[ \t]+v?{re.escape(version)}(?=$|[\s（(])", changelog, re.M):
        errors.append(f"CHANGELOG.md: missing section for {tag}")
    notes = (root / "RELEASE_NOTES.md").read_text(encoding="utf-8-sig")
    if not re.search(rf"(?<![a-zA-Z0-9]){re.escape(tag)}(?![a-zA-Z0-9-]|\.\d)", notes):
        errors.append(f"RELEASE_NOTES.md: expected non-empty notes containing {tag}")
    if re.search(r"\b(?:TODO|TBD)\b", notes, re.I | re.ASCII):
        errors.append("RELEASE_NOTES.md: resolve TODO/TBD placeholders")
    return errors + check_history(root / "data/update-history.json", tag)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--static-only", action="store_true", help="Check pins and credits only (default)")
    mode.add_argument("--version", metavar="X.Y.Z", help="Also check release files for this version")
    args = parser.parse_args()
    if args.version is not None and not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", args.version):
        parser.error("--version must be X.Y.Z")

    root = Path(__file__).resolve().parents[2]
    try:
        errors = check_static(root)
        if args.version:
            errors.extend(check_release(root, args.version))
    except (OSError, UnicodeError, ET.ParseError, json.JSONDecodeError) as exc:
        raise SystemExit(str(exc)) from exc
    if errors:
        raise SystemExit("\n".join(errors))
    print(f"Release readiness passed ({args.version or 'static only'}).")


if __name__ == "__main__":
    main()
