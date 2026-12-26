"""Recoverable, single-writer output batches. Readers can see individual replacements."""
from __future__ import annotations

import errno
import hashlib
import json
import os
import shutil
from collections.abc import Iterable, Mapping
from contextlib import contextmanager
from functools import partial
from pathlib import Path, PureWindowsPath

_TXN = ".output_batch_txn"
_LOCK = ".output_batch_lock"
Files = Mapping[str | Path, bytes]


def validate_paths(root: Path, paths: Iterable[str | Path]) -> list[str]:
    """Apply Windows filename rules on every host, including during recovery."""
    root = root.resolve(strict=True)
    names = []
    seen = set()
    for raw in paths:
        path = PureWindowsPath(raw)
        if (path.anchor or not path.parts or ".." in path.parts or path.parts[0].casefold() in (_TXN, _LOCK)
                or any(part.endswith((" ", ".")) or PureWindowsPath(part).is_reserved()
                       or any(c in '<>:"|?*' or ord(c) < 32 for c in part)
                       for part in path.parts)):
            raise ValueError(f"非法输出路径: {raw!r}")
        name = path.as_posix()
        target = root / name
        if target.resolve() != target:
            raise ValueError(f"输出路径包含链接或越界: {name}")
        if name.casefold() in seen:
            raise ValueError(f"输出路径冲突: {name}")
        seen.add(name.casefold())
        names.append(name)
    for name in names:
        if any(p.as_posix().casefold() in seen for p in Path(name).parents):
            raise ValueError(f"文件和目录冲突: {name}")
    return names


@contextmanager
def _writer_lock(root: Path):
    # Windows deletes the lock file when the last handle closes, even on exit.
    # On Unix lock the directory inode itself to avoid an unlink/reopen race.
    try:
        if os.name == "nt":
            import msvcrt
            lock = root / _LOCK
            if lock.is_symlink():
                raise ValueError(f"锁文件不能是链接: {lock}")
            fd = os.open(lock, os.O_CREAT | os.O_RDWR | os.O_TEMPORARY, 0o600)
        else:
            import fcntl
            fd = os.open(root, os.O_RDONLY)
    except OSError as exc:
        raise RuntimeError(f"无法独占输出目录: {root}: {exc}") from exc
    try:
        try:
            if os.name == "nt":
                msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
            else:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as exc:
            raise RuntimeError(f"无法独占输出目录，可能有活跃写入者: {root}") from exc
        yield
    finally:
        os.close(fd)


def _digest(path: Path) -> str | None:
    try:
        data = path.read_bytes()
    except FileNotFoundError:
        return None
    return hashlib.sha256(data).hexdigest()


def _write(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("xb") as stream:
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())


def _publish_marker(txn: Path, name: str, data: bytes) -> None:
    temp = txn / (name + ".tmp")
    _write(temp, data)
    os.replace(temp, txn / name)


def _prepare(root: Path, txn: Path, files: Files, templates: Files) -> list[dict]:
    names = validate_paths(root, [*files, *templates])
    contents = dict(zip(names, [*files.values(), *templates.values()]))
    create_only = set(names[len(files):])
    entries = []
    for name in sorted(contents, key=lambda n: (n in create_only, n)):
        exclusive = name in create_only
        if exclusive and (root / name).exists():
            continue
        old = None if exclusive else _digest(root / name)
        new = hashlib.sha256(contents[name]).hexdigest()
        if new != old:
            missing_dirs = [p.as_posix() for p in Path(name).parents
                            if p != Path(".") and not (root / p).exists()]
            entries.append(dict(path=name, existed=old is not None, old=old, new=new,
                                create_only=exclusive, missing_dirs=missing_dirs))

    for entry in entries:
        name = entry["path"]
        staged = txn / "new" / name
        _write(staged, contents[name])
        if _digest(staged) != entry["new"]:
            raise OSError(f"暂存校验失败: {name}")
        if entry["existed"]:
            backup = txn / "backup" / name
            _write(backup, (root / name).read_bytes())
            if _digest(backup) != entry["old"]:
                raise OSError(f"备份校验失败: {name}")
    _publish_marker(txn, "prepared", json.dumps(entries).encode())
    return entries


def _restore(root: Path, txn: Path, entries: list[dict]) -> None:
    validate_paths(root, (entry["path"] for entry in entries))
    for entry in reversed(entries):
        name = entry["path"]
        target = root / name
        try:
            # A competing template, even byte-identical, is never ours to remove.
            if entry["create_only"]:
                if not target.exists() or not target.samefile(txn / "new" / name):
                    continue
            current = _digest(target)
            if current == entry["old"]:
                continue
            if current != entry["new"]:
                raise RuntimeError(f"恢复冲突，目标已被外部修改: {name}")
            if not entry["existed"]:
                if not entry["create_only"] and (txn / "new" / name).exists():
                    raise RuntimeError(f"恢复冲突，暂存文件尚未移入目标: {name}")
                target.unlink()
                continue
            backup = txn / "backup" / name
            if _digest(backup) != entry["old"]:
                raise RuntimeError(f"恢复冲突，备份缺失或损坏: {name}")
            # Keep every backup until the entire reverse pass succeeds.
            temp = txn / "restore"
            shutil.copyfile(backup, temp)
            os.replace(temp, target)
        except OSError as exc:
            raise RuntimeError(f"恢复失败，保留清单与备份: {name}: {exc}") from exc


def _remove_empty_dirs(root: Path, entries: list[dict]) -> None:
    for entry in entries:
        for parent in Path(entry["path"]).parents:
            if parent == Path(".") or parent.as_posix() not in entry["missing_dirs"]:
                break
            try:
                (root / parent).rmdir()
            except OSError as exc:
                if exc.errno not in (errno.ENOENT, errno.ENOTEMPTY, errno.EEXIST):
                    raise


def _cleanup(txn: Path) -> None:
    # Never leave 'prepared' without 'committed' during interrupted cleanup.
    (txn / "prepared").unlink(missing_ok=True)
    shutil.rmtree(txn)


def _recover(root: Path) -> None:
    txn = root / _TXN
    if txn.resolve() != txn:
        raise ValueError(f"事务目录不能是链接: {txn}")
    if not txn.exists():
        return
    prepared = txn / "prepared"
    if not (txn / "committed").exists() and prepared.exists():
        entries = json.loads(prepared.read_bytes())
        _restore(root, txn, entries)
        _remove_empty_dirs(root, entries)
    _cleanup(txn)


def recover_pending_batch(root: Path) -> None:
    root = root.resolve(strict=True)
    with _writer_lock(root):
        _recover(root)


def _commit(root: Path, files: Files, *, create_only_files: Files | None = None) -> None:
    txn = root / _TXN
    txn.mkdir(mode=0o700)
    applied = []
    started = []
    try:
        entries = _prepare(root, txn, files, create_only_files or {})
        for entry in entries:
            if not entry["create_only"] and _digest(root / entry["path"]) != entry["old"]:
                raise RuntimeError(f"提交前目标已被外部修改: {entry['path']}")
        for entry in entries:
            name = entry["path"]
            target = root / name
            started.append(entry)
            target.parent.mkdir(parents=True, exist_ok=True)
            staged = txn / "new" / name
            if entry["create_only"]:
                # Publish the fsynced, exclusively created file in one no-clobber
                # operation. The staging link also proves ownership on recovery.
                try:
                    os.link(staged, target)
                except FileExistsError:
                    continue
            else:
                if _digest(target) != entry["old"]:
                    raise RuntimeError(f"替换时目标已被外部修改: {name}")
                os.replace(staged, target)
            applied.append(entry)
        _publish_marker(txn, "committed", b"")
    except Exception as error:
        try:
            _restore(root, txn, applied)
            _remove_empty_dirs(root, started)
            _cleanup(txn)
        except (RuntimeError, OSError, ValueError) as conflict:
            raise conflict from error
        raise
    _cleanup(txn)


@contextmanager
def output_session(root: Path):
    """Recover first and hold the writer lock while reading existing catalogues."""
    root = root.resolve(strict=True)
    with _writer_lock(root):
        _recover(root)
        yield partial(_commit, root)


def commit_batch(root: Path, files: Files, *, create_only_files: Files | None = None) -> None:
    with output_session(root) as commit:
        commit(files, create_only_files=create_only_files)
