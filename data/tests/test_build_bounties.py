"""Offline checks for both effect exporters and the shared capture contract."""
import json
import os
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch


DATA = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(DATA))
try:
    import build_bounties
    import build_tactics
    import effect_order
    import season_config
finally:
    sys.path.pop(0)


TACTICS = json.loads((DATA / "tactics.json").read_bytes())
BOUNTIES = json.loads((DATA / "bounties.json").read_bytes())["entries"]


def write_json(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")


def bounty_inputs(rows):
    effects = {}
    enemies = {}
    for index, row in enumerate(rows):
        effects[str(index)] = dict(effectType="ENEMY_GAIN", effectId=row["id"],
                                   effectName=row["subtitle"], effectDesc=row["text"])
        name = "护障·P" if row["title"] == "无人机护障·P" else row["title"]
        key = Path(row["icon"]).stem
        enemies[key] = dict(name=name, enemyId=key, hideInHandbook=False, abilityList=[],
                            damageType=[], description=row["mechanism"])
    versions = {"V3_1_1": {"effectInfoDataDict": effects}}
    activity = {"activity": {"AUTOCHESS": {"act3autochess": versions}}}
    stats = {"applyWay": {"m_value": "MELEE"}}
    database = {"enemies": [{"Key": key, "Value": [{"enemyData": stats}]} for key in enemies]}
    return activity, {"enemyData": enemies}, database


def tactic_inputs(source, rows):
    effects = {row["id"]: dict(effectType="BUFF_GAIN", name=row["name"], desc=row["desc"]) for row in rows}
    cards = [dict(effectId=row["id"], name=row["name"], desc=row["desc"], team=row["isTeamShared"])
             for row in rows]
    write_json(source / "effects.json", effects)
    write_json(source / "choices.json", {"cards": {"tactic": cards}})


class BountyTests(unittest.TestCase):
    def test_missing_current_version_never_falls_back(self):
        activity, handbook, database = bounty_inputs(BOUNTIES[:1])
        versions = activity["activity"]["AUTOCHESS"]["act3autochess"]
        versions["V3_1"] = versions.pop("V3_1_1")
        with self.assertRaisesRegex(ValueError, "缺少版本 V3_1_1.*可用版本.*'V3_1'"):
            build_bounties.build(activity, handbook, database)

    def test_archive_rejected_before_lookup(self):
        with self.assertRaisesRegex(ValueError, "ACTIVITY_SEASON_ARC"):
            build_bounties.build({}, {}, {}, season_config.resolve_target(2))

    def test_alias_and_rewards(self):
        row = build_bounties.build(*bounty_inputs(BOUNTIES[:1]))["entries"][0]
        self.assertEqual("无人机护障·P", row["title"])
        self.assertEqual(BOUNTIES[0]["icon"], row["icon"])
        for term, text, expected in [
            ("下场", "若达成完美作战，获得4资金", (1, "完美", 4)),
            ("两场", "将其击倒者获得3资金", (2, "击杀", 3)),
            ("每场", "击倒后不获得资金", (-1, "", 0)),
        ]:
            with self.subTest(term=term):
                data = dict(BOUNTIES[1], text=f"{term}添加1只法术大师A2，{text}")
                row = build_bounties.build(*bounty_inputs([data]))["entries"][0]
                self.assertEqual(expected, (row["rounds"], row["condition"], row["amount"]))

    def test_unparseable_or_contradictory_description(self):
        prefix = "下场添加1只法术大师A2，"
        for text, error in [
            ("下场若完美作战，获得2资金", "目标"),
            ("下场添加1只无人机护障·P，击倒获得1资金", "未知悬赏目标.*无人机护障"),
            ("添加1只法术大师A2，击倒获得1资金", "场次"),
            ("两场" + prefix + "击倒获得1资金", "场次"),
            (prefix + "若存活获得1资金", "条件"),
            (prefix + "若完美作战", "金额"),
            (prefix + "击倒获得资金", "金额"),
            (prefix + "击倒获得0资金", "金额"),
            (prefix + "击倒获得-1资金", "金额"),
            (prefix + "击倒获得1资金，获得2资金", "金额"),
            (prefix + "但不获得资金，获得 4 资金", "矛盾"),
            (prefix + "击倒且完美作战获得4资金", "矛盾"),
        ]:
            with self.subTest(text=text), self.assertRaisesRegex(ValueError, error):
                build_bounties.build(*bounty_inputs([dict(BOUNTIES[1], text=text)]))

    def test_invalid_or_duplicate_effect_id_without_ordering(self):
        for key in (" ", None, 1, BOUNTIES[0]["id"]):
            rows = [BOUNTIES[0], dict(BOUNTIES[1], id=key)]
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, "非空字符串|重复 ID.*enemyeffect_1"):
                build_bounties.build(*bounty_inputs(rows))


class EffectOrderTests(unittest.TestCase):
    def test_reversed_real_rows_and_wire_boundaries(self):
        keys = effect_order.read_effect_order()
        tactics, bounties = effect_order.split_effect_keys(keys)
        self.assertEqual((166, 31, 135), (len(keys), len(tactics), len(bounties)))
        self.assertEqual(("allybuff_select_6", "enemyeffect_1"), keys[30:32])
        self.assertEqual("enemyeffect_20_7", keys[-1])
        first = effect_order.order_effects(TACTICS[::-1], tactics, disallowed_ids=bounties)
        second = effect_order.order_effects(BOUNTIES[::-1], bounties, disallowed_ids=tactics)
        self.assertEqual(TACTICS + BOUNTIES, first + second)
        effect_order.verify_combined_order(first, second, keys)

    def test_only_the_unique_effect_keys_section_is_parsed(self):
        keys = [row["id"] for row in TACTICS + BOUNTIES]
        section = f"EffectKeys = {json.dumps(keys)};"
        with TemporaryDirectory() as folder:
            path = Path(folder) / "EffectKeys.cs"
            path.write_text('Other = ["before"]; ' + section + ' Last = ["after"];', encoding="utf-8")
            self.assertEqual(tuple(keys), effect_order.read_effect_order(path))
            for source, error in [
                ("OtherEffectKeys = [];", "唯一"),
                ("// " + section, "唯一"),
                ("/* " + section + " */", "唯一"),
                (section * 2, "唯一"),
                (section[:-2] + ' Next = ["tail"];', "边界"),
                (section[:-1], "边界"),
                ("EffectKeys = [ ];", "为空"),
                (section.replace('", "', '" "', 1), "无法解析"),
                (section.replace('"allybuff_select_2_2"', '"allybuff_select_2_1"'), "重复.*allybuff_select_2_1"),
                (f"EffectKeys = {json.dumps(keys[:-1])};", "实际 165"),
                (f"EffectKeys = {json.dumps(keys + ['enemyeffect_more'])};", "实际 167"),
                (f"EffectKeys = {json.dumps(keys[:30] + keys[30:32][::-1] + keys[32:])};", "分段"),
            ]:
                with self.subTest(error=error), self.assertRaisesRegex(ValueError, error):
                    path.write_text(source, encoding="utf-8")
                    effect_order.read_effect_order(path)

    def test_id_validation_before_ordering(self):
        for rows, error in [
            ([{}], "非空字符串"),
            ([{"id": " "}], "非空字符串"),
            ([{"id": 2}], "非空字符串"),
            ([{"id": "a"}] * 2, "重复 ID.*a"),
            ([{"id": "wrong"}], "类别串位.*wrong"),
            ([], "缺失.*a"),
            ([{"id": "a"}, {"id": "extra"}], "多余.*extra"),
            ([{"id": "other"}], "缺失.*a.*多余.*other"),
        ]:
            with self.subTest(rows=rows), self.assertRaisesRegex(ValueError, error):
                effect_order.order_effects(rows, ["a"], disallowed_ids={"wrong"})

    def test_first_mismatch_and_length_errors(self):
        keys = effect_order.read_effect_order()
        for rows, error in [
            (BOUNTIES[:2][::-1] + BOUNTIES[2:], r"\[31\].*enemyeffect_1.*enemyeffect_2"),
            (BOUNTIES[:-1], r"\[165\].*enemyeffect_20_7.*None"),
            (BOUNTIES + [{"id": "extra"}], r"\[166\].*None.*extra"),
        ]:
            with self.subTest(error=error), self.assertRaisesRegex(ValueError, error):
                effect_order.verify_combined_order(TACTICS, rows, keys)


class ExportTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.source = Path(tmp.name)
        self.output = self.source / "out"
        self.tactics = self.output / "tactics.json"
        self.bounties = self.output / "bounties.json"
        self.tactic_args = [str(self.source), "--output", str(self.output)]
        tactic_inputs(self.source, TACTICS[::-1])

        activity, handbook, database = bounty_inputs(BOUNTIES[::-1])
        versions = activity["activity"]["AUTOCHESS"]["act3autochess"]
        current = versions["V3_1_1"]["effectInfoDataDict"]
        versions["V3_1"] = {"effectInfoDataDict": current.copy()}
        first = str(len(BOUNTIES) - 1)
        current[first] = dict(current[first], effectDesc=BOUNTIES[0]["text"].replace("获得2资金", "获得9资金"))
        self.bounty_args = []
        for name, data in (("activity", activity), ("handbook", handbook), ("database", database)):
            path = self.source / (name + ".json")
            write_json(path, data)
            self.bounty_args.append(str(path))
        self.bounty_args.extend(["--output", str(self.output)])

    def test_select_version_and_restore_bounty_order(self):
        build_bounties.main(self.bounty_args)
        result = json.loads(self.bounties.read_bytes())
        self.assertEqual("act3autochess/V3_1_1", result["season"])
        self.assertEqual(9, result["entries"][0]["amount"])
        self.assertEqual(BOUNTIES[1:], result["entries"][1:])
        self.assertEqual([self.bounties], list(self.output.iterdir()))
        build_bounties.main(self.bounty_args + ["--version", "V3_1"])
        result = json.loads(self.bounties.read_bytes())
        self.assertEqual("act3autochess/V3_1", result["season"])
        self.assertEqual(BOUNTIES, result["entries"])
        self.assertEqual((json.dumps(result, ensure_ascii=False, indent=2) + "\n").encode(),
                         self.bounties.read_bytes())

    def test_unknown_version_does_not_create_output(self):
        with self.assertRaisesRegex(ValueError, "不支持版本.*V3_2"):
            build_bounties.main(self.bounty_args + ["--version", "V3_2"])
        self.assertFalse(self.output.exists())

    def test_restore_tactic_order_and_keep_stable_category_sort_without_protocol(self):
        build_tactics.main(self.tactic_args)
        self.assertEqual((json.dumps(TACTICS, ensure_ascii=False, indent=2) + "\n").encode(),
                         self.tactics.read_bytes())
        self.assertEqual([self.tactics], list(self.output.iterdir()))
        rows = build_tactics.build(self.source)
        self.assertEqual([row["category"] for row in TACTICS], [row["category"] for row in rows])
        self.assertEqual(TACTICS[10], rows[0])

    def test_both_builders_reject_cross_segment_ids(self):
        keys = effect_order.read_effect_order()
        tactics, bounties = effect_order.split_effect_keys(keys)
        with self.assertRaisesRegex(ValueError, "悬赏 类别串位.*allybuff_select_6"):
            build_bounties.build(*bounty_inputs([dict(BOUNTIES[0], id=tactics[-1])]),
                                 expected_ids=bounties, disallowed_ids=tactics)
        tactic_inputs(self.source, [dict(TACTICS[0], id=bounties[0])])
        with self.assertRaisesRegex(ValueError, "战术 类别串位.*enemyeffect_1"):
            build_tactics.build(self.source, expected_ids=tactics, disallowed_ids=bounties)

    def test_tactic_card_checks_before_ordering(self):
        tactic_inputs(self.source, TACTICS[:1] * 2)
        with self.assertRaisesRegex(ValueError, "重复 ID.*allybuff_select_2_1"):
            build_tactics.build(self.source)
        tactic_inputs(self.source, [dict(TACTICS[0], desc="无数值，若存在其他队友则他们也获得")])
        with self.assertRaisesRegex(ValueError, "数值"):
            build_tactics.build(self.source)
        tactic_inputs(self.source, [dict(TACTICS[0], isTeamShared=False)])
        with self.assertRaisesRegex(ValueError, "数据不一致"):
            build_tactics.build(self.source)
        write_json(self.source / "choices.json", {"cards": {"tactic": []}})
        with self.assertRaisesRegex(ValueError, "未收录.*allybuff_select_2_1"):
            build_tactics.build(self.source)

    def seed_output(self):
        self.output.mkdir()
        write_json(self.tactics, TACTICS[:2][::-1] + TACTICS[2:])
        write_json(self.bounties, {"entries": BOUNTIES[:2][::-1] + BOUNTIES[2:]})

    def output_bytes(self):
        return {path.name: path.read_bytes() for path in self.output.iterdir()}

    def test_local_companions_checked_without_reordering_and_explicit_override(self):
        self.seed_output()
        before = self.output_bytes()
        with self.assertRaisesRegex(ValueError, r"\[0\].*allybuff_select_2_1.*allybuff_select_2_2"):
            build_bounties.main(self.bounty_args)
        with self.assertRaisesRegex(ValueError, r"\[31\].*enemyeffect_1.*enemyeffect_2"):
            build_tactics.main(self.tactic_args)
        self.assertEqual(before, self.output_bytes())
        build_bounties.main(self.bounty_args + ["--tactics", str(DATA / "tactics.json")])
        self.assertEqual(before["tactics.json"], self.tactics.read_bytes())
        self.bounties.write_bytes(before["bounties.json"])
        build_tactics.main(self.tactic_args + ["--bounties", str(DATA / "bounties.json")])
        self.assertEqual(before["bounties.json"], self.bounties.read_bytes())

    def test_protocol_substitution_preserves_both_outputs(self):
        self.seed_output()
        before = self.output_bytes()
        path = self.source / "EffectKeys.cs"
        keys = list(effect_order.read_effect_order())
        keys[0], keys[31] = "allybuff_select_new", "enemyeffect_new"
        path.write_text(f"EffectKeys = {json.dumps(keys)};", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "缺失.*enemyeffect_new.*多余.*enemyeffect_1"):
            build_bounties.main(self.bounty_args + ["--effect-keys", str(path)])
        with self.assertRaisesRegex(ValueError, "缺失.*allybuff_select_new.*多余.*allybuff_select_2_1"):
            build_tactics.main(self.tactic_args + ["--effect-keys", str(path)])
        self.assertEqual(before, self.output_bytes())

    def test_replace_failures_preserve_both_outputs_without_residue(self):
        self.seed_output()
        before = self.output_bytes()
        replace = os.replace

        def fail_replace(src, dest):
            if Path(dest).name == failure_point:
                raise OSError("injected replace failure")
            replace(src, dest)

        for main, target, args in [
            (build_bounties.main, self.bounties, self.bounty_args + ["--tactics", str(DATA / "tactics.json")]),
            (build_tactics.main, self.tactics, self.tactic_args + ["--bounties", str(DATA / "bounties.json")]),
        ]:
            for failure_point in (target.name, "committed"):
                with self.subTest(exporter=main.__module__, failure=failure_point):
                    with patch("os.replace", side_effect=fail_replace):
                        with self.assertRaisesRegex(OSError, "injected replace failure"):
                            main(args)
                    self.assertEqual(before, self.output_bytes())


if __name__ == "__main__":
    unittest.main()
