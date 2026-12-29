using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Core.Data;

/// <summary>One generation of catalogues. Collections are immutable, each generation owns its own
/// model instances (including the roster fields used by existing operator bindings).</summary>
public sealed class GameDataSnapshot
{
    private GameDataSnapshot() { }
    public required DataAssetResolver Resolver { get; init; }
    public DataManifest? ActiveManifest => Resolver.ActiveManifest;
    public string DataVersion => ActiveManifest?.DataVersion ?? "";
    public bool IsHotDataActive => Resolver.IsHotDataActive;
    public required IReadOnlyList<Operator> Operators { get; init; }
    public required IReadOnlyList<Equipment> Equipment { get; init; }
    public required IReadOnlyList<string> ManualJobChangeEquipments { get; init; }
    public required IReadOnlyList<CovenantInfo> Covenants { get; init; }
    public required IReadOnlyDictionary<string, string> JobChangeEquipmentToCovenant { get; init; }
    public required CovenantCalculator CovenantCalculator { get; init; }
    public required IReadOnlyList<Strategy> Strategies { get; init; }
    public required IReadOnlyList<GameVersion> VersionChanges { get; init; }
    public required IReadOnlyList<CodexTactic> Tactics { get; init; }
    public required IReadOnlyList<CodexBounty> Bounties { get; init; }
    public required BossDataService Bosses { get; init; }
    public required EnemyTypeDataService EnemyTypes { get; init; }
    public required EnemyCatalog EnemyCatalog { get; init; }
    public required IPlacementSampleProvider PlacementSamples { get; init; }
    public required GarrisonBoardData BoardData { get; init; }
    public required GarrisonRoundRouteStore RoundRoutes { get; init; }
    public required LoadoutIconIndex LoadoutIcons { get; init; }
    public required IReadOnlyDictionary<string, string> SkinAvatarMap { get; init; }
    public required RunEffectCatalog EffectCatalog { get; init; }
    public required string ShopThemeRefs { get; init; }
    public required GameShopThemeDetector ThemeDetector { get; init; }
    public required SearchMatch.Index SearchIndex { get; init; }
    public required IReadOnlyList<string> ShopNames { get; init; }
    public required IReadOnlyList<string> CoreNames { get; init; }
    public required IReadOnlyList<string> AdditionalNames { get; init; }

    private static void ValidateIconReferences(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray()) ValidateIconReferences(child);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object) return;
        foreach (var field in element.EnumerateObject())
        {
            if (field.Name.Equals("icon", StringComparison.OrdinalIgnoreCase) ||
                field.Name.EndsWith("iconPath", StringComparison.OrdinalIgnoreCase))
            {
                if (field.Value.GetString() is not { Length: > 0 } path) continue;
                DataManifest.CheckPath(path);
                if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg"))
                    throw new InvalidDataException($"无效图标路径：{path}");
            }
            else ValidateIconReferences(field.Value);
        }
    }

    public static async Task<GameDataSnapshot> LoadAsync(DataAssetResolver resolver,
        IReadOnlyDictionary<string, CustomRosterEntry>? selectedCustom = null)
    {
        var samples = PlacementSampleProvider.Load(resolver);
        var versions = await GameVersion.LoadAsync(resolver);
        if (resolver.IsHotDataActive)
        {
            foreach (var asset in resolver.ActiveManifest!.Files)
            {
                using var file = resolver.OpenRead(asset.Path);
                switch (Path.GetExtension(asset.Path).ToLowerInvariant())
                {
                    case ".json":
                        using (var json = JsonDocument.Parse(file))
                            ValidateIconReferences(json.RootElement);
                        break;
                    case ".jpg":
                    case ".png":
                        using (System.Drawing.Image.FromStream(file, false, true)) { }
                        break;
                }
            }
        }
        var store = new JsonDataStore(resolver);
        var operators = await store.LoadOperatorsAsync();
        var custom = await store.LoadCustomOperatorsAsync();
        foreach (var op in custom) op.SetRosterEntry(selectedCustom?.GetValueOrDefault(op.Name));
        var (equipment, manual) = await store.LoadEquipmentAsync();
        var (covenants, mapping) = await store.LoadCovenantsAsync();
        if (operators.Count == 0 || equipment.Count == 0 || covenants.Count == 0 ||
            covenants.DistinctBy(c => c.Name).Count() != covenants.Count)
            throw new InvalidDataException("基础数据为空或存在重复盟约");
        if (equipment.Any(e => string.IsNullOrWhiteSpace(e.Name) || e.Categories == null) ||
            equipment.DistinctBy(e => e.Name).Count() != equipment.Count ||
            operators.Any(o => o.IsCustom) || custom.Any(o => !o.IsCustom) ||
            custom.DistinctBy(o => o.Name).Count() != custom.Count ||
            covenants.Any(c => string.IsNullOrWhiteSpace(c.Name)))
            throw new InvalidDataException("装备、自选干员或盟约目录无效");
        operators.AddRange(custom);
        foreach (var op in operators)
        {
            if (string.IsNullOrWhiteSpace(op.Name) || op.RequiredStrategyId == null ||
                op.CoreCovenants == null || op.AdditionalCovenants == null ||
                op.Normal?.Traits == null || op.Elite?.Traits == null ||
                op.Normal.Traits.Concat(op.Elite.Traits).Any(t => t.TraitDescription == null))
                throw new InvalidDataException($"干员资料无效：{op.Name}");
        }
        var bosses = new BossDataService();
        var types = new EnemyTypeDataService();
        await Task.WhenAll(bosses.LoadAsync(resolver), types.LoadAsync(resolver));
        if (bosses.Bosses.Count == 0 || !types.HasEntries)
            throw new InvalidDataException("首领或敌人类型为空");
        if (bosses.Bosses.Any(b => b.Hp == null || b.AbilityList == null || b.Aliases == null || b.DamageTypes == null))
            throw new InvalidDataException("首领资料缺少字段");
        var tactics = await store.LoadTacticsAsync();
        var bounties = CodexBounty.Load(resolver);
        var effects = tactics.ToDictionary(t => t.Id, t => new RunEffect(t.Name, t.Desc, false));
        foreach (var bounty in bounties)
            effects.Add(bounty.Id, RunEffect.FromBounty(bounty.Title, bounty.Text, bounty.Rounds));
        var board = await GarrisonBoardStore.LoadAsync(resolver) ?? throw new InvalidDataException("缺少棋盘");
        var routes = await GarrisonRoundRouteStore.LoadAsync(resolver) ?? throw new InvalidDataException("缺少路线");
        var theme = resolver.RequirePath("shop_theme_refs.json");
        var icons = await LoadoutIconIndex.LoadAsync(resolver);
        if (icons.Skills == null || icons.Modules == null) throw new InvalidDataException("缺少技能与模组索引");
        IReadOnlyList<string> Names(bool core) => covenants.Where(c =>
                string.Equals(c.BondType, "SEASON", StringComparison.OrdinalIgnoreCase) == core)
            .Select(c => c.Name).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToImmutableArray();
        return new()
        {
            Resolver = resolver, Operators = operators.ToImmutableArray(), Equipment = equipment.ToImmutableArray(),
            ManualJobChangeEquipments = manual.ToImmutableArray(), Covenants = covenants.ToImmutableArray(),
            JobChangeEquipmentToCovenant = mapping.ToFrozenDictionary(),
            CovenantCalculator = new(operators, covenants, mapping),
            Strategies = (await store.LoadStrategiesAsync()).ToImmutableArray(),
            VersionChanges = versions,
            Tactics = tactics.ToImmutableArray(), Bounties = bounties.ToImmutableArray(),
            Bosses = bosses, EnemyTypes = types, EnemyCatalog = new(resolver),
            PlacementSamples = samples, BoardData = board, RoundRoutes = routes, LoadoutIcons = icons,
            SkinAvatarMap = (await store.LoadSkinAvatarMapAsync()).ToFrozenDictionary(),
            EffectCatalog = new(effects), ShopThemeRefs = theme, ThemeDetector = new(theme),
            SearchIndex = SearchMatch.Read(resolver), CoreNames = Names(true), AdditionalNames = Names(false),
            ShopNames = operators.Where(o => !o.IsRotatedOut && o.RequiredStrategyId.Length == 0).Select(o => o.Name)
                .Concat(equipment.Select(e => e.Name)).Distinct().ToImmutableArray()
        };
    }
}
