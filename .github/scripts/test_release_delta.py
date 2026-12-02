import hashlib
import json
import random
import shutil
import subprocess
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

from create_release_delta import create_release_delta


def release(tag, *, draft=False, prerelease=False, published_at="2026-11-01T00:00:00Z"):
    return dict(tag_name=tag, draft=draft, prerelease=prerelease, published_at=published_at)


class ReleaseDeltaTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        self.publish = root / "publish"
        self.publish.mkdir()
        self.base = root / "hongxue-stronghold-companion-v1.10.0-win-x64.zip"
        self.target = self.publish / "hongxue-stronghold-companion-v1.10.2-win-x64.zip"
        original = random.Random(42).randbytes(8192)
        updated = original[:4096] + b"update" + original[4102:]
        with zipfile.ZipFile(self.base, "w") as archive:
            archive.writestr(self.base.stem + "/app/program.dll", original)
            archive.writestr(self.base.stem + "/license.txt", "same")
            archive.writestr(self.base.stem + "/obsolete.txt", "removed")
        with zipfile.ZipFile(self.target, "w") as archive:
            archive.writestr(self.target.stem + "/app/program.dll", updated)
            archive.writestr(self.target.stem + "/license.txt", "same")
            archive.writestr(self.target.stem + "/new.txt", "added")
        self.manifest = self.publish / "SHA256SUMS.txt"
        self.target_line = f"{hashlib.sha256(self.target.read_bytes()).hexdigest()}  {self.target.name}"
        self.manifest.write_bytes(f"{self.target_line}\r\n".encode("ascii"))
        self.base_hash = hashlib.sha256(self.base.read_bytes()).hexdigest()
        self.delta = self.publish / "delta-v1.10.0-to-v1.10.2.zip"

    def gather(self, pages):
        actual_run = subprocess.run

        def run(args, **kwargs):
            if args[0] != "gh":
                return actual_run(args, **kwargs)
            self.assertEqual(args[:7], ["gh", "release", "download", "v1.10.0", "--repo", "test/project", "--pattern"])
            self.assertEqual(args[7:11], [self.base.name, "--pattern", "SHA256SUMS.txt", "--dir"])
            directory = Path(args[11])
            shutil.copyfile(self.base, directory / self.base.name)
            (directory / "SHA256SUMS.txt").write_bytes(
                f"{self.base_hash}  {self.base.name}\r\n{'0' * 64}  an-older-delta.zip\r\n".encode("ascii")
            )

        with patch("create_release_delta.subprocess.check_output", return_value=json.dumps(pages).encode()) as api:
            with patch("create_release_delta.subprocess.run", side_effect=run) as commands:
                create_release_delta("test/project", "v1.10.2", self.publish)
        api.assert_called_once_with(["gh", "api", "--paginate", "--slurp", "repos/test/project/releases?per_page=100"])
        return commands.call_args_list

    def test_selects_highest_earlier_stable_release_and_checks_both_assets(self):
        calls = self.gather([[release("v1.10.2"), release("v1.11.0"), release("v1.9.9"),
                              release("v1.10.1", draft=True)],
                             [release("v1.10.1", prerelease=True), release("v1.10.0"),
                              release("v1.10.1", published_at=None)]])
        self.assertEqual(len(calls), 4)
        self.assertEqual(self.manifest.read_text(encoding="ascii").splitlines(), [
            self.target_line, f"{hashlib.sha256(self.delta.read_bytes()).hexdigest()}  {self.delta.name}",
        ])
        with zipfile.ZipFile(self.delta) as archive:
            plan = json.loads(archive.read("plan.json"))
            self.assertEqual((plan["Base"], plan["Target"]), ("1.10.0", "1.10.2"))
            self.assertEqual({name: entry["Mode"] for name, entry in plan["Files"].items()}, {
                "app/program.dll": "delta", "license.txt": "copy", "new.txt": "file",
            })
            self.assertIn("obsolete.txt", plan["Old"])

    def test_first_release_only_keeps_the_full_package(self):
        self.assertEqual(self.gather([[release("v1.10.2"), release("v1.11.0")]]), [])
        self.assertEqual(self.manifest.read_text(encoding="ascii").splitlines(), [self.target_line])
        self.assertFalse(self.delta.exists())

    def test_corrupt_base_cannot_generate_a_delta(self):
        self.base_hash = "f" * 64
        with self.assertRaises(subprocess.CalledProcessError):
            self.gather([[release("v1.10.0")]])
        self.assertFalse(self.delta.exists())
        self.assertEqual(self.manifest.read_text(encoding="ascii").splitlines(), [self.target_line])


if __name__ == "__main__":
    unittest.main()
