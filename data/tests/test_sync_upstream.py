"""Offline tests for the snapshot, release decision and route derivation."""
from contextlib import redirect_stderr, redirect_stdout
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
from urllib.error import HTTPError

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
try:
    import build_round_routes as routes
    import build_tactics
    import fetch_spdatabase as fetch
    import season_config
    import sync_upstream as sync
    import upstream
finally:
    sys.path.pop(0)


class DecisionTests(unittest.TestCase):
    def setUp(self):
        self.season = {
            **dict.fromkeys(season_config.SEASON_FIELDS),
            "bondInfoDict": {"yan": {"name": "炎", "activeCount": 3}},
            "trapShopChessDatas": {"item": {"itemType": "EQUIP"}},
            "trapChessDataDict": {"item": {"effectId": "a"}},
            "effectInfoDataDict": {"a": {"effectName": "铁盾"}},
        }
        self.table = {
            "activity": {"AUTOCHESS": {"act3autochess": {"V3_1_1": self.season}}},
            "autoChessData": {"versionInfoDict": {
                "V3_1_1": {"versionId": "V3_1_1", "activityId": "act3autochess", "startTime": 10}}},
        }
        self.resource = {"code": 0, "data": {
            "versionInfo": {"seasonId": "act3autochess", "versionId": "V3_1_1"},
            "chars": [{"bonds": [{"name": "炎", "bondType": 1}]}],
            "bonds": [{"bondId": "yan", "name": "炎"}]}}

    def decision(self, *errors):
        return season_config.classify_changes(self.table, self.resource, {"铁盾": ["防御"]}, {"炎"},
                                              validation_errors=errors)

    def review(self, reason):
        report = self.decision()
        self.assertEqual("needs_review", report["classification"])
        self.assertTrue(any(x.startswith(reason) for x in report["reasons"]), report)

    def test_same_season_balance_change(self):
        self.season["bondInfoDict"]["yan"]["activeCount"] = 4
        self.assertEqual({"classification": "auto_publish", "reasons": []}, self.decision())

    def test_new_version_alongside_previous(self):
        self.table["activity"]["AUTOCHESS"]["act3autochess"]["V3_2"] = {}
        self.review("new_version:V3_2")

    def test_official_version_ahead(self):
        self.resource["data"]["versionInfo"]["versionId"] = "V4"
        self.review("new_version:V4")

    def test_unknown_or_removed_season_field(self):
        self.season["futureShop"] = {}
        del self.season["modeDataDict"]
        self.review("unknown_field:futureShop")
        self.review("missing_field:modeDataDict")

    def test_new_season(self):
        self.table["activity"]["AUTOCHESS"]["act4autochess"] = {}
        self.review("new_season:act4autochess")

    def test_uncategorized_new_item(self):
        self.season["effectInfoDataDict"]["a"]["effectName"] = "新装备"
        self.review("unclassified_equipment:新装备")

    def test_unknown_official_bond(self):
        self.resource["data"]["chars"][0]["bonds"][0]["name"] = "未知盟约"
        self.review("unknown_covenant:未知盟约")

    def test_missing_field_and_failed_validation(self):
        self.assertEqual("needs_review", self.decision("failed_test")["classification"])
        del self.season["bondInfoDict"]["yan"]["activeCount"]
        self.review("invalid_input:")

    def test_equipment_uses_initial_amount_and_rejects_unknown_placeholders(self):
        self.season["effectBuffInfoDataDict"] = {"a": [{"blackboard": [{"key": "value", "value": 3.0}]}]}
        effect = {"effectId": "a", "showTag": "single", "effectDesc": "获得{showtag_value_1}资金"}
        self.assertEqual("获得3资金", fetch.equipment_description(self.season, effect))
        effect["effectDesc"] = "获得{unknown}资金"
        with self.assertRaisesRegex(ValueError, "未解析"):
            fetch.equipment_description(self.season, effect)

    def test_tactic_checks_independent_team_flag(self):
        self.season["effectInfoDataDict"] = {
            "x": {"effectType": "BUFF_GAIN", "effectId": "x", "effectName": "财富",
                  "effectDesc": "获得5资金", "effectDecoIconId": "icon_team_buff"}}
        with self.assertRaisesRegex(ValueError, "战术决策数据不一致"):
            build_tactics.build_activity(self.table, None, None)


class RouteTests(unittest.TestCase):
    def test_retired_variant_not_duplicated(self):
        normal = {"randomWeight": 10, "isInFirstHalf": False, "attachedNormalEnemyKeys": ["n"],
                  "attachedEliteEnemyKeys": ["e"]}
        key = "enemy_1431_lrmzrd"
        season = {"specialEnemyInfoDict": {key: normal, key + "_2": {**normal, "randomWeight": 0},
                                           "early": {**normal, "isInFirstHalf": True}}}
        groups = routes.season_groups(season, {key: {"isFlyEnemy": False}}, False)
        self.assertEqual([(key, False, {"Normal": "n", "Elite": "e", "Special": key})], groups)

    def test_historical_yokai_count_and_new_factor_guard(self):
        constants = {"enemyMaxHpFactor": 1, "enemyAtkFactor": 5, "enemyDefFactor": 3,
                     "enemyMagicResistanceFactor": 3, "minReplacedEnemyCount": 1, "maxReplacedEnemyCount": 5}
        template, key = "enemy_1042_frostd", "enemy_1005_yokai_2"
        attributes = {template: {"level": 0, "enemyBattleEffectivenessFactor": 1},
                      key: {"level": 0, "enemyBattleEffectivenessFactor": 0.47}}

        def stats(*values):
            fields = ("maxHp", "atk", "def", "magicResistance")
            data = {field: {"m_value": value} for field, value in zip(fields, values)}
            return [{"level": 0, "enemyData": {"attributes": data}}]

        db = {template: stats(6500, 100, 600, 30), key: stats(1550, 220, 50, 0)}
        count = routes.replacement_counter(constants, attributes, db)
        self.assertEqual([2, 4, 5], [count(template, key, n) for n in (1, 2, 3)])
        attributes[key]["enemyBattleEffectivenessFactor"] = 0.48
        with self.assertRaisesRegex(ValueError, "战斗力系数已变更"):
            routes.replacement_counter(constants, attributes, db)(template, key, 2)

    def test_spawn_actions_include_coop_branch(self):
        spawn = {"actionType": "SPAWN"}
        wave = {"fragments": [{"actions": [spawn, {"actionType": "WAIT"}]}]}
        level = {"waves": [wave], "branches": {"boss_battle_multi_player": {"phases": [{"actions": [spawn]}]}}}
        self.assertEqual([("routes", spawn), ("extraRoutes", spawn)], list(routes.spawn_actions(level)))


class SyncTests(unittest.TestCase):
    def test_channel_hotfix_extends_main(self):
        baseline = sync.DATA / "version_changes.json"
        data = sync.read(baseline)
        with tempfile.TemporaryDirectory() as tmp:
            previous = Path(tmp) / "previous.json"
            upstream.write_json(previous, data)
            self.assertEqual(baseline, sync.version_source(previous))
            data["versions"].append({"id": "V3_1_1@2026-12-24"})
            upstream.write_json(previous, data)
            self.assertEqual(previous, sync.version_source(previous))
            data["versions"][1]["id"] = "V3_2"
            upstream.write_json(previous, data)
            with self.assertRaisesRegex(ValueError, "归档不一致"):
                sync.version_source(previous)

    def test_version_history_generated_with_curated_notes(self):
        self.assertIn("version_changes", sync.OUTPUTS)
        self.assertNotIn("version_notes", sync.OUTPUTS)
        with tempfile.TemporaryDirectory() as tmp, patch.object(sync.shutil, "copytree"), \
                patch.object(sync.subprocess, "run") as run:
            out = Path(tmp)
            sync.generate(out, out, {"sha256": {}, "artCommit": "local", "gameCommit": "local",
                                     "observedDate": "2026-12-24"}, None)
            self.assertEqual((sync.DATA / "version_notes.json").read_bytes(),
                             (out / "version_notes.json").read_bytes())
            self.assertEqual("build_version_changes.py", run.call_args.args[0][2].name)
            self.assertEqual(["--as-of", "2026-12-24"], run.call_args.args[0][-2:])

    def test_no_network_when_local_table_is_missing(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(upstream, "fetch") as request:
            with self.assertRaises(FileNotFoundError):
                fetch.main(["--gamedata", tmp, "--output", tmp, "--skip-icons"])
            request.assert_not_called()

    def test_assets_prefer_pinned_primary_and_fallback_only_on_404(self):
        path = "icons/operators/甲.png"
        fallback = upstream.TORAPPU + "/assets/char_avatar/char_a.png"
        with patch.object(fetch, "download_image", return_value=b"ok") as download:
            fetch.fetch_asset(path, fallback, Path(path), "a" * 40)
            download.assert_called_once_with(upstream.art_url("a" * 40, "avatar/ASSISTANT/char_a.png"), Path(path))
        for code in (404, 503):
            with patch.object(fetch, "download_image", side_effect=[HTTPError(fallback, code, "", {}, None), b"ok"]) as download:
                if code == 404:
                    self.assertEqual(b"ok", fetch.fetch_asset(path, fallback, Path(path), "b" * 40))
                    download.assert_called_with(fallback, Path(path))
                else:
                    with self.assertRaises(HTTPError):
                        fetch.fetch_asset(path, fallback, Path(path), "b" * 40)
                    self.assertEqual(1, download.call_count)

    def test_reject_truncated_art_tree(self):
        with patch.object(upstream, "fetch", return_value=b'{"truncated":true}'):
            with self.assertRaisesRegex(ValueError, "资源树不完整"):
                upstream.art_tree("a" * 40)

    def test_detect_deleted_route_and_type_change(self):
        old = {"groups": [{"units": {"敌人": {"routes/1": 2}}}], "active": True}
        new = {"groups": [{"units": {"敌人": {}}}], "active": 1}
        diff = list(sync.differences(old, new))
        self.assertEqual(["/active", "/groups/0/units/敌人/routes~11"], [x["path"] for x in diff])

    def test_dry_run_is_disposable(self):
        with patch.object(sync, "sync", return_value={"classification": "auto_publish"}) as run, redirect_stdout(io.StringIO()):
            sync.main(["--dry-run"])
            self.assertFalse(run.call_args.args[-1].exists())

    def test_protect_released_data(self):
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            sync.main(["--output-dir", str(upstream.DATA)])

    def test_tampered_snapshot_emits_review_without_generation(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(sync, "generate") as generate:
            folder, out = Path(tmp) / "in", Path(tmp) / "out"
            folder.mkdir()
            upstream.write_json(folder / "upstream-lock.json", {"sha256": {"official.json": "invalid"}})
            upstream.write_json(folder / "official.json", {})
            with self.assertRaisesRegex(ValueError, "快照校验失败"):
                sync.main(["--snapshot-dir", str(folder), "--output-dir", str(out)])
            self.assertEqual("needs_review", json.loads((out / "sync-report.json").read_bytes())["classification"])
            generate.assert_not_called()


if __name__ == "__main__":
    unittest.main()
