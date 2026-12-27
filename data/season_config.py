"""卫戍协议活动版本与已核实的名单变更。"""
from dataclasses import dataclass, field


SP_SEASONS = {
    1: {
        "seasonCode": "act3autochess",
        "versionId": "V3_1_1",
        "versions": {"V3_1_1": "V3_1", "V3_1": None},
        "name": "规程·序列 I",
        "mode": "ACTIVITY_SEASON",
        "equipIconMap": {
            "盟约之币": "幸运硬币",
            "奥术法阵": "口袋法阵",
            "骑士储蓄罐": "竞技投币机",
        },
    },
    2: {
        "seasonCode": "act1autochess",
        "name": "盟约 (Alliance)",
        "mode": "ACTIVITY_SEASON_ARC",
        "archiveFile": "alliance_1st.json",
        "equipIconMap": {},
    },
}


@dataclass(frozen=True)
class RosterChanges:
    rotated: dict[str, tuple[str, int]] = field(default_factory=dict)
    additions: tuple[str, ...] = ()


ROSTER_CHANGES = {
    ("act3autochess", "V3_1_1"): RosterChanges(
        rotated={"char_455_nothin": ("乌有", 3), "char_4221_ju": ("矩", 2)},
        additions=("镜匠", "截云", "诗怀雅"),
    ),
}


@dataclass(frozen=True)
class SeasonTarget:
    season_code: str
    mode: str
    version_id: str | None
    legacy_version: str | None
    changes: RosterChanges


def resolve_target(season_no: int = 1, version: str | None = None) -> SeasonTarget:
    if season_no not in SP_SEASONS:
        raise ValueError(f"未知赛季 {season_no}，支持的赛季: {list(SP_SEASONS)}")
    cfg = SP_SEASONS[season_no]
    code, mode = cfg["seasonCode"], cfg["mode"]
    if mode == "ACTIVITY_SEASON_ARC":
        if version:
            raise ValueError(f"存档赛季 {season_no} ({code}) 不支持 --version {version}")
        return SeasonTarget(code, mode, None, None, RosterChanges())

    version_id = cfg["versionId"] if version is None else version
    versions = cfg["versions"]
    if version_id not in versions:
        raise ValueError(f"{code} 不支持版本 {version_id!r}，支持的版本: {list(versions)}")
    changes = ROSTER_CHANGES.get((code, version_id), RosterChanges())
    return SeasonTarget(code, mode, version_id, versions[version_id], changes)


def select_activity(activity_table: dict, target: SeasonTarget, *, version_override: str | None = None) -> dict:
    activity = activity_table["activity"]
    if target.mode == "ACTIVITY_SEASON_ARC":
        if version_override:
            raise ValueError(f"存档赛季 {target.season_code} 不支持版本 {version_override}")
        return activity["AUTOCHESS_SEASON"][target.season_code]

    versions = activity["AUTOCHESS"][target.season_code]
    version = target.version_id if version_override is None else version_override
    if version not in versions:
        raise ValueError(f"{target.season_code} 缺少版本 {version}，可用版本: {list(versions)}")
    return versions[version]


def detect_changes(table, resource):
    """Fail closed before selecting a known version, even when the old version still exists."""
    cfg = SP_SEASONS[1]
    code, version = cfg["seasonCode"], cfg["versionId"]
    reasons = []
    seasons = table["activity"]["AUTOCHESS"]
    for other in sorted(seasons.keys() - {code}):
        reasons.append(f"new_season:{other}")
    versions = seasons.get(code, {})
    for other in sorted(versions.keys() - cfg["versions"].keys()):
        reasons.append(f"new_version:{other}")
    if version not in versions:
        reasons.append(f"missing_version:{code}/{version}")
    schedule = table["autoChessData"]["versionInfoDict"]
    latest = max(schedule.values(), key=lambda entry: entry["startTime"])
    if resource["code"] != 0:
        raise ValueError(f"官方接口返回错误码 {resource['code']}")
    official = resource["data"]["versionInfo"]
    for season_id, version_id in ((latest["activityId"], latest["versionId"]),
                                  (official["seasonId"], official["versionId"])):
        if season_id != code:
            reasons.append(f"new_season:{season_id}")
        if version_id != version:
            reasons.append(f"new_version:{version_id}")
    return reasons


# V3_1_1 的赛季表结构。新增区块可能代表新的玩法或新的数据依赖。
SEASON_FIELDS = frozenset("""
    modeDataDict modeGroupDataDict chessNormalIdLookupDict diyChessDict diyChessInfoDict
    shopLevelDisplayDataDict stageDatasDict enemyInfoDict specialEnemyRandomTypeDict enemyRewardTypeDict
    enemyRewardTextFormatDict milestoneList periodicalRewards modeFactorInfo difficultyFactorInfo
    playerTitleDataDict shopCharChessInfoData constData seasonShop bandDataListDict bondInfoDict
    garrisonDataDict effectDescParamDataDict effectInfoDataDict skillInfoDataDict effectBuffInfoDataDict
    shopLevelDataDict charChessDataDict charShopChessDatas trapChessDataDict trapShopChessDatas
    effectChoiceInfoDict battleDataDict bossInfoDict specialEnemyInfoDict trainingNpcList trainingData
""".split())


def classify_changes(table, resource, categories, known_bonds, *, validation_errors):
    """Machine-readable decision for a completed run. Report input errors as review reasons."""
    reasons = list(validation_errors)
    try:
        version_changes = detect_changes(table, resource)
        reasons.extend(version_changes)
        if not version_changes:
            season = select_activity(table, resolve_target())
            reasons.extend(f"unknown_field:{key}" for key in season.keys() - SEASON_FIELDS)
            reasons.extend(f"missing_field:{key}" for key in SEASON_FIELDS - season.keys())
            bonds = season["bondInfoDict"]
            if not bonds or not season["trapShopChessDatas"] or not resource["data"]["chars"]:
                reasons.append("empty_catalogue")
            for key, bond in bonds.items():
                if bond["name"] not in known_bonds or not isinstance(bond["activeCount"], int):
                    reasons.append(f"unknown_covenant:{key}/{bond['name']}")
            if set(bonds) != {bond["bondId"] for bond in resource["data"]["bonds"]}:
                reasons.append("covenant_roster_mismatch")
            for bond in resource["data"]["bonds"]:
                if bond["bondId"] not in bonds or bond["name"] != bonds[bond["bondId"]]["name"]:
                    reasons.append(f"unknown_covenant:{bond['name']}")
            for char in resource["data"]["chars"]:
                for bond in char["bonds"]:
                    if bond["name"] not in known_bonds or bond["bondType"] not in (1, 2):
                        reasons.append(f"unknown_covenant:{bond['name']}")
            for key, item in season["trapShopChessDatas"].items():
                if item["itemType"] != "EQUIP":
                    continue
                chess = season["trapChessDataDict"][key]
                name = season["effectInfoDataDict"][chess["effectId"]]["effectName"]
                if not categories.get(name):
                    reasons.append(f"unclassified_equipment:{name}")
    except (KeyError, AttributeError, ValueError, TypeError) as exc:
        reasons.append(f"invalid_input:{exc}")
    return {"classification": "needs_review" if reasons else "auto_publish",
            "reasons": sorted(set(reasons))}
