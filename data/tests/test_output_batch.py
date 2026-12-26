"""Offline failure injection for the output transaction."""
import importlib.util
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


SCRIPT = Path(__file__).resolve().parents[1] / "output_batch.py"
spec = importlib.util.spec_from_file_location("output_batch", SCRIPT)
batch = importlib.util.module_from_spec(spec)
spec.loader.exec_module(batch)


class OutputBatchTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.txn = self.root / ".output_batch_txn"
        self.old = {"a": b"\x00old a", "c": b"old c", "d": b"old d"}
        self.files = {name: name.encode() for name in "dcba"}
        for name, content in self.old.items():
            (self.root / name).write_bytes(content)

    def assertFiles(self, expected):
        self.assertEqual({p.name: p.read_bytes() for p in self.root.iterdir()}, expected)

    def test_sorted_commit_skips_unchanged(self):
        replace = os.replace
        with patch.object(os, "replace", wraps=replace) as calls:
            batch.commit_batch(self.root, {"d": b"d", "c": b"c", Path("a"): self.old["a"], "b": b"b"})
        self.assertEqual([c.args[1].name for c in calls.call_args_list if c.args[1].parent == self.root],
                         ["b", "c", "d"])
        self.assertFiles({**self.files, "a": self.old["a"]})

    def test_invalid_paths_and_collisions(self):
        for invalid in ("", ".", "..", "../out", r"a\..\out", "/absolute", r"C:\absolute",
                        "C:drive", self.root / "a", "a:alternate", ".output_batch_txn/file",
                        ".OUTPUT_BATCH_LOCK", "NUL", "dir/trailing."):
            with self.subTest(path=invalid), self.assertRaises(ValueError):
                batch.commit_batch(self.root, {invalid: b"no"})
        for left, right in (("Case/icon", "case/ICON"), ("a", "a/b"), ("a", Path("a"))):
            with self.subTest(names=(left, right)), self.assertRaises(ValueError):
                batch.commit_batch(self.root, {left: b"x"}, create_only_files={right: b"y"})
        self.assertFiles(self.old)

    def test_staging_and_backup_errors(self):
        write = batch._write
        for step in ("new", "backup"):
            failure = OSError(step)

            def fail(path, data):
                if path == self.txn / step / "c":
                    raise failure
                write(path, data)

            with self.subTest(step=step), patch.object(batch, "_write", fail), self.assertRaises(OSError) as error:
                batch.commit_batch(self.root, self.files)
            self.assertIs(error.exception, failure)
            self.assertFiles(self.old)

    def test_replace_failures_keep_original_exception_and_restore_all(self):
        replace = os.replace
        for index in (2, 4):
            attempted = []
            failure = PermissionError("busy")

            def fail(src, dst):
                if dst.parent == self.root and src.parent == self.txn / "new":
                    attempted.append(dst.name)
                    if len(attempted) == index:
                        raise failure
                replace(src, dst)

            with self.subTest(index=index), patch.object(os, "replace", fail), self.assertRaises(PermissionError) as error:
                batch.commit_batch(self.root, self.files)
            self.assertIs(error.exception, failure)
            self.assertEqual(attempted, list("abcd"[:index]))
            self.assertFiles(self.old)

    def test_precommit_detects_modified_and_new_files_before_any_replace(self):
        publish = batch._publish_marker
        for name in ("b", "d"):
            def edit(txn, marker, data):
                publish(txn, marker, data)
                (self.root / name).write_bytes(b"external")

            with self.subTest(path=name), patch.object(batch, "_publish_marker", edit), \
                    self.assertRaisesRegex(RuntimeError, "提交前.*" + name):
                batch.commit_batch(self.root, self.files)
            self.assertFiles({**self.old, name: b"external"})
            if name == "b":
                (self.root / name).unlink()

    def interrupt(self):
        replace = os.replace

        def stop(src, dst):
            if dst == self.root / "d":
                raise KeyboardInterrupt()
            replace(src, dst)

        with patch.object(os, "replace", stop), self.assertRaises(KeyboardInterrupt):
            batch.commit_batch(self.root, self.files)
        entries = json.loads((self.txn / "prepared").read_bytes())
        self.assertEqual([e["path"] for e in entries], list("abcd"))
        self.assertEqual([e["existed"] for e in entries], [True, False, True, True])
        self.assertEqual((self.root / "b").read_bytes(), b"b")

    def test_recovery_twice_and_recovery_on_next_commit(self):
        self.interrupt()
        batch.recover_pending_batch(self.root)
        batch.recover_pending_batch(self.root)
        self.assertFiles(self.old)
        self.interrupt()
        batch.commit_batch(self.root, {"next": b"ok"})
        self.assertFiles({**self.old, "next": b"ok"})

    def test_interruption_before_replace_does_not_remove_an_external_match(self):
        original = os.replace

        def stop(src, dst):
            if dst == self.root / "b":
                dst.write_bytes(b"b")
                raise KeyboardInterrupt()
            original(src, dst)

        with patch.object(os, "replace", stop), self.assertRaises(KeyboardInterrupt):
            batch.commit_batch(self.root, self.files)
        with self.assertRaisesRegex(RuntimeError, "冲突.*b"):
            batch.recover_pending_batch(self.root)
        self.assertEqual((self.root / "b").read_bytes(), b"b")
        self.assertTrue((self.txn / "prepared").exists())

    def test_unknown_changes_stop_recovery_without_destroying_backups(self):
        for name in ("a", "b"):
            self.interrupt()
            (self.root / name).write_bytes(b"external")
            with self.subTest(path=name), self.assertRaisesRegex(RuntimeError, "冲突.*" + name):
                batch.recover_pending_batch(self.root)
            self.assertEqual((self.root / name).read_bytes(), b"external")
            self.assertTrue((self.txn / "prepared").is_file())
            self.assertEqual((self.txn / "backup/c").read_bytes(), self.old["c"])
            (self.root / name).write_bytes(self.files[name])
            batch.recover_pending_batch(self.root)
            self.assertFiles(self.old)

    def test_locked_target_during_recovery(self):
        self.interrupt()
        with patch.object(os, "replace", side_effect=PermissionError("locked")), \
                self.assertRaisesRegex(RuntimeError, "c.*locked"):
            batch.recover_pending_batch(self.root)
        self.assertTrue((self.txn / "prepared").is_file())
        self.assertEqual((self.txn / "backup/c").read_bytes(), self.old["c"])
        batch.recover_pending_batch(self.root)
        self.assertFiles(self.old)

    def test_rollback_conflict_retains_original_cause_and_manifest(self):
        replace = os.replace
        failure = OSError("replace failed")

        def fail(src, dst):
            if dst == self.root / "d":
                (self.root / "c").write_bytes(b"editor")
                raise failure
            replace(src, dst)

        with patch.object(os, "replace", fail), self.assertRaisesRegex(RuntimeError, "冲突.*c") as error:
            batch.commit_batch(self.root, self.files)
        self.assertIs(error.exception.__cause__, failure)
        self.assertTrue((self.txn / "prepared").is_file())
        self.assertEqual((self.txn / "backup/c").read_bytes(), self.old["c"])
        self.assertEqual((self.root / "c").read_bytes(), b"editor")

    def test_cleanup_unprepared_and_committed_only(self):
        self.txn.mkdir()
        (self.txn / "partial").write_bytes(b"partial")
        batch.recover_pending_batch(self.root)
        self.assertFiles(self.old)
        with patch.object(batch, "_cleanup", side_effect=KeyboardInterrupt), self.assertRaises(KeyboardInterrupt):
            batch.commit_batch(self.root, self.files)
        self.assertTrue((self.txn / "committed").exists())
        batch.recover_pending_batch(self.root)
        self.assertFiles(self.files)

    def test_other_writer_cannot_commit_or_clean(self):
        with batch.output_session(self.root):
            self.txn.mkdir()
            with self.assertRaisesRegex(RuntimeError, "独占"):
                batch.commit_batch(self.root, self.files)
            with self.assertRaisesRegex(RuntimeError, "独占"):
                batch.recover_pending_batch(self.root)
            self.assertTrue(self.txn.exists())
        batch.recover_pending_batch(self.root)
        self.assertFiles(self.old)

    def test_create_only_existing_and_racing_creator(self):
        link = os.link

        def race(src, dst):
            self.assertEqual((self.root / "c").read_bytes(), b"new")
            dst.write_bytes(b"user")
            link(src, dst)

        with patch.object(os, "link", race):
            batch.commit_batch(self.root, {"c": b"new"}, create_only_files={"a": b"x", "user": b"template"})
        self.assertFiles({**self.old, "c": b"new", "user": b"user"})

    def test_template_ownership_after_interruption(self):
        for competing in (False, True):
            original = os.replace

            def stop(src, dst):
                if dst == self.txn / "committed":
                    if competing:
                        (self.root / "user").unlink()
                        (self.root / "user").write_bytes(b"template")
                    raise KeyboardInterrupt()
                original(src, dst)

            with patch.object(os, "replace", stop), self.assertRaises(KeyboardInterrupt):
                batch.commit_batch(self.root, self.files, create_only_files={"user": b"template"})
            batch.recover_pending_batch(self.root)
            self.assertFiles({**self.old, "user": b"template"} if competing else self.old)
