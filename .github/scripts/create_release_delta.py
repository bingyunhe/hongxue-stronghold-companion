"""Add verified deltas from the three most recent earlier stable releases."""

import hashlib
import json
import os
import re
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory

from create_update_delta import build


def verify(directory, *packages):
    verifier = Path(__file__).with_name("verify-mirror-checksum.sh").resolve()
    bash = os.environ.get("RELEASE_CHECKSUM_BASH", "bash")
    for package in packages:
        subprocess.run([bash, verifier.as_posix(), package.name], cwd=directory, check=True)


def create_release_delta(repository, tag, publish):
    stable_tag = re.compile(r"v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)")
    current = stable_tag.fullmatch(tag)
    if current is None:
        print(f"Skipping incremental update for non-stable tag {tag}.")
        return

    current_version = tuple(map(int, current.groups()))
    pages = json.loads(subprocess.check_output([
        "gh", "api", "--paginate", "--slurp", f"repos/{repository}/releases?per_page=100",
    ]))
    earlier = []
    for page in pages:
        for release in page:
            previous = stable_tag.fullmatch(release["tag_name"])
            if release["draft"] or release["prerelease"] or not release["published_at"] or previous is None:
                continue
            version = tuple(map(int, previous.groups()))
            if version < current_version:
                earlier.append((version, release["tag_name"]))
    if not earlier:
        print(f"No earlier stable release for {tag}. Publishing the full package only.")
        return

    full = publish / f"hongxue-stronghold-companion-{tag}-win-x64.zip"
    deltas = []
    for _, previous_tag in sorted(earlier, reverse=True)[:3]:
        with TemporaryDirectory(prefix="release-delta-") as scratch:
            download = Path(scratch)
            base = download / f"hongxue-stronghold-companion-{previous_tag}-win-x64.zip"
            subprocess.run([
                "gh", "release", "download", previous_tag, "--repo", repository,
                "--pattern", base.name, "--pattern", "SHA256SUMS.txt", "--dir", str(download),
            ], check=True)
            verify(download, base)
            build(base, full, publish)
        deltas.append(publish / f"delta-{previous_tag}-to-{tag}.zip")

    with (publish / "SHA256SUMS.txt").open("a", encoding="ascii", newline="\n") as manifest:
        for delta in deltas:
            checksum = hashlib.sha256(delta.read_bytes()).hexdigest()
            manifest.write(f"{checksum}  {delta.name}\n")
    verify(publish, full, *deltas)


if __name__ == "__main__":
    create_release_delta(os.environ["GITHUB_REPOSITORY"], os.environ["PACKAGE_TAG"], Path("publish"))
