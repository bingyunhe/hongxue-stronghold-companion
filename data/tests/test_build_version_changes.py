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
    def test_shipped_versions(self):
        rows = versions.read(DATA / "version_changes.json")["versions"]
        base, patch = rows[:2]
        self.assertEqual(("V3_1", "V3_1_1"), (base["id"], patch["id"]))
        self.assertTrue(base["baseline"])
        self.assertEqual([], base["changes"])
        self.assertEqual(40, base["counts"]["机变"])
        changes = patch["changes"]
        self.assertEqual(["定期存折"], [x["name"] for x in changes if x["category"] == "装备"])
        self.assertEqual({"炎", "谢拉格", "叙拉古", "萨尔贡", "卡西米尔"},
                         {x["name"] for x in changes if x["category"] == "盟约"})
        self.assertEqual({"乌有", "矩"}, {x["name"] for x in changes if x["change"] == "移除"})
        self.assertEqual(16, sum(x["category"] == "首领" for x in changes))
        for x in changes:
            self.assertTrue((DATA / x["iconPath"]).is_file())
            text = json.dumps({k: v for k, v in x.items() if k != "iconPath"}, ensure_ascii=False)
            self.assertNotRegex(text, r"enemy_|identifier|chessIdList|showtag_")
        escort = next(x for x in changes if x["name"] == "马特奥的近卫")
        self.assertRegex(escort["after"]["普通随行"], "[一-龥]")
        boss = next(x for x in changes if x["name"] == "假想敌：胄")
        self.assertEqual(10, boss["percent"]["mode_single_8"])
        self.assertEqual(65, boss["percent"]["mode_multi_abyss"])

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
        updated = versions.timeline(schedule, rows, first, {})
        self.assertEqual([a, b], updated["versions"][:2])
        self.assertEqual("30", updated["versions"][2]["changes"][0]["after"]["生命"])

    def test_equipment_ignores_internal_number_but_tracks_price(self):
        season = dict(charShopChessDatas={}, charChessDataDict={}, garrisonDataDict={}, bondInfoDict={},
                      bandDataListDict={}, bossInfoDict={}, specialEnemyInfoDict={}, stageDatasDict={},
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
                             bondInfoDict={}, bandDataListDict={}, bossInfoDict={}, specialEnemyInfoDict={},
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
