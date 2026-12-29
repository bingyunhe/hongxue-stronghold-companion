import hashlib
import json
import tempfile
import unittest
import zipfile
import zlib
from pathlib import Path

from create_file_manifest import build


class FileManifestTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.package = self.root / "portable.zip"

    def test_raw_ranges_match_zip_reader_including_local_only_zip64_extra(self):
        with zipfile.ZipFile(self.package, "w") as archive:
            archive.writestr("portable/", b"")
            archive.writestr("portable/app/数据.txt", b"abc" * 500, zipfile.ZIP_DEFLATED)
            with archive.open("portable/local.bin", "w", force_zip64=True) as stream:
                stream.write(bytes(range(256)))
            archive.writestr("portable/empty", b"")
            archive.filelist.reverse()
        build(self.package, self.root)
        manifest = json.loads((self.root / "file-manifest.json").read_bytes())
        raw = self.package.read_bytes()
        files = manifest.pop("Files")
        self.assertEqual(manifest, dict(Format=1, PackageName="portable.zip", PackageSize=len(raw),
                                       PackageSha256=hashlib.sha256(raw).hexdigest(), RootPrefix="portable/"))
        self.assertEqual([entry["Method"] for entry in files], [8, 0, 0])
        self.assertEqual([entry["Path"] for entry in files], ["app/数据.txt", "local.bin", "empty"])
        with zipfile.ZipFile(self.package) as archive:
            local = archive.getinfo("portable/local.bin")
            self.assertEqual(local.extra, b"")
            self.assertEqual(raw[local.header_offset + 28:local.header_offset + 30], b"\x14\x00")
            for entry in files:
                start = entry["DataOffset"]
                data = raw[start:start + entry["CompressedSize"]]
                if entry["Method"] == 8:
                    data = zlib.decompress(data, -15)
                self.assertEqual(data, archive.read("portable/" + entry["Path"]))
                self.assertEqual(len(data), entry["Size"])
                self.assertEqual(hashlib.sha256(data).hexdigest(), entry["Sha256"])

    def test_rejects_invalid_or_ambiguous_paths(self):
        for name in ("other/a", "/absolute", "portable/../file", "portable/a//b", "portable/a/./b",
                     "portable/x:y", "portable/a?.txt", "portable/aux.txt", "portable/a. ", "portable/FILE"):
            with self.subTest(name=name):
                with zipfile.ZipFile(self.package, "w") as archive:
                    archive.writestr("portable/file", b"ok")
                    archive.writestr(name, b"bad")
                with self.assertRaises(ValueError):
                    build(self.package, self.root)

    def test_rejects_unsupported_compression(self):
        with zipfile.ZipFile(self.package, "w") as archive:
            archive.writestr("portable/file", b"bad", zipfile.ZIP_BZIP2)
        with self.assertRaisesRegex(ValueError, "Unsupported compression method"):
            build(self.package, self.root)
