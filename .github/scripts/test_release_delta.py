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
        self.bases = {}
        self.base_hashes = {}
        self.target = self.publish / "hongxue-stronghold-companion-v1.10.2-win-x64.zip"
        original = random.Random(42).randbytes(8192)
        updated = original[:4096] + b"update" + original[4102:]
        for tag in ("v1.10.0", "v1.9.9", "v1.9.8"):
            base = root / f"hongxue-stronghold-companion-{tag}-win-x64.zip"
            with zipfile.ZipFile(base, "w") as archive:
                archive.writestr(base.stem + "/app/program.dll", original)
                archive.writestr(base.stem + "/license.txt", "same")
                archive.writestr(base.stem + "/obsolete.txt", "removed")
            self.bases[tag] = base
            self.base_hashes[tag] = hashlib.sha256(base.read_bytes()).hexdigest()
        with zipfile.ZipFile(self.target, "w") as archive:
            archive.writestr(self.target.stem + "/app/program.dll", updated)
            archive.writestr(self.target.stem + "/license.txt", "same")
            archive.writestr(self.target.stem + "/new.txt", "added")
        self.manifest = self.publish / "SHA256SUMS.txt"
        self.target_line = f"{hashlib.sha256(self.target.read_bytes()).hexdigest()}  {self.target.name}"
        self.manifest.write_bytes(f"{self.target_line}\r\n".encode("ascii"))
        self.delta = self.publish / "delta-v1.10.0-to-v1.10.2.zip"

    def gather(self, pages):
        actual_run = subprocess.run

        def run(args, **kwargs):
            if args[0] != "gh":
                return actual_run(args, **kwargs)
            tag = args[3]
            base = self.bases[tag]
            self.assertEqual(args[:7], ["gh", "release", "download", tag, "--repo", "test/project", "--pattern"])
            self.assertEqual(args[7:11], [base.name, "--pattern", "SHA256SUMS.txt", "--dir"])
            directory = Path(args[11])
            shutil.copyfile(base, directory / base.name)
            (directory / "SHA256SUMS.txt").write_bytes(
                f"{self.base_hashes[tag]}  {base.name}\r\n{'0' * 64}  an-older-delta.zip\r\n".encode("ascii")
            )

        with patch("create_release_delta.subprocess.check_output", return_value=json.dumps(pages).encode()) as api:
            with patch("create_release_delta.subprocess.run", side_effect=run) as commands:
                create_release_delta("test/project", "v1.10.2", self.publish)
        api.assert_called_once_with(["gh", "api", "--paginate", "--slurp", "repos/test/project/releases?per_page=100"])
        return commands.call_args_list

    def test_one_earlier_release_generates_one_verified_delta(self):
        calls = self.gather([[release("v1.10.0")]])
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

    def test_two_earlier_releases_generate_two_verified_deltas(self):
        self.assert_verified_deltas([[release("v1.9.9"), release("v1.10.0")]], ["v1.10.0", "v1.9.9"])

    def test_three_earlier_releases_generate_three_verified_deltas(self):
        self.assert_verified_deltas([[release("v1.9.8"), release("v1.10.0"), release("v1.9.9")]],
                                    ["v1.10.0", "v1.9.9", "v1.9.8"])

    def test_only_three_latest_earlier_stable_releases_across_pages_are_used(self):
        pages = [[release("v1.10.2"), release("v1.11.0"), release("v1.9.9"), release("v1.9.7"),
                  release("v1.10.1", draft=True), release("v1.9.8")],
                 [release("v1.10.1", prerelease=True), release("v1.10.0"),
                  release("v1.10.1", published_at=None), release("v1.10.1-beta")]]
        self.assert_verified_deltas(pages, ["v1.10.0", "v1.9.9", "v1.9.8"])

    def assert_verified_deltas(self, pages, expected_tags):
        calls = self.gather(pages)
        downloads = [call.args[0] for call in calls if call.args[0][0] == "gh"]
        self.assertEqual([args[3] for args in downloads], expected_tags)
        self.assertEqual(len({args[-1] for args in downloads}), len(expected_tags))
        lines = [self.target_line]
        verified = []
        for args in downloads:
            tag = args[3]
            verified.append((Path(args[-1]), self.bases[tag].name))
            delta = self.publish / f"delta-{tag}-to-v1.10.2.zip"
            with zipfile.ZipFile(delta) as archive:
                plan = json.loads(archive.read("plan.json"))
                self.assertEqual((plan["Base"], plan["Target"]), (tag[1:], "1.10.2"))
            lines.append(f"{hashlib.sha256(delta.read_bytes()).hexdigest()}  {delta.name}")
        self.assertEqual(self.manifest.read_text(encoding="ascii").splitlines(), lines)
        verified.extend((self.publish, line.split()[1]) for line in lines)
        self.assertEqual([(call.kwargs["cwd"], call.args[0][-1]) for call in calls if call.args[0][0] != "gh"],
                         verified)

    def test_first_release_only_keeps_the_full_package(self):
        self.assertEqual(self.gather([[release("v1.10.2"), release("v1.11.0")]]), [])
        self.assertEqual(self.manifest.read_text(encoding="ascii").splitlines(), [self.target_line])
        self.assertFalse(self.delta.exists())

    def test_corrupt_base_cannot_generate_a_delta(self):
        self.base_hashes["v1.10.0"] = "f" * 64
        with self.assertRaises(subprocess.CalledProcessError):
            self.gather([[release("v1.10.0")]])
        self.assertFalse(self.delta.exists())
        self.assertEqual(self.manifest.read_text(encoding="ascii").splitlines(), [self.target_line])


if __name__ == "__main__":
    unittest.main()
