import base64
import json
import unittest
from pathlib import Path

DATA = Path(__file__).resolve().parents[1]


class PlacementSampleTests(unittest.TestCase):
    def test_damage(self):
        rows = json.loads((DATA / "placement_damage_samples.json").read_bytes())
        self.assertTrue(rows)
        self.assertEqual(len(rows), len({row["name"] for row in rows}))
        for row in rows:
            self.assertEqual({"name", "normal", "elite"}, row.keys())
            self.assertTrue(row["name"].strip())
            for key in ("normal", "elite"):
                self.assertIs(type(row[key]), int)
                self.assertTrue(0 <= row[key] <= 2**31 - 1)

    def check_heat(self, text):
        heat = base64.b64decode(text, validate=True)
        self.assertEqual(21 * 9, len(heat))
        self.assertEqual(255, max(heat))

    def test_wave_and_boss_grids(self):
        maps = json.loads((DATA / "placement_wave_samples.json").read_bytes())
        self.assertTrue(maps)
        self.assertEqual(len(maps), len({row["map"] for row in maps}))
        for row in maps:
            self.assertEqual({"map", "waves", "bosses"}, row.keys())
            self.assertTrue(row["map"].strip())
            self.assertEqual(16, len(row["waves"]))
            for heat in row["waves"]:
                self.check_heat(heat)
            bosses = row["bosses"]
            self.assertTrue(bosses)
            self.assertEqual(len(bosses), len({(b["name"], b["hidden"]) for b in bosses}))
            for boss in bosses:
                self.assertEqual({"name", "hidden", "heat", "isStationary", "bodyMask"}, boss.keys())
                self.assertTrue(boss["name"].strip())
                self.assertIs(type(boss["hidden"]), bool)
                self.check_heat(boss["heat"])
                mask = boss["bodyMask"]
                self.assertIs(boss["isStationary"], bool(mask))
                self.assertEqual(len(mask), len(set(map(tuple, mask))))
                for col, line in mask:
                    self.assertIs(type(col), int)
                    self.assertIs(type(line), int)
                    self.assertTrue(-3 <= col <= 17 and -2 <= line <= 6)
