import json
from pathlib import Path
import re
import struct
import unittest


DATA = Path(__file__).resolve().parents[1]


def read(name):
    return json.loads((DATA / name).read_bytes())


class EnemyDataTests(unittest.TestCase):
    def test_normal_roster_and_icons(self):
        keys = (DATA.parent / "src/HongxueCompanion.Core/Services/PassiveCapture/Shared/EnemyKeys.cs").read_text(encoding="utf8")
        roster = dict(re.findall(r'\("(enemy_[^"]+)", "([^"]+)", (?:null|"[^"]*")\)', keys))
        bosses = {b["name"]: b for b in read("bosses.json")["bosses"]}
        rows = read("enemies.json")["enemies"]
        self.assertEqual(len(rows), len({r["enemyId"] for r in rows}))
        self.assertEqual({key: name for key, name in roster.items() if name not in bosses},
                         {r["enemyId"]: r["name"] for r in rows})
        self.assertEqual(191, len({r["name"] for r in rows}))
        for row in rows:
            with self.subTest(enemy=row["enemyId"]):
                path = (DATA / row["iconPath"]).resolve()
                self.assertEqual(path.parent, DATA / "icons/enemies")
                image = path.read_bytes()
                self.assertEqual(image[:8], b"\x89PNG\r\n\x1a\n")
                self.assertEqual(struct.unpack(">II", image[16:24]), (158, 158))
                self.assertIn(row["motion"], ("地面", "飞行"))
                self.assertIn(row["attackType"], ("近战", "远程", "近战与远程", "不攻击"))
                self.assertGreater(row["maxHp"], 0)
                for stat in ("atk", "def", "magicResistance", "attackSpeed", "baseAttackTime",
                             "moveSpeed", "massLevel", "lifePointReduce"):
                    self.assertGreaterEqual(row[stat], 0)
                for line in row["abilities"]:
                    self.assertTrue(line.strip())
                    self.assertNotRegex(line, r"<[$@/]")

    def test_training_variants(self):
        rows = {r["enemyId"]: r for r in read("enemies.json")["enemies"]}
        for group in read("enemy_types.json")["types"].values():
            for variant in group["firstHalfVariants"] + group["secondHalfVariants"]:
                row = rows[variant["specialEnemyId"]]
                self.assertEqual(row["training"], group["typeName"])
                self.assertEqual(row["name"], variant["enemyName"])
                self.assertEqual(row["iconPath"], variant["iconPath"])
