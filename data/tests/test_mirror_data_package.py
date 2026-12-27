from hashlib import sha256
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from zipfile import ZIP_DEFLATED, ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / ".github/scripts"))
try:
    from prepare_mirror_data_package import build_manifest, prepare
finally:
    sys.path.pop(0)


class MirrorDataPackageTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.channel = Path(temp.name).resolve()
        self.files = self.channel / "files"
        (self.files / "icons").mkdir(parents=True)
        (self.files / "icons/折光.png").write_bytes(b"icon")
        (self.files / "operators.json").write_bytes(b"[]")
        self.manifest = build_manifest.build(self.files)
        self.output = self.channel / "mirror-data.zip"

    def package(self):
        (self.channel / "data-manifest.json").write_text(json.dumps(self.manifest), encoding="utf8")
        return prepare(self.channel, self.output)

    def test_deterministic_flat_archive(self):
        summary = self.package()
        data = self.output.read_bytes()
        self.assertEqual((3, len(data), sha256(data).hexdigest()),
                         (summary["fileCount"], summary["size"], summary["sha256"]))
        with ZipFile(self.output) as archive:
            self.assertEqual(["data-manifest.json", "icons/折光.png", "operators.json"], archive.namelist())
            self.assertEqual(self.manifest, json.loads(archive.read("data-manifest.json")))
            for entry in archive.infolist():
                self.assertEqual((1980, 1, 1, 0, 0, 0), entry.date_time)
                self.assertEqual(ZIP_DEFLATED, entry.compress_type)
        (self.files / "operators.json").touch()
        self.assertEqual(summary, prepare(self.channel, self.channel / "again.zip"))

    def test_reserved_names(self):
        for name in ("CHANGES.json", "icons/mirror-files.json"):
            with self.subTest(name=name):
                path = self.files / name
                path.write_bytes(b"{}")
                self.manifest = build_manifest.build(self.files)
                with self.assertRaisesRegex(ValueError, "保留"):
                    self.package()
                path.unlink()

    def test_rejects_unsafe_or_colliding_names(self):
        for name in ("../escape.json", "/root.json", "C:/root.json", "icons\\test.json", "OPERATORS.json"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                self.manifest["files"][0]["path"] = name
                self.package()

    def test_link_rejected(self):
        target = self.files / "operators.json"
        with patch.object(Path, "is_symlink", lambda path: path == target), self.assertRaises(ValueError):
            self.package()

    def test_content_mismatch(self):
        (self.files / "operators.json").write_bytes(b"{}")
        with self.assertRaises(ValueError):
            self.package()
