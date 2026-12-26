from datetime import date
import json
from pathlib import Path
import re
import struct
import unittest


DATA = Path(__file__).resolve().parents[1]
CONTRACT = DATA.parent / "src/HongxueCompanion.Core/Services/PassiveCapture/Shared"


def read(name):
    return json.loads((DATA / name).read_bytes())


def icon_paths(value):
    if isinstance(value, dict):
        for child in value.values():
            yield from icon_paths(child)
    elif isinstance(value, list):
        for child in value:
            yield from icon_paths(child)
    elif isinstance(value, str) and value.startswith("icons/"):
        yield value


def roster():
    return {op["name"]: op["tier"] for file in ("operators.json", "custom_operators.json")
            for op in read(file)["operators"] if not op.get("isRotatedOut")}


class DataIntegrityTests(unittest.TestCase):
    def test_unique_json_keys(self):
        def unique_object(pairs):
            result = {}
            for key, value in pairs:
                self.assertNotIn(key, result, f"重复键 {key!r}")
                result[key] = value
            return result

        for path in DATA.rglob("*.json"):
            with self.subTest(file=path.relative_to(DATA)):
                json.loads(path.read_bytes(), object_pairs_hook=unique_object)

    def test_bounty_descriptions_and_rewards(self):
        rows = read("bounties.json")["entries"]
        self.assertEqual(135, len(rows))
        self.assertEqual(len(rows), len({row["id"] for row in rows}))
        rounds = {"下场": 1, "两场": 2, "每场": -1}
        for row in rows:
            with self.subTest(bounty=row["id"]):
                text = row["text"]
                self.assertIs(type(row["rounds"]), int)
                self.assertIn(row["rounds"], rounds.values())
                self.assertEqual([row["rounds"]], [n for term, n in rounds.items() if term in text])
                self.assertRegex(text, r"添加[1-9]\d*[只个]" + re.escape(row["title"]) + r"[，（]")
                self.assertIs(type(row["amount"]), int)
                if "不获得资金" in text:
                    self.assertEqual(("", 0), (row["condition"], row["amount"]))
                    self.assertNotRegex(text, r"获得\d+资金")
                else:
                    condition = "完美" if "完美作战" in text else "击杀"
                    if condition == "击杀":
                        self.assertIn("击倒", text)
                    self.assertEqual(condition, row["condition"])
                    self.assertGreater(row["amount"], 0)
                    self.assertEqual([str(row["amount"])], re.findall(r"获得(\d+)资金", text))

    def test_bounty_enemy_names_icons_and_motion(self):
        keys = (CONTRACT / "EnemyKeys.cs").read_text(encoding="utf8")
        names = {key: (name, alias) for key, name, alias in re.findall(
            r'\("(enemy_[^"]+)", (?:null|"([^"]+)"), "([^"]+)"\)', keys)}
        enemies = {e["enemyId"]: e for e in read("enemies.json")["enemies"]}
        motion = read("garrison_round_routes.json")["bountyMotion"]
        rows = read("bounties.json")["entries"]
        self.assertEqual(set(motion), {row["title"] for row in rows})
        for row in rows:
            with self.subTest(bounty=row["id"]):
                path = (DATA / row["icon"]).resolve()
                self.assertEqual(DATA / "icons/enemies", path.parent)
                self.assertTrue(path.is_file(), row["icon"])
                name, alias = names[path.stem]
                self.assertEqual(alias, row["title"])
                mode = motion[alias]
                if name:
                    enemy = enemies[path.stem]
                    self.assertEqual(name, enemy["name"])
                    self.assertEqual({"地面": "WALK", "飞行": "FLY"}[enemy["motion"]], mode)
                # 仅在悬赏中出现的敌人没有普通图鉴条目。
                flying = "飞行单位" in row["mechanism"] or "空中敌人" in row["text"]
                self.assertEqual("FLY" if flying else "WALK", mode)

    def test_effect_keys_in_wire_order(self):
        keys = (CONTRACT / "EffectKeys.cs").read_text(encoding="utf8")
        actual = re.findall(r'"([^"]+)"', keys.split("EffectKeys =", 1)[1].split("];", 1)[0])
        expected = [row["id"] for row in read("tactics.json") + read("bounties.json")["entries"]]
        self.assertEqual(166, len(expected))
        self.assertEqual(len(expected), len(set(expected)))
        self.assertEqual(len(expected), len(actual))
        for index, key in enumerate(expected):
            self.assertEqual(key, actual[index], f"EffectKeys[{index}]")

    def test_field_prototype_bank(self):
        operators = roster()
        self.assertEqual(220, len(operators))
        meta = read("model/field/prototypes_meta.json")
        rows = meta["classes"]
        self.assertEqual([len(rows), 256], meta["shape"])
        self.assertEqual("row-major little-endian float32", meta["format"])
        bank = DATA / "model/field/prototypes.bin"
        self.assertEqual(len(rows) * 256 * struct.calcsize("<f"), bank.stat().st_size)
        names = set()
        previous = None
        for index, row in enumerate(rows):
            self.assertEqual(index, row["index"])
            name = row["operator_name"]
            self.assertEqual(operators[name], row["tier"], name)
            if name != previous:
                self.assertNotIn(name, names, f"{name} 的原型分组不连续")
                names.add(name)
                previous = name
        self.assertEqual({"莫菲丝"}, operators.keys() - names, "原型覆盖变化，请复核并同步已知缺口")

    def test_field_templates_cover_roster(self):
        operators = roster()
        for filename, magic in (("field-shapes.bin", b"FSH1"), ("field-sprites.bin", b"HSF1")):
            with self.subTest(file=filename), (DATA / "template" / filename).open("rb") as stream:
                self.assertEqual(magic, stream.read(4))
                poses, = struct.unpack("<H", stream.read(2))
                names = set()
                for _ in range(poses):
                    name = stream.read(stream.read(1)[0]).decode("utf8")
                    if magic == b"FSH1":
                        stream.read(stream.read(1)[0])  # 皮肤标识
                    self.assertEqual(operators[name], stream.read(1)[0], name)
                    count = struct.unpack("<H", stream.read(2))[0] if magic == b"FSH1" else stream.read(1)[0]
                    self.assertEqual(count * 5, len(stream.read(count * 5)), name)
                    names.add(name)
                self.assertEqual(operators.keys(), names)
                self.assertEqual(b"", stream.read(1))

    def test_explicit_icon_paths(self):
        for file in DATA.glob("*.json"):
            for icon in icon_paths(read(file)):
                with self.subTest(file=file.name, icon=icon):
                    path = (DATA / icon).resolve()
                    self.assertIn(DATA, path.parents)
                    if DATA / "icons/skin_avatars" in path.parents:
                        continue
                    with path.open("rb") as image:
                        self.assertEqual(b"\x89PNG\r\n\x1a\n", image.read(8))

    def test_update_history_versions_and_dates(self):
        versions = set()
        entries = read("update-history.json")
        self.assertTrue(entries)
        for entry in entries:
            with self.subTest(version=entry["Version"]):
                version = entry["Version"].removeprefix("v")
                self.assertRegex(version, r"^\d+(?:\.\d+){1,3}$")
                normalized = tuple(map(int, version.split(".")))
                self.assertNotIn(normalized, versions)
                versions.add(normalized)
                date.fromisoformat(entry["PublishedDate"])
