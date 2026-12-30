// Modified for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Text.Json.Serialization;

namespace HongxueCompanion.Core.Models;

public enum TrackingType
{
    Operator,
    Equipment
}

/// <summary>
/// Why a tracked equipment is wanted: in an operator's equipment slots (装备), a priority candidate (优先) or a
/// plain candidate (候选). When several operators want it, the strongest reason wins.
/// </summary>
public enum TrackedEquipmentKind
{
    Planned,
    Priority,
    Candidate,
}

/// <summary>成型阵容 = part of the final lineup (green); 过渡 = only used on the way (orange).</summary>
public enum TrackingRole
{
    Final,
    Transition
}

// Live shopping information is separate from the saved tracking targets.
public sealed record ShopPoolOdds(int Tier, int Initial, int Own, int Teammates, bool IsCustom, bool Unlocked,
    int PoolRemaining, int Slots, bool Multiplayer, bool TeamSynced)
{
    public int Remaining => Math.Max(0, Initial - Own - Teammates);
    public bool Low => Unlocked && Remaining <= 1;
    private double PerSlot => Unlocked ? (double)Remaining / Math.Max(1, PoolRemaining) : 0;
    public double Rate => Math.Min(1, PerSlot * Slots);
    public double AtLeastOne => 1 - Math.Pow(1 - PerSlot, Slots);

    public string Badge => !Unlocked ? $"{Tier}级解锁" : Remaining == 0 ? "已空 · 0%"
        : $"剩 {Remaining}/{Initial} · {Rate:0.##%}";
    public string Details
    {
        get
        {
            string source = IsCustom ? " · 自选独立" : !Multiplayer ? ""
                : TeamSynced ? $"\n队友占用随场景同步 · {Teammates} 张" : "\n队友占用未同步";
            string rate = !Unlocked ? Badge : Remaining == 0 ? "0%"
                : $"{Remaining}/{PoolRemaining} × {Slots} = {Rate:0.##%}";
            return $"剩余 {Remaining}/{Initial} 张 · 本人占用 {Own} 张{source}\n可用池剩余 {PoolRemaining} 张\n"
                + $"单刷期望出率 {rate}\n单刷至少出 1 张 {AtLeastOne:0.##%}";
        }
    }
}

public class TrackingEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("type")]
    public TrackingType Type { get; set; }

    [JsonPropertyName("transformedCovenant")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TransformedCovenant { get; set; }

    [JsonPropertyName("equipments")]
    public List<string> Equipments { get; set; } = [];

    /// <summary>Operators only: candidate equipment from the lineup; tracked as equipment entries.</summary>
    [JsonPropertyName("candidateEquipments")]
    public List<CandidateEquipment> CandidateEquipments { get; set; } = [];

    /// <summary>Equipment only, derived from the tracked operators (manual entries stay <see cref="TrackedEquipmentKind.Planned"/>).</summary>
    [JsonPropertyName("equipmentKind")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TrackedEquipmentKind EquipmentKind { get; set; }

    [JsonPropertyName("isElite")]
    public bool IsElite { get; set; }

    [JsonPropertyName("alwaysTrack")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AlwaysTrack { get; set; }

    [JsonPropertyName("isAcquired")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsAcquired { get; set; }

    [JsonPropertyName("isManual")]
    public bool IsManual { get; set; } = true;

    [JsonPropertyName("role")]
    public TrackingRole Role { get; set; } = TrackingRole.Final;

    /// <summary>Route stages that use this operator (route import only), e.g. “开局 · 前期”.</summary>
    [JsonPropertyName("stages")]
    public string Stages { get; set; } = "";

    /// <summary>
    /// 过渡 only: terminal level from which every route stage using this operator is behind the player
    /// (see <see cref="PlannedRoute.ExpiresAt"/>); 0 = never.
    /// </summary>
    [JsonPropertyName("expiresAt")]
    public int ExpiresAt { get; set; }

    [JsonPropertyName("origins")]
    public List<TrackingOrigin> Origins { get; set; } = [];

    [JsonIgnore]
    public string PlaceholderProgress { get; internal set; } = "";

    [JsonIgnore]
    public bool PlaceholderSatisfied { get; internal set; }

    [JsonIgnore]
    public bool IsPlaceholderAlternative { get; internal set; }

    [JsonIgnore]
    public bool IsComplete => IsAcquired || PlaceholderSatisfied && !AlwaysTrack;

    [JsonIgnore]
    public bool IsStageActive { get; set; } = true;

    [JsonIgnore]
    public bool IsTransition => Role == TrackingRole.Transition;

    /// <summary>Set by the tracking list from the current terminal level; expired entries get no shop marker.</summary>
    [JsonIgnore]
    public bool IsExpired { get; set; }

    public bool ExpiredAt(int terminalLevel) => IsTransition && ExpiresAt > 0 && terminalLevel >= ExpiresAt;
}
