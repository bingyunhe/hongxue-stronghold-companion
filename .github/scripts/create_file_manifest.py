"""Index the compressed file data in a portable release ZIP."""

import argparse
import hashlib
import json
import re
import struct
import zipfile
from pathlib import Path


def validate_path(name):
    for part in name.split("/"):
        if (not part or part.endswith((".", " ")) or re.search(r'[\x00-\x1f<>:"\\|?*]', part)
                or re.fullmatch(r"(?i)(con|prn|aux|nul|com[1-9¹²³]|lpt[1-9¹²³]) *(?:\..*)?", part)):
            raise ValueError(f"Invalid package path: {name!r}")


def data_offset(stream, item):
    stream.seek(item.header_offset)
    header = stream.read(30)
    if len(header) != 30 or header[:4] != b"PK\x03\x04":
        raise ValueError(f"Invalid local header: {item.filename}")
    if struct.unpack_from("<H", header, 8)[0] != item.compress_type:
        raise ValueError(f"Inconsistent compression method: {item.filename}")
    # ZIP64 can add a local extra field even when the central directory has none.
    name_length, extra_length = struct.unpack_from("<HH", header, 26)
    return item.header_offset + 30 + name_length + extra_length


def build(package, directory):
    prefix = package.stem + "/"
    files = []
    seen = set()
    with package.open("rb") as stream, zipfile.ZipFile(stream) as archive:
        stream.seek(0)
        package_hash = hashlib.file_digest(stream, "sha256").hexdigest()
        for item in archive.infolist():
            name = item.orig_filename.replace("\\", "/")
            validate_path(name.removesuffix("/"))
            if not name.startswith(prefix):
                raise ValueError(f"Unexpected package root: {name}")
            if item.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED):
                raise ValueError(f"Unsupported compression method {item.compress_type}: {name}")
            if name.endswith("/"):
                continue
            path = name[len(prefix):]
            if path.casefold() in seen:
                raise ValueError(f"Duplicate package path: {path}")
            seen.add(path.casefold())
            offset = data_offset(stream, item)
            with archive.open(item) as source:
                digest = hashlib.file_digest(source, "sha256").hexdigest()
            files.append(dict(Path=path, Size=item.file_size, Sha256=digest, DataOffset=offset,
                              CompressedSize=item.compress_size, Method=item.compress_type))
    if not files:
        raise ValueError("Empty package")
    files.sort(key=lambda entry: entry["DataOffset"])
    manifest = dict(Format=1, PackageName=package.name, PackageSize=package.stat().st_size,
                    PackageSha256=package_hash, RootPrefix=prefix, Files=files)
    directory.mkdir(parents=True, exist_ok=True)
    (directory / "file-manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    build(args.package, args.directory)
