import hashlib
import json
import sys
import tempfile
import unittest
from pathlib import Path

DATA = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DATA))
import build_manifest


class ManifestTests(unittest.TestCase):
    def test_package_boundary_and_reproducibility(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            included = ["icons/maps/a.jpg", "icons/甲.png", "operators.json", "template/field-shapes.bin"]
            excluded = ["update-history.json", "data-manifest.json", "maa_resource/a.json",
                        "model/a.json", "build.py", "tests/a.json", "icons/skin_avatars/a.png",
                        "icons/a.exe", "template/backups/a.png", "covenants.user.json"]
            for name in included + excluded:
                (root / name).parent.mkdir(parents=True, exist_ok=True)
                (root / name).write_bytes(b"abc")
            build_manifest.generate(root)
            output = root / "data-manifest.json"
            before = output.read_bytes()
            build_manifest.generate(root)
            self.assertEqual(before, output.read_bytes())
            manifest = json.loads(before)
            self.assertEqual(manifest["deleted"], [])
            self.assertEqual(manifest["files"], [
                {"path": key, "size": 3, "sha256": hashlib.sha256(b"abc").hexdigest()}
                for key in included])

    def test_checked_in_baseline(self):
        manifest = json.loads((DATA / "data-manifest.json").read_bytes())
        self.assertEqual(build_manifest.build(DATA), manifest)
        paths = {asset["path"] for asset in manifest["files"]}
        self.assertTrue({"placement_damage_samples.json", "placement_wave_samples.json"} <= paths)
