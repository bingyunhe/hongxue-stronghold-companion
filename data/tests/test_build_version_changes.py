from datetime import date
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

DATA = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DATA))
try:
    import build_version_changes as versions
finally:
    sys.path.pop(0)


class VersionTests(unittest.TestCase):
    def test_only_horizontal_padding_after_tags_is_ignored(self):
        body = "第 3 回合，A B + 2 > 1\n<战斗中>\n【炎】"
        self.assertEqual("<获得时>" + body, versions.normalize_field("<获得时> \t " + body))
        self.assertEqual("<获得时>【炎】", versions.normalize_field("<获得时> 【炎】"))
        self.assertNotEqual(versions.normalize_field("<获得时> 层数+1"), versions.normalize_field("<获得时>层数+2"))

    def test_shipped_versions(self):
        rows = versions.read(DATA / "version_changes.json")["versions"]
        base, patch, hotfix = rows
        self.assertEqual(("V3_1", "V3_1_1"), (base["id"], patch["id"]))
        self.assertTrue(base["baseline"])
        self.assertEqual([], base["changes"])
        self.assertEqual(166, base["counts"]["机变"])
        self.assertEqual(50, base["counts"]["其他"])  # 40 enemy modifiers plus 10 maps
        self.assertEqual("V3_1_1@2026-12-23", hotfix["id"])
        self.assertEqual(12, len(hotfix["changes"]))
        self.assertEqual(["攻坚装备" + n for n in "LXI LXII LXIII LXIV LXV LXVI LXVII LXVIII LXIX LXX LXXI LXXII".split()],
                         [x["name"] for x in hotfix["changes"] if (x["category"], x["change"]) == ("其他", "新增")])
        changes = patch["changes"]
        self.assertEqual(["定期存折"], [x["name"] for x in changes if x["category"] == "装备"])
        self.assertEqual({"炎", "谢拉格", "叙拉古", "萨尔贡", "卡西米尔"},
                         {x["name"] for x in changes if x["category"] == "盟约"})
        self.assertEqual({"乌有", "矩"}, {x["name"] for x in changes if x["category"] == "干员" and x["change"] == "移除"})
        self.assertEqual(16, sum(x["category"] == "首领" for x in changes))
        self.assertEqual(94, len(changes))
        self.assertFalse({"风絮", "可露希尔", "夕"}.intersection(x["name"] for x in changes))
        star = next(x for x in changes if x["name"] == "溯光星源")
        self.assertEqual({"附加盟约": ("奥术", "奥术、迅捷")},
                         {k: (v, star["after"][k]) for k, v in star["before"].items() if star["after"][k] != v})
        note = versions.read(DATA / "version_notes.json")[hotfix["id"]]
        self.assertEqual(3, len(hotfix["notes"]))
        self.assertEqual(note["notes"], hotfix["notes"])
        self.assertEqual(note["summary"], hotfix["summary"])
        self.assertEqual({"联合政府军犬pro": "新增", "无畏掷弹兵": "移除", "神勇的帕拉杜利斯": "移除"},
                         {x["name"]: x["change"] for x in changes if x["kind"] == "敌人池" and x["key"].startswith("CRITIC:")})
        self.assertEqual(6, sum(x["kind"] == "特殊敌人" and x["change"] == "调整" for x in changes))
        self.assertEqual(["攻坚装备LVIII", "攻坚装备LIX", "攻坚装备LX"],
                         [x["name"] for x in changes if x["kind"] == "敌方强化"])
        self.assertEqual(2, sum(x["kind"] == "地图" and x["category"] == "其他" for x in changes))
        self.assertEqual({"战术", "悬赏"}, {x["kind"] for x in versions.read(DATA / "version_changes.json")["snapshot"]
                                      if x["category"] == "机变"})
        for x in changes + hotfix["changes"]:
            self.assertNotEqual("机变", x["category"])
            if x["category"] == "盟约":
                for fields in (x["before"], x["after"]):
                    self.assertEqual({"激活人数", "效果"}, fields.keys())
                    self.assertIn("层数", fields["效果"])
            if "profile" in x:
                self.assertEqual(x["iconPath"], x["profile"]["iconPath"])
                self.assertEqual(x["name"], x["profile"]["name"])
                self.assertEqual(f'icons/enemies/{x["profile"]["enemyId"]}.png', x["iconPath"])
                self.assertNotIn("enemy_", str(x["profile"]["abilities"]))
            self.assertTrue((DATA / x["iconPath"]).is_file())
            text = json.dumps({k: v for k, v in x.items() if k not in ("iconPath", "profile")}, ensure_ascii=False)
            self.assertNotRegex(text, r"enemy_|identifier|chessIdList|showtag_")
        escort = next(x for x in changes if x["name"] == "马特奥的近卫")
        self.assertRegex(escort["after"]["普通随行"], "[一-龥]")
        boss = next(x for x in changes if x["name"] == "假想敌：胄")
        self.assertEqual(10, boss["percent"]["mode_single_8"])
        self.assertEqual(65, boss["percent"]["mode_multi_abyss"])

        self.assertEqual((1.1, 1.65), (boss["multiplier"], boss["abyssMultiplier"]))
        self.assertEqual(6, sum(x["kind"] == "隐秘核心" for x in changes))
        self.assertEqual({"说明": "说明"}, versions.bond_text({"effectInfoDataDict": {}}, {"desc": "说明"}))

    def test_rolling_history_and_notes(self):
        ids = ["V3_1", "V3_1_1", "V3_2"]
        schedule = {key: dict(startTime=i, activityId=versions.SEASON) for i, key in reversed(list(enumerate(ids)))}
        def roster(hp):
            return {("策略", "a"): dict(category="策略", kind="策略", key="a", fields={"生命": hp})}
        rows = {key: roster(str(10 + i)) for i, key in enumerate(ids)}
        notes = {"V3_1_1": {"summary": "调整", "notes": ["修复异常"]}}
        first = versions.timeline(schedule, rows, {}, notes)
        a, b, c = first["versions"]
        self.assertEqual(ids, [x["id"] for x in first["versions"]])
        self.assertEqual("调整", b["summary"])
        self.assertEqual(["修复异常"], b["notes"])
        self.assertEqual(b["changes"][0]["after"], c["changes"][0]["before"])
        del rows["V3_1"]
        rows["V3_2"] = roster("30")
        day = date(2026, 12, 23)
        updated = versions.timeline(schedule, rows, first, {}, day)
        self.assertEqual([a, b], updated["versions"][:2])
        self.assertEqual(c, updated["versions"][2])
        hotfix = updated["versions"][3]
        self.assertEqual("V3_2@2026-12-23", hotfix["id"])
        self.assertEqual(c["changes"][0]["after"], hotfix["changes"][0]["before"])
        self.assertEqual("30", hotfix["changes"][0]["after"]["生命"])
        self.assertEqual(updated, versions.timeline(schedule, rows, updated, {}, day))
        repeated = versions.timeline(schedule, {"V3_2": roster("32")}, updated, {}, day)
        self.assertEqual("V3_2@2026-12-23#2", repeated["versions"][-1]["id"])
        self.assertEqual("30", repeated["versions"][-1]["changes"][0]["before"]["生命"])
        with self.assertRaisesRegex(ValueError, "热修日期"):
            versions.timeline(schedule, {"V3_2": roster("32")}, updated, {}, date(2026, 12, 22))
        schedule["V3_3"] = dict(startTime=hotfix["startTime"] + 86400, activityId=versions.SEASON)
        future = versions.timeline(schedule, {"V3_3": roster("31")}, updated, {})
        self.assertEqual(hotfix["changes"][0]["after"], future["versions"][-1]["changes"][0]["before"])

    def test_equipment_ignores_internal_number_but_tracks_price(self):
        season = dict(charShopChessDatas={}, charChessDataDict={}, garrisonDataDict={}, bondInfoDict={},
                      bandDataListDict={}, bossInfoDict={}, specialEnemyInfoDict={}, enemyInfoDict={}, stageDatasDict={},
                      trapShopChessDatas={"a": dict(itemLevel=1, itemType="EQUIP", shopLevelSortId=0)},
                      trapChessDataDict={"a": dict(effectId="id", identifier=4, purchasePrice=1)},
                      effectInfoDataDict={"id": dict(effectType="EQUIP", effectName="甲", effectDesc="效果")})
        def build():
            return versions.catalogue(season, {"bondInfoDict": {}}, {}, {}, DATA)
        before = build()
        season["trapChessDataDict"]["a"]["identifier"] = 123
        self.assertEqual([], versions.changes(before, build()))
        season["trapChessDataDict"]["a"]["purchasePrice"] = 2
        self.assertEqual("2", versions.changes(before, build())[0]["after"]["价格"])

    def test_missing_empty_and_manual_notes_with_explicit_archive(self):
        ids = ("V3_1", "V3_1_1", "V3_2")
        schedule = {key: dict(startTime=100 + i, activityId=versions.SEASON) for i, key in enumerate(ids)}
        seasons = {key: dict(charShopChessDatas={}, charChessDataDict={}, garrisonDataDict={},
                             bondInfoDict={}, bandDataListDict={}, bossInfoDict={}, specialEnemyInfoDict={}, enemyInfoDict={},
                             stageDatasDict={}, trapShopChessDatas={}, trapChessDataDict={},
                             effectInfoDataDict={}) for key in ids}
        seasons["V3_1_1"]["effectInfoDataDict"]["a"] = dict(effectType="ENEMY", effectName="机变",
                                                           effectDesc="添加 enemy_123_alpha")
        table = dict(autoChessData=dict(versionInfoDict=schedule, bondInfoDict={}),
                     activity={"AUTOCHESS": {versions.SEASON: seasons}})
        tables = dict(activity_table=table, character_table={},
                      enemy_handbook_table={"enemyData": {"enemy_123_alpha": {"name": "敌兵"}}})
        with tempfile.TemporaryDirectory() as tmp, patch.object(versions.upstream, "table",
                side_effect=lambda _, name: tables[name]):
            out = Path(tmp)
            args = ["--gamedata", tmp, "--output", tmp]
            target = out / "version_changes.json"
            notes = out / "version_notes.json"
            versions.main(args)
            generated = versions.read(target)
            notes.write_text("", encoding="utf-8")
            versions.main(args)
            self.assertEqual(generated, versions.read(target))
            self.assertEqual("添加 敌兵", generated["versions"][1]["changes"][0]["after"]["效果"])
            del seasons["V3_1"]
            archive = out / "previous.json"
            target.rename(archive)
            notes.write_text('{"V3_2":{"summary":"修正","notes":["修复说明"]}}', encoding="utf-8")
            versions.main([*args, "--archive", str(archive)])
            history = versions.read(target)["versions"]
            self.assertEqual(generated["versions"][:2], history[:2])
            self.assertEqual("移除", history[2]["changes"][0]["change"])
            self.assertEqual("修正", history[2]["summary"])
            self.assertEqual(["修复说明"], history[2]["notes"])
