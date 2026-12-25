using System.Text.Json;

namespace HongxueCompanion.Core.Models;

public enum ShopMarkerMode { Icon, Text }
public enum ShopMarkerAnchor { NameTop, CardTopCenter, CardTopLeft, CardTopRight }
public enum ShopMarkerIcon { Check, Star, Diamond, Arrow }
public enum ShopMarkerTarget { Stage, RequiredEquipment, AlternativeEquipment, AllEquipment }

public readonly record struct ResolvedShopMarker(bool Visible, ShopMarkerMode Mode, ShopMarkerAnchor Position,
    ShopMarkerIcon Icon, string Label, string Color);

public class ShopMarkerStyle
{
    internal const string MainColor = "#4CAF50";
    internal const string TransitionColor = "#FF9800";
    public bool Enabled { get; set; } = true;
    public ShopMarkerIcon Icon { get; set; }
    public string Label { get; set; } = "";
    public string Color { get; set; } = "";

    internal void Normalize(bool transition = false)
    {
        Label = Label?.Trim() ?? "";
        if (Label.Length is < 1 or > 4 || Label.Any(char.IsControl))
            Label = transition ? "过渡" : "必抓";
        if (Color is not { Length: 7 } || Color[0] != '#' || Color.AsSpan(1).ContainsAnyExcept("0123456789abcdefABCDEF"))
            Color = transition ? TransitionColor : MainColor;
    }
}

public sealed class ShopMarkerRule : ShopMarkerStyle
{
    public ShopMarkerTarget BindTarget { get; set; }
    public string Stage { get; set; } = "";

    internal bool Matches(TrackingEntry entry)
    {
        if (BindTarget == ShopMarkerTarget.Stage)
        {
            if (Stage.Length == 0) return false;
            // Final lineup origins store an empty stage name. Manual targets have no such stage.
            if (Stage == "成型" && entry.Type == TrackingType.Operator && entry.Role == TrackingRole.Final &&
                entry.Stages.Length == 0 && !entry.IsManual) return true;
            return !string.IsNullOrEmpty(entry.Stages) && (entry.Stages == Stage ||
                entry.Stages.Contains(" · ", StringComparison.Ordinal) &&
                entry.Stages.Split(" · ", StringSplitOptions.TrimEntries).Contains(Stage));
        }

        return entry.Type == TrackingType.Equipment && BindTarget switch
        {
            ShopMarkerTarget.RequiredEquipment => entry.Role == TrackingRole.Final &&
                entry.EquipmentKind is TrackedEquipmentKind.Planned or TrackedEquipmentKind.Priority,
            ShopMarkerTarget.AlternativeEquipment => entry.EquipmentKind == TrackedEquipmentKind.Candidate || entry.IsTransition,
            ShopMarkerTarget.AllEquipment => true,
            _ => false
        };
    }
}

public sealed class ShopMarkerSettings
{
    internal static readonly ShopMarkerSettings Defaults = new();
    public const int MaxRules = 12;
    public ShopMarkerMode Mode { get; set; }
    public ShopMarkerAnchor Position { get; set; }
    public List<ShopMarkerRule> Rules { get; set; } = [];
    public ShopMarkerStyle Main { get; set; } = new() { Label = "必抓", Color = ShopMarkerStyle.MainColor };
    public ShopMarkerStyle Transition { get; set; } = new() { Label = "过渡", Color = ShopMarkerStyle.TransitionColor };

    public void Normalize()
    {
        if (Rules is null || Rules.Count > MaxRules || Main is null || Transition is null)
            throw new JsonException("商店标记种类列表无效");
        Main.Normalize();
        Transition.Normalize(transition: true);
        foreach (var rule in Rules)
        {
            if (rule is null) throw new JsonException("商店标记种类为空");
            rule.Stage = rule.Stage?.Trim() ?? "";
            rule.Normalize();
        }
    }

    public ResolvedShopMarker Resolve(ShopMarkerStyle style) =>
        new(style.Enabled, Mode, Position, style.Icon, style.Label, style.Color);

    public ResolvedShopMarker Resolve(IEnumerable<TrackingEntry> entries, bool transition)
    {
        foreach (var rule in Rules)
            if (entries.Any(rule.Matches)) return Resolve(rule);
        return Resolve(transition ? Transition : Main);
    }
}
