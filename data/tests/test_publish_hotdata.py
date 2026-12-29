import hashlib
import io
import json
import os
from contextlib import redirect_stdout
from datetime import date
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
try:
    import build_manifest
    import publish_hotdata as publish
    import sync_upstream
    import upstream
finally:
    sys.path.pop(0)

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / ".github/scripts"))
try:
    import prepare_mirror_data_package
finally:
    sys.path.pop(0)


class VersionTests(unittest.TestCase):
    def test_calendar_and_numeric_order(self):
        today = date(2026, 12, 27)
        self.assertEqual("2026.12.27.11", publish.next_version(today, "2026.12.27.9", "2026.12.27.10"))
        self.assertEqual("2026.12.27.1", publish.next_version(today, "2026.12.26.99", "2026.12.25.1"))
        self.assertEqual("2026.12.28.4", publish.next_version(today, "2026.12.28.3", "2026.12.27.9"))
        self.assertEqual("2026.12.29.1", publish.next_version(today, "2026.12.27", "2026.12.29"))
        self.assertEqual(publish.version("1.13.3"), publish.version("1.13.3.0"))
        for value in ("v1.2.3", "1", "1.2.", "1.２", "1.2.3.4.5", "1.2.2147483648"):
            with self.subTest(value=value), self.assertRaises(ValueError):
                publish.version(value)


class PublishTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.data = self.root / "data"
        self.out = self.root / "channel"
        self.previous = self.out / publish.MANIFEST
        self.other = self.root / "again"
        self.enterContext(patch.object(publish, "DATA", self.data))
        self.files = {"operators.json": b"[]", "template/a.json": b"{}", "icons/甲.png": b"abc",
                      "template/field-sprites.bin": b"\x00", "icons/maps/map.jpg": b"\xff"}
        for name, content in self.files.items():
            path = self.data / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
        build_manifest.generate(self.data, data_version="2098.01.02.9", min_app_version="1.2.3")

    def test_complete_tree_deterministic_zip_and_exclusions(self):
        for name in ("update-history.json", "covenants.user.json", "maa_resource/empty.json",
                     "model/file.json", "tests/a.json", "icons/skin_avatars/甲.png", "icons/evil.ps1"):
            path = self.data / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"private")
        result = publish.build_channel(self.out, min_app_version="1.9.2")
        publish.build_channel(self.other)
        manifest = publish.read(self.previous)
        self.assertEqual("2098.01.02.10", result["dataVersion"])
        self.assertEqual("1.9.2", manifest["minAppVersion"])
        self.assertEqual(set(self.files), {x["path"] for x in manifest["files"]})
        self.assertEqual(self.files, {p.relative_to(self.out / "files").as_posix(): p.read_bytes()
                                      for p in (self.out / "files").rglob("*") if p.is_file()})
        bundle = (self.out / publish.BUNDLE).read_bytes()
        self.assertEqual(bundle, (self.other / publish.BUNDLE).read_bytes())
        self.assertEqual(hashlib.sha256(bundle).hexdigest(), result["bundle"]["sha256"])
        self.assertEqual(len(bundle), result["bundle"]["size"])
        with ZipFile(self.out / publish.BUNDLE) as archive:
            self.assertEqual(["operators.json", "template/a.json"], archive.namelist())
            for info in archive.infolist():
                self.assertEqual((1980, 1, 1, 0, 0, 0), info.date_time)
                self.assertEqual(self.files[info.filename], archive.read(info))
        with self.assertRaises(ValueError):
            publish.build_channel(self.out)

    def test_channel_readme_is_deterministic_and_excluded_from_packages(self):
        for output in (self.out, self.other):
            result = publish.build_channel(output, min_app_version="1.9.2")
            self.assertEqual("changed", result["status"])
        readme = self.out / "README.md"
        self.assertEqual(readme.read_bytes(), (self.other / "README.md").read_bytes())
        text = readme.read_text(encoding="utf-8")
        self.assertIn("`dataVersion` — `2098.01.02.10`", text)
        self.assertIn("`minAppVersion` — `1.9.2`", text)
        self.assertNotIn("maxAppVersion", text)
        self.assertIn(f"Managed files — {len(self.files)}", text)
        self.assertIn("请勿手动编辑本分支或向此分支提交 PR", text)
        self.assertIn("Do not edit this branch manually or open pull requests against it", text)
        self.assertIn("https://github.com/bingyunhe/hongxue-stronghold-companion/tree/main", text)
        self.assertNotIn("README.md", self.previous.read_text(encoding="utf-8"))
        with ZipFile(self.out / publish.BUNDLE) as archive:
            self.assertNotIn("README.md", archive.namelist())

        package = self.root / "mirror-data.zip"
        prepare_mirror_data_package.prepare(self.out, package)
        with ZipFile(package) as archive:
            self.assertEqual(sorted([publish.MANIFEST, *self.files]), archive.namelist())

    def test_channel_readme_includes_optional_max_app_version(self):
        baseline = self.data / publish.MANIFEST
        upstream.write_json(baseline, {**publish.read(baseline), "maxAppVersion": "2.0.0"})
        publish.build_channel(self.out)
        self.assertIn("`maxAppVersion` — `2.0.0`", (self.out / "README.md").read_text(encoding="utf-8"))

    def test_tombstone_persists_until_restore_and_no_empty_publish(self):
        publish.build_channel(self.out)
        (self.data / "icons/甲.png").unlink()
        (self.data / "operators.json").write_bytes(b"[1]")
        (self.data / "new.json").write_bytes(b"{}")
        summary = publish.build_channel(self.other, previous_manifest=self.previous)
        self.assertEqual({"added": 1, "modified": 1, "deleted": 1}, summary["counts"])
        self.assertEqual(["icons/甲.png"], publish.read(self.other / publish.MANIFEST)["deleted"])
        out = self.root / "same"
        result = publish.build_channel(out, previous_manifest=self.other / publish.MANIFEST)
        self.assertEqual("unchanged", result["status"])
        self.assertEqual(["sync-summary.json"], [p.name for p in out.iterdir()])
        (self.data / "icons/甲.png").write_bytes(b"restored")
        out = self.root / "restore"
        publish.build_channel(out, previous_manifest=self.other / publish.MANIFEST)
        self.assertEqual([], publish.read(out / publish.MANIFEST)["deleted"])

    def test_unsafe_previous_manifest_is_rejected(self):
        publish.build_channel(self.out)
        manifest = publish.read(self.previous)
        for name in ("../x.json", "/x.json", "C:/x.json", "a//x.json", "a/./x.json", r"a\x.json",
                     "CON.json", "icons/tool.exe", "icons/skin_avatars/a.png", "tests/a.json",
                     "covenants.user.json", "OPERATORS.json", ".git/a.json", "model/a.json"):
            upstream.write_json(self.previous, {**manifest, "deleted": [name]})
            with self.subTest(name=name), self.assertRaises(ValueError):
                publish.build_channel(self.other, previous_manifest=self.previous)
        self.assertFalse(self.other.exists())

    def test_declared_tombstones_and_client_version(self):
        build_manifest.generate(self.data, deleted=["retired.json"])
        publish.build_channel(self.out, dry_run=True)
        self.assertEqual(["retired.json"], publish.read(self.previous)["deleted"])
        self.assertEqual("dry-run", publish.read(self.out / "sync-summary.json")["mode"])
        with self.assertRaises(ValueError):
            publish.build_channel(self.other, min_app_version="1.2\n3")
        with self.assertRaises(ValueError):
            publish.build_channel(self.data / "output")

    def test_reject_linked_directory(self):
        target = self.root / "private"
        target.mkdir()
        (target / "secret.json").write_bytes(b"{}")
        link = self.data / "linked"
        if os.name == "nt":
            subprocess.run(["cmd.exe", "/d", "/c", "mklink", "/J", "linked", "..\\private"],
                           cwd=self.data, stdout=subprocess.PIPE, check=True)
        else:
            link.symlink_to(target, target_is_directory=True)
        with self.assertRaises(ValueError):
            publish.build_channel(self.out)

    def test_review_candidate_overlay_preserves_templates_and_omits_reports(self):
        samples = ("placement_damage_samples.json", "placement_wave_samples.json")
        for name in samples:
            self.assertNotIn(Path(name).stem, sync_upstream.OUTPUTS)
            (self.data / name).write_bytes((upstream.DATA / name).read_bytes())
        candidate = self.root / "candidate"
        (candidate / "icons").mkdir(parents=True)
        for name in sync_upstream.OUTPUTS:
            upstream.write_json(candidate / (name + ".json"), [1])
        upstream.write_json(candidate / "data-diff.json", {})
        upstream.write_json(candidate / "sync-report.json", {"classification": "needs_review",
                                                            "reasons": ["recognition_signature_changes"]})
        lock = {"gameCommit": "a" * 40, "artCommit": "b" * 40, "sha256": {"official.json": "c" * 64}}
        upstream.write_json(candidate / "upstream-lock.json", lock)
        result = publish.build_channel(self.out, candidate=candidate)
        self.assertEqual("needs_review", result["classification"])
        self.assertEqual(["recognition_signature_changes"], result["reasons"])
        self.assertEqual(lock, publish.read(self.out / "upstream-lock.json"))
        self.assertEqual([1], publish.read(self.out / "files/operators.json"))
        self.assertEqual([1], publish.read(self.out / "files/version_changes.json"))
        self.assertEqual(b"\x00", (self.out / "files/template/field-sprites.bin").read_bytes())
        with ZipFile(self.out / publish.BUNDLE) as archive:
            for name in samples:
                expected = (upstream.DATA / name).read_bytes()
                self.assertEqual(expected, (self.out / "files" / name).read_bytes())
                self.assertEqual(expected, archive.read(name))
        self.assertFalse((self.out / "files/sync-report.json").exists())
        self.assertFalse((self.out / "files/data-diff.json").exists())
        upstream.write_json(candidate / "sync-report.json", {"classification": "auto_publish",
                                                            "reasons": ["recognition_signature_changes"]})
        with self.assertRaises(ValueError):
            publish.build_channel(self.other, candidate=candidate)
        upstream.write_json(candidate / "sync-report.json", {"classification": "auto_publish", "reasons": []})
        auto = publish.build_channel(self.root / "auto", candidate=candidate)
        self.assertEqual("auto_publish", auto["classification"])
        (candidate / "operators.json").unlink()
        with self.assertRaises(ValueError):
            publish.build_channel(self.other, candidate=candidate)

    def test_lock_probe_checks_only_heads_and_official_hash(self):
        path = self.root / "lock.json"
        raw = b'{"code":0}'
        lock = {"gameCommit": "a" * 40, "artCommit": "b" * 40,
                "sha256": {"official.json": hashlib.sha256(raw).hexdigest()}}
        upstream.write_json(path, lock)
        for game, art, body, expected in (("a", "b", raw, "unchanged"), ("a", "b", raw + b" ", "changed"),
                                          ("a", "c", raw, "changed"), ("c", "b", raw, "changed")):
            stream = io.StringIO()
            responses = [json.dumps({"sha": v * 40}).encode() for v in (game, art)] + [body]
            with patch.object(upstream, "fetch", side_effect=responses) as fetch, redirect_stdout(stream):
                sync_upstream.main(["--check-upstream-lock", str(path)])
            self.assertEqual(expected, json.loads(stream.getvalue())["status"])
            self.assertEqual(3, fetch.call_count)
            fetch.assert_called_with(upstream.OFFICIAL)
            self.assertFalse(self.out.exists())
