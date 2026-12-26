"""Current-season catalogue regression against the public official editor resource."""
import json
import re
import unittest
from pathlib import Path


DATA = Path(__file__).resolve().parents[1]
FIXTURES = DATA.parent / "src/HongxueCompanion.Tests/TestData"
OFFICIAL = json.loads((FIXTURES / "official_operators_v3_1.json").read_text(encoding="utf-8"))
DEFAULT_CHANGES = json.loads((FIXTURES / "official_operator_changes_v3_1_1.json").read_text(encoding="utf-8"))
DEFAULTS = {op["name"]: op for op in OFFICIAL["operators"] if not op["isCustom"]}
for name, changes in DEFAULT_CHANGES.items():
    DEFAULTS[name] = DEFAULTS.get(name, {}) | changes
CUSTOM = [op for op in OFFICIAL["operators"] if op["isCustom"]] + [
    {"charId": "char_4152_morphs", "name": "莫菲丝", "coreCovenants": ["维多利亚"], "additionalCovenants": []},
]


class OfficialCatalogueTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.defaults = json.loads((DATA / "operators.json").read_text(encoding="utf-8-sig"))["operators"]
        cls.custom = json.loads((DATA / "custom_operators.json").read_text(encoding="utf-8-sig"))["operators"]
        cls.profiles = json.loads((DATA / "operator_profiles.json").read_text(encoding="utf-8-sig"))["operators"]

    def test_complete_default_and_custom_rosters(self):
        self.assertEqual({o["name"] for o in self.defaults}, set(DEFAULTS))
        self.assertEqual({o["sourceCharId"] for o in self.custom},
                         {o["charId"] for o in CUSTOM})
        self.assertEqual(len(self.defaults), len(DEFAULTS))

    def test_published_order_and_active_rosters(self):
        self.assertEqual(len(self.defaults), 146)
        rotated = [(i, op["name"], op["tier"], op["coreCovenants"])
                   for i, op in enumerate(self.defaults, 1) if op.get("isRotatedOut") is True]
        self.assertEqual(rotated, [(104, "乌有", 3, ["炎"]), (112, "矩", 2, ["炎"])])
        self.assertEqual([op["requiredStrategyId"] for op in self.defaults[109:111]],
                         ["band_pith", "band_mech"])
        self.assertEqual([op["name"] for op in self.defaults[143:]], ["镜匠", "截云", "诗怀雅"])
        active = {op["name"] for op in self.defaults if not op.get("isRotatedOut")}
        custom = {op["name"] for op in self.custom if not op.get("isRotatedOut")}
        self.assertEqual(len(active), 144)
        self.assertEqual(len(custom), 76)
        self.assertEqual(len(active | custom), 220)

    def test_every_custom_covenant_matches_official_season(self):
        by_id = {o["sourceCharId"]: o for o in self.custom}
        for expected in CUSTOM:
            with self.subTest(name=expected["name"]):
                actual = by_id[expected["charId"]]
                self.assertEqual(sorted(actual["coreCovenants"]), sorted(expected["coreCovenants"]))
                self.assertEqual(sorted(actual["additionalCovenants"]), sorted(expected["additionalCovenants"]))

    def test_default_tiers_and_both_traits_match_official_season(self):
        by_name = {o["name"]: o for o in self.defaults}
        for expected in DEFAULTS.values():
            with self.subTest(name=expected["name"]):
                actual = by_name[expected["name"]]
                self.assertEqual(actual["tier"], expected["tier"])
                self.assertEqual(actual.get("isRotatedOut", False), expected.get("isRotatedOut", False))
                for covenants in ("coreCovenants", "additionalCovenants"):
                    self.assertEqual(sorted(actual[covenants]), sorted(expected[covenants]))
                for variant in ("normal", "elite"):
                    self.assertEqual(
                        [(t["traitType"], re.sub(r"\s", "", t["traitDescription"])) for t in actual[variant]["traits"]],
                        [(t["traitType"], re.sub(r"\s", "", t["traitDescription"])) for t in expected[variant]["traits"]])

    def test_strategy_operator_has_prts_profile_and_no_dynamic_placeholders(self):
        support = self.profiles["盟约·辅助干员"]
        self.assertEqual(support["profession"], "辅助")
        self.assertEqual(support["subProfession"], "巫役")
        self.assertEqual(support["normalSkill"]["name"], "战术咏唱·双型")
        self.assertEqual(support["normalSkill"]["spCost"], 20)
        self.assertEqual(support["eliteSkill"]["spCost"], 17)
        for op in self.defaults:
            for variant in ("normal", "elite"):
                for trait in op[variant]["traits"]:
                    self.assertNotIn("{showtag_", trait["traitDescription"], op["name"])


if __name__ == "__main__":
    unittest.main()
