"""Offline regression tests: python -m unittest discover -s data/tests -v."""
import base64
import io
import json
import os
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from copy import deepcopy
from pathlib import Path
from unittest.mock import patch
from urllib.parse import unquote


sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
try:
    import fetch_spdatabase as fetch
finally:
    sys.path.pop(0)


PNG = base64.b64decode(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")


def setUpModule():
    network = patch("urllib.request.urlopen", side_effect=AssertionError("unexpected network request"))
    revision = patch.object(fetch.upstream, "revision", return_value="a" * 40)
    revision.start()
    unittest.addModuleCleanup(revision.stop)
    network.start()
    unittest.addModuleCleanup(network.stop)


def seed_icons(root):
    for name in ("bosses/fin", "bosses/matrix", "enemies/a", "enemies/b", "enemies/c",
                 "enemy_types/CRITIC", "enemy_types/REBORN", "operators/测试干员", "equipment/测试装备",
                 "operators/乌有", "operators/矩"):
        folder, stem = name.split("/")
        if folder in ("bosses", "enemies"):
            stem = "enemy_" + stem
        path = root / "icons" / folder / (stem + ".png")
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(PNG)


def historical_row(name, tier):
    return {
        "name": name, "tier": tier, "isRotatedOut": True, "iconPath": f"icons/operators/{name}.png",
        "coreCovenants": [], "additionalCovenants": [],
        "normal": {"traits": [{"traitType": "整备", "traitDescription": "审核普通"}]},
        "elite": {"traits": [{"traitType": "整备", "traitDescription": "审核精锐"}]},
    }


class EnemyFixture(unittest.TestCase):
    def setUp(self):
        self.season = {
            "bossInfoDict": {
                "hidden": {"bossId": "hidden", "sortId": 2, "isHidingBoss": True},
                "fin": {"bossId": "fin", "sortId": 1},
                "matrix": {"bossId": "matrix", "sortId": 3},
            },
            "specialEnemyInfoDict": {
                "enemy_a": {"type": "CRITIC", "isInFirstHalf": True, "randomWeight": 1},
                "enemy_b": {"type": "CRITIC", "isInFirstHalf": True, "randomWeight": 10},
                "enemy_c": {"type": "REBORN", "isInFirstHalf": False, "randomWeight": 5},
            },
        }
        self.metadata = {
            "bossInfoDict": {
                "fin": {"enemyId": "enemy_fin", "handbookEnemyId": "book_fin"},
                "hidden": {"enemyId": "enemy_fin_2", "handbookEnemyId": "book_fin"},
                "matrix": {"enemyId": "enemy_matrix", "handbookEnemyId": "book_matrix"},
            },
            "enemyTypeDatas": {
                "CRITIC": {"name": "特训敌人·致命", "sortId": 8},
                "REBORN": {"name": "特训敌人·复苏", "sortId": 9},
            },
        }
        self.book = {"enemyData": {
            "book_fin": {"name": "假想敌：鳍", "attackType": "近战", "abilityList": [{"text": "鳍的能力"}]},
            "book_matrix": {"name": "矩兽", "attackType": "远程", "description": "矩兽介绍"},
            "unrelated": {"name": "不属于当前赛季的首领", "enemyLevel": "BOSS"},
            "enemy_a": {"name": "致命敌人甲"},
            "enemy_b": {"name": "致命敌人乙"},
            "enemy_c": {"name": "复苏敌人"},
        }}

        def enemy(key, attack):
            attrs = {name: {"m_value": 0} for name in ("def", "magicResistance", "baseAttackTime", "moveSpeed",
                                                       "massLevel", "hpRecoveryPerSec", "epResistance", "epDamageResistance")}
            attrs["atk"] = {"m_value": attack}
            for name in fetch.BOSS_CONTROLS:
                attrs[name + "Immune"] = {"m_value": name not in ("disarmedCombat", "palsy")}
            return {"Key": key, "Value": [{"enemyData": {"attributes": attrs, "rangeRadius": {"m_value": -1},
                    "applyWay": {"m_defined": True, "m_value": "MELEE"}}}]}

        self.db = {"enemies": [enemy("enemy_fin", 650), enemy("enemy_fin_2", 750), enemy("enemy_matrix", 1500)]}



class EnemyFetchTests(EnemyFixture):
    def test_boss_pool_order_deduplication_and_handbook_mapping(self):
        bosses = fetch.process_bosses(self.book, self.season, self.metadata["bossInfoDict"])
        self.assertEqual([b["name"] for b in bosses], ["假想敌：鳍", "矩兽"])
        self.assertEqual(bosses[0]["enemyId"], "enemy_fin")
        self.assertEqual(bosses[0]["iconPath"], "icons/bosses/enemy_fin.png")
        self.assertEqual(bosses[0]["abilityList"], ["鳍的能力"])
        self.assertEqual(bosses[1]["description"], "矩兽介绍")

    def test_known_boss_short_alias_is_preserved(self):
        self.metadata["bossInfoDict"]["matrix"]["enemyId"] = "enemy_9032_aclionk"
        self.book["enemyData"]["book_matrix"]["name"] = "阿利斯泰尔，帝国余晖"
        bosses = fetch.process_bosses(self.book, self.season, self.metadata["bossInfoDict"])
        self.assertEqual(bosses[1]["aliases"], ["帝国余晖"])

    def test_missing_boss_mapping_fails(self):
        del self.metadata["bossInfoDict"]["fin"]
        with self.assertRaisesRegex(ValueError, "fin.*全局映射"):
            fetch.process_bosses(self.book, self.season, self.metadata["bossInfoDict"])

    def test_missing_handbook_entry_fails(self):
        del self.book["enemyData"]["book_fin"]
        with self.assertRaisesRegex(ValueError, "book_fin.*未收录"):
            fetch.process_bosses(self.book, self.season, self.metadata["bossInfoDict"])

    def test_empty_boss_pool_fails(self):
        self.season["bossInfoDict"] = {}
        with self.assertRaisesRegex(ValueError, "首领池为空"):
            fetch.process_bosses(self.book, self.season, self.metadata["bossInfoDict"])

    def test_missing_season_field_is_not_treated_as_empty_output(self):
        del self.season["bossInfoDict"]
        with self.assertRaisesRegex(KeyError, "bossInfoDict"):
            fetch.process_bosses(self.book, self.season, self.metadata["bossInfoDict"])

    def test_empty_boss_name_fails(self):
        self.book["enemyData"]["book_fin"]["name"] = " "
        with self.assertRaisesRegex(ValueError, "名称为空"):
            fetch.process_bosses(self.book, self.season, self.metadata["bossInfoDict"])

    def test_new_types_use_localized_metadata_and_keep_halves_and_weights(self):
        types = fetch.process_enemy_types(self.season, self.metadata["enemyTypeDatas"],
                                          fetch.build_enemy_name_map(self.book))
        self.assertEqual([t["typeName"] for t in types.values()], ["致命", "复苏"])
        self.assertEqual([v["enemyName"] for v in types["CRITIC"]["firstHalfVariants"]],
                         ["致命敌人乙", "致命敌人甲"])
        self.assertEqual(types["CRITIC"]["secondHalfVariants"], [])
        self.assertEqual(types["REBORN"]["secondHalfVariants"][0]["enemyName"], "复苏敌人")
        self.assertEqual(types["REBORN"]["typeIconPath"], "icons/enemy_types/REBORN.png")

    def test_future_type_needs_no_script_name_mapping(self):
        self.season["specialEnemyInfoDict"]["enemy_a"]["type"] = "FUTURE"
        self.metadata["enemyTypeDatas"]["FUTURE"] = {"name": "特训敌人·新分类", "sortId": 1}
        types = fetch.process_enemy_types(self.season, self.metadata["enemyTypeDatas"], {})
        self.assertEqual(list(types)[0], "FUTURE")
        self.assertEqual(types["FUTURE"]["typeName"], "新分类")

    def test_unknown_type_without_metadata_fails(self):
        del self.metadata["enemyTypeDatas"]["CRITIC"]
        with self.assertRaisesRegex(ValueError, "未知特训类型 CRITIC"):
            fetch.process_enemy_types(self.season, self.metadata["enemyTypeDatas"], {})

    def test_invalid_type_name_fails(self):
        self.metadata["enemyTypeDatas"]["CRITIC"]["name"] = "CRITIC"
        with self.assertRaisesRegex(ValueError, "中文名称无效"):
            fetch.process_enemy_types(self.season, self.metadata["enemyTypeDatas"], {})

    def test_empty_special_enemy_pool_fails(self):
        self.season["specialEnemyInfoDict"] = {}
        with self.assertRaisesRegex(ValueError, "特训敌人列表为空"):
            fetch.process_enemy_types(self.season, self.metadata["enemyTypeDatas"], {})

    def test_type_icons_follow_current_localized_names(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(fetch, "download_image", return_value=PNG) as download:
            destination = Path(directory)
            seed_icons(destination)
            for icon in (destination / "icons/enemy_types").glob("*.png"):
                icon.unlink()
            with patch.object(fetch, "fetch_json", return_value=self.book), redirect_stdout(io.StringIO()):
                fetch.update_enemy_data(self.season, self.metadata, destination,
                                        skip_icons=False, skip_bosses=True, skip_enemies=False)
            self.assertEqual([unquote(c.args[0]).rsplit("/", 1)[1] for c in download.call_args_list],
                             ["特训敌人_致命.png", "特训敌人_复苏.png"])
            self.assertEqual([c.args[1].name for c in download.call_args_list], ["CRITIC.png", "REBORN.png"])

    def test_invalid_boss_does_not_replace_either_catalogue_or_download_icons(self):
        del self.book["enemyData"]["book_matrix"]
        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory)
            for name in ("bosses.json", "enemy_types.json"):
                (destination / name).write_bytes(b"original data")
            with patch.object(fetch, "fetch_json", return_value=self.book), \
                    patch.object(fetch, "download_image") as icons, redirect_stdout(io.StringIO()):
                with self.assertRaisesRegex(ValueError, "book_matrix"):
                    fetch.update_enemy_data(self.season, self.metadata, destination,
                                            skip_icons=False, skip_bosses=False, skip_enemies=False)
                icons.assert_not_called()
            for name in ("bosses.json", "enemy_types.json"):
                self.assertEqual((destination / name).read_bytes(), b"original data")

    def test_skip_bosses_does_not_require_boss_fields_or_replace_boss_file(self):
        del self.metadata["bossInfoDict"]
        del self.season["bossInfoDict"]
        with tempfile.TemporaryDirectory() as directory, patch.object(fetch, "fetch_json", return_value=self.book):
            destination = Path(directory)
            seed_icons(destination)
            (destination / "bosses.json").write_bytes(b"original boss data")
            with redirect_stdout(io.StringIO()):
                fetch.update_enemy_data(self.season, self.metadata, destination,
                                        skip_icons=True, skip_bosses=True, skip_enemies=False)
            self.assertEqual((destination / "bosses.json").read_bytes(), b"original boss data")
            self.assertEqual(len(json.loads((destination / "enemy_types.json").read_text(encoding="utf-8"))["types"]), 2)

    def test_only_enemies_preserves_other_files_for_current_and_archive_seasons(self):
        for season_no in (1, 2):
            with self.subTest(season=season_no), tempfile.TemporaryDirectory() as directory:
                destination = Path(directory)
                seed_icons(destination)
                other_files = ("operators.json", "equipment.json", "covenants.json", "equipment_categories.json")
                for name in other_files:
                    (destination / name).write_bytes(b"keep unchanged")
                config = fetch.SP_SEASONS[season_no]
                if season_no == 1:
                    activity = {"activity": {"AUTOCHESS": {config["seasonCode"]: {config["versionId"]: self.season}}}}
                else:
                    activity = {"activity": {"AUTOCHESS_SEASON": {config["seasonCode"]: self.season}}}
                activity["autoChessData"] = self.metadata
                with patch.object(fetch, "__file__", str(destination / "fetch_spdatabase.py")), \
                        patch("sys.argv", ["fetch_spdatabase.py", "--only-enemies", "--skip-icons", "--season", str(season_no)]), \
                        patch.object(fetch, "fetch_json", side_effect=[activity, self.book, self.db]) as download, \
                        patch.object(fetch, "process_operators") as operators, redirect_stdout(io.StringIO()):
                    fetch.main()
                    self.assertEqual(download.call_count, 3)
                    self.assertNotIn("character_table", download.call_args_list[0].args[0])
                    operators.assert_not_called()
                for name in other_files:
                    self.assertEqual((destination / name).read_bytes(), b"keep unchanged")
                self.assertEqual([b["name"] for b in json.loads((destination / "bosses.json").read_text(encoding="utf-8"))["bosses"]],
                                 ["假想敌：鳍", "矩兽"])

    def test_missing_attack_type_uses_prts_combat_enemy_id(self):
        self.book["enemyData"]["book_fin"]["attackType"] = None
        with tempfile.TemporaryDirectory() as directory, patch.object(fetch, "fetch_json", side_effect=[self.book, self.db]):
            destination = Path(directory)
            seed_icons(destination)
            fetch.update_enemy_data(self.season, self.metadata, destination,
                                    skip_icons=True, skip_bosses=False, skip_enemies=True)
            rows = json.loads((destination / "bosses.json").read_bytes())["bosses"]
            self.assertEqual([b["attackType"] for b in rows], ["近战", "远程"])

            self.assertEqual(rows[0]["stats"]["atk"], 650)
            self.assertEqual(rows[0]["hiddenStats"]["atk"], 750)
            self.assertEqual(rows[0]["stats"]["effectiveControls"], ["惊吓", "麻痹"])
            self.assertEqual(rows[0]["stats"]["rangeRadius"], 0)
            self.assertIsNone(rows[1]["hiddenStats"])

    def test_skip_special_enemies_does_not_require_type_fields(self):
        del self.metadata["enemyTypeDatas"]
        del self.season["specialEnemyInfoDict"]
        with tempfile.TemporaryDirectory() as directory, patch.object(fetch, "fetch_json", side_effect=[self.book, self.db]):
            destination = Path(directory)
            seed_icons(destination)
            (destination / "enemy_types.json").write_bytes(b"original type data")
            with redirect_stdout(io.StringIO()):
                fetch.update_enemy_data(self.season, self.metadata, destination,
                                        skip_icons=True, skip_bosses=False, skip_enemies=True)
            self.assertEqual((destination / "enemy_types.json").read_bytes(), b"original type data")
            self.assertEqual(len(json.loads((destination / "bosses.json").read_text(encoding="utf-8"))["bosses"]), 2)

    def test_full_update_still_processes_regular_data_and_enemy_catalogues(self):
        self.season["bondInfoDict"] = {}
        activity = {
            "activity": {"AUTOCHESS": {"act3autochess": {"V3_1": {}, "V3_1_1": self.season}}},
            "autoChessData": {**self.metadata, "bondInfoDict": {}},
        }
        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory)
            seed_icons(destination)
            retired = [historical_row("乌有", 3), historical_row("矩", 2)]
            previous = {"operators": [{"name": "测试干员", "old": True}, *retired]}
            (destination / "operators.json").write_text(json.dumps(previous), encoding="utf-8")
            with patch.object(fetch, "__file__", str(destination / "fetch_spdatabase.py")), \
                    patch("sys.argv", ["fetch_spdatabase.py", "--skip-icons"]), \
                    patch.object(fetch, "fetch_json", side_effect=[activity, {}, self.book, self.db]) as download, \
                    patch.object(fetch, "process_operators", return_value=[
                        {"name": "测试干员", "_charId": "char_test", "_identity": "char_test"}]), \
                    patch.object(fetch, "process_equipment", return_value=[{"name": "测试装备"}]), \
                    patch.object(fetch, "process_covenants", return_value=[{"name": "测试盟约", "bondType": "SEASON", "activateCount": 2}]), \
                    patch.object(fetch, "build_job_change_equipment_map", return_value={}), redirect_stdout(io.StringIO()):
                fetch.main()
                self.assertEqual(download.call_count, 4)
                self.assertIn("activity_table", download.call_args_list[0].args[0])
                self.assertIn("character_table", download.call_args_list[1].args[0])
                self.assertEqual(download.call_args_list[2].args[0], fetch.upstream.game_url("a" * 40) + "/excel/enemy_handbook_table.json")
            self.assertEqual(json.loads((destination / "operators.json").read_text(encoding="utf-8")),
                             {"operators": [{"name": "测试干员"}, *retired]})
            self.assertEqual(json.loads((destination / "equipment.json").read_text(encoding="utf-8"))["equipment"],
                             [{"name": "测试装备"}])
            self.assertTrue((destination / "covenants.json").is_file())
            self.assertTrue((destination / "bosses.json").is_file())
            self.assertTrue((destination / "enemy_types.json").is_file())

    def test_incompatible_flags_fail_before_network(self):
        for flags in (["--download-skins"], ["--apply-mask"], ["--skip-enemies", "--skip-bosses"]):
            with self.subTest(flags=flags), patch("sys.argv", ["fetch_spdatabase.py", "--only-enemies", *flags]), \
                    patch.object(fetch, "fetch_json") as download, redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as error:
                    fetch.main()
                self.assertEqual(error.exception.code, 2)
                download.assert_not_called()


class FullFetchFixture(EnemyFixture):
    def setUp(self):
        super().setUp()
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.chars = {"char_test": {"name": "甲"}}
        self.metadata["bondInfoDict"] = {
            "core": {"name": "火", "bondType": "SEASON"},
            "extra": {"name": "精准", "bondType": "REGULAR"},
        }
        self.season.update({
            "bondInfoDict": {"core": {"name": "火", "activeCount": 3}, "extra": {"name": "精准"}},
            "charChessDataDict": {"a": {"upgradeChessId": "elite", "bondIds": ["core", "extra"]},
                                  "elite": {"upgradeChessId": None}},
            "charShopChessDatas": {"a": {"charId": "char_test", "chessLevel": 2, "isHidden": False}},
            "garrisonDataDict": {},
            "trapShopChessDatas": {key: {"itemType": "EQUIP", "itemLevel": 1, "shopLevelSortId": i}
                                    for i, key in enumerate(("x", "y"))},
            "trapChessDataDict": {"x": {"giveBondId": "core", "effectId": "x", "purchasePrice": 1},
                                  "y": {"giveBondId": "extra", "effectId": "y", "purchasePrice": 2}},
            "effectInfoDataDict": {"x": {"effectName": "刀", "effectDesc": "攻击"},
                                   "y": {"effectName": "镜", "effectDesc": "防御"}},
        })
        self.skins = {"charSkins": {"one": {"charId": "char_test", "avatarId": "char_test#1"}}}
        self.legacy = deepcopy(self.season)
        self.versions = {"V3_1": self.legacy, "V3_1_1": self.season}
        self.activity = {
            "activity": {"AUTOCHESS": {"act3autochess": self.versions}},
            "autoChessData": self.metadata,
        }
        base = fetch.upstream.game_url("a" * 40)
        self.responses = {
            base + "/excel/activity_table.json": self.activity,
            base + "/excel/character_table.json": self.chars,
            fetch.upstream.game_url("a" * 40) + "/excel/enemy_handbook_table.json": self.book,
            base + "/levels/enemydata/enemy_database.json": self.db,
            base + "/excel/skin_table.json": self.skins,
        }
        self.requested = []
        self.images = []
        self.write("operators", {"_modificationNotice": "保留 operators", "operators": [
            historical_row("乌有", 3), {"name": "甲"}, historical_row("矩", 2)]})
        self.write("covenants", {"_modificationNotice": "保留 covenants", "old": 1})
        self.write("equipment", {"_modificationNotice": "保留 equipment", "manualJobChangeEquipments": ["刀"]})
        self.write("skin_avatar_map", {"past.png": "历史", "optional.png": "镜匠"})
        self.write("custom_operators", {"operators": [{"sourceCharId": "other", "name": "镜匠"}]})
        self.write("bosses", {"old": 1})
        self.write("enemy_types", {"old": 1})
        self.icon = self.root / "icons/operators/甲.png"
        self.icon.parent.mkdir(parents=True)
        self.icon.write_bytes(PNG)
        for name in ("乌有", "矩"):
            (self.icon.parent / f"{name}.png").write_bytes(PNG)

    def write(self, name, value):
        (self.root / f"{name}.json").write_text(json.dumps(value), encoding="utf8")

    def read(self, name):
        return json.loads((self.root / f"{name}.json").read_bytes())

    def snapshot(self):
        return {p.relative_to(self.root): p.read_bytes() if p.is_file() else None
                for p in self.root.rglob("*")}

    def invoke(self, *flags, png=PNG):
        def respond(req, timeout):
            url = req.full_url
            filename = url.rsplit("/", 1)[1]
            if url in self.responses:
                self.requested.append(filename)
                return io.BytesIO(json.dumps(self.responses[url]).encode())
            if url.startswith(fetch.upstream.art_url("a" * 40, "")):
                raise fetch.urllib.error.HTTPError(url, 404, "missing upstream icon", {}, None)
            if filename.endswith(".png") and url.startswith((
                    fetch.TORAPPU_ENDPOINT + "/assets/", fetch.YUANYAN_ENEMY_BASE_URL + "/",
                    fetch.MEDIA_ENDPOINT + "/")):
                self.images.append(url)
                return io.BytesIO(png)
            raise AssertionError(url)

        with patch("urllib.request.urlopen", respond), redirect_stdout(io.StringIO()) as log, \
                patch.object(fetch, "__file__", str(self.root / "fetch_spdatabase.py")):
            fetch.main(list(flags))
        return log.getvalue()

    def assertRejected(self, message, *flags):
        before = self.snapshot()
        with self.assertRaisesRegex(ValueError, message):
            self.invoke(*flags)
        self.assertEqual(self.images, [])
        self.assertEqual(self.snapshot(), before)


class FullFetchTests(FullFetchFixture):
    def test_late_missing_handbook(self):
        del self.book["enemyData"]["book_matrix"]
        self.assertRejected("book_matrix")
        self.assertIn("character_table.json", self.requested)

    def test_late_missing_hidden_database(self):
        self.db["enemies"].pop(1)
        self.assertRejected("enemy_fin_2")

    def test_late_missing_type(self):
        del self.metadata["enemyTypeDatas"]["CRITIC"]
        self.assertRejected("CRITIC")

    def test_late_bad_skin_table(self):
        self.skins["charSkins"] = []
        self.assertRejected("skin_table.json", "--download-skins")

    def test_non_png_and_truncated_downloads(self):
        before = self.snapshot()
        for damaged in (b"html error", PNG[:-3]):
            with self.subTest(damaged=damaged), self.assertRaisesRegex(ValueError, "PNG"):
                self.invoke("--download-skins", png=damaged)
            self.assertTrue(self.images)
            self.assertEqual(self.snapshot(), before)

    def test_final_replace_error_rolls_back_new_icons_and_all_json(self):
        replace = os.replace
        before = self.snapshot()

        def fail(src, dst):
            if dst == self.root / "skin_avatar_map.json" and "new" in src.parts:
                self.assertTrue((self.root / "icons/equipment/刀.png").exists())
                raise PermissionError("locked skin map")
            replace(src, dst)

        with patch.object(os, "replace", fail), self.assertRaisesRegex(PermissionError, "locked skin map"):
            self.invoke("--download-skins")
        self.assertEqual(self.snapshot(), before)

    def test_preserve_notices_manual_subset_and_create_template(self):
        self.invoke()
        for name in ("operators", "equipment", "covenants"):
            self.assertEqual(self.read(name)["_modificationNotice"], "保留 " + name)
        self.assertEqual(self.read("equipment")["manualJobChangeEquipments"], ["刀"])
        self.assertEqual(self.read("covenants")["jobChangeEquipmentToCovenant"], {"刀": "火", "镜": "精准"})
        self.assertEqual(self.read("covenants.user")["covenants"], [{"name": "精准", "activateCount": None}])
        self.assertNotIn("_charId", self.read("operators")["operators"][0])
        self.assertNotIn(fetch.TORAPPU_ENDPOINT + "/assets/char_avatar/char_test.png", self.images)
        self.assertEqual((self.root / "icons/equipment/刀.png").read_bytes(), PNG)

    def test_manual_order_and_default_when_missing(self):
        self.write("equipment", {"manualJobChangeEquipments": ["镜", "刀"]})
        self.invoke()
        self.assertEqual(self.read("equipment")["manualJobChangeEquipments"], ["镜", "刀"])
        (self.root / "equipment.json").unlink()
        self.invoke()
        self.assertEqual(self.read("equipment")["manualJobChangeEquipments"], ["刀", "镜"])

    def test_invalid_manual_entry(self):
        self.write("equipment", {"manualJobChangeEquipments": ["不存在"]})
        self.assertRejected("manualJobChangeEquipments.*不存在")

    def test_existing_user_file_is_not_read_or_replaced(self):
        user = self.root / "covenants.user.json"
        user.write_bytes(b"\xffnot-json")
        original = Path.open

        def protect(path, *args, **kwargs):
            self.assertNotEqual(path, user)
            return original(path, *args, **kwargs)

        with patch.object(Path, "open", protect):
            self.invoke()
        self.assertEqual(user.read_bytes(), b"\xffnot-json")

    def test_keep_history_and_custom_maps_without_local_png(self):
        self.skins["charSkins"]["custom"] = {"charId": "other", "avatarId": "optional"}
        self.invoke("--download-skins")
        self.assertEqual(self.read("skin_avatar_map"),
                         {"char_test_1.png": "甲", "optional.png": "镜匠", "past.png": "历史"})
        self.assertTrue((self.root / "icons/skin_avatars/char_test_1.png").is_file())
        self.assertFalse((self.root / "icons/skin_avatars/optional.png").exists())
        self.assertIn(fetch.TORAPPU_ENDPOINT + "/assets/char_avatar/char_test%231.png", self.images)

    def test_hash_replacement_identity_conflict(self):
        self.write("skin_avatar_map", {"char_test_1.png": "乙"})
        self.assertRejected("char_test_1.png.*冲突", "--download-skins")

    def test_custom_identity_conflict_with_new_avatar(self):
        self.skins["charSkins"]["two"] = {"charId": "other", "avatarId": "char_test_1"}
        self.assertRejected("char_test_1.png.*冲突", "--download-skins")

    def test_broken_training_roster_reference(self):
        self.write("enemies", {"enemies": [{"enemyId": "other"}]})
        self.assertRejected("enemy_types.json.*enemy_b.*enemies.json")

    def test_skip_both_fetches_no_enemy_inputs_and_preserves_catalogues(self):
        for key in ("specialEnemyInfoDict", "bossInfoDict"):
            del self.season[key]
        del self.metadata["enemyTypeDatas"], self.metadata["bossInfoDict"]
        self.invoke("--skip-bosses", "--skip-enemies")
        self.assertEqual(self.requested, ["activity_table.json", "character_table.json"])
        self.assertEqual(self.read("bosses"), {"old": 1})
        self.assertEqual(self.read("enemy_types"), {"old": 1})

    def test_skip_icons_requires_local_files_but_allows_explicit_skins(self):
        self.assertRejected("skip-icons.*刀", "--skip-icons", "--download-skins")
        seed_icons(self.root)
        for name in ("刀", "镜"):
            (self.root / f"icons/equipment/{name}.png").write_bytes(PNG)
        self.invoke("--skip-icons", "--download-skins")
        self.assertEqual(self.images, [fetch.TORAPPU_ENDPOINT + "/assets/char_avatar/char_test%231.png"])

    def test_duplicate_json_keys(self):
        (self.root / "operators.json").write_bytes(b'{"x": 0, "x": 1}')
        self.assertRejected("operators.json.*重复 JSON 键.*x")

    def test_empty_catalogue(self):
        self.season["charChessDataDict"].clear()
        self.assertRejected("operators.json.*为空")

    def test_unknown_operator_covenant(self):
        del self.season["bondInfoDict"]["extra"]
        self.assertRejected("甲.*精准")

    def test_mask_failure_does_not_replace_first_image(self):
        folder = self.root / "icons/skin_avatars"
        folder.mkdir()
        for name in ("a", "b"):
            (folder / f"{name}.png").write_bytes(PNG)
        before = self.snapshot()
        with patch.object(fetch, "_PIL_AVAILABLE", True), \
                patch.object(fetch, "_white_png", side_effect=[b"converted", OSError("bad mask")]), \
                self.assertRaisesRegex(OSError, "bad mask"):
            self.invoke("--apply-mask")
        self.assertEqual(self.requested, [])
        self.assertEqual(self.images, [])
        self.assertEqual(self.snapshot(), before)

    def test_mask_commits_all_converted_images_without_network(self):
        folder = self.root / "icons/skin_avatars"
        folder.mkdir()
        for name in ("a", "b"):
            (folder / f"{name}.png").write_bytes(PNG)
        with patch.object(fetch, "_PIL_AVAILABLE", True), \
                patch.object(fetch, "_white_png", side_effect=[b"first", b"second"]):
            self.invoke("--apply-mask")
        self.assertEqual(self.requested, [])
        self.assertEqual(self.images, [])
        self.assertEqual((folder / "a.png").read_bytes(), b"first")
        self.assertEqual((folder / "b.png").read_bytes(), b"second")


class SeasonVersionTests(FullFetchFixture):
    def setUp(self):
        super().setUp()
        for season, label, count in ((self.legacy, "旧", 2), (self.season, "新", 4)):
            season["bondInfoDict"]["core"]["activeCount"] = count
            season["effectInfoDataDict"]["x"]["effectDesc"] = label + "装备"
            for key, variant in (("a", "普通"), ("elite", "精锐")):
                season["charChessDataDict"][key]["garrisonIds"] = [key]
                season["garrisonDataDict"][key] = {"eventTypeDesc": "作战", "garrisonDesc": label + variant}
        del self.legacy["bossInfoDict"]["matrix"]
        self.add_piece(self.legacy, "char_455_nothin", "乌有", 3)
        self.add_piece(self.legacy, "char_4221_ju", "矩", 2)
        self.add_piece(self.legacy, "char_extra", "仅旧表", 1)
        self.add_piece(self.season, "char_sw", "诗怀雅", 3)
        self.add_piece(self.season, "char_jy", "截云", 2)
        self.add_piece(self.season, "char_jj", "镜匠", 1)
        self.add_piece(self.season, "char_hidden", "隐藏棋", 3, hidden=True)
        self.add_piece(self.season, "char_618_acrbot", "铁皮", 5, hidden=True)
        self.add_piece(self.season, "char_616_pithst", "辅助", 3, hidden=True)
        self.previous = [historical_row("乌有", 3), {"name": "铁皮"}, {"name": "甲", "tier": 1},
                         historical_row("矩", 2), {"name": "辅助"}]
        self.write("operators", {"operators": self.previous})

    def add_piece(self, season, char_id, name, tier, *, hidden=False):
        self.chars[char_id] = {"name": name}
        season["charChessDataDict"][char_id] = deepcopy(season["charChessDataDict"]["a"])
        season["charShopChessDatas"][char_id] = {"charId": char_id, "chessLevel": tier, "isHidden": hidden}

    def test_default_modes_select_new_version_in_either_order(self):
        for reverse in (False, True):
            if reverse:
                self.activity["activity"]["AUTOCHESS"]["act3autochess"] = dict(reversed(self.versions.items()))
            for flags in ((), ("--skip-bosses", "--skip-enemies"), ("--only-enemies",)):
                with self.subTest(reverse=reverse, flags=flags):
                    self.write("operators", {"operators": self.previous})
                    self.write("bosses", {"old": 1})
                    log = self.invoke(*flags)
                    self.assertIn("act3autochess 版本: V3_1_1 模式: ACTIVITY_SEASON 历史来源: V3_1", log)
                    if "--only-enemies" in flags:
                        self.assertEqual(self.read("operators")["operators"], self.previous)
                    else:
                        common = self.read("operators")["operators"][2]
                        self.assertEqual(common["normal"]["traits"][0]["traitDescription"], "新普通")
                        self.assertEqual(self.read("covenants")["covenants"][0]["activateCount"], 4)
                        self.assertEqual(self.read("equipment")["equipment"][0]["normal"]["effectDescription"], "新装备")
                    if "--skip-bosses" in flags:
                        self.assertEqual(self.read("bosses"), {"old": 1})
                    else:
                        self.assertEqual([b["enemyId"] for b in self.read("bosses")["bosses"]],
                                         ["enemy_fin", "enemy_matrix"])

    def test_old_version_isolated_export_has_no_new_fields_or_rotation(self):
        before = self.snapshot()
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "old"
            log = self.invoke("--output", str(output), "--version", "V3_1")
            self.assertIn("版本: V3_1 模式: ACTIVITY_SEASON 历史来源: 无", log)
            rows = json.loads((output / "operators.json").read_bytes())["operators"]
            self.assertEqual({row["name"] for row in rows}, {"乌有", "矩", "甲", "仅旧表"})
            self.assertFalse(any("isRotatedOut" in row for row in rows))
            common = next(row for row in rows if row["name"] == "甲")
            self.assertEqual(common["normal"]["traits"][0]["traitDescription"], "旧普通")
            self.assertEqual(json.loads((output / "covenants.json").read_bytes())["covenants"][0]["activateCount"], 2)
            equipment = json.loads((output / "equipment.json").read_bytes())["equipment"]
            self.assertEqual(equipment[0]["normal"]["effectDescription"], "旧装备")
            self.assertEqual([b["enemyId"] for b in json.loads((output / "bosses.json").read_bytes())["bosses"]],
                             ["enemy_fin"])
        self.assertEqual(self.snapshot(), before)

    def test_missing_new_version_never_falls_back(self):
        del self.versions["V3_1_1"]
        self.assertRejected("缺少版本 V3_1_1.*可用版本.*'V3_1'")
        self.assertEqual(self.requested, ["activity_table.json"])

    def test_archive_regular_export_has_no_version_or_rotation(self):
        self.responses[fetch.ARCHIVE_ENDPOINT + "/archive/alliance_1st.json"] = {
            "activity": {"AUTOCHESS_SEASON": {"act1autochess": self.legacy}},
            "autoChessData": self.metadata,
        }
        log = self.invoke("--season", "2", "--skip-enemies", "--skip-bosses")
        self.assertIn("act1autochess 版本: 无 模式: ACTIVITY_SEASON_ARC 历史来源: 无", log)
        rows = self.read("operators")["operators"]
        self.assertEqual([row["name"] for row in rows], sorted(["乌有", "矩", "甲", "仅旧表"]))
        self.assertFalse(any("isRotatedOut" in row for row in rows))

    def test_invalid_target_rejected_before_fetch_or_output(self):
        output = self.root / "invalid"
        for flags in (("--season", "2", "--version", "V3_1"), ("--version", "V3_2"), ("--season", "9")):
            with self.subTest(flags=flags), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as exc:
                self.invoke(*flags, "--output", str(output))
            self.assertEqual(exc.exception.code, 2)
        self.assertFalse(output.exists())
        self.assertEqual(self.requested, [])
        with self.assertRaisesRegex(ValueError, "支持的赛季.*1.*2"):
            fetch.resolve_target(9)
        with self.assertRaisesRegex(ValueError, "支持的版本.*V3_1_1.*V3_1"):
            fetch.resolve_target(version="V3_2")

    def test_reviewed_rows_keep_positions_and_current_rows_replace_old_fields(self):
        self.skins["charSkins"]["old"] = {"charId": "char_4221_ju", "avatarId": "retired"}
        self.invoke("--download-skins")
        rows = self.read("operators")["operators"]
        self.assertEqual([row["name"] for row in rows], ["乌有", "铁皮", "甲", "矩", "辅助", "镜匠", "截云", "诗怀雅"])
        self.assertEqual([r for r in rows if r.get("isRotatedOut")], [self.previous[0], self.previous[3]])
        self.assertEqual(rows[1]["requiredStrategyId"], "band_mech")
        self.assertEqual(rows[4]["requiredStrategyId"], "band_pith")
        self.assertEqual(rows[2]["tier"], 2)
        self.assertEqual(rows[2]["coreCovenants"], ["火"])
        self.assertEqual(rows[2]["additionalCovenants"], ["精准"])
        for row in rows:
            self.assertFalse(any(key.startswith("_") for key in row))
            if not row.get("isRotatedOut"):
                self.assertEqual(row["normal"]["traits"][0]["traitDescription"], "新普通")
                self.assertEqual(row["elite"]["traits"][0]["traitDescription"], "新精锐")
        self.assertNotIn("retired.png", self.read("skin_avatar_map"))
        self.assertFalse(any("char_4221_ju" in url or "char_455_nothin" in url for url in self.images))

    def test_reversed_source_tables_are_byte_identical_without_previous(self):
        def export(path):
            self.invoke("--output", str(path))
            return {p.relative_to(path): p.read_bytes() for p in path.rglob("*") if p.is_file()}

        first = export(self.root / "first")
        for source in (self.legacy, self.season, self.metadata):
            for key, table in source.items():
                if isinstance(table, dict):
                    source[key] = dict(reversed(table.items()))
        self.activity["activity"]["AUTOCHESS"]["act3autochess"] = dict(reversed(self.versions.items()))
        self.assertEqual(export(self.root / "second"), first)
        rows = json.loads(first[Path("operators.json")])["operators"]
        self.assertEqual(len(rows), 8)
        self.assertEqual([r["name"] for r in rows[-3:]], ["镜匠", "截云", "诗怀雅"])
        rotated = {row["name"]: row for row in rows if row.get("isRotatedOut")}
        self.assertEqual({k: v["tier"] for k, v in rotated.items()}, {"乌有": 3, "矩": 2})
        for row in rotated.values():
            self.assertEqual(row["elite"]["traits"][0]["traitDescription"], "旧精锐")
            self.assertNotIn("_identity", row)
            self.assertNotIn("_charId", row)

    def test_partial_history_uses_template_identity_but_original_avatar_id(self):
        self.write("operators", {"operators": self.previous[1:]})
        entry = self.legacy["charShopChessDatas"]["char_455_nothin"]
        entry.update(tmplId="char_455_nothin", charId="char_avatar")
        self.chars["char_avatar"] = {"name": "乌有"}
        (self.icon.parent / "乌有.png").unlink()
        self.invoke()
        rows = {row["name"]: row for row in self.read("operators")["operators"]}
        self.assertEqual(rows["矩"], self.previous[3])
        self.assertIs(rows["乌有"]["isRotatedOut"], True)
        self.assertEqual(rows["乌有"]["normal"]["traits"][0]["traitDescription"], "旧普通")
        self.assertIn(fetch.TORAPPU_ENDPOINT + "/assets/char_avatar/char_avatar.png", self.images)

    def test_missing_legacy_requires_complete_local_rows(self):
        del self.versions["V3_1"]
        self.invoke()
        self.assertEqual(self.read("operators")["operators"][0], self.previous[0])
        self.write("operators", {"operators": self.previous[1:]})
        self.images.clear()
        self.assertRejected("缺少版本 V3_1.*可用版本")

    def test_legacy_must_contain_registered_identity_and_tier(self):
        self.write("operators", {"operators": self.previous[1:]})
        entry = self.legacy["charShopChessDatas"]["char_455_nothin"]
        entry["tmplId"] = "wrong"
        self.assertRejected("乌有.*身份")
        entry.update(tmplId=None, chessLevel=2)
        self.assertRejected("乌有.*阶级")
        del self.legacy["charShopChessDatas"]["char_455_nothin"]
        self.assertRejected("缺少轮换干员 乌有")

    def test_bad_previous_tier_or_incomplete_row_fails(self):
        self.previous[0]["tier"] = 4
        self.write("operators", {"operators": self.previous})
        self.assertRejected("乌有.*阶级")
        self.previous[0]["tier"] = 3
        del self.previous[0]["elite"]
        self.write("operators", {"operators": self.previous})
        self.assertRejected("乌有.*不完整")

    def test_unregistered_disappearance_fails(self):
        del self.season["charShopChessDatas"]["a"]
        self.assertRejected("未登记轮换.*甲.*消失")

    def test_registered_rotation_still_active_by_name_or_template_fails(self):
        self.add_piece(self.season, "char_copy", "乌有", 3)
        self.assertRejected("乌有.*活跃池")
        self.chars["char_copy"]["name"] = "异名"
        self.season["charShopChessDatas"]["char_copy"]["tmplId"] = "char_455_nothin"
        self.assertRejected("乌有.*活跃池")

    def test_duplicate_requires_same_template_and_fields_even_in_old_version(self):
        for version, season in self.versions.items():
            with self.subTest(version=version):
                self.write("operators", {"operators": self.previous})
                season["charChessDataDict"]["copy"] = deepcopy(season["charChessDataDict"]["a"])
                copy = season["charShopChessDatas"]["copy"] = dict(season["charShopChessDatas"]["a"])
                copy["tmplId"] = "other"
                self.assertRejected("甲.*冲突", "--version", version)
                copy.update(tmplId="char_test", chessLevel=3)
                self.assertRejected("甲.*冲突", "--version", version)
                copy["chessLevel"] = 2
                self.invoke("--version", version)
                self.assertEqual([r["name"] for r in self.read("operators")["operators"]].count("甲"), 1)
                self.images.clear()


class StrategyOperatorTests(unittest.TestCase):
    def test_strategy_mech_is_kept_but_other_hidden_characters_are_not(self):
        normal = {"upgradeChessId": "elite", "bondIds": ["emptyShip"], "garrisonIds": []}
        season = {
            "charChessDataDict": {"mech": normal, "elite": {"upgradeChessId": None}, "hidden": normal},
            "charShopChessDatas": {
                "mech": {"charId": "char_618_acrbot", "chessLevel": 5, "isHidden": True},
                "hidden": {"charId": "char_hidden", "chessLevel": 3, "isHidden": True},
            }, "garrisonDataDict": {}
        }
        result = fetch.process_operators({"char_618_acrbot": {"name": "“暴躁铁皮”"}}, season,
                                        {"emptyShip": {"name": "协防干员", "bondType": "REGULAR"}})
        self.assertEqual(len(result), 1)
        self.assertEqual(result[0]["requiredStrategyId"], "band_mech")
        self.assertEqual(result[0]["tier"], 5)
        self.assertEqual(result[0]["additionalCovenants"], ["协防干员"])

    def test_pith_strategy_piece_is_kept_with_its_actual_covenant(self):
        season = {
            "charChessDataDict": {"pith": {"upgradeChessId": "elite", "bondIds": ["harmony"], "garrisonIds": []},
                                  "elite": {"upgradeChessId": None}},
            "charShopChessDatas": {"pith": {"charId": "char_616_pithst", "chessLevel": 3, "isHidden": True}},
            "garrisonDataDict": {}}
        result = fetch.process_operators({"char_616_pithst": {"name": "盟约·辅助干员"}}, season,
                                        {"harmony": {"name": "调和", "bondType": "REGULAR"}})
        self.assertEqual(result[0]["requiredStrategyId"], "band_pith")
        self.assertEqual(result[0]["additionalCovenants"], ["调和"])
        self.assertEqual(result[0]["tier"], 3)

    def test_dynamic_trait_uses_static_chess_description(self):
        result = fetch.build_traits({"garrisonIds": ["refresh"], "desc": "<获得时>获得<@ba.vup>1</>次免费刷新"},
                                    {"refresh": {"eventTypeDesc": "单次叠加",
                                                 "garrisonDesc": "<获得时>获得{showtag_value_1}次免费刷新"}})
        self.assertEqual(result, [{"traitType": "单次叠加", "traitDescription": "<获得时>获得1次免费刷新"}])

    def test_equipment_mapping_includes_additional_covenants(self):
        season = {
            "trapShopChessDatas": {"core": {"itemType": "EQUIP"}, "extra": {"itemType": "EQUIP"}},
            "trapChessDataDict": {"core": {"giveBondId": "fire", "effectId": "knife"},
                                  "extra": {"giveBondId": "precise", "effectId": "scope"}},
            "effectInfoDataDict": {"knife": {"effectName": "炎国短刀"}, "scope": {"effectName": "精准狙击镜"}},
        }
        result = fetch.build_job_change_equipment_map(season,
            {"fire": {"name": "炎", "bondType": "SEASON"}, "precise": {"name": "精准", "bondType": "REGULAR"}})
        self.assertEqual(result, {"炎国短刀": "炎", "精准狙击镜": "精准"})


if __name__ == "__main__":
    unittest.main()
