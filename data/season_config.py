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
