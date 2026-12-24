using HongxueCompanion.Core.ViewModels;
using System.Collections.Immutable;

namespace HongxueCompanion.Core.Services.PassiveCapture;

// Used on the UI thread. A room selection can be repeated by the opening
// scene, and later snapshots carry the same selection on every movement.
public sealed class PassiveBanSync(IReadOnlyList<string> core, IReadOnlyList<string> additional)
{
    internal static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["yanShip"] = "炎", ["sargonShip"] = "萨尔贡", ["victoriaShip"] = "维多利亚",
        ["kjeragShip"] = "谢拉格", ["egirShip"] = "阿戈尔", ["siracusaShip"] = "叙拉古",
        ["kazimierzShip"] = "卡西米尔", ["ursusShip"] = "乌萨斯", ["iberiaShip"] = "伊比利亚",
        ["lethaniaShip"] = "莱塔尼亚", ["preciShip"] = "精准", ["swiftShip"] = "迅捷",
        ["skillfulShip"] = "灵巧", ["steadShip"] = "坚守", ["deputShip"] = "助力",
        ["visiShip"] = "远见", ["miraShip"] = "奇迹", ["investShip"] = "投资人",
        ["raidShip"] = "突袭", ["indomShip"] = "不屈", ["maniShip"] = "调和",
        ["emptyShip"] = "协防干员", ["soloShip"] = "独行", ["suntShip"] = "绝技",
        ["docShip"] = "聚合", ["arcaneShip"] = "奥术"
    };

    // act3autochess V3_1_1 modeDataDict.inactiveBondIdList. All other modes have the full pool.
    private static readonly ImmutableHashSet<string> LimitedPoolMissing = ImmutableHashSet.Create(
        Names["egirShip"], Names["kazimierzShip"], Names["skillfulShip"], Names["miraShip"],
        Names["investShip"], Names["raidShip"], Names["soloShip"], Names["suntShip"]);

    internal static IReadOnlySet<string> MissingForMode(byte index) =>
        index != byte.MaxValue && CaptureContract.Modes[index].Key is "mode_single_funny" or "mode_multi_funny"
            or "mode_single_1" or "mode_single_2" or "mode_single_3" or "mode_single_4"
            ? LimitedPoolMissing : ImmutableHashSet<string>.Empty;

    private readonly record struct Origin(int Run, long Capture, long? Match, bool Battle, long Stream)
    {
        internal static Origin From(PassiveMatchSnapshot snapshot) =>
            new(snapshot.RunRevision, snapshot.CaptureRevision, snapshot.MatchGeneration, snapshot.MatchBans,
                snapshot.MatchBans ? snapshot.BattleStreamGeneration : snapshot.RoomStreamGeneration);
    }

    private Origin _last;
    private HashSet<string>? _applied;
    private IReadOnlySet<string> _visualMissing = ImmutableHashSet<string>.Empty;
    private IReadOnlySet<string> _missing = ImmutableHashSet<string>.Empty;
    private HashSet<string>? _automatic;

    public static bool IsCurrent(PassiveMatchSnapshot snapshot, int run, long capture) =>
        snapshot.RunRevision == run && snapshot.CaptureRevision == capture &&
        snapshot.Bans.Freshness == DataFreshness.Complete && !snapshot.Bans.Value.IsDefault &&
        snapshot.Bans.Value.All(Names.ContainsKey);

    // A confirmed opening advances the scanner revision before the coordinator
    // has received any frame for it. Bind this opening to the first valid stream.
    public void BeginOpening(int run, long capture)
    {
        if (_last.Capture != capture || _last.Battle || _last.Stream == 0)
            _automatic = null;
        _applied = null;
        _visualMissing = _missing = ImmutableHashSet<string>.Empty;
        _last = new(run, capture, null, false, 0);
    }

    public BanScreenResult MergeVisual(BanScreenResult visual, PassiveMatchSnapshot snapshot, int run, long capture)
    {
        if (_last.Run != run || _last.Capture != capture) BeginOpening(run, capture);
        _visualMissing = _missing = visual.MissingCovenants;
        var visualBans = visual.CoreCovenants.Concat(visual.AdditionalCovenants)
            .Where(c => c.IsBanned).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        if (!IsCurrent(snapshot, run, capture))
        {
            _applied = visualBans;
            return visual;
        }
        _last = Origin.From(snapshot);
        _applied = BannedNames(snapshot);
        _missing = MergeMissing(snapshot);
        return _applied.SetEquals(visualBans) && _missing.SetEquals(visual.MissingCovenants)
            ? visual : BuildResult(visual.EnemyFaction);
    }

    private IReadOnlySet<string> MergeMissing(PassiveMatchSnapshot snapshot)
    {
        var missing = snapshot.MissingCovenants;
        if (_visualMissing.Count == 0) return missing;
        if (missing.Count == 0) return _visualMissing;
        return _visualMissing.Union(missing).ToHashSet(StringComparer.Ordinal);
    }

    public BanScreenResult? Take(PassiveMatchSnapshot snapshot, int run, long capture)
    {
        if (!IsCurrent(snapshot, run, capture)) return null;
        var key = Origin.From(snapshot);
        bool sameContext = _last.Run == run && _last.Capture == capture;
        bool promotion = !_last.Battle && key.Battle && key.Match == _last.Match + 1;
        bool sameOpening = sameContext && (_last.Match == null || promotion ||
            _last.Match == key.Match && _last.Battle == key.Battle);
        bool duplicateSource = _last == key || _last.Match == null || promotion;
        if (!sameOpening)
        {
            _visualMissing = ImmutableHashSet<string>.Empty;
            _automatic = null;
        }
        _last = key;
        var banned = BannedNames(snapshot);
        var missing = MergeMissing(snapshot);
        if (sameOpening && duplicateSource && _applied?.SetEquals(banned) == true && _missing.SetEquals(missing)) return null;
        _missing = missing;
        _applied = banned;
        return BuildResult(null);
    }

    private static HashSet<string> BannedNames(PassiveMatchSnapshot snapshot) =>
        snapshot.Bans.Value.Select(id => Names[id]).ToHashSet(StringComparer.Ordinal);

    private BanScreenResult BuildResult(string? enemy)
    {
        CovenantBanState[] Pool(IReadOnlyList<string> names) => names.Where(name => !_missing.Contains(name))
            .Select(name => new CovenantBanState(name, _applied!.Contains(name), 0)).ToArray();
        return new(Pool(core), Pool(additional), enemy, _missing);
    }

    // Compare with the previous automatic set before enriching it. User additions
    // must remain manual so ClearRunBans can later keep them.
    public void ApplyAutomatic(BanViewModel model, IReadOnlyList<string> names)
    {
        var next = names.ToHashSet(StringComparer.Ordinal);
        if (_automatic == null)
            model.SetBans(next);
        else if (!_automatic.SetEquals(next))
        {
            var added = model.BannedNames.Except(_automatic).ToHashSet(StringComparer.Ordinal);
            var removed = _automatic.Except(model.BannedNames).ToHashSet(StringComparer.Ordinal);
            model.SetBans(next.Except(removed).Except(added));
            foreach (string name in added) model.ToggleBan(name);
            // Keep explicit overrides distinguishable if a later correction
            // happens to agree with the user, then changes again.
            next.ExceptWith(added);
            next.UnionWith(removed);
        }
        _automatic = next;
    }
}
