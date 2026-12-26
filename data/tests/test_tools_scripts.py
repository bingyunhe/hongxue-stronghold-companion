import json
import sys
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[2] / "tools"
sys.path.insert(0, str(TOOLS))
import build_spine_field_templates as builder
import compile_field_poses as compiler
import replay_planner_policy as planner
import replay_shop_observations as shop


class ShopReplayTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.repo = Path(temp.name)
        versions = self.repo / "Stronghold-Protocol/data/versions"
        self.current = versions / "act3autochess-v3_1_1"
        self.old = versions / "act3autochess-v3_1"
        self.spec = {"operators": [{"id": "a", "name": "甲"}, {"id": "b", "name": "乙"}]}

    def write_prices(self, directory, price, visible):
        directory.mkdir(parents=True)
        prices = {"a": {"price": 1, "visible": visible}, "b": {"price": price, "visible": True}}
        (directory / "chess.json").write_text(json.dumps(prices), encoding="utf-8")

    def test_version_directory(self):
        self.assertEqual(shop.version_data_dir(self.repo, "act3autochess@V3_1_1"), self.current)
        self.assertEqual(shop.version_data_dir(self.repo, "act3autochess@V3_1"), self.old)
        for version in ("", "act3autochess/V3_1", "../act3autochess@V3_1", "act3autochess@V3__1",
                        "act3autochess@V3_1/..", "act3autochess@V3_1@V3_1_1"):
            with self.subTest(version=version), self.assertRaises(ValueError):
                shop.version_data_dir(self.repo, version)

    def test_current_table_preserves_catalogue_indices(self):
        self.write_prices(self.current, 4, False)
        self.assertEqual(shop.load_operator_prices(self.repo, self.spec), {"乙": (1, 4)})

    def test_only_requested_version_controls_visibility_and_price(self):
        self.write_prices(self.current, 4, False)
        self.write_prices(self.old, 2, True)
        self.assertEqual(shop.load_operator_prices(self.repo, self.spec, planner.VERSION), {"乙": (1, 4)})
        self.assertEqual(shop.load_operator_prices(self.repo, self.spec, "act3autochess@V3_1"),
                         {"甲": (0, 1), "乙": (1, 2)})

    def test_missing_current_directory_or_table_never_falls_back(self):
        self.write_prices(self.old, 2, True)
        for create_dir in (False, True):
            if create_dir:
                self.current.mkdir()
            with self.subTest(create_dir=create_dir), self.assertRaises(FileNotFoundError) as error:
                shop.load_operator_prices(self.repo, self.spec)
            self.assertIn(planner.VERSION, str(error.exception))
            self.assertIn(str(self.current / "chess.json"), str(error.exception))

    def test_missing_operator_id(self):
        self.write_prices(self.current, 4, False)
        self.spec["operators"].append({"id": "absent", "name": "丙"})
        with self.assertRaisesRegex(ValueError, "absent"):
            shop.load_operator_prices(self.repo, self.spec)

    def test_snapshots_deduplicate_frames_and_copies(self):
        path = self.repo / "shop.log"
        offer = "Baseline established: round=4, mode=规程等级8, shop money=7, cards=[甲@1, 乙@2]\n"
        path.write_text("[Terminal] Terminal level 3\n"
                        "[Economy] ShopEconomy Round = 4, Money = 7, UpgradeCost = 5, UpgradeMaxed = False, "
                        "Mode = 规程等级8, IsPreparation = True\n" + offer * 2 + offer.replace("money=7", "money=6")
                        + "progress reset\n" + offer.replace("甲", "丙"), encoding="utf-8-sig")
        self.assertEqual(list(shop.snapshots([path, path])), [
            dict(round=4, difficulty=8, terminal=3, funds=7, upgrade=5, cards=["甲", "乙"])])


class TemplateGuardTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.work = Path(temp.name)
        self.data = self.work / "data"
        self.output = self.data / "template"
        self.output.mkdir(parents=True)
        current = [{"name": "甲", "tier": 2}, {"name": "轮替", "tier": 3, "isRotatedOut": True}]
        custom = [{"name": "乙", "tier": 4}]
        for filename, rows in (("operators.json", current), ("custom_operators.json", custom)):
            (self.data / filename).write_text(json.dumps({"operators": rows}), encoding="utf-8")

    def test_selection_protects_both_template_directories(self):
        repo = compiler.REPO_DATA_DIR
        for data, target in ((repo, repo / "template"), (self.data, self.output),
                             (self.data, repo / "nested/../template")):
            with self.subTest(data=data, target=target), self.assertRaisesRegex(ValueError, "separate"):
                builder.validate_subset_output(["甲"], target, data)
        builder.validate_subset_output(["甲"], self.work / "review", self.data)
        builder.validate_subset_output([], repo / "template", repo)

    def test_full_roster_and_isolated_subset_allowed(self):
        full = {"甲": 2, "乙": 4}
        self.assertEqual(compiler.load_expected_full_roster(self.data), full)
        compiler.validate_output_target(self.output, full, data_dir=self.data, protected_template_dir=self.output)
        compiler.validate_output_target(self.work / "review", {"甲": 2}, data_dir=self.data)

    def test_real_template_target_is_protected_by_default(self):
        with self.assertRaisesRegex(ValueError, "missing"):
            compiler.validate_output_target(compiler.REPO_DATA_DIR / "template", {"甲": 2})

    def test_pack_rejects_incomplete_or_wrong_tiers_before_reading_frames_or_writing(self):
        sentinels = {"field-shapes.bin": b"original shapes", "field-sprites.bin": b"original sprites"}
        for filename, content in sentinels.items():
            (self.output / filename).write_bytes(content)
        first, second = {"name": "甲", "tier": 2}, {"name": "乙", "tier": 4}
        for entries, message in (([first], "missing=.*乙"),
                                 ([first, dict(second, tier=3)], "tier mismatches.*乙"),
                                 ([first, second, {"name": "丙", "tier": 1}], "extra=.*丙"),
                                 ([dict(first, tier=1), first, second], "Conflicting tiers.*甲")):
            with self.subTest(entries=entries):
                (self.work / "rendered.json").write_text(json.dumps(entries), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, message):
                    compiler.pack(self.work, self.output, data_dir=self.data, protected_template_dir=self.output)
                self.assertEqual({p.name: p.read_bytes() for p in self.output.iterdir()}, sentinels)
                self.assertFalse((self.work / "pack-stats.json").exists())
                self.assertEqual(list(self.work.rglob("*.part")), [])


class PlannerReplayTests(unittest.TestCase):
    def metadata(self, focus=None):
        return planner.build_metadata({}, difficulty=8, style="policy", branch=None, from_round=4, focus=focus)

    def test_equal_and_legacy_focus(self):
        current = self.metadata()
        self.assertIsNone(current["focus"])
        self.assertEqual(self.metadata(""), current)
        legacy = current.copy()
        del legacy["focus"]
        for saved in (legacy, current, dict(current, focus="")):
            planner.validate_replay_metadata(saved, current)
        planner.validate_replay_metadata(self.metadata("yanShip"), self.metadata("yanShip"))

    def test_focus_mismatch_in_either_direction(self):
        focused = self.metadata("yanShip")
        legacy = self.metadata()
        del legacy["focus"]
        for saved, current in ((focused, self.metadata()), (self.metadata(), focused), (legacy, focused),
                               (focused, self.metadata("sargonShip"))):
            with self.subTest(saved=saved, current=current), self.assertRaisesRegex(ValueError, "focus"):
                planner.validate_replay_metadata(saved, current)

    def test_other_settings_are_required_and_must_match(self):
        current = self.metadata()
        for key in ("checkpoint", "version", "catalogue", "difficulty", "style", "branch", "fromRound"):
            saved = current.copy()
            del saved[key]
            for invalid in (saved, {**saved, key: "different"}):
                with self.subTest(key=key, saved=invalid), self.assertRaisesRegex(ValueError, key):
                    planner.validate_replay_metadata(invalid, current)


class PipelineDocumentationTests(unittest.TestCase):
    def test_current_counts_and_external_cache(self):
        doc = (TOOLS / "field-template-pipeline.md").read_text(encoding="utf-8")
        self.assertIn("当前池 144 名和自选池 76 名", doc)
        self.assertNotIn("144 名和自选池 75 名", doc)
        self.assertIn("源码树外", doc)
        self.assertNotIn(".tools/", doc)
        self.assertNotRegex(doc, r"(?i)[a-z]:[/\\]Program\+\+")


if __name__ == "__main__":
    unittest.main()
